using ERP.Host.Services.Knowledge;
using ERP.Host.Services.Workflows;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 section 9.3): the in-memory knowledge
/// answer store, the answer ledger behind the workflow and the tool
/// surface. The request exists before the run starts, the workflow
/// outcome lands exactly once, and failures carry their cause, so the
/// tool surface can only return entries that conclude loudly.
/// </summary>
public class KnowledgeAnswerStoreTests
{
    private static KnowledgeAnswerRequest Request(Guid? requestId = null) => new(
        requestId ?? Guid.NewGuid(),
        "What is the notice period?",
        "lars",
        "11111111-1111-1111-1111-111111111111",
        DateTimeOffset.UtcNow);

    private static KnowledgeAnswerView Answer() => new(
        "The notice period is 30 days [1].",
        Grounded: true,
        TopSimilarity: 0.9f,
        new[] { new KnowledgeCitationView(1, "supply-agreement-acme", "Supply Agreement ACME, 2. Liability") },
        new[]
        {
            new KnowledgeChunkView(
                Guid.NewGuid(),
                "supply-agreement-acme",
                "Supply Agreement ACME",
                "Supply Agreement ACME, 2. Liability",
                "The agreement may be terminated with 30 days notice.",
                0.9f,
                GraphJoined: false)
        });

    [Fact]
    public void Add_CreatesThePendingEntry()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();

        // Act
        var entry = store.Add(request);

        // Assert: the entry is pending, with no outcome yet.
        Assert.Equal(request.RequestId, entry.Request.RequestId);
        Assert.Equal(KnowledgeAnswerStatus.Pending, entry.Status);
        Assert.Null(entry.WorkflowInstanceId);
        Assert.Null(entry.Answer);
        Assert.True(store.TryGet(request.RequestId, out var stored));
        Assert.Equal(entry.Request.RequestId, stored.Request.RequestId);
    }

    [Fact]
    public void Add_DuplicateRequest_Refused()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();

        // Act
        store.Add(request);
        var exception = Assert.Throws<InvalidOperationException>(
            () => store.Add(request));

        // Assert
        Assert.Contains(request.RequestId.ToString(), exception.Message);
    }

    [Fact]
    public void AttachWorkflow_TiesTheRunToTheEntry()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();
        store.Add(request);

        // Act
        var entry = store.AttachWorkflow(request.RequestId, "instance-1");

        // Assert
        Assert.Equal("instance-1", entry.WorkflowInstanceId);
        Assert.Equal(KnowledgeAnswerStatus.Pending, entry.Status);
    }

    [Fact]
    public void AttachWorkflow_UnknownRequest_Refused()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var unknown = Guid.NewGuid();

        // Act
        var exception = Assert.Throws<KeyNotFoundException>(
            () => store.AttachWorkflow(unknown, "instance-1"));

        // Assert
        Assert.Contains(unknown.ToString(), exception.Message);
    }

    [Fact]
    public void SetAnswered_StoresTheOutcomeOnce()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();
        store.Add(request);

        // Act
        var entry = store.SetAnswered(request.RequestId, Answer());

        // Assert
        Assert.Equal(KnowledgeAnswerStatus.Answered, entry.Status);
        Assert.NotNull(entry.Answer);
        Assert.Equal("The notice period is 30 days [1].", entry.Answer!.Answer);

        // Act: answering twice is refused, never silently overwritten.
        var exception = Assert.Throws<InvalidOperationException>(
            () => store.SetAnswered(request.RequestId, Answer()));

        // Assert
        Assert.Contains("already answered", exception.Message);
    }

    [Fact]
    public void SetFailed_RecordsTheCause()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();
        store.Add(request);

        // Act
        var entry = store.SetFailed(request.RequestId, "the synthesis provider failed");

        // Assert
        Assert.Equal(KnowledgeAnswerStatus.Failed, entry.Status);
        Assert.Null(entry.Answer);
        Assert.Equal("the synthesis provider failed", entry.Error);

        // Act: a late answer cannot overwrite a recorded failure.
        var exception = Assert.Throws<InvalidOperationException>(
            () => store.SetAnswered(request.RequestId, Answer()));

        // Assert
        Assert.Contains(request.RequestId.ToString(), exception.Message);
    }

    [Fact]
    public void SetFailed_LateFailureCannotOverwriteAnAnswer()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();
        store.Add(request);
        store.SetAnswered(request.RequestId, Answer());

        // Act
        var exception = Assert.Throws<InvalidOperationException>(
            () => store.SetFailed(request.RequestId, "a late failure"));

        // Assert: the recorded answer stands.
        Assert.True(store.TryGet(request.RequestId, out var stored));
        Assert.Equal(KnowledgeAnswerStatus.Answered, stored.Status);
        Assert.Contains("already answered", exception.Message);
    }

    [Fact]
    public void SetFailed_BlankError_Refused()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var request = Request();
        store.Add(request);

        // Act
        var exception = Assert.Throws<InvalidOperationException>(
            () => store.SetFailed(request.RequestId, "  "));

        // Assert
        Assert.Contains("non-empty", exception.Message);
    }

    [Fact]
    public void List_ReturnsEveryEntryOldestFirst()
    {
        // Arrange
        var store = new KnowledgeAnswerStore();
        var older = Request();
        var newer = Request();
        store.Add(older with { AskedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) });
        store.Add(newer);

        // Act
        var entries = store.List();

        // Assert
        Assert.Equal(2, entries.Count);
        Assert.Equal(older.RequestId, entries[0].Request.RequestId);
        Assert.Equal(newer.RequestId, entries[1].Request.RequestId);
    }
}
