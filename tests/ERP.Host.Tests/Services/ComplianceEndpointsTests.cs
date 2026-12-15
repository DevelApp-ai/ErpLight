using System.Text;
using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the compliance HTTP surface (TDS v3.0 section 10,
/// milestone M18): the data map, erasure drill, legal hold, retention
/// and audit contracts; the 200/422/404/400 mapping with the refusal
/// reasons.
/// </summary>
public class ComplianceEndpointsTests
{
    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static ErasureResult Result()
    {
        var request = new ErasureRequestRow
        {
            Id = Guid.NewGuid(),
            PartyRef = Guid.NewGuid(),
            RequestedBy = "lars",
            Status = "completed",
            PlanJson = "{}",
            RequestedAtUtc = DateTime.UtcNow,
            CompletedAtUtc = DateTime.UtcNow,
        };
        var plan = ErasurePlanner.Build(
            "party-1", null, Array.Empty<PersonalDataEntry>(), (_, _) => false, DateTimeOffset.UtcNow);
        return new ErasureResult(request, plan);
    }

    // Data map.

    [Fact]
    public async Task GenerateDataMapAsync_ReturnsTheDocument()
    {
        // Arrange
        var dataMap = new Mock<IDataMapService>();
        dataMap
            .Setup(service => service.GenerateAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataMapDocument(null, DateTimeOffset.UtcNow, new[]
            {
                new PersonalDataEntry("party", "person", "email", "contact", "privacy-team", "contact-default"),
            }));

        // Act
        var result = await ComplianceEndpoints.GenerateDataMapAsync(dataMap.Object, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        dataMap.Verify(service => service.GenerateAsync(null, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task GenerateDataMapAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var dataMap = new Mock<IDataMapService>();

        // Act
        var result = await ComplianceEndpoints.GenerateDataMapAsync(dataMap.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        dataMap.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GenerateDataMapAsync_MalformedAnnotation_ReturnsUnprocessableEntity()
    {
        // Arrange
        var dataMap = new Mock<IDataMapService>();
        dataMap
            .Setup(service => service.GenerateAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArgumentException("The personal-data annotation at 'email' is malformed."));

        // Act
        var result = await ComplianceEndpoints.GenerateDataMapAsync(dataMap.Object, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Erasure drill.

    [Fact]
    public async Task RequestErasureAsync_ValidBody_ReturnsTheRequest()
    {
        // Arrange
        var partyRef = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var erasure = new Mock<IErasureService>();
        erasure
            .Setup(service => service.ExecuteErasureAsync(
                partyRef, tenantId, "lars", "GDPR Article 17 request", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result());
        using var body = Body(
            $$"""{"partyRef":"{{partyRef}}","tenantId":"{{tenantId}}","requestedBy":"lars","reason":"GDPR Article 17 request"}""");

        // Act
        var result = await ComplianceEndpoints.RequestErasureAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        erasure.Verify(service => service.ExecuteErasureAsync(
            partyRef, tenantId, "lars", "GDPR Article 17 request", It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RequestErasureAsync_MissingPartyRef_ReturnsBadRequest()
    {
        // Arrange
        var erasure = new Mock<IErasureService>();
        using var body = Body("""{"requestedBy":"lars"}""");

        // Act
        var result = await ComplianceEndpoints.RequestErasureAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        erasure.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RequestErasureAsync_MissingRequestedBy_ReturnsBadRequest()
    {
        // Arrange
        var partyRef = Guid.NewGuid();
        var erasure = new Mock<IErasureService>();
        using var body = Body($$"""{"partyRef":"{{partyRef}}"}""");

        // Act
        var result = await ComplianceEndpoints.RequestErasureAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        erasure.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RequestErasureAsync_InvalidJson_ReturnsBadRequest()
    {
        // Arrange
        var erasure = new Mock<IErasureService>();
        using var body = Body("not json");

        // Act
        var result = await ComplianceEndpoints.RequestErasureAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        erasure.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RequestErasureAsync_Refusal_ReturnsUnprocessableEntity()
    {
        // Arrange
        var partyRef = Guid.NewGuid();
        var erasure = new Mock<IErasureService>();
        erasure
            .Setup(service => service.ExecuteErasureAsync(
                partyRef, null, "lars", null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "The erasure drill has no handler for the party surface 'unknown'."));
        using var body = Body($$"""{"partyRef":"{{partyRef}}","requestedBy":"lars"}""");

        // Act
        var result = await ComplianceEndpoints.RequestErasureAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetErasureRequestAsync_UnknownRequest_ReturnsNotFound()
    {
        // Arrange
        var erasure = new Mock<IErasureService>();
        erasure
            .Setup(service => service.GetRequestAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("The erasure request is unknown."));

        // Act
        var result = await ComplianceEndpoints.GetErasureRequestAsync(erasure.Object, Guid.NewGuid());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListErasureRequestsAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var erasure = new Mock<IErasureService>();

        // Act
        var result = await ComplianceEndpoints.ListErasureRequestsAsync(erasure.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        erasure.VerifyNoOtherCalls();
    }

    // Legal holds.

    [Fact]
    public async Task AddLegalHoldAsync_ValidBody_ReturnsTheHold()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var erasure = new Mock<IErasureService>();
        erasure
            .Setup(service => service.AddLegalHoldAsync(
                "orders", "invoice", tenantId, "tax audit", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LegalHoldRow
            {
                Id = Guid.NewGuid(),
                Module = "orders",
                Entity = "invoice",
                TenantId = tenantId,
                Reason = "tax audit",
            });
        using var body = Body(
            $$"""{"module":"orders","entity":"invoice","tenantId":"{{tenantId}}","reason":"tax audit"}""");

        // Act
        var result = await ComplianceEndpoints.AddLegalHoldAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        erasure.Verify(service => service.AddLegalHoldAsync(
            "orders", "invoice", tenantId, "tax audit", It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task AddLegalHoldAsync_MissingModule_ReturnsBadRequest()
    {
        // Arrange
        var erasure = new Mock<IErasureService>();
        using var body = Body("""{"entity":"invoice","reason":"tax audit"}""");

        // Act
        var result = await ComplianceEndpoints.AddLegalHoldAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        erasure.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddLegalHoldAsync_DuplicateScope_ReturnsUnprocessableEntity()
    {
        // Arrange
        var erasure = new Mock<IErasureService>();
        erasure
            .Setup(service => service.AddLegalHoldAsync(
                "orders", "invoice", null, "tax audit", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("A legal hold already exists for 'orders.invoice'."));
        using var body = Body("""{"module":"orders","entity":"invoice","reason":"tax audit"}""");

        // Act
        var result = await ComplianceEndpoints.AddLegalHoldAsync(erasure.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Retention.

    [Fact]
    public async Task RegisterRetentionPolicyAsync_ValidBody_ReturnsThePolicy()
    {
        // Arrange
        var retention = new Mock<IRetentionService>();
        retention
            .Setup(service => service.RegisterPolicyAsync(
                "contact-default", 365, "contract", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RetentionPolicyRow
            {
                RetentionClass = "contact-default",
                RetentionDays = 365,
                LegalBasis = "contract",
            });
        using var body = Body("""{"retentionClass":"contact-default","retentionDays":365,"legalBasis":"contract"}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task RegisterRetentionPolicyAsync_MissingDays_ReturnsBadRequest()
    {
        // Arrange
        var retention = new Mock<IRetentionService>();
        using var body = Body("""{"retentionClass":"contact-default"}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        retention.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisterRetentionPolicyAsync_NegativePeriod_ReturnsUnprocessableEntity()
    {
        // Arrange
        var retention = new Mock<IRetentionService>();
        retention
            .Setup(service => service.RegisterPolicyAsync(
                "contact-default", -1, null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The retention period cannot be negative."));
        using var body = Body("""{"retentionClass":"contact-default","retentionDays":-1}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task EvaluateRetentionAsync_UnknownClass_ReturnsNotFound()
    {
        // Arrange
        var retention = new Mock<IRetentionService>();
        retention
            .Setup(service => service.EvaluateAsync(
                "unknown-class", new DateOnly(2026, 1, 1), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("Unknown retention class 'unknown-class'."));
        using var body = Body("""{"retentionClass":"unknown-class","createdOn":"2026-01-01"}""");

        // Act
        var result = await ComplianceEndpoints.EvaluateRetentionAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task EvaluateRetentionAsync_MissingCreatedOn_ReturnsBadRequest()
    {
        // Arrange
        var retention = new Mock<IRetentionService>();
        using var body = Body("""{"retentionClass":"contact-default"}""");

        // Act
        var result = await ComplianceEndpoints.EvaluateRetentionAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        retention.VerifyNoOtherCalls();
    }

    // Audit store.

    [Fact]
    public async Task ListAuditAsync_ReturnsTheEntries()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var audit = new Mock<IAuditService>();
        audit
            .Setup(service => service.ListAsync(tenantId, "party", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<AuditEntryRow>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Actor = "lars",
                    Action = "erasure-anonymize",
                    Module = "party",
                    Entity = "contactMechanism",
                },
            });

        // Act
        var result = await ComplianceEndpoints.ListAuditAsync(audit.Object, tenantId.ToString(), "party");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        audit.Verify(service => service.ListAsync(tenantId, "party", It.IsAny<int>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task ListAuditAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var audit = new Mock<IAuditService>();

        // Act
        var result = await ComplianceEndpoints.ListAuditAsync(audit.Object, "not-a-guid", null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        audit.VerifyNoOtherCalls();
    }
}
