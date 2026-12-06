using ERP.SharedKernel.Jobs;
using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Tests.Jobs;

/// <summary>
/// Tests for <see cref="EfJobStore"/> (TDS v2.0 §4.7, milestone M12):
/// enqueue/claim semantics and outcome recording on the job ledger, using
/// the EF Core InMemory provider (the M8 outbox store test pattern).
/// </summary>
public class JobStoreTests
{
    private static (JobDbContext Context, EfJobStore Store) CreateStore()
    {
        var options = new DbContextOptionsBuilder<JobDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var context = new JobDbContext(options);
        return (context, new EfJobStore(context, TimeProvider.System));
    }

    [Fact]
    public async Task Enqueue_AddsPendingJob()
    {
        // Arrange
        var (_, store) = CreateStore();
        var job = new Job { JobExecutor = "FinanceDunning", JobData = "{}" };

        // Act
        await store.EnqueueAsync(job);

        // Assert
        Assert.Equal(1, await store.CountPendingAsync());
        var claimed = Assert.Single(await store.ClaimDueAsync(10));
        Assert.Equal(JobStatus.Pending, claimed.JobStatus);
        Assert.Equal("FinanceDunning", claimed.JobExecutor);
    }

    [Fact]
    public async Task ClaimDue_ReturnsPendingOldestFirst_AndRespectsBatchSize()
    {
        // Arrange: three pending jobs enqueued out of order.
        var (context, store) = CreateStore();
        var oldest = new Job { JobExecutor = "A", Enqueued = new DateTime(2026, 12, 6, 1, 0, 0, DateTimeKind.Utc) };
        var middle = new Job { JobExecutor = "B", Enqueued = new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc) };
        var newest = new Job { JobExecutor = "C", Enqueued = new DateTime(2026, 12, 6, 3, 0, 0, DateTimeKind.Utc) };
        context.Jobs.AddRange(newest, oldest, middle);
        await context.SaveChangesAsync();

        // Act + Assert: oldest first, capped at the batch size.
        var claimed = await store.ClaimDueAsync(2);
        Assert.Equal(new[] { "A", "B" }, claimed.Select(j => j.JobExecutor).ToArray());

        var all = await store.ClaimDueAsync(10);
        Assert.Equal(new[] { "A", "B", "C" }, all.Select(j => j.JobExecutor).ToArray());
    }

    [Fact]
    public async Task ClaimDue_ExcludesNonPendingJobs()
    {
        // Arrange: completed and failed rows must not re-execute
        // (at-least-once only applies to rows still pending).
        var (context, store) = CreateStore();
        context.Jobs.AddRange(
            new Job { JobExecutor = "Done", JobStatus = JobStatus.Success },
            new Job { JobExecutor = "Dead", JobStatus = JobStatus.Failed },
            new Job { JobExecutor = "Live", JobStatus = JobStatus.Pending });
        await context.SaveChangesAsync();

        // Act
        var claimed = await store.ClaimDueAsync(10);

        // Assert
        var job = Assert.Single(claimed);
        Assert.Equal("Live", job.JobExecutor);
    }

    [Fact]
    public async Task MarkOutcome_Success_ReplacesJobDataWithReturnedData()
    {
        // Arrange
        var (context, store) = CreateStore();
        var job = new Job { JobExecutor = "FinanceReportGeneration", JobData = "{\"report\":\"outstanding\"}" };
        await store.EnqueueAsync(job);

        // Act
        await store.MarkOutcomeAsync(job, true, "{\"totalOutstanding\":950}", "generated", TimeSpan.FromSeconds(2));

        // Assert: the row is no longer pending and carries the returned
        // job data (PJR semantics: job data may be updated by execution).
        var tracked = await context.Jobs.SingleAsync(j => j.JobId == job.JobId);
        Assert.Equal(JobStatus.Success, tracked.JobStatus);
        Assert.Equal("{\"totalOutstanding\":950}", tracked.JobData);
        Assert.Equal("generated", tracked.JobExecutionMessage);
        Assert.Equal(0, await store.CountPendingAsync());
    }

    [Fact]
    public async Task MarkOutcome_RecordsStatusDurationAndMessage()
    {
        // Arrange
        var (context, store) = CreateStore();
        var job = new Job { JobExecutor = "FinanceDunning", JobData = "{}" };
        await store.EnqueueAsync(job);

        // Act
        await store.MarkOutcomeAsync(job, false, null, "no invoices overdue", TimeSpan.FromMilliseconds(250));

        // Assert
        var tracked = await context.Jobs.SingleAsync(j => j.JobId == job.JobId);
        Assert.Equal(JobStatus.Failed, tracked.JobStatus);
        Assert.Equal(TimeSpan.FromMilliseconds(250), tracked.JobExecutionDuration);
        Assert.Equal("no invoices overdue", tracked.JobExecutionMessage);
        Assert.NotNull(tracked.LastOutcomeAtUtc);
        Assert.Equal(0, await store.CountPendingAsync());
    }

    [Fact]
    public async Task MarkOutcome_TruncatesLongMessages()
    {
        // Arrange
        var (context, store) = CreateStore();
        var job = new Job { JobExecutor = "FinanceDunning" };
        await store.EnqueueAsync(job);
        var longMessage = new string('x', 5000);

        // Act
        await store.MarkOutcomeAsync(job, false, null, longMessage, TimeSpan.Zero);

        // Assert
        var tracked = await context.Jobs.SingleAsync(j => j.JobId == job.JobId);
        Assert.Equal(4000, tracked.JobExecutionMessage!.Length);
    }
}
