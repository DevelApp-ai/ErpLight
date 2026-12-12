using System.Text.RegularExpressions;
using ERP.Host.Data;
using ERP.ModelingPrimitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host taxonomy service (TDS v3.0 section 6.4, milestone M16): the
/// storage-backed category tree. Every add delegates the rules to the
/// ERP.ModelingPrimitives taxonomy engine (sealed parents refuse new
/// children, the retire-with-usage-check refuses referenced or childed
/// categories) and maintains the ltree materialized path via the
/// hierarchy engine. The path segment of a category is a slug of its
/// name (lowercase, alphanumerics and underscores only), so display names
/// with spaces still produce legal ltree labels.
/// </summary>
public class TaxonomyService : ITaxonomyService
{
    private static readonly Regex UnsafeLabelCharacters = new("[^a-z0-9_]", RegexOptions.Compiled);

    private readonly ModelingDbContext _database;
    private readonly ILogger<TaxonomyService> _logger;

    public TaxonomyService(ModelingDbContext database, ILogger<TaxonomyService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<TaxonomyCategory> AddCategoryAsync(
        string name,
        Guid? parentId = null,
        bool isSealed = false,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("the category name is required");
        }

        // The parent must exist within the tenant when given; the engine's
        // sealed check needs the parent node. Root categories have no
        // parent, so no sealed check applies.
        TaxonomyCategory? parent = null;
        if (parentId is { } parentIdentifier)
        {
            parent = await _database.Categories
                .FirstOrDefaultAsync(c => c.Id == parentIdentifier, cancellationToken)
                ?? throw new KeyNotFoundException($"category '{parentIdentifier}' does not exist");

            var addDecision = Taxonomy.ValidateAddChild(ToNode(parent));
            if (!addDecision.Allowed)
            {
                throw new InvalidOperationException(addDecision.Reason);
            }
        }

        var duplicate = await _database.Categories.AnyAsync(
            c => c.ParentId == parentId && c.Name == name && c.TenantId == tenantId,
            cancellationToken);
        if (duplicate)
        {
            throw new InvalidOperationException(
                $"a category named '{name}' already exists under this parent; category names are unique per parent");
        }

        var category = new TaxonomyCategory
        {
            Id = Guid.NewGuid(),
            ParentId = parentId,
            Name = name,
            Sealed = isSealed,
            TenantId = tenantId,
            Path = string.Empty,
        };
        _database.Categories.Add(category);
        await _database.SaveChangesAsync(cancellationToken);

        // The ltree path is materialized root first; the hierarchy engine
        // refuses unsafe labels and cycles.
        category.Path = Hierarchy.BuildPath(category.Id, ParentOf, SegmentOf);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Taxonomy: added category {CategoryId} '{Name}' (path {Path})", category.Id, name, category.Path);
        return category;
    }

    /// <inheritdoc />
    public async Task<TaxonomyBreadcrumb> GetBreadcrumbAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var category = await FindAsync(id, cancellationToken);
        var breadcrumb = Taxonomy.PathOf(id, NodeOf);
        return new TaxonomyBreadcrumb(breadcrumb, category.Path);
    }

    /// <inheritdoc />
    public async Task<TaxonomyCategory> RetireCategoryAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var category = await FindAsync(id, cancellationToken);

        var childCount = await _database.Categories.CountAsync(
            c => c.ParentId == id, cancellationToken);
        var decision = Taxonomy.ValidateRetire(ToNode(category), category.UsageCount, childCount);
        if (!decision.Allowed)
        {
            throw new InvalidOperationException(decision.Reason);
        }

        _database.Categories.Remove(category);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Taxonomy: retired category {CategoryId} '{Name}'", category.Id, category.Name);
        return category;
    }

    private async Task<TaxonomyCategory> FindAsync(Guid id, CancellationToken cancellationToken)
        => await _database.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException($"category '{id}' does not exist");

    private TaxonomyCategory? RowOf(Guid id)
        => _database.Categories.AsEnumerable().FirstOrDefault(c => c.Id == id);

    private Guid? ParentOf(Guid id)
        => RowOf(id)?.ParentId;

    private string SegmentOf(Guid id)
        => SlugOf(RowOf(id)?.Name ?? "category");

    private CategoryNode? NodeOf(Guid id)
        => RowOf(id) is { } row ? ToNode(row) : null;

    private static CategoryNode ToNode(TaxonomyCategory row)
        => new(row.Id, row.ParentId, row.Name, row.Sealed, row.TenantId);

    /// <summary>
    /// The ltree label of a display name: lowercase, spaces and hyphens
    /// become underscores, everything outside alphanumerics and
    /// underscores is dropped. Falls back to "category" when nothing
    /// survives, so every row keeps a legal label.
    /// </summary>
    private static string SlugOf(string name)
    {
        var slug = UnsafeLabelCharacters.Replace(name.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_'), string.Empty);
        return slug.Length == 0 ? "category" : slug;
    }
}
