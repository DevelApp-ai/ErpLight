using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Builds the knowledge answer workflow (TDS v3.0 sections 6.9 and
/// 9.3, milestone M24 part 4). Shared by the provider (registry
/// population) and the materializer (execution after a reload or cold
/// start), so both paths always produce the same graph. The flow is
/// tier 1 decision support: one activity answers the question through
/// the host IKnowledgeAnswerFlow seam and stores the mapped answer, so
/// the MCP tool surface, the evidence pack and the execution journal
/// share one trace.
/// </summary>
public static class KnowledgeWorkflowBuilder
{
    /// <summary>The stable definition id of the knowledge answer flow.</summary>
    public const string DefinitionId = "knowledge-answer";

    /// <summary>The stable version id of the answer flow's first version.</summary>
    public const string VersionId = "knowledge-v1";

    /// <summary>The definition version number.</summary>
    public const int Version = 1;

    /// <summary>Builds the knowledge answer workflow graph.</summary>
    public static async Task<Workflow> BuildAsync(
        IWorkflowBuilderFactory workflowBuilderFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflowBuilderFactory);

        var builder = workflowBuilderFactory.CreateBuilder();
        builder.DefinitionId = DefinitionId;
        builder.Id = VersionId;
        builder.Version = Version;
        builder.Name = "Knowledge answer";

        // The question, the request key of the answer store and the
        // chunk budget travel as the workflow input the flow starts the
        // run with; declaring them makes the inputs part of the
        // definition contract the runtime input bag is matched against.
        builder.WithInput<string>("question");
        builder.WithInput<string>("requestId");
        builder.WithInput<int>("maxChunks");
        builder.WithInput<string>("tenantId");

        builder.Root = new Sequence
        {
            Activities =
            {
                new AnswerKnowledgeQuestionActivity()
            }
        };

        var workflow = await builder.BuildWorkflowAsync(cancellationToken);

        // Definitions import as tenant-agnostic ("*"), matching the
        // approval and obligation flows: the populator filters to the
        // current or agnostic tenant and no Elsa tenant bridge ships
        // yet. Tenant scope lives in the store entry and the evidence
        // pack, not the definition.
        workflow.Identity = workflow.Identity with { TenantId = "*" };
        return workflow;
    }
}

/// <summary>
/// Workflow provider (TDS v3.0 sections 6.9 and 9.3, milestone M24
/// part 4): materializes the knowledge answer workflow definition at
/// registry population time. The definition is code-owned (the answer
/// store is the run data), so there is exactly one versioned
/// definition per milestone state of the flow, like the obligation
/// flow.
/// </summary>
public sealed class KnowledgeWorkflowProvider : IWorkflowsProvider
{
    /// <summary>Provider name persisted with the imported definition.</summary>
    public const string ProviderName = "ErpKnowledgeFlow";

    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public KnowledgeWorkflowProvider(IWorkflowBuilderFactory workflowBuilderFactory)
    {
        _workflowBuilderFactory = workflowBuilderFactory
            ?? throw new ArgumentNullException(nameof(workflowBuilderFactory));
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<IEnumerable<MaterializedWorkflow>> GetWorkflowsAsync(CancellationToken cancellationToken = default)
    {
        var workflow = await KnowledgeWorkflowBuilder.BuildAsync(_workflowBuilderFactory, cancellationToken);
        return new[]
        {
            new MaterializedWorkflow(
                workflow,
                ProviderName: Name,
                MaterializerName: KnowledgeWorkflowMaterializer.MaterializerName,
                MaterializerContext: KnowledgeWorkflowBuilder.DefinitionId)
        };
    }
}

/// <summary>
/// Materializer (TDS v3.0 sections 6.9 and 9.3, milestone M24 part
/// 4): rebuilds the knowledge answer workflow when Elsa loads the
/// definition for execution after a restart or replica cold start.
/// Definitions imported by the provider carry this materializer's
/// name, so import and execution resolve through the same builder.
/// </summary>
public sealed class KnowledgeWorkflowMaterializer : IWorkflowMaterializer
{
    /// <summary>Materializer name persisted on the imported definition.</summary>
    public const string MaterializerName = "ErpKnowledgeFlow";

    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public KnowledgeWorkflowMaterializer(IWorkflowBuilderFactory workflowBuilderFactory)
    {
        _workflowBuilderFactory = workflowBuilderFactory
            ?? throw new ArgumentNullException(nameof(workflowBuilderFactory));
    }

    /// <inheritdoc />
    public string Name => MaterializerName;

    /// <inheritdoc />
    public async ValueTask<Workflow> MaterializeAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.DefinitionId != KnowledgeWorkflowBuilder.DefinitionId)
        {
            throw new InvalidOperationException(
                $"No knowledge answer workflow definition '{definition.DefinitionId}'; expected '{KnowledgeWorkflowBuilder.DefinitionId}'.");
        }

        return await KnowledgeWorkflowBuilder.BuildAsync(_workflowBuilderFactory, cancellationToken);
    }
}
