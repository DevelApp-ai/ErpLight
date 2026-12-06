using ERP.Host.Services.Jobs;
using ERP.SharedKernel.Jobs;
using Quartz;
using Quartz.Impl.Triggers;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Tests for the Quartz emission bridge (TDS v2.0 §4.7, milestone M12):
/// schedules build Quartz job details/triggers with the schedule metadata,
/// and each emitted job row carries the PJR contract fields (correlation
/// id, emitted-by, trigger identity, next fire time).
/// </summary>
public class QuartzEmissionTests
{
    [Fact]
    public void BuildJobDetail_CarriesExecutorAndScheduleInJobData()
    {
        // Arrange
        var schedule = new JobScheduleOptions
        {
            Name = "dunning-nightly",
            JobExecutor = "FinanceDunning",
            CronExpression = "0 0 2 * * ?",
            JobData = "{\"level\":1}"
        };

        // Act
        var detail = QuartzJobScheduler.BuildJobDetail(schedule);

        // Assert
        Assert.Equal("dunning-nightly", detail.Key.Name);
        Assert.Equal(typeof(QuartzEmissionJob), detail.JobType);
        Assert.Equal("FinanceDunning", detail.JobDataMap.GetString(QuartzEmissionJob.ExecutorKey));
        Assert.Equal("dunning-nightly", detail.JobDataMap.GetString(QuartzEmissionJob.ScheduleNameKey));
        Assert.Equal("0 0 2 * * ?", detail.JobDataMap.GetString(QuartzEmissionJob.TriggerExpressionKey));
        Assert.Equal("{\"level\":1}", detail.JobDataMap.GetString(QuartzEmissionJob.JobDataKey));
    }

    [Fact]
    public void BuildJobDetail_WithoutJobData_OmitsTheKey()
    {
        // Arrange
        var schedule = new JobScheduleOptions
        {
            Name = "reorder",
            JobExecutor = "InventoryReorderPoint",
            IntervalSeconds = 900
        };

        // Act
        var detail = QuartzJobScheduler.BuildJobDetail(schedule);

        // Assert: Quartz's JobDataMap.GetString throws on a missing key, so
        // absence is asserted through ContainsKey.
        Assert.False(detail.JobDataMap.ContainsKey(QuartzEmissionJob.JobDataKey));
        Assert.Equal("interval:900s", detail.JobDataMap.GetString(QuartzEmissionJob.TriggerExpressionKey));
    }

    [Fact]
    public void BuildTrigger_CronSchedule_BuildsCronTrigger()
    {
        // Arrange
        var schedule = new JobScheduleOptions
        {
            Name = "dunning-nightly",
            JobExecutor = "FinanceDunning",
            CronExpression = "0 0 2 * * ?"
        };

        // Act
        var trigger = QuartzJobScheduler.BuildTrigger(schedule);

        // Assert
        Assert.Equal("dunning-nightly.trigger", trigger.Key.Name);
        var cronTrigger = Assert.IsType<CronTriggerImpl>(trigger);
        Assert.Equal("0 0 2 * * ?", cronTrigger.CronExpressionString);
    }

    [Fact]
    public void BuildTrigger_IntervalSchedule_RepeatsForever()
    {
        // Arrange
        var schedule = new JobScheduleOptions
        {
            Name = "reorder",
            JobExecutor = "InventoryReorderPoint",
            IntervalSeconds = 900
        };

        // Act
        var trigger = QuartzJobScheduler.BuildTrigger(schedule);

        // Assert
        var simpleTrigger = Assert.IsType<SimpleTriggerImpl>(trigger);
        Assert.Equal(TimeSpan.FromSeconds(900), simpleTrigger.RepeatInterval);
        Assert.Equal(SimpleTriggerImpl.RepeatIndefinitely, simpleTrigger.RepeatCount);
    }

    [Fact]
    public void BuildTrigger_NoCronOrInterval_Throws()
    {
        // Arrange: a schedule entry with neither trigger source must be
        // rejected loudly (it is then skipped by the scheduler host).
        var schedule = new JobScheduleOptions { Name = "broken", JobExecutor = "FinanceDunning" };

        // Act + Assert
        Assert.Throws<ArgumentException>(() => QuartzJobScheduler.BuildTrigger(schedule));
    }

    [Fact]
    public void BuildJob_CarriesPjrContractFields()
    {
        // Arrange
        var nextFire = new DateTime(2026, 12, 7, 2, 0, 0, DateTimeKind.Utc);

        // Act
        var job = QuartzEmissionJob.BuildJob(
            "FinanceDunning",
            "{\"level\":1}",
            "dunning-nightly.trigger",
            "0 0 2 * * ?",
            nextFire);

        // Assert
        Assert.Equal("FinanceDunning", job.JobExecutor);
        Assert.Equal("{\"level\":1}", job.JobData);
        Assert.Equal("ERP.Host", job.EmittedBy);
        Assert.Equal("dunning-nightly.trigger", job.TriggerId);
        Assert.Equal("0 0 2 * * ?", job.TriggerExpression);
        Assert.Equal(nextFire, job.NextFireAtUtc);
        Assert.Equal(JobStatus.Pending, job.JobStatus);
        Assert.False(string.IsNullOrEmpty(job.CorrelationId));
    }
}
