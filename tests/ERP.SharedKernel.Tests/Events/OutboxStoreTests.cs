using ERP.SharedKernel.Events.Outbox;
using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Tests.Events;

/// <summary>
/// Tests for <see cref="EfOutboxStore"/> (TDS v2.0 §4.6, milestone M8) on
/// the EF in-memory provider with a fixed time source: claim-due queries,
/// retry scheduling and terminal dead-letter parking.
/// </summary>
public class OutboxStoreTests
{
    private sealed class FixedTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTimeOffset start)
        {
            _utcNow = start;
        }

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private static DateTimeOffset Start => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static (EfOutboxStore Store, FixedTimeProvider Time) CreateStore()
    {
        var options = new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var time = new FixedTimeProvider(Start);
        return (new EfOutboxStore(new OutboxDbContext(options), time), time);
    }

    private static OutboxMessage CreateMessage(DateTime occurredAt, string eventType = "TestEvent")
        => new()
        {
            Id = Guid.NewGuid(),
            EventType = eventType,
            Payload = "{}",
            SourceModule = "test",
            OccurredAt = occurredAt,
            CreatedAt = occurredAt,
            Status = OutboxMessageStatus.Pending
        };

    [Fact]
    public async Task Enqueue_ThenClaimDue_ReturnsPendingMessagesOldestFirst()
    {
        // Arrange
        var (store, _) = CreateStore();
        var oldest = CreateMessage(Start.UtcDateTime);
        var newest = CreateMessage(Start.UtcDateTime.AddMinutes(1));
        await store.EnqueueAsync(oldest);
        await store.EnqueueAsync(newest);

        // Act
        var claimed = await store.ClaimDueAsync(10);

        // Assert
        Assert.Equal(2, claimed.Count);
        Assert.Equal(oldest.Id, claimed[0].Id);
        Assert.Equal(newest.Id, claimed[1].Id);
    }

    [Fact]
    public async Task ClaimDue_RespectsBatchSize()
    {
        // Arrange
        var (store, _) = CreateStore();
        for (var i = 0; i < 3; i++)
        {
            await store.EnqueueAsync(CreateMessage(Start.UtcDateTime.AddMinutes(i)));
        }

        // Act
        var claimed = await store.ClaimDueAsync(2);

        // Assert: the claim is a read-only snapshot capped at the batch
        // size; all messages remain pending.
        Assert.Equal(2, claimed.Count);
        Assert.Equal(3, await store.CountPendingAsync());
    }

    [Fact]
    public async Task MarkDispatched_RemovesMessageFromDue()
    {
        // Arrange
        var (store, _) = CreateStore();
        var message = CreateMessage(Start.UtcDateTime);
        await store.EnqueueAsync(message);
        var claimed = await store.ClaimDueAsync(10);

        // Act
        await store.MarkDispatchedAsync(claimed[0]);

        // Assert
        Assert.Empty(await store.ClaimDueAsync(10));
        Assert.Equal(0, await store.CountPendingAsync());
    }

    [Fact]
    public async Task MarkFailed_SchedulesRetry_MessageIsDueAfterRetryTime()
    {
        // Arrange
        var (store, time) = CreateStore();
        var message = CreateMessage(Start.UtcDateTime);
        await store.EnqueueAsync(message);
        var claimed = await store.ClaimDueAsync(10);
        var retryAt = time.GetUtcNow().UtcDateTime.AddMinutes(10);

        // Act
        await store.MarkFailedAsync(claimed[0], "delivery failed", retryAt);

        // Assert: not due before the retry time, due after it.
        Assert.Empty(await store.ClaimDueAsync(10));
        time.Advance(TimeSpan.FromMinutes(11));
        var dueAgain = await store.ClaimDueAsync(10);
        var retried = Assert.Single(dueAgain);
        Assert.Equal(message.Id, retried.Id);
        Assert.Equal(1, retried.AttemptCount);
        Assert.Equal("delivery failed", retried.LastError);
    }

    [Fact]
    public async Task MarkFailed_Terminal_ParksMessageAsFailedDeadLetter()
    {
        // Arrange
        var (store, _) = CreateStore();
        var message = CreateMessage(Start.UtcDateTime);
        await store.EnqueueAsync(message);
        var claimed = await store.ClaimDueAsync(10);

        // Act: a null retry time parks the message terminally.
        await store.MarkFailedAsync(claimed[0], "gave up", null);

        // Assert
        Assert.Empty(await store.ClaimDueAsync(10));
        Assert.Equal(0, await store.CountPendingAsync());
    }
}
