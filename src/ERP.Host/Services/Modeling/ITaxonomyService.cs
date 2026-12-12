using ERP.Host.Data;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The breadcrumb view served to pickers: the display path root first and
/// the materialized ltree path.
/// </summary>
/// <param name="Breadcrumb">The display path, e.g. "Electronics &gt; Laptops".</param>
/// <param name="Path">The ltree materialized path, e.g. "electronics.laptops".</param>
public sealed record TaxonomyBreadcrumb(string Breadcrumb, string Path);

/// <summary>
/// The host taxonomy service (TDS v3.0 section 6.4, milestone M16):
/// persists the category tree, delegates the rules to the
/// ERP.ModelingPrimitives taxonomy engine (sealed parents, retire with
/// usage and child checks, breadcrumbs) and maintains the ltree
/// materialized path on every add.
/// </summary>
public interface ITaxonomyService
{
    /// <summary>
    /// Adds a category under the given parent (or as a root), builds the
    /// ltree path and persists the row.
    /// </summary>
    /// <param name="name">The display name, non-blank, unique under the parent within the tenant.</param>
    /// <param name="parentId">The parent category, null for a root.</param>
    /// <param name="isSealed">True when the category starts sealed (no children).</param>
    /// <param name="tenantId">The owning tenant, null for shared trees.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted category row.</returns>
    /// <exception cref="KeyNotFoundException">When the parent does not exist.</exception>
    /// <exception cref="InvalidOperationException">When a rule refuses the add, with the reason.</exception>
    Task<TaxonomyCategory> AddCategoryAsync(
        string name,
        Guid? parentId = null,
        bool isSealed = false,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Serves the breadcrumb view of a category: the display path and the
    /// materialized ltree path.
    /// </summary>
    /// <param name="id">The category id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The breadcrumb view.</returns>
    /// <exception cref="KeyNotFoundException">When the category does not exist.</exception>
    Task<TaxonomyBreadcrumb> GetBreadcrumbAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retires a category after the retire-with-usage-check passes: the
    /// category must have no child categories and no referencing entities.
    /// </summary>
    /// <param name="id">The category to retire.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The retired category row.</returns>
    /// <exception cref="KeyNotFoundException">When the category does not exist.</exception>
    /// <exception cref="InvalidOperationException">When the check refuses the retire, with the reason.</exception>
    Task<TaxonomyCategory> RetireCategoryAsync(Guid id, CancellationToken cancellationToken = default);
}
