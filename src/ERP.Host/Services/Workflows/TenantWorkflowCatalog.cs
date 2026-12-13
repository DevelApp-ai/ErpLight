namespace ERP.Host.Services.Workflows;

/// <summary>
/// One row of the tenant workflow catalog (TDS v3.0 section 6.7, milestone
/// M17): the registry data a tenant's decision table review workflow is
/// built from. Adjusting a tenant's flow means adjusting its catalog row,
/// not deploying code. Rows follow Elsa's versioning semantics: a stable
/// DefinitionId across versions, a stable VersionId per version, the
/// highest Version wins, and a null TenantId means the tenant-agnostic
/// base flow.
/// </summary>
public sealed record CatalogWorkflow(
    string DefinitionId,
    string VersionId,
    int Version,
    string Name,
    Guid? TenantId,
    string EvidenceLabel);

/// <summary>
/// Read access to the tenant workflow catalog. The spike ships an in-memory
/// implementation seeded by tests and demo hosts; a database backed registry
/// is the rollout item (docs/M17-Elsa-Spike-Report.md).
/// </summary>
public interface ITenantWorkflowCatalog
{
    /// <summary>Returns all catalog rows, tenant specific and shared base.</summary>
    Task<IReadOnlyList<CatalogWorkflow>> ListAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// In-memory catalog for the spike. Rows are seeded with <see cref="Add"/>;
/// the catalog stays the single source of truth for both the provider and
/// the materializer, so imported definitions always rebuild from it.
/// </summary>
public sealed class InMemoryWorkflowCatalog : ITenantWorkflowCatalog
{
    private readonly object _gate = new();
    private readonly List<CatalogWorkflow> _rows = new();

    /// <summary>Adds one catalog row.</summary>
    public void Add(CatalogWorkflow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        lock (_gate)
        {
            _rows.Add(row);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CatalogWorkflow>> ListAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<CatalogWorkflow>>(_rows.ToList());
        }
    }
}
