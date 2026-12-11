using System.Text;
using System.Text.Json.Nodes;
using ERP.Host.Services.SchemaRegistry;
using ERP.SchemaRegistry;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the effective-schema HTTP surface (TDS v3.0 sections 4.3
/// and 4.4, milestone M15): X-Tenant-Id handling, the
/// application/schema+json serving convention, 404 for unknown entities,
/// 409 with the conflict list for refused compositions, and the write-path
/// validate endpoint's 200/422/400 mapping.
/// </summary>
public class SchemaRegistryEndpointsTests
{
    private static EffectiveSchema Composed(JsonObject schema)
        => new(
            schema,
            Array.Empty<PropertyAttribution>(),
            Array.Empty<CompositionConflict>(),
            Array.Empty<AppliedOverride>(),
            Array.Empty<KeywordContribution>());

    [Fact]
    public async Task GetEffectiveSchemaAsync_MissingTenantHeader_ReturnsBadRequest()
    {
        // Arrange
        var registry = new Mock<ISchemaRegistryService>();

        // Act
        var result = await SchemaRegistryEndpoints.GetEffectiveSchemaAsync(
            registry.Object, "products", "Product", tenantHeader: null);

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, status.StatusCode);
        registry.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_MalformedTenantHeader_ReturnsBadRequest()
    {
        // Arrange
        var registry = new Mock<ISchemaRegistryService>();

        // Act
        var result = await SchemaRegistryEndpoints.GetEffectiveSchemaAsync(
            registry.Object, "products", "Product", tenantHeader: "not-a-guid");

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, status.StatusCode);
        registry.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_UnknownEntity_ReturnsNotFound()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var registry = new Mock<ISchemaRegistryService>();
        registry
            .Setup(service => service.GetEffectiveSchemaAsync(tenantId, "products", "Product", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("No active core schema is registered for 'products.Product'."));

        // Act
        var result = await SchemaRegistryEndpoints.GetEffectiveSchemaAsync(
            registry.Object, "products", "Product", tenantId.ToString());

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, status.StatusCode);
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_ServesEffectiveSchemaJson()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var registry = new Mock<ISchemaRegistryService>();
        registry
            .Setup(service => service.GetEffectiveSchemaAsync(tenantId, "products", "Product", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Composed(new JsonObject { ["type"] = "object" }));

        // Act
        var result = await SchemaRegistryEndpoints.GetEffectiveSchemaAsync(
            registry.Object, "products", "Product", tenantId.ToString());

        // Assert
        var contentType = Assert.IsAssignableFrom<IContentTypeHttpResult>(result);
        Assert.Equal("application/schema+json", contentType.ContentType);
        // Results.Text serves 200 implicitly (the per-plugin schema endpoint
        // convention), so IStatusCodeHttpResult.StatusCode stays null.
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Null(status.StatusCode);
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_CompositionConflict_ReturnsConflict()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var registry = new Mock<ISchemaRegistryService>();
        registry
            .Setup(service => service.GetEffectiveSchemaAsync(tenantId, "products", "Product", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SchemaCompositionConflictException(new[]
            {
                new CompositionConflict(
                    "name", "maxLength", "Overlay relaxed a bound without a justified override",
                    SchemaLayer.Company, "products.Product", "1.2.0"),
            }));

        // Act
        var result = await SchemaRegistryEndpoints.GetEffectiveSchemaAsync(
            registry.Object, "products", "Product", tenantId.ToString());

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, status.StatusCode);
    }

    [Fact]
    public async Task ValidateDocumentAsync_ValidDocument_ReturnsOk()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var registry = new Mock<ISchemaRegistryService>();
        registry
            .Setup(service => service.ValidateWriteAsync(
                tenantId, "products", "Product", It.IsAny<JsonNode>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationOutcome(true, Array.Empty<ValidationIssue>()));
        using var body = new MemoryStream(
            Encoding.UTF8.GetBytes("""{"name":"bolts","email":"ops@example.com"}"""));

        // Act
        var result = await SchemaRegistryEndpoints.ValidateDocumentAsync(
            registry.Object, "products", "Product", tenantId.ToString(), body);

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, status.StatusCode);
    }

    [Fact]
    public async Task ValidateDocumentAsync_InvalidDocument_ReturnsUnprocessableEntity()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var registry = new Mock<ISchemaRegistryService>();
        registry
            .Setup(service => service.ValidateWriteAsync(
                tenantId, "products", "Product", It.IsAny<JsonNode>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationOutcome(
                false,
                new[] { new ValidationIssue("/name", "#/properties/name/maxLength", "maxLength", "Too long") }));
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("""{"name":"twelve-chars"}"""));

        // Act
        var result = await SchemaRegistryEndpoints.ValidateDocumentAsync(
            registry.Object, "products", "Product", tenantId.ToString(), body);

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, status.StatusCode);
    }

    [Fact]
    public async Task ValidateDocumentAsync_InvalidJsonBody_ReturnsBadRequest()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var registry = new Mock<ISchemaRegistryService>();
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("not json"));

        // Act
        var result = await SchemaRegistryEndpoints.ValidateDocumentAsync(
            registry.Object, "products", "Product", tenantId.ToString(), body);

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, status.StatusCode);
        registry.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ValidateDocumentAsync_MissingTenantHeader_ReturnsBadRequest()
    {
        // Arrange
        var registry = new Mock<ISchemaRegistryService>();
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("""{"name":"bolts"}"""));

        // Act
        var result = await SchemaRegistryEndpoints.ValidateDocumentAsync(
            registry.Object, "products", "Product", tenantHeader: null, body);

        // Assert
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, status.StatusCode);
        registry.VerifyNoOtherCalls();
    }
}
