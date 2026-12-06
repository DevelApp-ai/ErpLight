using System.Diagnostics;
using DevelApp.Utility.Model;
using ERP.SharedKernel.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ERP.SharedKernel.Tests.Jobs;

/// <summary>
/// Tests for the <see cref="JobDispatcher"/> (TDS v2.0 §4.7, milestone
/// M12): pending jobs are dispatched to the matching
/// <see cref="IJobExecutor"/> with the blessed context, outcomes are
/// recorded on the row, missing executors fail the job, and executions
/// are tagged with the PluginJobRunner-aligned telemetry.
/// </summary>
public class JobDispatcherTests
{
    private sealed class ScriptedJobStore : IJobStore
    {
        private readonly List<Job> _batch = new();

        public List<Job> Enqueued { get; } = new();

        public List<(Job Job, bool Success, string? ReturnedJobData, string? Message, TimeSpan Duration)> Outcomes { get; } = new();

        public void ScriptNextBatch(params Job[] jobs)
        {
            _batch.Clear();
            _batch.AddRange(jobs);
        }

        public Task EnqueueAsync(Job job, CancellationToken cancellationToken = default)
        {
            Enqueued.Add(job);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Job>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Job>>(_batch.Take(maxBatchSize).ToList());

        public Task MarkOutcomeAsync(Job job, bool success, string? returnedJobData, string? message, TimeSpan duration, CancellationToken cancellationToken = default)
        {
            Outcomes.Add((job, success, returnedJobData, message, duration));
            return Task.CompletedTask;
        }

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private sealed class RecordingExecutor : IJobExecutor
    {
        private readonly (bool success, string returnedJobData, string error) _result;

        public RecordingExecutor((bool success, string returnedJobData, string error) result)
        {
            _result = result;
        }

        public List<IJobExecutionContext> Contexts { get; } = new();

        public List<string> JobData { get; } = new();

        public IdentifierString Name => "RecordingExecutor";

        public NamespaceString Module => "Test";

        public string Description => "Recording test executor";

        public SemanticVersionNumber Version => "1.0.0";

        public (bool success, string returnedJobData, string error) ExecuteJob(IJobExecutionContext jobExecutionContext, string jobData)
        {
            Contexts.Add(jobExecutionContext);
            JobData.Add(jobData);
            jobExecutionContext.Log.Add("executed by RecordingExecutor");
            return _result;
        }
    }

    private sealed class ThrowingExecutor : IJobExecutor
    {
        public IdentifierString Name => "ThrowingExecutor";

        public NamespaceString Module => "Test";

        public string Description => "Throwing test executor";

        public SemanticVersionNumber Version => "1.0.0";

        public (bool success, string returnedJobData, string error) ExecuteJob(IJobExecutionContext jobExecutionContext, string jobData)
            => throw new InvalidOperationException("executor exploded");
    }

    private static (ServiceProvider Provider, ScriptedJobStore Store) BuildHost(
        Action<JobsOptions>? configure = null,
        Action<ServiceCollection>? registerExtra = null)
    {
        var services = new ServiceCollection();
        var store = new ScriptedJobStore();
        services.AddSingleton<IJobStore>(store);
        registerExtra?.Invoke(services);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddErpLightJobs(configure);
        var provider = services.BuildServiceProvider();
        return (provider, store);
    }

    private static Job NewPendingJob(string executor, string correlationId = "corr-m12", string? triggerId = "dunning.trigger")
        => new()
        {
            JobId = 42,
            JobExecutor = executor,
            JobData = "{\"level\":1}",
            CorrelationId = correlationId,
            EmittedBy = "ERP.Host",
            TriggerId = triggerId,
            TriggerExpression = "0 0 2 * * ?",
            Enqueued = new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc),
            NextFireAtUtc = new DateTime(2026, 12, 7, 2, 0, 0, DateTimeKind.Utc)
        };

    [Fact]
    public async Task Dispatch_ExecutesJobWithBlessedContextAndRecordsSuccess()
    {
        // Arrange
        var executor = new RecordingExecutor((true, "{\"checked\":3}", string.Empty));
        var (provider, store) = BuildHost(registerExtra: services =>
            services.AddSingleton<IJobExecutor>(executor));
        store.ScriptNextBatch(NewPendingJob("RecordingExecutor"));
        var dispatcher = provider.GetRequiredService<JobDispatcher>();

        // Act
        var executed = await dispatcher.DispatchDueOnceAsync();

        // Assert
        Assert.Equal(1, executed);
        var context = Assert.Single(executor.Contexts);
        Assert.Equal("42", context.JobId);
        Assert.Equal("corr-m12", context.CorrelationId);
        Assert.Equal("RecordingExecutor", context.JobExecutorName);
        Assert.Equal("ERP.Host", context.EmittedBy);
        Assert.Equal("dunning.trigger", context.TriggerId);
        Assert.Equal("0 0 2 * * ?", context.TriggerExpression);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 2, 0, 0, TimeSpan.Zero), context.EnqueuedAtUtc);
        Assert.Equal("{\"level\":1}", Assert.Single(executor.JobData));

