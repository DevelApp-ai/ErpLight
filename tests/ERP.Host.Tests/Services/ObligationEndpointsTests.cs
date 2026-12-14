using System.Text;
using ERP.Host.Services.Workflows;
using ERP.SharedKernel.Legal;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M17 part 5 endpoint tests (TDS v3.0 section 6.7): the obligation
/// monitoring human task HTTP surface on the IObligationFlow seam: the
/// 200/422/404/400 mapping of watch, read, watching list and
/// fulfillment confirmation.
/// </summary>
public class ObligationEndpointsTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private static readonly Guid ObligationA = new("22222222-2222-2222-2222-222222222222");

    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static ObligationWatch Watch(
        ObligationWatchStatus status = ObligationWatchStatus.Watching,
        Guid? tenantId = null)
        => new(
            ObligationA,
            Guid.NewGuid(),
            "delivery-confirmation",
            new DateOnly(2026, 12, 13),
            tenantId,
            "contracts-service",
            "confirm the delivery",
            status,
            FulfilledBy: status == ObligationWatchStatus.Watching ? null : "lars",
            FulfilledAtUtc: status == ObligationWatchStatus.Watching ? null : DateTimeOffset.UtcNow,
            WorkflowInstanceId: "workflow-instance-1");

    // Starting an obligation watch.

    [Fact]
    public async Task WatchObligationAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.StartWatchAsync(
                It.IsAny<ObligationWatchRequest>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Watch(tenantId: TenantA));
        using var body = Body(
            $$"""{"obligationId":"{{ObligationA}}","tenantId":"{{TenantA}}","requestedBy":"contracts-service","summary":"confirm the delivery"}""");

        // Act
        var result = await ObligationEndpoints.WatchObligationAsync(obligations.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        obligations.Verify(flow => flow.StartWatchAsync(
            It.Is<ObligationWatchRequest>(request =>
                request.ObligationId == ObligationA
                && request.TenantId == TenantA
                && request.RequestedBy == "contracts-service"
                && request.Summary == "confirm the delivery"),
            It.IsAny<DateOnly>(),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task WatchObligationAsync_MissingObligationId_ReturnsBadRequest()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        using var body = Body("""{"requestedBy":"contracts-service"}""");

        // Act
        var result = await ObligationEndpoints.WatchObligationAsync(obligations.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        obligations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WatchObligationAsync_MalformedObligationId_ReturnsBadRequest()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        using var body = Body("""{"obligationId":"not-a-guid"}""");

        // Act
        var result = await ObligationEndpoints.WatchObligationAsync(obligations.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        obligations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WatchObligationAsync_MalformedTenantId_ReturnsBadRequest()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        using var body = Body(
            $$"""{"obligationId":"{{ObligationA}}","tenantId":"not-a-guid"}""");

        // Act
        var result = await ObligationEndpoints.WatchObligationAsync(obligations.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        obligations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WatchObligationAsync_UnknownObligation_ReturnsNotFound()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.StartWatchAsync(
                It.IsAny<ObligationWatchRequest>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException($"obligation '{ObligationA}' does not exist"));
        using var body = Body($$"""{"obligationId":"{{ObligationA}}"}""");

        // Act
        var result = await ObligationEndpoints.WatchObligationAsync(obligations.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task WatchObligationAsync_RefusedObligation_ReturnsUnprocessable()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.StartWatchAsync(
                It.IsAny<ObligationWatchRequest>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("obligation is not open"));
        using var body = Body($$"""{"obligationId":"{{ObligationA}}"}""");

        // Act
        var result = await ObligationEndpoints.WatchObligationAsync(obligations.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Reading and listing watches.

    [Fact]
    public async Task GetWatchAsync_KnownObligation_ReturnsOk()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Watch());

        // Act
        var result = await ObligationEndpoints.GetWatchAsync(obligations.Object, ObligationA);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        obligations.Verify(flow => flow.GetAsync(ObligationA, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task GetWatchAsync_UnknownObligation_ReturnsNotFound()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException($"no obligation watch '{ObligationA}' exists"));

        // Act
        var result = await ObligationEndpoints.GetWatchAsync(obligations.Object, ObligationA);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListWatchingAsync_ValidTenant_ReturnsOk()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.ListWatchingAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Watch(tenantId: TenantA) });

        // Act
        var result = await ObligationEndpoints.ListWatchingAsync(
            obligations.Object, TenantA.ToString());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        obligations.Verify(flow => flow.ListWatchingAsync(TenantA, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task ListWatchingAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();

        // Act
        var result = await ObligationEndpoints.ListWatchingAsync(obligations.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        obligations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListWatchingAsync_NoTenant_ReturnsOk()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.ListWatchingAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Watch() });

        // Act
        var result = await ObligationEndpoints.ListWatchingAsync(obligations.Object, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        obligations.Verify(flow => flow.ListWatchingAsync(null, It.IsAny<CancellationToken>()));
    }

    // Recording the fulfillment confirmation.

    [Fact]
    public async Task FulfillObligationAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.FulfillAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Watch(ObligationWatchStatus.Fulfilled));
        using var body = Body("""{"fulfilledBy":"lars"}""");

        // Act
        var result = await ObligationEndpoints.FulfillObligationAsync(
            obligations.Object, ObligationA, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        obligations.Verify(flow => flow.FulfillAsync(
            ObligationA, "lars", It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task FulfillObligationAsync_MissingFulfilledBy_ReturnsBadRequest()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        using var body = Body("""{}""");

        // Act
        var result = await ObligationEndpoints.FulfillObligationAsync(
            obligations.Object, ObligationA, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        obligations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task FulfillObligationAsync_UnknownWatch_ReturnsNotFound()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.FulfillAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException($"no obligation watch '{ObligationA}' exists"));
        using var body = Body("""{"fulfilledBy":"lars"}""");

        // Act
        var result = await ObligationEndpoints.FulfillObligationAsync(
            obligations.Object, ObligationA, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task FulfillObligationAsync_AlreadyFulfilled_ReturnsUnprocessable()
    {
        // Arrange
        var obligations = new Mock<IObligationFlow>();
        obligations
            .Setup(flow => flow.FulfillAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("obligation is not open"));
        using var body = Body("""{"fulfilledBy":"lars"}""");

        // Act
        var result = await ObligationEndpoints.FulfillObligationAsync(
            obligations.Object, ObligationA, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }
}
