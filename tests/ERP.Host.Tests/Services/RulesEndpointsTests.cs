using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ERP.Host.Services.Modeling;
using ERP.ModelingPrimitives;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the rules HTTP surface (TDS v3.0 section 6.7,
/// milestone M17): the 200/422/404/400 mapping of the decision-table
/// registration, effective-table read and evaluation endpoints, the
/// X-Tenant-Id header parsing, and the wire documents staying camelCase
/// with readable enum strings.
/// </summary>
public class RulesEndpointsTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static string TableDocument()
        => JsonSerializer.Serialize(
            new DecisionTable(
                "Manufacturing Setup Matrix",
                new[]
                {
                    new DecisionInput("partFamily", DecisionValueType.String, Required: true),
                    new DecisionInput("orderQuantity", DecisionValueType.Number, Required: true),
                },
                new[] { "setupMinutes", "line" },
                new[]
                {
                    new DecisionRule(
                        new[]
                        {
                            new DecisionCondition("partFamily", DecisionMatchKind.Equals, Value: "housing"),
                        },
                        new[] { new DecisionOutputCell("setupMinutes", "30") },
                        Id: "housing-small"),
                }),
            Serialization);

    private static DecisionResult Decision()
        => new(
            true,
            new Dictionary<string, string> { ["setupMinutes"] = "30" },
            new[]
            {
                new DecisionExplanation(
                    "housing-small",
                    new[] { "partFamily = housing" },
                    new Dictionary<string, string> { ["setupMinutes"] = "30" }),
            },
            "setupMinutes 30: partFamily = housing, from table 'Manufacturing Setup Matrix'",
            1);

    // Registration.

    [Fact]
    public async Task RegisterDecisionTableAsync_ValidDocument_ReturnsOk()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        using var body = Body(TableDocument());

        // Act
        var result = await RulesEndpoints.RegisterDecisionTableAsync(rules.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        rules.Verify(service => service.RegisterAsync(
            It.Is<DecisionTable>(table =>
                table.Code == "Manufacturing Setup Matrix"
                && table.Inputs.Count == 2
                && table.Inputs[1].Type == DecisionValueType.Number
                && table.Rules[0].Conditions[0].Kind == DecisionMatchKind.Equals),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RegisterDecisionTableAsync_IncompleteDocument_ReturnsBadRequest()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        using var body = Body("""{"code":"Broken"}""");

        // Act
        var result = await RulesEndpoints.RegisterDecisionTableAsync(rules.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        rules.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisterDecisionTableAsync_InvalidJson_ReturnsBadRequest()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        using var body = Body("not json");

        // Act
        var result = await RulesEndpoints.RegisterDecisionTableAsync(rules.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        rules.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisterDecisionTableAsync_ServiceRefuses_ReturnsUnprocessable()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        rules
            .Setup(service => service.RegisterAsync(It.IsAny<DecisionTable>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "invalid decision table 'Broken': table must declare at least one input"));
        using var body = Body(TableDocument());

        // Act
        var result = await RulesEndpoints.RegisterDecisionTableAsync(rules.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Effective table read.

    [Fact]
    public async Task GetEffectiveDecisionTableAsync_RegisteredCode_ReturnsOk()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        rules
            .Setup(service => service.GetEffectiveAsync(
                "Manufacturing Setup Matrix", TenantA, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DecisionTable(
                "Manufacturing Setup Matrix",
                new[] { new DecisionInput("partFamily") },
                new[] { "setupMinutes" },
                new[]
                {
                    new DecisionRule(
                        new[] { new DecisionCondition("partFamily", DecisionMatchKind.Any) },
                        new[] { new DecisionOutputCell("setupMinutes", "15") }),
                }));

        // Act
        var result = await RulesEndpoints.GetEffectiveDecisionTableAsync(
            rules.Object, "Manufacturing Setup Matrix", TenantA.ToString());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        rules.Verify(service => service.GetEffectiveAsync(
            "Manufacturing Setup Matrix", TenantA, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task GetEffectiveDecisionTableAsync_InvalidTenantHeader_ReturnsBadRequest()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();

        // Act
        var result = await RulesEndpoints.GetEffectiveDecisionTableAsync(
            rules.Object, "Manufacturing Setup Matrix", "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        rules.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetEffectiveDecisionTableAsync_UnknownCode_ReturnsNotFound()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        rules
            .Setup(service => service.GetEffectiveAsync(
                It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException(
                "no published decision table 'Missing' is registered for the shared base scope"));

        // Act
        var result = await RulesEndpoints.GetEffectiveDecisionTableAsync(rules.Object, "Missing", null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    // Evaluation.

    [Fact]
    public async Task EvaluateAsync_ValidBody_ReturnsDecision()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        rules
            .Setup(service => service.EvaluateAsync(
                "Manufacturing Setup Matrix",
                It.IsAny<JsonObject?>(),
                It.IsAny<Guid?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Decision());
        using var body = Body("""{"code":"Manufacturing Setup Matrix","instance":{"partFamily":"housing"}}""");

        // Act
        var result = await RulesEndpoints.EvaluateAsync(
            rules.Object, body, TenantA.ToString());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        rules.Verify(service => service.EvaluateAsync(
            "Manufacturing Setup Matrix",
            It.Is<JsonObject?>(instance => (string?)instance!["partFamily"] == "housing"),
            TenantA,
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task EvaluateAsync_MissingCode_ReturnsBadRequest()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        using var body = Body("""{"instance":{"partFamily":"housing"}}""");

        // Act
        var result = await RulesEndpoints.EvaluateAsync(rules.Object, body, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        rules.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EvaluateAsync_InvalidJson_ReturnsBadRequest()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        using var body = Body("not json");

        // Act
        var result = await RulesEndpoints.EvaluateAsync(rules.Object, body, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        rules.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EvaluateAsync_InvalidTenantHeader_ReturnsBadRequest()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        using var body = Body("""{"code":"Manufacturing Setup Matrix","instance":{}}""");

        // Act
        var result = await RulesEndpoints.EvaluateAsync(rules.Object, body, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        rules.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EvaluateAsync_UnknownCode_ReturnsNotFound()
    {
        // Arrange
        var rules = new Mock<IDecisionTableService>();
        rules
            .Setup(service => service.EvaluateAsync(
                It.IsAny<string>(),
                It.IsAny<JsonObject?>(),
                It.IsAny<Guid?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("no published decision table 'Missing' is registered"));
        using var body = Body("""{"code":"Missing","instance":{}}""");

        // Act
        var result = await RulesEndpoints.EvaluateAsync(rules.Object, body, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }
}
