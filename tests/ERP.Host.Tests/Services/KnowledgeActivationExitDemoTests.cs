using System.Security.Claims;
using System.Text.Json.Nodes;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Runtime;
using ERP.Host.Data;
using ERP.Host.Services.AiTools;
using ERP.Host.Services.Compliance;
using ERP.Host.Services.Knowledge;
using ERP.Host.Services.Workflows;
using Microsoft.AspNetCore.Authorization;

namespace ERP.Host.Tests.Services;

/// <summary>
/// The M24 exit-criteria demo on the host side (TDS v3.0 sections 9.2,
/// 9.3 and 10.4, milestone M24 part 5): the pilot demo of the tiered
/// assistant. A contract question travels the real AI tool pipeline
/// end to end on a non hosted Elsa service provider (permission, input
/// re-validation, dispatch through the knowledge answer workflow, the
/// stored outcome and its serialization), the tier gate refuses
/// anything above tier 1 behind the human gate, and the AI register
/// bootstrap composes the AI Act transparency pack with the milestone
/// doc as its artifact. The only fakes are the answer flow (the
/// plugin surface is covered by its own demo) and the authorization
/// service (the plugin policies are the M9 surface).
/// </summary>
public class KnowledgeActivationExitDemoTests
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

        // The policy extension the permission service calls funnels
        // into this overload, so the stub must implement both
        // interface members; the Succeeds flag drives them
        // identically.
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

        public int? LastMaxChunks { get; private set; }

        public Task<KnowledgeAnswerView> AnswerAsync(string question, int maxChunks, CancellationToken cancellationToken = default)
        {
            LastMaxChunks = maxChunks;
            return Task.FromResult(Answer!);
        }
    }

    private sealed class FakeAiRegisterService : IAiRegisterService
    {
        public List<AiRegisterRow> Rows { get; } = new();

        public Task<AiRegisterRow> RegisterCapabilityAsync(
            string capability,
            string tier,
            string? transparencyArtifactRef,
            string? evaluationRecordJson,
            Guid? tenantId,
            CancellationToken cancellationToken = default)
        {
            var row = new AiRegisterRow
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Capability = capability,
                Tier = tier,
                TransparencyArtifactRef = transparencyArtifactRef,
                EvaluationRecordJson = evaluationRecordJson,
                CreatedAtUtc = DateTime.UtcNow
            };
            Rows.Add(row);
            return Task.FromResult(row);
        }

        public Task<IReadOnlyList<AiRegisterRow>> ListAsync(Guid? tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AiRegisterRow>>(Rows);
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

            // Import the knowledge answer workflow into the
            // definition store; hosted applications run this as an
            // Elsa startup task.
            Services.GetRequiredService<IRegistriesPopulator>().PopulateAsync().GetAwaiter().GetResult();
        }

        public AiToolExecutionService Execution => Services.CreateScope()
            .ServiceProvider.GetRequiredService<AiToolExecutionService>();
    }

    private sealed class AiRegisterHarness
    {
        public FakeAiRegisterService Register { get; } = new();

        public IServiceProvider Services { get; }

        public AiRegisterHarness()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IAiRegisterService>(Register);
            Services = services.BuildServiceProvider();
        }
    }

    private static ClaimsPrincipal User() => new(new ClaimsIdentity("test-user", "test", "test"));

    /// <summary>
    /// The pilot answer view of the exit-criterion demo: grounded in
    /// the termination clause of the ingested supply agreement, cited
    /// at clause level like the plugin-side demo.
    /// </summary>
    private static KnowledgeAnswerView GroundedContractAnswer() => new(
        "The agreement may be terminated with 30 days notice in writing. [1]",
        Grounded: true,
        TopSimilarity: 0.92f,
        new[] { new KnowledgeCitationView(1, "legal.contract:acme", "Supply Agreement ACME, 3. Termination") },
        new[]
        {
            new KnowledgeChunkView(
                Guid.NewGuid(),
                "legal.contract:acme",
                "Supply Agreement ACME",
                "Supply Agreement ACME, 3. Termination",
                "The agreement may be terminated with 30 days notice in writing.",
                0.92f,
                GraphJoined: false)
        });

    [Fact]
    public async Task ContractQuestion_PilotDemo_AnswersWithClauseCitationsThroughTheWorkflow()
    {
        // Arrange: the pilot answers through the real tool pipeline:
        // the tier 1 knowledge-answer tool, the real permission,
        // validation and dispatch gates, the real knowledge answer
        // workflow on a non hosted Elsa provider and the real answer
        // ledger. Only the answer flow is faked, with the clause
        // citation the plugin-side demo produces.
        var harness = new Harness();
        harness.Flow.Answer = GroundedContractAnswer();

        // Act: the exit-criterion question.
        var stored = await harness.Execution.InvokeAsync(
            User(),
            AiToolRegistry.KnowledgeAnswerToolName,
            JsonNode.Parse("""{"question":"What is the notice period?"}""")!,
            tenantId: null);

        // Assert: the stored outcome is answered, drawn from the
        // termination clause, cited at clause level, and the
        // serialized tool result carries the citations and the
        // workflow instance id that ties request, evidence pack and
        // execution journal into one trace.
        Assert.Equal(KnowledgeAnswerStatus.Answered, stored.Status);
        Assert.False(string.IsNullOrWhiteSpace(stored.WorkflowInstanceId));
        Assert.True(stored.Answer!.Grounded);
        Assert.Contains("30 days notice", stored.Answer.Answer);
        var citation = Assert.Single(stored.Answer.Citations);
        Assert.Equal(1, citation.Index);
        Assert.Equal("legal.contract:acme", citation.SourceKey);
        Assert.Contains("3. Termination", citation.Citation);

        // The evidence pack carries the answered event of the run.
        var entry = Assert.Single(harness.Collector.Snapshot(), candidate =>
            candidate.EventName == "knowledge-answered");
        Assert.Equal(stored.WorkflowInstanceId, entry.WorkflowInstanceId);

        var serialized = AiToolExecutionService.SerializeResult(stored);
        Assert.Contains("Supply Agreement ACME, 3. Termination", serialized);
        Assert.Contains(stored.WorkflowInstanceId, serialized);
        Assert.Contains("\"grounded\":true", serialized);
    }

    [Fact]
    public async Task AboveTier1_PilotDemo_FailsClosedBehindTheHumanGate()
    {
        // Arrange: a tier 2 tool behind the same contract surface: the
        // tiered pilot must refuse it (TDS 9.2, GDPR Art. 22 posture):
        // nothing above tier 1 executes without a registered
        // human-approval workflow.
        var tier2Tool = new AiToolDefinition(
            "KnowledgeActivation",
            "knowledge-write-back",
            "A tier 2 test tool that must never execute.",
            AiToolRegistry.KnowledgeAnswerInputSchema(),
            KnowledgeWorkflowBuilder.DefinitionId,
            AiToolRiskTier.Tier2);
        var harness = new Harness(new AiToolRegistry(new[] { tier2Tool }));
        harness.Flow.Answer = GroundedContractAnswer();

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Execution.InvokeAsync(
                User(),
                "knowledge-write-back",
                JsonNode.Parse("""{"question":"?"}""")!,
                tenantId: null));

        // Assert: the tier gate names the tier and the
        // human-approval requirement, and nothing reached the answer
        // flow.
        Assert.Contains("tier 2", exception.Message);
        Assert.Contains("human-approval", exception.Message);
        Assert.Null(harness.Flow.LastMaxChunks);
    }

    [Fact]
    public async Task AiRegister_PilotDemo_ComposesTheTransparencyPack()
    {
        // Arrange: the M18 AI register with the knowledge assistant
        // not on it yet.
        var harness = new AiRegisterHarness();

        // Act: the hosted startup registers the assistant.
        await KnowledgeAiRegisterBootstrap.RegisterAssistantAsync(harness.Services);

        // Assert: the AI Act transparency pack composes end to end:
        // the capability registers once, at the transparency tier,
        // with the milestone doc as the transparency artifact and the
        // evaluation record carrying the GDPR Art. 22 HITL posture,
        // the fail-closed tier gate and the grounding rule.
        var capability = Assert.Single(harness.Register.Rows);
        Assert.Equal(KnowledgeAiRegisterBootstrap.Capability, capability.Capability);
        Assert.Equal("transparency", capability.Tier);
        Assert.Equal("docs/M24-Knowledge-Activation.md", capability.TransparencyArtifactRef);
        Assert.Contains("Art. 22", capability.EvaluationRecordJson);
        Assert.Contains("fail-closed", capability.EvaluationRecordJson);
        Assert.Contains("decision support", capability.EvaluationRecordJson);
    }
}
