using System.Security.Claims;
using System.Text.Json.Nodes;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using ERP.Host.Services.AiTools;
using ERP.Host.Services.Knowledge;
using ERP.Host.Services.Workflows;
using Microsoft.AspNetCore.Authorization;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 sections 9.1 to 9.3): the AI tool
/// execution pipeline end to end on a non hosted Elsa service
/// provider with the real knowledge answer workflow, the real M15
/// schema validation and the real answer ledger: permission, strict
/// draft 2020-12 input re-validation, the tier gate, dispatch through
/// the workflow, and the structural outcome re-validation. The only
/// fakes are the answer flow (the plugin surface is covered by its own
/// tests) and the authorization service (the plugin policies are the
/// M9 surface).
/// </summary>
public class AiToolExecutionServiceTests
{
    private sealed class StubAuthorizationService : IAuthorizationService
    {
        public bool Succeeds { get; set; } = true;

        public Task<AuthorizationResult> AuthorizeAsync(
            ClaimsPrincipal user,
            object? resource,
            IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(Succeeds
                ? AuthorizationResult.Success()
                : AuthorizationResult.Failed());

        // The policy extension the permission service calls funnels into
        // this overload, so the stub must implement both interface
        // members; the Succeeds flag drives them identically.
        public Task<AuthorizationResult> AuthorizeAsync(
            ClaimsPrincipal user,
            object? resource,
            string policyName)
            => Task.FromResult(Succeeds
                ? AuthorizationResult.Success()
                : AuthorizationResult.Failed());
    }

    private sealed class FakeAnswerFlow : IKnowledgeAnswerFlow
    {
        public KnowledgeAnswerView? Answer { get; set; }

        public string? LastQuestion { get; private set; }

        public int? LastMaxChunks { get; private set; }

        public Task<KnowledgeAnswerView> AnswerAsync(string question, int maxChunks, CancellationToken cancellationToken = default)
        {
            LastQuestion = question;
            LastMaxChunks = maxChunks;
            return Task.FromResult(Answer!);
        }
    }

    private sealed class Harness
    {
        public WorkflowEvidenceCollector Collector { get; } = new();

        public KnowledgeAnswerStore Store { get; } = new();

        public FakeAnswerFlow Flow { get; } = new();

        public StubAuthorizationService Authorization { get; } = new();

        public AiToolRegistry Registry { get; }

        public IServiceProvider Services { get; }

        public Harness(AiToolRegistry? registry = null)
        {
            Registry = registry ?? AiToolRegistry.CreateDefault();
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
            services.AddSingleton<IAuthorizationService>(Authorization);
            services.AddSingleton(Registry);
            services.AddScoped<AiToolPermissionService>();
            services.AddScoped<AiToolExecutionService>();
            Services = services.BuildServiceProvider();

            // Import the knowledge answer workflow into the definition
            // store; hosted applications run this as an Elsa startup
            // task.
            Services.GetRequiredService<IRegistriesPopulator>().PopulateAsync().GetAwaiter().GetResult();
        }

        public AiToolExecutionService Execution => Services.CreateScope()
            .ServiceProvider.GetRequiredService<AiToolExecutionService>();

        public AiToolPermissionService Permissions => Services.CreateScope()
            .ServiceProvider.GetRequiredService<AiToolPermissionService>();
    }

    private static ClaimsPrincipal User() => new(new ClaimsIdentity("test-user", "test", "test"));

    private static KnowledgeAnswerView GroundedAnswer() => new(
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

    private static KnowledgeAnswerView UngroundedAnswer() => new(
        "No grounded sources were found for this question in the knowledge corpus, so no answer is synthesized.",
        Grounded: false,
        TopSimilarity: 0f,
        Array.Empty<KnowledgeCitationView>(),
        Array.Empty<KnowledgeChunkView>());

    [Fact]
    public async Task Invoke_GroundedAnswer_ReturnsTheStoredOutcome()
    {
        // Arrange
        var harness = new Harness();
        harness.Flow.Answer = GroundedAnswer();

        // Act
        var stored = await harness.Execution.InvokeAsync(
            User(),
            AiToolRegistry.KnowledgeAnswerToolName,
            JsonNode.Parse("""{"question":"What is the notice period?","maxChunks":7}""")!,
            tenantId: null);

        // Assert: the stored outcome is answered, tied to the run, and
        // the serialized result carries the answer with its citations.
        Assert.Equal(KnowledgeAnswerStatus.Answered, stored.Status);
        Assert.False(string.IsNullOrWhiteSpace(stored.WorkflowInstanceId));
        Assert.Equal("The notice period is 30 days [1].", stored.Answer!.Answer);
        Assert.Equal(7, harness.Flow.LastMaxChunks);
        var serialized = AiToolExecutionService.SerializeResult(stored);
        Assert.Contains("\"grounded\":true", serialized);
        Assert.Contains("Supply Agreement ACME, 2. Liability", serialized);

        // The serialized result ties back to the run that produced it.
        Assert.Contains(stored.WorkflowInstanceId, serialized);
    }

    [Fact]
    public async Task Invoke_UngroundedAnswer_PassesTheStructuralReValidation()
    {
        // Arrange: an ungrounded answer is an honest outcome, not a
        // failure: no citations, no supporting chunks (9.3.4).
        var harness = new Harness();
        harness.Flow.Answer = UngroundedAnswer();

        // Act
        var stored = await harness.Execution.InvokeAsync(
            User(),
            AiToolRegistry.KnowledgeAnswerToolName,
            JsonNode.Parse("""{"question":"an obscure question"}""")!,
            tenantId: null);

        // Assert
        Assert.Equal(KnowledgeAnswerStatus.Answered, stored.Status);
        Assert.False(stored.Answer!.Grounded);
        Assert.Empty(stored.Answer.Citations);
        Assert.Contains("\"grounded\":false", AiToolExecutionService.SerializeResult(stored));
    }

    [Fact]
    public async Task Invoke_RecordTheEvidence()
    {
        // Arrange
        var harness = new Harness();
        harness.Flow.Answer = GroundedAnswer();

        // Act
        var stored = await harness.Execution.InvokeAsync(
            User(),
            AiToolRegistry.KnowledgeAnswerToolName,
            JsonNode.Parse("""{"question":"What is the notice period?"}""")!,
            tenantId: "11111111-1111-1111-1111-111111111111");

        // Assert: the evidence pack carries the answered event tied to
        // the run, with the tenant scope.
        var entry = Assert.Single(harness.Collector.Snapshot(), candidate =>
            candidate.EventName == "knowledge-answered");
        Assert.Equal(stored.WorkflowInstanceId, entry.WorkflowInstanceId);
        Assert.Equal("11111111-1111-1111-1111-111111111111", entry.TenantId);
    }

    [Fact]
    public async Task Invoke_UnknownTool_FailsClosed()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            harness.Execution.InvokeAsync(
                User(),
                "not-a-tool",
                JsonNode.Parse("""{"question":"?"}""")!,
                tenantId: null));

