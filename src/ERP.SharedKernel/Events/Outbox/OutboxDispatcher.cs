using System.Reflection;
using System.Text.Json;
using ERP.SharedKernel.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// Background dispatcher for the outbox (TDS v2.0 §4.6, milestones M8/M12).
/// Polls the outbox store for due messages, deserializes each payload to
/// its integration event type and delivers it to every registered
/// <see cref="IIntegrationEventHandler{TEvent}"/>, then to every registered
/// <see cref="IOutboxExternalPublisher"/> adapter (milestone M12; the
/// Postmaster transport is the first). Failed deliveries retry with
/// exponential backoff until <see cref="OutboxOptions.MaxAttempts"/>,
/// after which the message is parked as
/// <see cref="OutboxMessageStatus.Failed"/> for inspection.
/// <para>
/// Infrastructure errors (e.g. database unreachable) never crash the
/// host: the cycle logs a warning and retries after the poll interval.
/// </para>
/// </summary>
public class OutboxDispatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxDispatcher> _logger;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxDispatcher"/> class.
    /// </summary>
    /// <param name="scopeFactory">The scope factory (per-cycle scopes).</param>
    /// <param name="logger">The logger.</param>
    /// <param name="options">The outbox options.</param>
    /// <param name="timeProvider">The time source for retry backoff.</param>
    public OutboxDispatcher(
        IServiceScopeFactory scopeFactory,
        ILogger<OutboxDispatcher> logger,
        IOptions<OutboxOptions> options,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.AutoDispatch)
        {
            _logger.LogInformation("Outbox dispatcher: AutoDispatch is off, staying idle");
            return;
        }

        _logger.LogInformation(
            "Outbox dispatcher: polling every {PollInterval}, batch {BatchSize}, max attempts {MaxAttempts}",
            _options.PollInterval, _options.BatchSize, _options.MaxAttempts);

        while (!stoppingToken.IsCancellationRequested)
        {
            var dispatched = 0;
            try
            {
                dispatched = await DispatchDueOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Infrastructure errors must never crash the host: log and
                // retry after the poll interval.
                _logger.LogWarning(ex, "Outbox dispatch cycle failed");
            }

            if (dispatched == 0)
            {
                try
                {
                    await Task.Delay(_options.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Runs one dispatch cycle: claim due messages, deliver each to all
    /// registered handlers, mark the outcome. Public so hosts and tests
    /// can drive the dispatcher deterministically (M8 acceptance: bus ->
    /// outbox -> background dispatcher end to end).
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of messages handled in this cycle.</returns>
    public async Task<int> DispatchDueOnceAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        var resolver = scope.ServiceProvider.GetRequiredService<IIntegrationEventTypeResolver>();

        var batch = await store.ClaimDueAsync(_options.BatchSize, cancellationToken);
        var dispatched = 0;
        foreach (var message in batch)
        {
            await DispatchSingleAsync(scope.ServiceProvider, store, resolver, message, cancellationToken);
            dispatched++;
        }

        return dispatched;
    }

    private async Task DispatchSingleAsync(
        IServiceProvider services,
        IOutboxStore store,
        IIntegrationEventTypeResolver resolver,
        OutboxMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            var eventType = resolver.Resolve(message.EventType);
            if (eventType is null)
            {
                await MarkFailedAsync(
                    store, message,
                    $"No loaded integration event type named '{message.EventType}'",
                    cancellationToken);
                return;
            }

            var integrationEvent =
                JsonSerializer.Deserialize(message.Payload, eventType, OutboxSerialization.Options)
                as IntegrationEvent;
            if (integrationEvent is null)
            {
                await MarkFailedAsync(
                    store, message,
                    $"Payload for '{message.EventType}' is not valid JSON",
                    cancellationToken);
                return;
            }

            var handlerInterfaceType = typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);
            foreach (var handler in services.GetServices(handlerInterfaceType))
            {
                var handleMethod = handlerInterfaceType.GetMethod(
                    nameof(IIntegrationEventHandler<IntegrationEvent>.HandleAsync));
                var invocation = handleMethod!.Invoke(handler, new object[] { integrationEvent, cancellationToken });
                if (invocation is Task task)
                {
                    await task;
                }
            }

            // External adapters (TDS v2.0 §4.6 leg 3, milestone M12): every
            // registered IOutboxExternalPublisher receives the event after
            // the in-process handlers, before the message is marked
            // dispatched. A throwing publisher fails the whole delivery
            // attempt (at-least-once: in-process handlers see the event
            // again on the retry pass), so adapters must be idempotent.
            foreach (var externalPublisher in services.GetServices<IOutboxExternalPublisher>())
            {
                await externalPublisher.PublishAsync(integrationEvent, cancellationToken);
            }

            await store.MarkDispatchedAsync(message, cancellationToken);
            OutboxTelemetry.RecordDispatched();
        }
        catch (Exception ex)
        {
            var error = ex is TargetInvocationException { InnerException: not null } targetInvocation
                ? targetInvocation.InnerException
                : ex;
            await MarkFailedAsync(store, message, error.Message, cancellationToken);
        }
    }

    private async Task MarkFailedAsync(
        IOutboxStore store,
        OutboxMessage message,
        string error,
        CancellationToken cancellationToken)
    {
        // Exponential backoff: base * 2^(attempt - 1), capped at
        // RetryMaxDelay. After MaxAttempts attempts the message is parked
        // as Failed (dead letter) for inspection.
        var attempts = message.AttemptCount + 1;
        DateTime? nextAttemptAt = null;
        if (attempts < _options.MaxAttempts)
        {
            var backoff = _options.RetryBaseDelay * Math.Pow(2, attempts - 1);
            if (backoff > _options.RetryMaxDelay)
            {
                backoff = _options.RetryMaxDelay;
            }

            nextAttemptAt = _timeProvider.GetUtcNow().UtcDateTime + backoff;
        }

        await store.MarkFailedAsync(message, error, nextAttemptAt, cancellationToken);
        OutboxTelemetry.RecordFailed();
        _logger.LogWarning(
            "Outbox: dispatch of {EventType} {EventId} failed (attempt {Attempt}/{MaxAttempts}): {Error}",
            message.EventType, message.Id, attempts, _options.MaxAttempts, error);
    }
}
