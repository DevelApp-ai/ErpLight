using System.Text.Json.Nodes;
using ERP.Host.Services.AiTools;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 sections 9.1 to 9.3, org decision #26):
/// the SBOB-lineage tool-surface profile is a drift-gated generated
/// artifact: the committed JSON under docs/ is regenerated
/// deterministically from the AiToolRegistry, and this test compares
/// the regenerated profile with the committed file, so the committed
/// artifact can never silently drift from the shipped tool surface.
/// </summary>
public class AiToolSurfaceProfileDriftTests
{
    [Fact]
    public void CommittedProfile_MatchesTheRegistry()
    {
        // Arrange: locate the committed artifact by walking up from the
        // test bin to the repository root; the solution file marks it.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ErpLight.sln")))
        {
            directory = directory.Parent!;
        }

        Assert.True(directory is not null, "the repository root (ErpLight.sln) was not found above the test bin");
        var committedPath = Path.Combine(directory.FullName, "docs", "M24-Tool-Surface-Profiles.json");
        Assert.True(File.Exists(committedPath), $"the committed profile is missing: {committedPath}");

        // Act
        var committed = JsonNode.Parse(File.ReadAllText(committedPath));
        var generated = JsonNode.Parse(AiToolSurfaceProfileGenerator.Generate(AiToolRegistry.CreateDefault()));

        // Assert: the committed artifact is semantically equal to the
        // regenerated profile; any tool, schema or tier change that did
        // not regenerate the artifact fails here.
        Assert.NotNull(committed);
        Assert.NotNull(generated);
        Assert.True(
            JsonNode.DeepEquals(committed, generated),
            "the committed tool-surface profile drifted from the AiToolRegistry; regenerate docs/M24-Tool-Surface-Profiles.json with AiToolSurfaceProfileGenerator");
    }

    [Fact]
    public void Generate_IsDeterministicAcrossRuns()
    {
        // Arrange
        var registry = AiToolRegistry.CreateDefault();

        // Act: two generations over the same registry are identical.
        var first = AiToolSurfaceProfileGenerator.Generate(registry);
        var second = AiToolSurfaceProfileGenerator.Generate(registry);

        // Assert: the generator never embeds timestamps or randomness,
        // so the profile is byte-stable.
        Assert.Equal(first, second);
    }

    [Fact]
    public void Generate_CarriesTheToolContract()
    {
        // Arrange
        var registry = AiToolRegistry.CreateDefault();

        // Act
        var profile = JsonNode.Parse(AiToolSurfaceProfileGenerator.Generate(registry))!;

        // Assert: the profile type, its format version, and the full
        // tool contract: module, tool, risk tier, workflow, policy and
        // the draft 2020-12 input schema.
        Assert.Equal(AiToolSurfaceProfileGenerator.ProfileType, profile["profile"]!.GetValue<string>());
        Assert.Equal(AiToolSurfaceProfileGenerator.ProfileVersion, profile["schemaVersion"]!.GetValue<string>());
        var tool = Assert.Single(profile["tools"]!.AsArray());
        Assert.Equal("KnowledgeActivation", tool!["module"]!.GetValue<string>());
        Assert.Equal(AiToolRegistry.KnowledgeAnswerToolName, tool["tool"]!.GetValue<string>());
        Assert.Equal(1, tool["riskTier"]!.GetValue<int>());
        Assert.Equal("knowledge-answer", tool["workflowDefinitionId"]!.GetValue<string>());
        Assert.Equal("Plugin-KnowledgeActivation", tool["policyName"]!.GetValue<string>());
        Assert.Equal(
            "https://json-schema.org/draft/2020-12/schema",
            tool["inputSchema"]!["$schema"]!.GetValue<string>());
    }
}
