using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Builds the obligation monitoring workflow (TDS v3.0 section 6.7,
/// milestone M17). Shared by the provider (registry population) and the
/// materializer (execution after a reload or cold start), so both paths
/// always produce the same graph. The flow is the human task: the run
/// blocks on the WaitObligationFulfillmentActivity bookmark until the
/// obligation endpoints resume it with the fulfillment confirmation.
/// </summary>
public static class ObligationWorkflowBuilder
{
    /// <summary>The stable definition id of the obligation monitoring flow.</summary>
    public const string DefinitionId = "obligation-monitoring";

    /// <summary>The stable version id of the monitoring flow's first version.</summary>
    public const string VersionId = "obligation-v1";

    /// <summary>The definition version number.</summary>
    public const int Version = 1;

    /// <summary>Builds the obligation monitoring workflow graph.</summary>
    public static async Task<Workflow> BuildAsync(
        IWorkflowBuilderFactory workflowBuilderFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflowBuilderFactory);

        var builder = workflowBuilderFactory.CreateBuilder();
        builder.DefinitionId = DefinitionId;
        builder.Id = VersionId;
        builder.Version = Version;
        builder.Name = "Obligation monitoring";

        // The obligation id travels as the workflow input the flow starts
        // the run with; declaring it makes the input part of the
        // definition contract the runtime input bag is matched against.
        builder.WithInput<string>("obligationId");

        builder.Root = new Sequence
        {
            Activities =
            {
                new WaitObligationFulfillmentActivity()
            }
        };

        var workflow = await builder.BuildWorkflowAsync(cancellationToken);

        // Definitions import as tenant-agnostic ("*"), matching the spike
        // and the approval flow: the populator filters to the current or
        // agnostic tenant and no Elsa tenant bridge ships yet. Tenant
        // scope lives in the watch and the bookmark payload, not the
        // definition.
        workflow.Identity = workflow.Identity with { TenantId = "*" };
        return workflow;
    }
}

/// <summary>
/// Workflow provider (TDS v3.0 section 6.7, milestone M17):
/// materializes the obligation monitoring workflow definition at
/// registry population time. The definition is code-owned (the watch is
/// the registry data), so there is exactly one versioned definition per
/// milestone state of the flow, like the approval flow.
/// </summary>
public sealed class ObligationWorkflowProvider : IWorkflowsProvider
{
    /// <summary>Provider name persisted with the imported definition.</summary>
    public const string ProviderName = "ErpObligationFlow";

    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public ObligationWorkflowProvider(IWorkflowBuilderFactory workflowBuilderFactory)
    {
        _workflowBuilderFactory = workflowBuilderFactory
            ?? throw new ArgumentNullException(nameof(workflowBuilderFactory));
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<IEnumerable<MaterializedWorkflow>> GetWorkflowsAsync(CancellationToken cancellationToken = default)
    {
        var workflow = await ObligationWorkflowBuilder.BuildAsync(_workflowBuilderFactory, cancellationToken);
        return new[]
        {
            new MaterializedWorkflow(
                workflow,
                ProviderName: Name,
                MaterializerName: ObligationWorkflowMaterializer.MaterializerName,
                MaterializerContext: ObligationWorkflowBuilder.DefinitionId)
        };
    }
}

/// <summary>
/// Materializer (TDS v3.0 section 6.7, milestone M17): rebuilds the
/// obligation monitoring workflow when Elsa loads the definition for
/// execution after a restart or replica cold start. Definitions imported
/// by the provider carry this materializer's name, so import and
/// execution resolve through the same builder.
/// </summary>
public sealed class ObligationWorkflowMaterializer : IWorkflowMaterializer
{
    /// <summary>Materializer name persisted on the imported definition.</summary>
    public const string MaterializerName = "ErpObligationFlow";

    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public ObligationWorkflowMaterializer(IWorkflowBuilderFactory workflowBuilderFactory)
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

        if (definition.DefinitionId != ObligationWorkflowBuilder.DefinitionId)
        {
            throw new InvalidOperationException(
                $"No obligation monitoring workflow definition '{definition.DefinitionId}'; expected '{ObligationWorkflowBuilder.DefinitionId}'.");
        }

        return await ObligationWorkflowBuilder.BuildAsync(_workflowBuilderFactory, cancellationToken);
    }
}