        // Assert
        Assert.Contains("not-a-tool", exception.Message);
    }

    [Fact]
    public async Task Invoke_WithoutThePluginPolicy_Refused()
    {
        // Arrange: the caller does not hold the KnowledgeActivation
        // plugin policy.
        var harness = new Harness
        {
            Authorization = { Succeeds = false }
        };
        harness.Flow.Answer = GroundedAnswer();

        // Act
        var exception = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            harness.Execution.InvokeAsync(
                User(),
                AiToolRegistry.KnowledgeAnswerToolName,
                JsonNode.Parse("""{"question":"What is the notice period?"}""")!,
                tenantId: null));

        // Assert: the refusal names the missing policy, and nothing
        // reached the answer flow.
        Assert.Contains("Plugin-KnowledgeActivation", exception.Message);
        Assert.Null(harness.Flow.LastMaxChunks);
    }

    [Fact]
    public async Task Invoke_InvalidInput_FailsClosed()
    {
        // Arrange: maxChunks outside the strict draft 2020-12 contract.
        var harness = new Harness();
        harness.Flow.Answer = GroundedAnswer();

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            harness.Execution.InvokeAsync(
                User(),
                AiToolRegistry.KnowledgeAnswerToolName,
                JsonNode.Parse("""{"question":"?","maxChunks":11}""")!,
                tenantId: null));

        // Assert: the server-side re-validation names the violation,
        // and nothing reached the answer flow.
        Assert.Contains("at most 10", exception.Message);
        Assert.Null(harness.Flow.LastMaxChunks);
    }

    [Fact]
    public async Task Invoke_InputNotAnObject_Refused()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            harness.Execution.InvokeAsync(
                User(),
                AiToolRegistry.KnowledgeAnswerToolName,
                JsonNode.Parse("""["a list is not an object"]""")!,
                tenantId: null));

        // Assert
        Assert.Contains("JSON object", exception.Message);
    }

    [Fact]
    public async Task Invoke_Tier3Tool_FailsClosedBehindTheHumanGate()
    {
        // Arrange: a registry entry above tier 1 without a registered
        // human-approval workflow must never execute (TDS 9.2, GDPR
        // Art. 22 posture).
        var tier3Tool = new AiToolDefinition(
            "KnowledgeActivation",
            "dangerous-tool",
            "A tier 3 test tool that must never execute.",
            AiToolRegistry.KnowledgeAnswerInputSchema(),
            KnowledgeWorkflowBuilder.DefinitionId,
            AiToolRiskTier.Tier3);
        var harness = new Harness(new AiToolRegistry(new[] { tier3Tool }));
        harness.Flow.Answer = GroundedAnswer();

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Execution.InvokeAsync(
                User(),
                "dangerous-tool",
                JsonNode.Parse("""{"question":"?"}""")!,
                tenantId: null));

        // Assert: the tier gate names the tier and the human-approval
        // requirement, and nothing reached the answer flow.
        Assert.Contains("tier 3", exception.Message);
        Assert.Contains("human-approval", exception.Message);
        Assert.Null(harness.Flow.LastMaxChunks);
    }

    [Fact]
    public async Task ListAuthorizedTools_IntersectsTheRegistryWithThePolicies()
    {
        // Arrange: the caller holds no plugin policy.
        var harness = new Harness
        {
            Authorization = { Succeeds = false }
        };

        // Act
        var denied = await harness.Permissions.ListAuthorizedToolsAsync(User());
        harness.Authorization.Succeeds = true;
        var allowed = await harness.Permissions.ListAuthorizedToolsAsync(User());

        // Assert: tools the caller cannot invoke do not exist in their
        // list.
        Assert.Empty(denied);
        Assert.Single(allowed);
        Assert.Equal(AiToolRegistry.KnowledgeAnswerToolName, allowed[0].ToolName);
    }
}
