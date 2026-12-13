using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Materializer (TDS v3.0 section 6.7, milestone M17): rebuilds a catalog
/// workflow when Elsa loads the definition for execution after a restart
/// or replica cold start. Definitions imported by the provider carry this
/// materializer's name, so both import and execution resolve through the
/// catalog. The row is resolved by definition id and version rather than
/// the serialized materializer context, which keeps the rebuild
/// deterministic while the catalog remains the source of truth.
/// </summary>
public sealed class CatalogWorkflowMaterializer : IWorkflowMaterializer
{
    /// <summary>Materializer name persisted on imported definitions.</summary>
    public const string MaterializerName = "ErpTenantCatalog";

    private readonly ITenantWorkflowCatalog _catalog;
    private readonly IWorkflowBuilderFactory _workflowBuilderFactory;

    public CatalogWorkflowMaterializer(
        ITenantWorkflowCatalog catalog,
        IWorkflowBuilderFactory workflowBuilderFactory)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _workflowBuilderFactory = workflowBuilderFactory ?? throw new ArgumentNullException(nameof(workflowBuilderFactory));
    }

    /// <inheritdoc />
    public string Name => MaterializerName;

    /// <inheritdoc />
    public async ValueTask<Workflow> MaterializeAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var rows = await _catalog.ListAsync(cancellationToken);
        var row = rows.FirstOrDefault(candidate =>
            candidate.DefinitionId == definition.DefinitionId && candidate.Version == definition.Version);
        if (row is null)
        {
            throw new InvalidOperationException(
                $"No tenant workflow catalog row for definition '{definition.DefinitionId}' version {definition.Version}.");
        }

        return await CatalogWorkflowBuilder.BuildAsync(_workflowBuilderFactory, row, cancellationToken);
    }
}