        var (job, success, returnedJobData, message, _) = Assert.Single(store.Outcomes);
        Assert.True(success);
        Assert.Equal("{\"checked\":3}", returnedJobData);
        Assert.Equal("executed by RecordingExecutor", message);
    }

    [Fact]
    public async Task Dispatch_ExecutorReportsFailure_RecordsFailedOutcome()
    {
        // Arrange
        var executor = new RecordingExecutor((false, string.Empty, "three invoices need review"));
        var (provider, store) = BuildHost(registerExtra: services =>
            services.AddSingleton<IJobExecutor>(executor));
        store.ScriptNextBatch(NewPendingJob("RecordingExecutor"));
        var dispatcher = provider.GetRequiredService<JobDispatcher>();

        // Act
        await dispatcher.DispatchDueOnceAsync();

        // Assert
        var (_, success, returnedJobData, message, _) = Assert.Single(store.Outcomes);
        Assert.False(success);
        Assert.Null(returnedJobData);
        Assert.Equal("three invoices need review", message);
    }

    [Fact]
    public async Task Dispatch_ExecutorThrows_RecordsFailedOutcome()
    {
        // Arrange
        var (provider, store) = BuildHost(registerExtra: services =>
            services.AddSingleton<IJobExecutor>(new ThrowingExecutor()));
        store.ScriptNextBatch(NewPendingJob("ThrowingExecutor"));
        var dispatcher = provider.GetRequiredService<JobDispatcher>();

        // Act
        await dispatcher.DispatchDueOnceAsync();

        // Assert: the crash is recorded as a failed outcome, not an
        // unhandled dispatcher error.
        var (_, success, _, message, _) = Assert.Single(store.Outcomes);
        Assert.False(success);
        Assert.Equal("executor exploded", message);
    }

    [Fact]
    public async Task Dispatch_UnknownExecutor_RecordsFailedOutcome()
    {
        // Arrange: a job for an executor no plugin registered (e.g. the
        // plugin is not installed).
        var (provider, store) = BuildHost();
        store.ScriptNextBatch(NewPendingJob("FinanceDunning"));
        var dispatcher = provider.GetRequiredService<JobDispatcher>();

        // Act
        await dispatcher.DispatchDueOnceAsync();

        // Assert
        var (_, success, _, message, _) = Assert.Single(store.Outcomes);
        Assert.False(success);
        Assert.Contains("FinanceDunning", message);
        Assert.Contains("No IJobExecutor", message);
    }

    [Fact]
    public async Task Dispatch_MatchesExecutorByTypeFullName()
    {
        // Arrange: the PJR convention also allows namespace.className form.
        var executor = new RecordingExecutor((true, "{}", string.Empty));
        var (provider, store) = BuildHost(registerExtra: services =>
            services.AddSingleton<IJobExecutor>(executor));
        var fullName = typeof(RecordingExecutor).FullName;
        store.ScriptNextBatch(NewPendingJob(fullName!));
        var dispatcher = provider.GetRequiredService<JobDispatcher>();

        // Act
        await dispatcher.DispatchDueOnceAsync();

        // Assert
        Assert.Single(executor.Contexts);
        var (_, success, _, _, _) = Assert.Single(store.Outcomes);
        Assert.True(success);
    }

    [Fact]
    public async Task Dispatch_StartsJobActivityWithPjrTags()
    {
        // Arrange: a listener captures activities from the shared
        // DevelApp.PluginJobRunner source.
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == JobTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => activities.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);

        var executor = new RecordingExecutor((true, "{}", string.Empty));
        var (provider, store) = BuildHost(registerExtra: services =>
            services.AddSingleton<IJobExecutor>(executor));
        store.ScriptNextBatch(NewPendingJob("RecordingExecutor", correlationId: "corr-telemetry"));
        var dispatcher = provider.GetRequiredService<JobDispatcher>();

        // Act
        await dispatcher.DispatchDueOnceAsync();

        // Assert: the PJR-aligned source and tag keys carry the job
        // identity, so traces correlate across substrates (PJr-3).
        var activity = Assert.Single(activities);
        Assert.Equal(JobTelemetry.ActivityNameJobExecution, activity.OperationName);
        Assert.Equal("42", GetTag(activity, JobTelemetry.TagJobId));
        Assert.Equal("corr-telemetry", GetTag(activity, JobTelemetry.TagCorrelationId));
        Assert.Equal("RecordingExecutor", GetTag(activity, JobTelemetry.TagJobExecutor));
        Assert.Equal("dunning.trigger", GetTag(activity, JobTelemetry.TagTriggerId));
        Assert.Equal("ERP.Host", GetTag(activity, JobTelemetry.TagEmittedBy));
    }

    /// <summary>
    /// Reads a tag from an activity's <see cref="Activity.TagObjects"/>
    /// (net8.0 has no <c>Activity.GetTagValue</c>, which is .NET 9+).
    /// </summary>
    /// <param name="activity">The activity.</param>
    /// <param name="key">The tag key.</param>
    /// <returns>The tag value as a string, or null.</returns>
    private static string? GetTag(Activity activity, string key)
    {
        foreach (var (tagKey, value) in activity.TagObjects)
        {
            if (string.Equals(tagKey, key, StringComparison.Ordinal))
            {
                return value as string;
            }
        }

        return null;
    }
}
