using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Messages;
using ERP.Host.Services.Knowledge;
using ERP.Host.Services.Workflows;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 sections 6.9 and 9.3): the knowledge
/// answer workflow on Elsa 3.11. Each test builds a non hosted Elsa
/// service provider with in-memory persistence, imports the knowledge
/// answer workflow through the registries populator, and drives the
/// flow only through the runtime: the run answers through the
/// IKnowledgeAnswerFlow seam, the mapped answer lands on the store
/// entry keyed by the request id, and the evidence pack plus the
/// execution journal carry the trace. Failures fail loud: the store
/// entry carries the failure and the evidence pack records it.
/// </summary>
public class KnowledgeWorkflowTests
{
    private sealed class FakeAnswerFlow : IKnowledgeAnswerFlow
    {
        public KnowledgeAnswerView? Answer { get; set; }

        public string? Failure { get; set; }

        public string? LastQuestion { get; private set; }

        public int? LastMaxChunks { get; private set; }

        public Task<KnowledgeAnswerView> AnswerAsync(string question, int maxChunks, CancellationToken cancellationToken = default)
        {
            LastQuestion = question;
            LastMaxChunks = maxChunks;
            if (Failure is not null)
            {
                throw new InvalidOperationException(Failure);
            }

            return Task.FromResult(Answer!);
        }
    }

    private sealed class Harness
    {
        public WorkflowEvidenceCollector Collector { get; } = new();

        public KnowledgeAnswerStore Store { get; } = new();

        public FakeAnswerFlow Flow { get; } = new();

        public IServiceProvider Services { get; }

        public Harness()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddElsa(elsa =>
            {
                elsa.UseWorkflowManagement();
                elsa.UseWorkflowRuntime();
                elsa.AddActivity<AnswerKnowledgeQuestionActivity>();
            });
            services.AddWorkflowsProvider<KnowledgeWorkflowProvider>();
            services.AddScoped<IWorkflowMaterializer, KnowledgeWorkflowMaterializer>();
            services.AddSingleton(Collector);
            services.AddSingleton(Store);
            services.AddSingleton<IKnowledgeAnswerFlow>(Flow);
            Services = services.BuildServiceProvider();

            // Import the knowledge answer workflow into the definition
            // store; hosted applications run this as an Elsa startup
            // task.
            Services.GetRequiredService<IRegistriesPopulator>().PopulateAsync().GetAwaiter().GetResult();
        }

        public IWorkflowRuntime Runtime => Services.GetRequiredService<IWorkflowRuntime>();

