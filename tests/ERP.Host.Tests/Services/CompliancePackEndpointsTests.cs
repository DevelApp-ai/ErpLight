using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the compliance pack HTTP surface (TDS v3.0 section
/// 10.5, milestone M18 part 4): the export download with its tenant
/// scoping and the 400 mapping.
/// </summary>
public class CompliancePackEndpointsTests
{
    private static CompliancePack Pack()
    {
        var dataMap = new DataMapDocument(null, DateTimeOffset.UtcNow, Array.Empty<PersonalDataEntry>());
        return new CompliancePack(
            null,
            DateTimeOffset.UtcNow,
            DateOnly.FromDateTime(DateTime.UtcNow),
            dataMap,
            Array.Empty<RetentionPolicyRow>(),
            Array.Empty<LegalHoldRow>(),
            Array.Empty<ErasureRequestRow>(),
            Array.Empty<IncidentRow>(),
            Array.Empty<IncidentOverdue>(),
            Array.Empty<RiskEntryRow>(),
            Array.Empty<ControlAssessmentRow>(),
            Array.Empty<IctServiceRow>(),
            Array.Empty<AiRegisterRow>(),
            new CompliancePackAuditSummary(
                0,
                Array.Empty<CompliancePackActionCount>(),
                Array.Empty<AuditEntryRow>()));
    }

    [Fact]
    public async Task ExportPackAsync_ReturnsTheFileDownload()
    {
        // Arrange
        var packs = new Mock<ICompliancePackService>();
        packs
            .Setup(service => service.GenerateAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pack());

        // Act
        var result = await ComplianceEndpoints.ExportPackAsync(packs.Object, null);

        // Assert
        var file = Assert.IsAssignableFrom<IFileHttpResult>(result);
        Assert.Equal("erplight-compliance-pack.json", file.FileDownloadName);
        Assert.Equal("application/json", file.ContentType);
    }

    [Fact]
    public async Task ExportPackAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var packs = new Mock<ICompliancePackService>();

        // Act
        var result = await ComplianceEndpoints.ExportPackAsync(packs.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        packs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportPackAsync_ValidTenant_PassesTheScope()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var packs = new Mock<ICompliancePackService>();
        packs
            .Setup(service => service.GenerateAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pack());

        // Act
        var result = await ComplianceEndpoints.ExportPackAsync(packs.Object, tenantId.ToString());

        // Assert
        var file = Assert.IsAssignableFrom<IFileHttpResult>(result);
        Assert.Equal("erplight-compliance-pack.json", file.FileDownloadName);
        packs.Verify(service => service.GenerateAsync(tenantId, It.IsAny<CancellationToken>()));
    }
}
