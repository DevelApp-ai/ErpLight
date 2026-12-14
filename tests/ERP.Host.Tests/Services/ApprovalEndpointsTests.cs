using System.Text;
using ERP.Host.Services.Workflows;
using ERP.SharedKernel.Approvals;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M17 part 4 endpoint tests (TDS v3.0 section 6.7): the approval human
/// task HTTP surface on the IApprovalFlow seam: the 200/422/404/400
/// mapping of request, read, pending list and decision.
/// </summary>
public class ApprovalEndpointsTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static ApprovalTicket Ticket(
        ApprovalTicketStatus status = ApprovalTicketStatus.Pending,
        Guid? tenantId = null)
        => new(
            Guid.NewGuid(),
            "publish discount table v3",
            tenantId,
            "registry-service",
            "please review",
            status,
            DecidedBy: status == ApprovalTicketStatus.Pending ? null : "lars",
            DecidedAtUtc: status == ApprovalTicketStatus.Pending ? null : DateTimeOffset.UtcNow,
            WorkflowInstanceId: "workflow-instance-1");

    // Requesting an approval.

    [Fact]
    public async Task RequestApprovalAsync_ValidBody_ReturnsOk()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        approvals
            .Setup(flow => flow.RequestAsync(It.IsAny<ApprovalRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ticket(tenantId: TenantA));
        using var body = Body(
            """{"subject":"publish discount table v3","tenantId":"11111111-1111-1111-1111-111111111111","requestedBy":"registry-service","summary":"please review"}""");

        // Act
        var result = await ApprovalEndpoints.RequestApprovalAsync(approvals.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        approvals.Verify(flow => flow.RequestAsync(
            It.Is<ApprovalRequest>(request =>
                request.Subject == "publish discount table v3"
                && request.TenantId == TenantA
                && request.RequestedBy == "registry-service"
                && request.Summary == "please review"),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RequestApprovalAsync_MissingSubject_ReturnsBadRequest()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        using var body = Body("""{"requestedBy":"registry-service"}""");

        // Act
        var result = await ApprovalEndpoints.RequestApprovalAsync(approvals.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        approvals.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RequestApprovalAsync_MalformedTenantId_ReturnsBadRequest()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        using var body = Body("""{"subject":"publish discount table v3","tenantId":"not-a-guid"}""");

        // Act
        var result = await ApprovalEndpoints.RequestApprovalAsync(approvals.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        approvals.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RequestApprovalAsync_InvalidJson_ReturnsBadRequest()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        using var body = Body("not json");

        // Act
        var result = await ApprovalEndpoints.RequestApprovalAsync(approvals.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        approvals.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RequestApprovalAsync_ServiceRefuses_ReturnsUnprocessable()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        approvals
            .Setup(flow => flow.RequestAsync(It.IsAny<ApprovalRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the approval subject must be non-empty"));
        using var body = Body("""{"subject":"publish discount table v3"}""");

        // Act
        var result = await ApprovalEndpoints.RequestApprovalAsync(approvals.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Reading tickets.

    [Fact]
    public async Task GetApprovalAsync_ExistingTicket_ReturnsOk()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        var ticket = Ticket();
        approvals
            .Setup(flow => flow.GetAsync(ticket.TicketId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);

        // Act
        var result = await ApprovalEndpoints.GetApprovalAsync(approvals.Object, ticket.TicketId);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetApprovalAsync_UnknownTicket_ReturnsNotFound()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        approvals
            .Setup(flow => flow.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("no approval ticket exists"));
        var unknown = Guid.NewGuid();

        // Act
        var result = await ApprovalEndpoints.GetApprovalAsync(approvals.Object, unknown);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    // Pending lists.

    [Fact]
    public async Task ListPendingApprovalsAsync_WithoutScope_ReturnsAllPending()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        approvals
            .Setup(flow => flow.ListPendingAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Ticket() });

        // Act
        var result = await ApprovalEndpoints.ListPendingApprovalsAsync(approvals.Object, null);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        approvals.Verify(flow => flow.ListPendingAsync(null, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task ListPendingApprovalsAsync_MalformedTenant_ReturnsBadRequest()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();

        // Act
        var result = await ApprovalEndpoints.ListPendingApprovalsAsync(approvals.Object, "not-a-guid");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        approvals.VerifyNoOtherCalls();
    }

    // Deciding tickets.

    [Fact]
    public async Task DecideApprovalAsync_ValidDecision_ReturnsOk()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        var ticketId = Guid.NewGuid();
        approvals
            .Setup(flow => flow.DecideAsync(ticketId, ApprovalDecision.Approved, "lars", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ticket(ApprovalTicketStatus.Approved));
        using var body = Body("""{"decision":"approved","decidedBy":"lars"}""");

        // Act
        var result = await ApprovalEndpoints.DecideApprovalAsync(approvals.Object, ticketId, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        approvals.Verify(flow => flow.DecideAsync(
            ticketId, ApprovalDecision.Approved, "lars", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DecideApprovalAsync_InvalidDecisionValue_ReturnsBadRequest()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        using var body = Body("""{"decision":"maybe","decidedBy":"lars"}""");

        // Act
        var result = await ApprovalEndpoints.DecideApprovalAsync(approvals.Object, Guid.NewGuid(), body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        approvals.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DecideApprovalAsync_MissingDecidedBy_ReturnsBadRequest()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        using var body = Body("""{"decision":"approved"}""");

        // Act
        var result = await ApprovalEndpoints.DecideApprovalAsync(approvals.Object, Guid.NewGuid(), body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        approvals.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DecideApprovalAsync_UnknownTicket_ReturnsNotFound()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        approvals
            .Setup(flow => flow.DecideAsync(It.IsAny<Guid>(), It.IsAny<ApprovalDecision>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("no approval ticket exists"));
        using var body = Body("""{"decision":"approved","decidedBy":"lars"}""");

        // Act
        var result = await ApprovalEndpoints.DecideApprovalAsync(approvals.Object, Guid.NewGuid(), body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task DecideApprovalAsync_AlreadyDecided_ReturnsUnprocessable()
    {
        // Arrange
        var approvals = new Mock<IApprovalFlow>();
        approvals
            .Setup(flow => flow.DecideAsync(It.IsAny<Guid>(), It.IsAny<ApprovalDecision>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("approval ticket is already decided"));
        using var body = Body("""{"decision":"rejected","decidedBy":"lars"}""");

        // Act
        var result = await ApprovalEndpoints.DecideApprovalAsync(approvals.Object, Guid.NewGuid(), body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }
}
