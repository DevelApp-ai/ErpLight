using System.Diagnostics.Metrics;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// OpenTelemetry emission point for outbox dispatch outcomes (TDS v2.0
/// §4.6, milestones M8/M12). Pure BCL meter: no OpenTelemetry package
/// dependency; the host's MeterProvider picks the meter up via
/// AddMeter("DevelApp.*") when telemetry is enabled, and emission is a no-op
/// when no listener is attached.
/// </summary>
public static class OutboxTelemetry
{
    /// <summary>
    /// The meter name.
    /// </summary>
    public const string MeterName = "DevelApp.Outbox";

    /// <summary>
    /// The meter instance for outbox dispatch metrics.
    /// </summary>
    public static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> DispatchedCounter =
        Meter.CreateCounter<long>("outbox.messages.dispatched", description: "Integration events successfully dispatched (in-process handlers + external adapters)");

    private static readonly Counter<long> FailedCounter =
        Meter.CreateCounter<long>("outbox.messages.failed", description: "Outbox delivery attempts that failed (retried with backoff; parked as dead letter after MaxAttempts)");

    /// <summary>
    /// Records a successfully dispatched message.
    /// </summary>
    public static void RecordDispatched() => DispatchedCounter.Add(1);

    /// <summary>
    /// Records a failed delivery attempt.
    /// </summary>
    public static void RecordFailed() => FailedCounter.Add(1);
}
