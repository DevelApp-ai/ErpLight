namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the taxonomy engine (TDS v3.0 section 6.4).</summary>
public sealed class TaxonomyTests
{
    private static readonly Guid Electronics = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid Laptops = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid Gaming = Guid.Parse("20000000-0000-0000-0000-000000000003");

    private static CategoryNode? NodeOf(Guid id)
    {
        return id == Electronics ? new CategoryNode(Electronics, null, "Electronics")
            : id == Laptops ? new CategoryNode(Laptops, Electronics, "Laptops")
            : id == Gaming ? new CategoryNode(Gaming, Laptops, "Gaming")
            : null;
    }

    [Fact]
    public void ValidateAddChild_AllowsOpenParent()
    {
        // Arrange
        var parent = new CategoryNode(Electronics, null, "Electronics", Sealed: false);

        // Act
        var decision = Taxonomy.ValidateAddChild(parent);

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidateAddChild_RefusesSealedParent()
    {
        // Arrange
        var parent = new CategoryNode(Electronics, null, "Electronics", Sealed: true);

        // Act
        var decision = Taxonomy.ValidateAddChild(parent);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("sealed", decision.Reason);
    }

    [Fact]
    public void ValidateRetire_AllowsUnusedLeaf()
    {
        // Arrange
        var leaf = new CategoryNode(Gaming, Laptops, "Gaming");

        // Act
        var decision = Taxonomy.ValidateRetire(leaf, usageCount: 0, childCount: 0);

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidateRetire_RefusesInUseCategory()
    {
        // Arrange
        var leaf = new CategoryNode(Gaming, Laptops, "Gaming");

        // Act
        var decision = Taxonomy.ValidateRetire(leaf, usageCount: 2, childCount: 0);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("usage count 2", decision.Reason);
    }

    [Fact]
    public void ValidateRetire_RefusesCategoryWithChildren()
    {
        // Arrange
        var branch = new CategoryNode(Laptops, Electronics, "Laptops");

        // Act
        var decision = Taxonomy.ValidateRetire(branch, usageCount: 0, childCount: 1);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("1 child category", decision.Reason);
    }

    [Fact]
    public void ValidateRetire_ThrowsOnNegativeCounts()
    {
        // Arrange
        var leaf = new CategoryNode(Gaming, Laptops, "Gaming");

        // Act & Assert
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Taxonomy.ValidateRetire(leaf, usageCount: -1, childCount: 0));
    }

    [Fact]
    public void PathOf_BuildsBreadcrumbRootFirst()
    {
        // Act
        var breadcrumb = Taxonomy.PathOf(Gaming, NodeOf);

        // Assert
        Assert.Equal("Electronics > Laptops > Gaming", breadcrumb);
    }

    [Fact]
    public void PathOf_RootNodeIsSingleName()
    {
        // Act
        var breadcrumb = Taxonomy.PathOf(Electronics, NodeOf);

        // Assert
        Assert.Equal("Electronics", breadcrumb);
    }
}