        public async Task<string> StartAsync(Guid requestId, string question = "What is the notice period?", int maxChunks = 5)
        {
            // The request exists before the run starts, matching the
            // production dispatch path (the tool execution service
            // adds the pending entry before starting the run).
            Store.Add(new KnowledgeAnswerRequest(
                requestId,
                question,
                "knowledge-workflow-test",
                "11111111-1111-1111-1111-111111111111",
                DateTimeOffset.UtcNow));
            var client = await Runtime.CreateClientAsync();
            var result = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
            {
                WorkflowDefinitionHandle = Elsa.Workflows.Models.WorkflowDefinitionHandle.ByDefinitionId(
                    KnowledgeWorkflowBuilder.DefinitionId,
                    VersionOptions.Latest),
                Input = new Dictionary<string, object>
                {
                    ["question"] = question,
                    ["requestId"] = requestId.ToString(),
                    ["maxChunks"] = maxChunks,
                    ["tenantId"] = "11111111-1111-1111-1111-111111111111"
                },
                CorrelationId = $"knowledge-question:{requestId}"
            });
            return result.WorkflowInstanceId;
        }
    }

    private static KnowledgeAnswerView Answer() => new(
        "The notice period is 30 days [1].",
        Grounded: true,
        TopSimilarity: 0.92f,
        new[] { new KnowledgeCitationView(1, "supply-agreement-acme", "Supply Agreement ACME, 2. Liability") },
        new[]
        {
            new KnowledgeChunkView(
                Guid.NewGuid(),
                "supply-agreement-acme",
                "Supply Agreement ACME",
                "Supply Agreement ACME, 2. Liability",
                "The agreement may be terminated with 30 days notice.",
                0.92f,
                GraphJoined: false)
        });

    [Fact]
    public async Task Run_AnswersAndStoresTheOutcome()
    {
        // Arrange
        var harness = new Harness();
        harness.Flow.Answer = Answer();
        var requestId = Guid.NewGuid();

        // Act
        var result = await harness.StartAsync(requestId);

        // Assert: the answer lands on the store entry keyed by the
        // request id, and the flow saw the question and the budget.
        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.True(harness.Store.TryGet(requestId, out var stored));
        Assert.Equal(KnowledgeAnswerStatus.Answered, stored.Status);
        Assert.Equal("The notice period is 30 days [1].", stored.Answer!.Answer);
        Assert.Equal("What is the notice period?", harness.Flow.LastQuestion);
        Assert.Equal(5, harness.Flow.LastMaxChunks);

        var entry = Assert.Single(harness.Collector.Snapshot(), candidate =>
            candidate.EventName == "knowledge-answered");
        Assert.Equal(result, entry.WorkflowInstanceId);
        Assert.Equal("11111111-1111-1111-1111-111111111111", entry.TenantId);
    }

    [Fact]
    public async Task Run_WritesTheAnswerToTheExecutionJournal()
    {
        // Arrange
        var harness = new Harness();
        harness.Flow.Answer = Answer();
        var requestId = Guid.NewGuid();
        var result = await harness.StartAsync(requestId);

        // Act
        var journal = harness.Services.GetRequiredService<IWorkflowExecutionLogStore>();
        var page = await journal.FindManyAsync(
            new WorkflowExecutionLogRecordFilter { WorkflowInstanceId = result },
            new PageArgs());

        // Assert: the journal for the run shows the answering activity.
        var records = page.Items.OrderBy(record => record.Sequence).ToList();
        Assert.NotEmpty(records);
        Assert.All(records, record => Assert.Equal(result, record.WorkflowInstanceId));
        Assert.Contains(records, record =>
            (record.Message ?? string.Empty).Contains("Knowledge question answered"));
        for (var index = 1; index < records.Count; index++)
        {
            Assert.True(records[index].Sequence > records[index - 1].Sequence);
        }
    }

    [Fact]
    public async Task Run_FlowFailure_FailsLoudAndRecordsTheCause()
    {
        // Arrange
        var harness = new Harness();
        harness.Flow.Failure = "the synthesis provider is unreachable";
        var requestId = Guid.NewGuid();

        // Act: the fault either surfaces on the call or lands on the
        // store entry; both paths fail loud.
        try
        {
            await harness.StartAsync(requestId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The run surfaced the fault to the caller; the assertions
            // below still hold because the activity recorded the
            // failure before rethrowing.
            Assert.NotEqual("expected-not-to-reach-the-assertions", ex.Message);
        }

        // Assert: the store entry carries the failure, and the
        // evidence pack records it next to the run.
        Assert.True(harness.Store.TryGet(requestId, out var stored));
        Assert.Equal(KnowledgeAnswerStatus.Failed, stored.Status);
        Assert.Null(stored.Answer);
        Assert.Equal("the synthesis provider is unreachable", stored.Error);
        var entry = Assert.Single(harness.Collector.Snapshot(), candidate =>
            candidate.EventName == "knowledge-answer-failed");
        Assert.Contains("the synthesis provider is unreachable", entry.Message);
    }

    [Fact]
    public async Task Materializer_RebuildsTheKnowledgeWorkflow()
    {
        // Arrange: the materializer rebuilds the knowledge answer
        // workflow, which is what a replica cold start or definition
        // reload goes through.
        var harness = new Harness();
        var materializers = harness.Services.GetRequiredService<IEnumerable<IWorkflowMaterializer>>();
        var materializer = Assert.Single(materializers, candidate =>
            candidate.Name == KnowledgeWorkflowMaterializer.MaterializerName);

        // Act
        var workflow = await materializer.MaterializeAsync(new WorkflowDefinition
        {
            DefinitionId = KnowledgeWorkflowBuilder.DefinitionId,
            Version = KnowledgeWorkflowBuilder.Version
        });

        // Assert: the rebuilt graph matches the knowledge answer flow.
        Assert.Equal(KnowledgeWorkflowBuilder.DefinitionId, workflow.Identity.DefinitionId);
        Assert.Equal(KnowledgeWorkflowBuilder.Version, workflow.Identity.Version);
        Assert.Equal("*", workflow.Identity.TenantId);
        Assert.NotNull(workflow.Root);

        // Act: another definition id is a hard failure, not a silent
        // default.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            materializer.MaterializeAsync(new WorkflowDefinition
            {
                DefinitionId = "something-else",
                Version = 1
            }).AsTask());
    }
}
