using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Builds the approval workflow (TDS v3.0 section 6.7, milestone M17).
/// Shared by the provider (registry population) and the materializer
/// (execution after a reload or cold start), so both paths always produce
/// the same graph. The flow is the human task: the run blocks on the
/// WaitApprovalDecisionActivity bookmark until the approval endpoints
/// resume it with the decision.
/// </summary>
public static class ApprovalFlowWorkflowBuilder
{
    /// <summary>The stable definition id of the approval flow.</summary>
    public const string DefinitionId = "document-approval";

    /// <summary>The stable version id of the approval flow's first version.</summary>
    public const string VersionId = "approval-v1";

    /// <summary>The definition version number.</summary>
    public const int Version = 1;

    /// <summary>Builds the approval workflow graph.</summary>
    public static async Task<Workflow> BuildAsync(
        IWorkflowBuilderFactory workflowBuilderFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflowBuilderFactory);

        var builder = workflowBuilderFactory.CreateBuilder();
        builder.DefinitionId = DefinitionId;
        builder.Id = VersionId;
        builder.Version = Version;
        builder.Name = "Document approval";

        // The ticket id travels as the workflow input the flow starts the
        // run with; declaring it makes the input part of the definition
        // contract the runtime input bag is matched against.
        builder.WithInput<string>("ticketId");

        builder.Root = new Sequence
        {
            Activities =
            {
                new WaitApprovalDecisionActivity()
            }
        };

        var workflow = await builder.BuildWorkflowAsync(cancellationToken);

        // Definitions import as tenant-agnostic ("*"), matching the spike:
        // the populator filters to the current or agnostic tenant and the
        // spike ships no Elsa tenant bridge. Tenant scope lives in the
        // ticket and the bookmark payload, not the definition.
        workflow.Identity = workflow.Identity with { TenantId = "*" };
        return workflow;
    }
}

/// <summary>
/// Workflow provider (TDS v3.0 section 6.7, milestone M17): materializes
/// the approval workflow definition at registry population time. The
/// definition is code-owned (the ticket is the registry data), so unlike
/// the tenant catalog review flows there is exactly one versioned
/// definition per milestone state of the flow.
/// </summary>
public sealed class ApprovalWorkflowProvider : IWorkflowsProvider
{
    /// <summary>Provider name persisted with the imported definition.</summary>
    public const string ProviderName = "ErpApprovalFlow";

    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public ApprovalWorkflowProvider(IWorkflowBuilderFactory workflowBuilderFactory)
    {
        _workflowBuilderFactory = workflowBuilderFactory
            ?? throw new ArgumentNullException(nameof(workflowBuilderFactory));
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<IEnumerable<MaterializedWorkflow>> GetWorkflowsAsync(CancellationToken cancellationToken = default)
    {
        var workflow = await ApprovalFlowWorkflowBuilder.BuildAsync(_workflowBuilderFactory, cancellationToken);
        return new[]
        {
            new MaterializedWorkflow(
                workflow,
                ProviderName: Name,
                MaterializerName: ApprovalWorkflowMaterializer.MaterializerName,
                MaterializerContext: ApprovalFlowWorkflowBuilder.DefinitionId)
        };
    }
}

/// <summary>
/// Materializer (TDS v3.0 section 6.7, milestone M17): rebuilds the
/// approval workflow when Elsa loads the definition for execution after a
/// restart or replica cold start. Definitions imported by the provider
/// carry this materializer's name, so import and execution resolve through
/// the same builder.
/// </summary>
public sealed class ApprovalWorkflowMaterializer : IWorkflowMaterializer
{
    /// <summary>Materializer name persisted on the imported definition.</summary>
    public const string MaterializerName = "ErpApprovalFlow";

    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public ApprovalWorkflowMaterializer(IWorkflowBuilderFactory workflowBuilderFactory)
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

        if (definition.DefinitionId != ApprovalFlowWorkflowBuilder.DefinitionId)
        {
            throw new InvalidOperationException(
                $"No approval workflow definition '{definition.DefinitionId}'; expected '{ApprovalFlowWorkflowBuilder.DefinitionId}'.");
        }

        return await ApprovalFlowWorkflowBuilder.BuildAsync(_workflowBuilderFactory, cancellationToken);
    }
}
