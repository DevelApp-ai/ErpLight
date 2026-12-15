using System.Text;
using System.Text.Json.Nodes;
using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.AspNetCore.Http;
using Moq;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M18 part 2 endpoint tests (TDS v3.0 section 10): the compliance HTTP
/// surface: the 200/422/404/400 mapping of the retention policies and
/// clock, the legal holds, the erasure drill, the data map and the audit
/// store.
/// </summary>
public class ComplianceEndpointsTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    // Retention policies.

    [Fact]
    public async Task RegisterRetentionPolicyAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        using var body = Body("""{"retentionClass":"contact-default","retentionDays":365,"legalBasis":"contract"}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        retention.Verify(service => service.UpsertAsync(
            "contact-default", 365, "contract", null, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RegisterRetentionPolicyAsync_MissingClass_ReturnsBadRequest()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        using var body = Body("""{"retentionDays":365}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        retention.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisterRetentionPolicyAsync_MissingDays_ReturnsBadRequest()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        using var body = Body("""{"retentionClass":"contact-default"}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        retention.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisterRetentionPolicyAsync_ServiceRefuses_ReturnsUnprocessable()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        retention
            .Setup(service => service.UpsertAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the retention period must not be negative"));
        using var body = Body("""{"retentionClass":"contact-default","retentionDays":-1}""");

        // Act
        var result = await ComplianceEndpoints.RegisterRetentionPolicyAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListRetentionPoliciesAsync_ReturnsOk()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        retention
            .Setup(service => service.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new RetentionPolicy("contact-default", 365, "contract", null)
            });

        // Act
        var result = await ComplianceEndpoints.ListRetentionPoliciesAsync(retention.Object);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task EvaluateRetentionAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        retention
            .Setup(service => service.EvaluateAsync("contact-default", new DateOnly(2026, 1, 1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RetentionEvaluation("contact-default", 365, "contract", new DateOnly(2027, 1, 1)));
        using var body = Body("""{"retentionClass":"contact-default","createdOn":"2026-01-01"}""");

        // Act
        var result = await ComplianceEndpoints.EvaluateRetentionAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task EvaluateRetentionAsync_MalformedDate_ReturnsBadRequest()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        using var body = Body("""{"retentionClass":"contact-default","createdOn":"12/12/2026"}""");

        // Act
        var result = await ComplianceEndpoints.EvaluateRetentionAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        retention.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EvaluateRetentionAsync_UnknownClass_ReturnsNotFound()
    {
        // Arrange
        var retention = new Mock<IRetentionPolicyService>();
        retention
            .Setup(service => service.EvaluateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("no retention policy is registered for class 'unknown'"));
        using var body = Body("""{"retentionClass":"unknown","createdOn":"2026-01-01"}""");

        // Act
        var result = await ComplianceEndpoints.EvaluateRetentionAsync(retention.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    // Legal holds.

    [Fact]
    public async Task AddLegalHoldAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var holds = new Mock<ILegalHoldService>();
        var hold = new LegalHold
        {
            Id = Guid.NewGuid(),
            Module = "party",
            Entity = "contactMechanism",
            Reason = "dispute",
            TenantId = TenantA,
            PlacedAtUtc = DateTime.UtcNow,
        };
        holds
            .Setup(service => service.AddAsync("party", "contactMechanism", "dispute", TenantA, It.IsAny<CancellationToken>()))
            .ReturnsAsync(hold);
        using var body = Body(
            """{"module":"party","entity":"contactMechanism","reason":"dispute","tenantId":"11111111-1111-1111-1111-111111111111"}""");

        // Act
        var result = await ComplianceEndpoints.AddLegalHoldAsync(holds.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task AddLegalHoldAsync_MissingModule_ReturnsBadRequest()
    {
        // Arrange
        var holds = new Mock<ILegalHoldService>();
        using var body = Body("""{"entity":"contactMechanism","reason":"dispute"}""");

        // Act
        var result = await ComplianceEndpoints.AddLegalHoldAsync(holds.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        holds.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddLegalHoldAsync_DuplicateHold_ReturnsUnprocessable()
    {
        // Arrange
        var holds = new Mock<ILegalHoldService>();
        holds
            .Setup(service => service.AddAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("a legal hold is already active"));
        using var body = Body("""{"module":"party","entity":"contactMechanism","reason":"dispute"}""");

        // Act
        var result = await ComplianceEndpoints.AddLegalHoldAsync(holds.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListLegalHoldsAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var holds = new Mock<ILegalHoldService>();

        // Act
        var result = await ComplianceEndpoints.ListLegalHoldsAsync(holds.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        holds.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReleaseLegalHoldAsync_UnknownHold_ReturnsNotFound()
    {
        // Arrange
        var holds = new Mock<ILegalHoldService>();
        var holdId = Guid.NewGuid();
        holds
            .Setup(service => service.ReleaseAsync(holdId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("no legal hold exists"));

        // Act
        var result = await ComplianceEndpoints.ReleaseLegalHoldAsync(holds.Object, holdId);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    // Erasure drill.

    [Fact]
    public async Task RunErasureDrillAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var gdpr = new Mock<IGdprService>();
        var subject = Guid.NewGuid();
        var record = new ErasureRecord
        {
            Id = Guid.NewGuid(),
            SubjectRef = subject,
            TenantId = TenantA,
            Status = "completed",
            PlanJson = "{}",
            ResultJson = "{}",
            RequestedAtUtc = DateTime.UtcNow,
            CompletedAtUtc = DateTime.UtcNow,
        };
        var plan = new ErasurePlan(
            subject.ToString(),
            TenantA,
            DateTimeOffset.UtcNow,
            Array.Empty<ErasureStep>(),
            ErasurePlanner.StandardSecondaryStores);
        gdpr
            .Setup(service => service.RunErasureDrillAsync(subject, TenantA, "gdpr-drill", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ErasureDrillResult(record, plan, new JsonObject()));
        using var body = Body(
            "{\"subjectRef\":\"" + subject + "\",\"tenantId\":\"11111111-1111-1111-1111-111111111111\"}");

        // Act
        var result = await ComplianceEndpoints.RunErasureDrillAsync(gdpr.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task RunErasureDrillAsync_MalformedSubject_ReturnsBadRequest()
    {
        // Arrange
        var gdpr = new Mock<IGdprService>();
        using var body = Body("""{"subjectRef":"not-a-guid"}""");

        // Act
        var result = await ComplianceEndpoints.RunErasureDrillAsync(gdpr.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        gdpr.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListErasureRecordsAsync_ReturnsOk()
    {
        // Arrange
        var gdpr = new Mock<IGdprService>();
        gdpr
            .Setup(service => service.ListErasureRecordsAsync(TenantA, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ErasureRecord>());

        // Act
        var result = await ComplianceEndpoints.ListErasureRecordsAsync(gdpr.Object, TenantA.ToString());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    // Data map and audit store.

    [Fact]
    public async Task GetDataMapAsync_ReturnsOk()
    {
        // Arrange
        var gdpr = new Mock<IGdprService>();
        gdpr
            .Setup(service => service.BuildDataMapAsync(TenantA, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ERP.Compliance.DataMapDocument(TenantA, DateTimeOffset.UtcNow, Array.Empty<ERP.Compliance.PersonalDataEntry>()));

        // Act
        var result = await ComplianceEndpoints.GetDataMapAsync(gdpr.Object, TenantA.ToString());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task AppendAuditEntryAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var audit = new Mock<IAuditStore>();
        audit
            .Setup(store => store.AppendAsync(
                TenantA, "registry-service", "schema-registered", "person", "1",
                It.IsAny<JsonObject?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                TenantId = TenantA,
                Actor = "registry-service",
                Action = "schema-registered",
                EntityType = "person",
                EntityId = "1",
            });
        using var body = Body(
            """{"tenantId":"11111111-1111-1111-1111-111111111111","actor":"registry-service","action":"schema-registered","entityType":"person","entityId":"1"}""");

        // Act
        var result = await ComplianceEndpoints.AppendAuditEntryAsync(audit.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task AppendAuditEntryAsync_MissingActor_ReturnsBadRequest()
    {
        // Arrange
        var audit = new Mock<IAuditStore>();
        using var body = Body("""{"action":"schema-registered","entityType":"person","entityId":"1"}""");

        // Act
        var result = await ComplianceEndpoints.AppendAuditEntryAsync(audit.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        audit.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task QueryAuditAsync_MalformedFromUtc_ReturnsBadRequest()
    {
        // Arrange
        var audit = new Mock<IAuditStore>();

        // Act
        var result = await ComplianceEndpoints.QueryAuditAsync(audit.Object, null, "yesterday", null, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        audit.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task QueryAuditAsync_ValidFilters_ReturnsOk()
    {
        // Arrange
        var audit = new Mock<IAuditStore>();
        audit
            .Setup(store => store.QueryAsync(TenantA, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), "person", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<AuditEntry>());

        // Act
        var result = await ComplianceEndpoints.QueryAuditAsync(audit.Object, TenantA.ToString(), null, null, "person");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }
}
