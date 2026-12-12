using System.Text.Json.Nodes;
using ERP.SchemaRegistry;

namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the hierarchy engine and its options (TDS v3.0 section 6.1).</summary>
public sealed class HierarchyTests
{
    private static readonly Guid Root = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Mid = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid Leaf = Guid.Parse("10000000-0000-0000-0000-000000000003");
    private static readonly Guid Spare = Guid.Parse("10000000-0000-0000-0000-000000000004");
    private static readonly Guid LoopA = Guid.Parse("10000000-0000-0000-0000-000000000005");
    private static readonly Guid LoopB = Guid.Parse("10000000-0000-0000-0000-000000000006");

    private static Guid? ParentOf(Guid id)
    {
        return id == Mid ? Root : id == Leaf ? Mid : null;
    }

    private static Guid? LoopingParentOf(Guid id)
    {
        return id == LoopA ? LoopB : id == LoopB ? LoopA : null;
    }

    private static string SegmentOf(Guid id)
    {
        return "node_" + id.ToString().Substring(id.ToString().Length - 1);
    }

    [Fact]
    public void Ancestors_ReturnsNearestFirst()
    {
        // Act
        var ancestors = Hierarchy.Ancestors(Leaf, ParentOf);

        // Assert
        Assert.Equal(new[] { Mid, Root }, ancestors);
    }

    [Fact]
    public void Ancestors_EmptyAtRoot()
    {
        // Act
        var ancestors = Hierarchy.Ancestors(Root, ParentOf);

        // Assert
        Assert.Empty(ancestors);
    }

    [Fact]
    public void Ancestors_StopsInsteadOfLoopingOnMalformedCycle()
    {
        // Act: LoopA's parent is LoopB and LoopB's parent is LoopA; the walk must stop.
        var ancestors = Hierarchy.Ancestors(LoopA, LoopingParentOf);

        // Assert: LoopB is reported once, then the walk stops instead of looping forever.
        Assert.Equal(new[] { LoopB }, ancestors);
    }

    [Fact]
    public void Depth_CountsAncestors()
    {
        // Act
        var leafDepth = Hierarchy.Depth(Leaf, ParentOf);
        var rootDepth = Hierarchy.Depth(Root, ParentOf);

        // Assert
        Assert.Equal(2, leafDepth);
        Assert.Equal(0, rootDepth);
    }

    [Fact]
    public void ValidateNewParent_RejectsSelfParent()
    {
        // Act
        var decision = Hierarchy.ValidateNewParent(Mid, Mid, ParentOf, new HierarchyOptions());

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("own parent", decision.Reason);
    }

    [Fact]
    public void ValidateNewParent_RejectsMoveUnderOwnDescendant()
    {
        // Act: Leaf is a descendant of Root; moving Root under Leaf would create a cycle.
        var decision = Hierarchy.ValidateNewParent(Root, Leaf, ParentOf, new HierarchyOptions());

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("cycle", decision.Reason);
    }

    [Fact]
    public void ValidateNewParent_RejectsDepthOverflow()
    {
        // Arrange: Leaf sits at depth 2; with maxDepth 2 the node would land at depth 3.
        var options = new HierarchyOptions(MaterializePath: true, MaxDepth: 2);

        // Act
        var decision = Hierarchy.ValidateNewParent(Spare, Leaf, ParentOf, options);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("maxDepth 2", decision.Reason);
    }

    [Fact]
    public void ValidateNewParent_AllowsMoveWithinDepth()
    {
        // Arrange: the same move with maxDepth 3 lands the node at depth 3.
        var options = new HierarchyOptions(MaterializePath: true, MaxDepth: 3);

        // Act
        var decision = Hierarchy.ValidateNewParent(Spare, Leaf, ParentOf, options);

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidateNewParent_AllowsMoveToRoot()
    {
        // Act: a null parent moves the node to the root, depth 1 within maxDepth 1.
        var decision = Hierarchy.ValidateNewParent(Leaf, null, ParentOf, new HierarchyOptions(MaxDepth: 1));

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void BuildPath_MaterializesRootFirst()
    {
        // Act
        var path = Hierarchy.BuildPath(Leaf, ParentOf, SegmentOf);

        // Assert: root segment first, dot-separated, ltree-ready.
        Assert.Equal("node_1.node_2.node_3", path);
    }

    [Fact]
    public void BuildPath_ThrowsOnUnsafeSegment()
    {
        // Act & Assert: dashes are not legal ltree labels.
        var ex = Assert.Throws<InvalidOperationException>(
            () => Hierarchy.BuildPath(Root, ParentOf, _ => "bad-segment"));
        Assert.Contains("ltree label", ex.Message);
    }

    [Fact]
    public void BuildPath_ThrowsOnCyclicChain()
    {
        // Act & Assert: the malformed loop cannot be materialized.
        var ex = Assert.Throws<InvalidOperationException>(
            () => Hierarchy.BuildPath(LoopA, LoopingParentOf, SegmentOf));
        Assert.Contains("cycle", ex.Message);
    }

    [Fact]
    public void FromSchema_ReadsDeclaredOptions()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["type"] = "object",
            [ErpAnnotations.Hierarchy] = new JsonObject
            {
                ["path"] = false,
                ["maxDepth"] = 4,
                ["cycles"] = "forbidden"
            }
        };

        // Act
        var options = HierarchyOptions.FromSchema(schema);

        // Assert
        Assert.False(options.MaterializePath);
        Assert.Equal(4, options.MaxDepth);
    }

    [Fact]
    public void FromSchema_DefaultsWithoutAnnotation()
    {
        // Arrange
        var schema = new JsonObject { ["type"] = "object" };

        // Act
        var options = HierarchyOptions.FromSchema(schema);

        // Assert: path materialization on, unlimited depth.
        Assert.True(options.MaterializePath);
        Assert.Null(options.MaxDepth);
    }

    [Fact]
    public void FromAnnotation_ToleratesPartialAnnotation()
    {
        // Arrange: only maxDepth declared.
        var annotation = new JsonObject { ["maxDepth"] = 6 };

        // Act
        var options = HierarchyOptions.FromAnnotation(annotation);

        // Assert
        Assert.True(options.MaterializePath);
        Assert.Equal(6, options.MaxDepth);
    }
}
