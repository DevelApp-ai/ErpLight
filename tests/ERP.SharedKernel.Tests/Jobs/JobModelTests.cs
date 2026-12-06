using ERP.SharedKernel.Jobs;

namespace ERP.SharedKernel.Tests.Jobs;

/// <summary>
/// Tests for the job ledger model and the blessed context (TDS v2.0 §4.7,
/// milestone M12): PJR-parity defaults, enum wire values, telemetry
/// constants and <see cref="JobExecutionContext"/> behavior.
/// </summary>
public class JobModelTests
{
    [Fact]
    public void Job_DefaultsToPendingWithEnqueueTime()
    {
        // Arrange + Act
        var before = DateTime.UtcNow.AddSeconds(-5);
        var job = new Job();
        var after = DateTime.UtcNow.AddSeconds(5);

        // Assert
        Assert.Equal(JobStatus.Pending, job.JobStatus);
        Assert.InRange(job.Enqueued, before, after);
        Assert.Null(job.JobExecutor);
        Assert.Null(job.JobData);
        Assert.Null(job.NextFireAtUtc);
        Assert.Null(job.LastOutcomeAtUtc);
    }

    [Fact]
    public void JobStatus_ValuesMatchPluginJobRunnerContract()
    {
        // The PJR wire contract: Pending=0, Running=1, Success=2, Failed=3.
        Assert.Equal(0, (int)JobStatus.Pending);
        Assert.Equal(1, (int)JobStatus.Running);
        Assert.Equal(2, (int)JobStatus.Success);
        Assert.Equal(3, (int)JobStatus.Failed);
    }

    [Fact]
    public void JobTelemetry_UsesPluginJobRunnerSourceAndTags()
    {
        // The stable wire contract (PJr-3): same source name and tag keys
        // as DevelApp.PluginJobRunner so both substrates feed one tracer.
        Assert.Equal("DevelApp.PluginJobRunner", JobTelemetry.ActivitySourceName);
        Assert.Equal("DevelApp.PluginJobRunner.JobExecution", JobTelemetry.ActivityNameJobExecution);
        Assert.Equal("pjr.job.job_id", JobTelemetry.TagJobId);
        Assert.Equal("pjr.job.correlation_id", JobTelemetry.TagCorrelationId);
        Assert.Equal("pjr.job.executor", JobTelemetry.TagJobExecutor);
        Assert.Equal("pjr.job.trigger_id", JobTelemetry.TagTriggerId);
        Assert.Equal("pjr.job.emitted_by", JobTelemetry.TagEmittedBy);
    }

    [Fact]
    public void JobExecutionContext_CarriesIdentityAndMetadata()
    {
        // Arrange
        var enqueued = new DateTimeOffset(2026, 12, 6, 2, 0, 0, TimeSpan.Zero);

        // Act
        var context = new JobExecutionContext(
            "42",
            "corr-m12",
            "FinanceDunning",
            emittedBy: "ERP.Host",
            triggerId: "dunning.trigger",
            triggerExpression: "0 0 2 * * ?",
            enqueuedAtUtc: enqueued);

        // Assert
        Assert.Equal("42", context.JobId);
        Assert.Equal("corr-m12", context.CorrelationId);
        Assert.Equal("FinanceDunning", context.JobExecutorName);
        Assert.Equal("ERP.Host", context.EmittedBy);
        Assert.Equal("dunning.trigger", context.TriggerId);
        Assert.Equal("0 0 2 * * ?", context.TriggerExpression);
        Assert.Equal(enqueued, context.EnqueuedAtUtc);
        Assert.Empty(context.Properties);
        Assert.NotNull(context.Properties);
    }

    [Fact]
    public void JobExecutionContext_LogAppendsInOrderAndSkipsEmpty()
    {
        // Arrange
        var context = new JobExecutionContext("1", "c", "e");

        // Act
        context.Log.Add("first");
        context.Log.Add(string.Empty);
        context.Log.Add(null!);
        context.Log.Add("second");

        // Assert
        Assert.Equal(new[] { "first", "second" }, context.Log.Messages);
    }

    [Fact]
    public void JobExecutionContext_PropertiesAreMutable()
    {
        // Arrange
        var context = new JobExecutionContext("1", "c", "e");

        // Act
        context.Properties["connection"] = "finance-db";

        // Assert
        Assert.Equal("finance-db", context.Properties["connection"]);
    }
}
