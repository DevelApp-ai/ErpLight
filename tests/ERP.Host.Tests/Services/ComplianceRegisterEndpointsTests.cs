using System.Text;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the compliance register HTTP surface (TDS v3.0
/// sections 10.2 to 10.4, milestone M18 part 3): the incident, risk,
/// ICT services and AI register endpoints; the 200/422/404/400 mapping
/// with the refusal reasons.
/// </summary>
public class ComplianceRegisterEndpointsTests
{
    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static IncidentRow Incident()
        => new()
        {
            Id = Guid.NewGuid(),
            Module = "manufacturing",
            Title = "Order API outage",
            Severity = "major",
            DetectedOn = new DateOnly(2026, 12, 15),
            EarlyWarningDueOn = new DateOnly(2026, 12, 16),
            NotificationDueOn = new DateOnly(2026, 12, 18),
            FinalReportDueOn = new DateOnly(2027, 1, 15),
            Nis2Status = "detected",
            RegisteredBy = "lars",
        };

    // Incident register.

    [Fact]
    public async Task RegisterIncidentAsync_ValidBody_ReturnsTheIncident()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        incidents
            .Setup(service => service.RegisterIncidentAsync(
                "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15),
                "users affected", null, null, "lars", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Incident());
        using var body = Body(
            """
            {"module":"manufacturing","title":"Order API outage","severity":"major","detectedOn":"2026-12-15","description":"users affected","registeredBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.RegisterIncidentAsync(incidents.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task RegisterIncidentAsync_MissingTitle_ReturnsBadRequest()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        using var body = Body(
            """
            {"module":"manufacturing","severity":"major","detectedOn":"2026-12-15","registeredBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.RegisterIncidentAsync(incidents.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        incidents.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RegisterIncidentAsync_MalformedDetectedOn_ReturnsBadRequest()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        using var body = Body(
            """
            {"module":"manufacturing","title":"Order API outage","severity":"major","detectedOn":"15/12/2026","registeredBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.RegisterIncidentAsync(incidents.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        incidents.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListIncidentsAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();

        // Act
        var result = await ComplianceEndpoints.ListIncidentsAsync(incidents.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        incidents.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListOverdueAsync_ReturnsTheOverdueSteps()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        var on = new DateOnly(2026, 12, 17);
        var tenantId = Guid.NewGuid();
        var incident = Incident();
        incidents
            .Setup(service => service.ListOverdueAsync(on, tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new IncidentOverdue(incident, "early-warning", new DateOnly(2026, 12, 16)),
                new IncidentOverdue(incident, "dora-initial-notification", new DateOnly(2026, 12, 16)),
            });

        // Act
        var result = await ComplianceEndpoints.ListOverdueAsync(
            incidents.Object, "2026-12-17", tenantId.ToString());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListOverdueAsync_MalformedOn_ReturnsBadRequest()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();

        // Act
        var result = await ComplianceEndpoints.ListOverdueAsync(incidents.Object, "17/12/2026", null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        incidents.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MarkNis2ReportedAsync_OutOfOrderStep_ReturnsUnprocessableEntity()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        var incidentId = Guid.NewGuid();
        incidents
            .Setup(service => service.MarkNis2ReportedAsync(incidentId, "notification", "lars", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "The NIS2 reporting step 'notification' cannot follow status 'detected'."));
        using var body = Body("""{"step":"notification","by":"lars"}""");

        // Act
        var result = await ComplianceEndpoints.MarkNis2ReportedAsync(incidents.Object, incidentId, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task MarkNis2ReportedAsync_MissingStep_ReturnsBadRequest()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        using var body = Body("""{"by":"lars"}""");

        // Act
        var result = await ComplianceEndpoints.MarkNis2ReportedAsync(incidents.Object, Guid.NewGuid(), body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        incidents.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MarkNis2ReportedAsync_UnknownIncident_ReturnsNotFound()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        var incidentId = Guid.NewGuid();
        incidents
            .Setup(service => service.MarkNis2ReportedAsync(incidentId, "early-warning", "lars", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("The incident '" + incidentId + "' is unknown."));
        using var body = Body("""{"step":"early-warning","by":"lars"}""");

        // Act
        var result = await ComplianceEndpoints.MarkNis2ReportedAsync(incidents.Object, incidentId, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task MarkDoraReportedAsync_UnclassifiedIncident_ReturnsUnprocessableEntity()
    {
        // Arrange
        var incidents = new Mock<IIncidentService>();
        var incidentId = Guid.NewGuid();
        incidents
            .Setup(service => service.MarkDoraReportedAsync(incidentId, "lars", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "The incident '" + incidentId + "' is not classified as a DORA incident."));
        using var body = Body("""{"by":"lars"}""");

        // Act
        var result = await ComplianceEndpoints.MarkDoraReportedAsync(incidents.Object, incidentId, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Risk register.

    [Fact]
    public async Task AddRiskEntryAsync_MissingModule_ReturnsBadRequest()
    {
        // Arrange
        var risks = new Mock<IRiskRegisterService>();
        using var body = Body("""{"riskCode":"R1","description":"unvalidated machine input"}""");

        // Act
        var result = await ComplianceEndpoints.AddRiskEntryAsync(risks.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        risks.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddRiskEntryAsync_DuplicateRisk_ReturnsUnprocessableEntity()
    {
        // Arrange
        var risks = new Mock<IRiskRegisterService>();
        risks
            .Setup(service => service.AddRiskEntryAsync(
                "manufacturing", "R1", "unvalidated machine input", "planned", null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "The risk 'R1' is already registered for module 'manufacturing'."));
        using var body = Body(
            """
            {"module":"manufacturing","riskCode":"R1","description":"unvalidated machine input"}
            """);

        // Act
        var result = await ComplianceEndpoints.AddRiskEntryAsync(risks.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task AddControlAssessmentAsync_MissingAssessedBy_ReturnsBadRequest()
    {
        // Arrange
        var risks = new Mock<IRiskRegisterService>();
        using var body = Body(
            """
            {"module":"manufacturing","controlName":"mfa-enforced","status":"effective","assessedOn":"2026-12-15"}
            """);

        // Act
        var result = await ComplianceEndpoints.AddControlAssessmentAsync(risks.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        risks.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddControlAssessmentAsync_InvalidStatus_ReturnsUnprocessableEntity()
    {
        // Arrange
        var risks = new Mock<IRiskRegisterService>();
        risks
            .Setup(service => service.AssessControlAsync(
                "manufacturing", "mfa-enforced", "excellent", new DateOnly(2026, 12, 15), "lars",
                null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArgumentException("The assessment status must be one of: effective, partial, missing."));
        using var body = Body(
            """
            {"module":"manufacturing","controlName":"mfa-enforced","status":"excellent","assessedOn":"2026-12-15","assessedBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.AddControlAssessmentAsync(risks.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // ICT services register.

    [Fact]
    public async Task AddIctServiceAsync_UnknownContract_ReturnsNotFound()
    {
        // Arrange
        var ict = new Mock<IIctRegisterService>();
        var contractRef = Guid.NewGuid();
        ict
            .Setup(service => service.AddServiceAsync(
                "Nordic Hosting A/S", "primary hosting", "critical", contractRef, null, null,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("The contract '" + contractRef + "' is unknown."));
        using var body = Body(
            """
            {"provider":"Nordic Hosting A/S","serviceDescription":"primary hosting","criticality":"critical","contractRef":"REPLACED"}
            """.Replace("REPLACED", contractRef.ToString()));

        // Act
        var result = await ComplianceEndpoints.AddIctServiceAsync(ict.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    // AI register.

    [Fact]
    public async Task RegisterAiCapabilityAsync_ProhibitedTier_ReturnsUnprocessableEntity()
    {
        // Arrange
        var ai = new Mock<IAiRegisterService>();
        ai
            .Setup(service => service.RegisterCapabilityAsync(
                "social-scoring", "prohibited", null, null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "A prohibited AI capability cannot be registered: the system must not run."));
        using var body = Body("""{"capability":"social-scoring","tier":"prohibited"}""");

        // Act
        var result = await ComplianceEndpoints.RegisterAiCapabilityAsync(ai.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task RegisterAiCapabilityAsync_MissingCapability_ReturnsBadRequest()
    {
        // Arrange
        var ai = new Mock<IAiRegisterService>();
        using var body = Body("""{"tier":"transparency"}""");

        // Act
        var result = await ComplianceEndpoints.RegisterAiCapabilityAsync(ai.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        ai.VerifyNoOtherCalls();
    }
}
