using System.Text;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the DORA deep pack HTTP surface (TDS v3.0 section
/// 10.3, milestone M20 part 3): the resilience-testing records and
/// the DORA register export download; the 200/422/400 mapping with
/// the refusal reasons.
/// </summary>
public class ComplianceDoraEndpointsTests
{
    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static ResilienceTestRow Test()
        => new()
        {
            Id = Guid.NewGuid(),
            Module = "financialservices",
            ScenarioName = "backup-restore",
            Outcome = "passed",
            TestedOn = new DateOnly(2026, 12, 10),
            TestedBy = "lars",
        };

    private static DoraRegister Register()
        => new(
            null,
            DateTimeOffset.UtcNow,
            DateOnly.FromDateTime(DateTime.UtcNow),
            Array.Empty<RiskEntryRow>(),
            Array.Empty<IctServiceRow>(),
            Array.Empty<IncidentRow>(),
            Array.Empty<IncidentOverdue>(),
            Array.Empty<ResilienceTestRow>());

    [Fact]
    public async Task RecordResilienceTestAsync_ValidBody_ReturnsTheTest()
    {
        // Arrange
        var tests = new Mock<IResilienceTestService>();
        tests
            .Setup(service => service.RecordTestAsync(
                "financialservices", "backup-restore", "passed", new DateOnly(2026, 12, 10),
                "lars", "{\"gaps\":[]}", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Test());
        using var body = Body(
            """
            {"module":"financialservices","scenarioName":"backup-restore","outcome":"passed","testedOn":"2026-12-10","testedBy":"lars","findings":"{\"gaps\":[]}"}
            """);

        // Act
        var result = await ComplianceEndpoints.RecordResilienceTestAsync(tests.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task RecordResilienceTestAsync_MissingScenario_ReturnsBadRequest()
    {
        // Arrange
        var tests = new Mock<IResilienceTestService>();
        using var body = Body(
            """
            {"module":"financialservices","outcome":"passed","testedOn":"2026-12-10","testedBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.RecordResilienceTestAsync(tests.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        tests.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RecordResilienceTestAsync_MalformedTestedOn_ReturnsBadRequest()
    {
        // Arrange
        var tests = new Mock<IResilienceTestService>();
        using var body = Body(
            """
            {"module":"financialservices","scenarioName":"backup-restore","outcome":"passed","testedOn":"10/12/2026","testedBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.RecordResilienceTestAsync(tests.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        tests.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RecordResilienceTestAsync_InvalidOutcome_MapsToUnprocessable()
    {
        // Arrange
        var tests = new Mock<IResilienceTestService>();
        tests
            .Setup(service => service.RecordTestAsync(
                "financialservices", "backup-restore", "crashed", new DateOnly(2026, 12, 10),
                "lars", null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArgumentException("The outcome must be one of: passed, partial, failed."));
        using var body = Body(
            """
            {"module":"financialservices","scenarioName":"backup-restore","outcome":"crashed","testedOn":"2026-12-10","testedBy":"lars"}
            """);

        // Act
        var result = await ComplianceEndpoints.RecordResilienceTestAsync(tests.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListResilienceTestsAsync_ReturnsTheTests()
    {
        // Arrange
        var tests = new Mock<IResilienceTestService>();
        tests
            .Setup(service => service.ListTestsAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Test() });

        // Act
        var result = await ComplianceEndpoints.ListResilienceTestsAsync(tests.Object, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListResilienceTestsAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var tests = new Mock<IResilienceTestService>();

        // Act
        var result = await ComplianceEndpoints.ListResilienceTestsAsync(tests.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        tests.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportDoraRegisterAsync_ReturnsTheFileDownload()
    {
        // Arrange
        var dora = new Mock<IDoraRegisterService>();
        dora
            .Setup(service => service.GenerateAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Register());

        // Act
        var result = await ComplianceEndpoints.ExportDoraRegisterAsync(dora.Object, null);

        // Assert
        var file = Assert.IsAssignableFrom<IFileHttpResult>(result);
        Assert.Equal("erplight-dora-register.json", file.FileDownloadName);
        Assert.Equal("application/json", file.ContentType);
    }

    [Fact]
    public async Task ExportDoraRegisterAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var dora = new Mock<IDoraRegisterService>();

        // Act
        var result = await ComplianceEndpoints.ExportDoraRegisterAsync(dora.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        dora.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportDoraRegisterAsync_ValidTenant_PassesTheScope()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var dora = new Mock<IDoraRegisterService>();
        dora
            .Setup(service => service.GenerateAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Register());

        // Act
        var result = await ComplianceEndpoints.ExportDoraRegisterAsync(dora.Object, tenantId.ToString());

        // Assert
        var file = Assert.IsAssignableFrom<IFileHttpResult>(result);
        Assert.Equal("erplight-dora-register.json", file.FileDownloadName);
        dora.Verify(service => service.GenerateAsync(tenantId, It.IsAny<CancellationToken>()));
    }
}
