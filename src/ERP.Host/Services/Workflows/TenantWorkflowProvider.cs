using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Builds the review workflow for one catalog row. Shared by the provider
/// (registry population) and the materializer (execution after a reload or
/// cold start), so both paths always produce the same workflow graph from
/// the same catalog row.
/// </summary>
public static class CatalogWorkflowBuilder
{
    /// <summary>Builds the three step review workflow for one catalog row.</summary>
    public static async Task<Workflow> BuildAsync(
        IWorkflowBuilderFactory workflowBuilderFactory,
        CatalogWorkflow row,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflowBuilderFactory);
        ArgumentNullException.ThrowIfNull(row);

        var tenantId = row.TenantId?.ToString() ?? string.Empty;

        var builder = workflowBuilderFactory.CreateBuilder();
        builder.DefinitionId = row.DefinitionId;
        builder.Id = row.VersionId;
        builder.Version = row.Version;
        builder.Name = row.Name;
        builder.Root = new Sequence
        {
            Activities =
            {
                new RecordEvidenceActivity
                {
                    EventName = new Input<string>("table-review-started"),
                    Message = new Input<string>($"{row.EvidenceLabel} started"),
                    TenantId = new Input<string>(tenantId)
                },
                new WaitOutboxEventActivity
                {
                    EventName = new Input<string>(DecisionTableWorkflowTriggerHandler.OutboxEventName),
                    TenantId = new Input<string>(tenantId)
                },
                new RecordEvidenceActivity
                {
                    EventName = new Input<string>("table-review-resumed"),
                    Message = new Input<string>($"{row.EvidenceLabel} resumed"),
                    TenantId = new Input<string>(tenantId)
                }
            }
        };

        var workflow = await builder.BuildWorkflowAsync(cancellationToken);

        // Definitions import as tenant-agnostic ("*"): the populator only
        // imports rows matching the current tenant or the agnostic tenant,
        // and the spike ships no Elsa tenant bridge yet. Tenant routing
        // lives in the catalog, where the handler maps the event's tenant
        // to its row, so every catalog row stays importable while the
        // per-tenant story remains a registry concern.
        workflow.Identity = workflow.Identity with { TenantId = "*" };
        return workflow;
    }
}

/// <summary>
/// Workflow provider (TDS v3.0 section 6.7, milestone M17): materializes
/// the tenant workflow catalog into Elsa workflow definitions at registry
/// population time, so tenant flows are registry data rather than code.
/// Each row becomes a three step review flow: record the start as
/// evidence, block until the decision table updated outbox event resumes
/// the instance, then record the resume as evidence.
/// </summary>
public sealed class TenantWorkflowProvider : IWorkflowsProvider
{
    /// <summary>Provider name persisted with the imported definitions.</summary>
    public const string ProviderName = "ErpTenantCatalog";

    private readonly ITenantWorkflowCatalog _catalog;
    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public TenantWorkflowProvider(
        ITenantWorkflowCatalog catalog,
        IWorkflowBuilderFactory workflowBuilderFactory)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _workflowBuilderFactory = workflowBuilderFactory ?? throw new ArgumentNullException(nameof(workflowBuilderFactory));
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<IEnumerable<MaterializedWorkflow>> GetWorkflowsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _catalog.ListAsync(cancellationToken);
        var results = new List<MaterializedWorkflow>();

        foreach (var row in rows)
        {
            var workflow = await CatalogWorkflowBuilder.BuildAsync(_workflowBuilderFactory, row, cancellationToken);
            results.Add(new MaterializedWorkflow(
                workflow,
                ProviderName: Name,
                MaterializerName: CatalogWorkflowMaterializer.MaterializerName,
                MaterializerContext: row));
        }

        return results;
    }
}
