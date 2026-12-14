using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using ERP.Host.Services.Workflows;
using ERP.SharedKernel.Approvals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M17 part 4 tests (TDS v3.0 section 6.7): the approval flow on Elsa
/// 3.11 behind the SharedKernel IApprovalFlow seam. Each test builds a
/// non hosted Elsa service provider with in-memory persistence, imports
/// the approval workflow through the registries populator, and drives
/// the flow only through the seam: request creates the pending ticket
/// and the blocked run, decide updates the ticket and resumes the run,
/// and the evidence pack plus the execution journal carry the trace.
/// </summary>
public class ApprovalFlowTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private sealed class Harness
    {
        public WorkflowEvidenceCollector Collector { get; } = new();

        public ApprovalTicketStore Store { get; } = new();

        public IServiceProvider Services { get; }

        public Harness()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddElsa(elsa =>
            {
                elsa.UseWorkflowManagement();
                elsa.UseWorkflowRuntime();
                elsa.AddActivity<WaitApprovalDecisionActivity>();
            });
            services.AddWorkflowsProvider<ApprovalWorkflowProvider>();
            services.AddScoped<IWorkflowMaterializer, ApprovalWorkflowMaterializer>();
            services.AddSingleton(Collector);
            services.AddSingleton(Store);
            services.AddScoped<IApprovalFlow, ElsaApprovalFlow>();
            Services = services.BuildServiceProvider();

            // Import the approval workflow into the definition store;
            // hosted applications run this as an Elsa startup task.
            Services.GetRequiredService<IRegistriesPopulator>().PopulateAsync().GetAwaiter().GetResult();
        }

        public IApprovalFlow Flow => Services.GetRequiredService<IApprovalFlow>();

        public IWorkflowExecutionLogStore Journal =>
            Services.GetRequiredService<IWorkflowExecutionLogStore>();
    }

    private static ApprovalRequest Request(
        string subject = "publish discount table v3",
        Guid? tenantId = null,
        string requestedBy = "registry-service")
        => new(subject, tenantId, requestedBy, "please review");

    [Fact]
    public async Task Request_CreatesPendingTicketAndStartsTheRun()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var ticket = await harness.Flow.RequestAsync(Request(tenantId: TenantA));

        // Assert: the ticket is pending and tied to the run; the evidence
        // pack carries the request next to the ticket.
        Assert.Equal(ApprovalTicketStatus.Pending, ticket.Status);
        Assert.Equal("publish discount table v3", ticket.Subject);
        Assert.Equal(TenantA, ticket.TenantId);
        Assert.Equal("registry-service", ticket.RequestedBy);
        Assert.False(string.IsNullOrWhiteSpace(ticket.WorkflowInstanceId));

        var entry = Assert.Single(harness.Collector.Snapshot());
        Assert.Equal("approval-requested", entry.EventName);
        Assert.Equal(ticket.WorkflowInstanceId, entry.WorkflowInstanceId);
        Assert.Equal(TenantA.ToString(), entry.TenantId);
    }

    [Fact]
    public async Task DecideApproved_UpdatesTicketAndCompletesTheRun()
    {
        // Arrange
        var harness = new Harness();
        var ticket = await harness.Flow.RequestAsync(Request(tenantId: TenantA));

        // Act
        var decided = await harness.Flow.DecideAsync(ticket.TicketId, ApprovalDecision.Approved, "lars");

        // Assert: the ticket carries the decision, and the run that the
        // request started is the run the decision resumed.
        Assert.Equal(ApprovalTicketStatus.Approved, decided.Status);
        Assert.Equal("lars", decided.DecidedBy);
        Assert.NotNull(decided.DecidedAtUtc);

        var entries = harness.Collector.Snapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("approval-requested", entries[0].EventName);
        Assert.Equal("approval-decided", entries[1].EventName);
        Assert.Contains("approved by lars", entries[1].Message);
        Assert.Equal(entries[0].WorkflowInstanceId, entries[1].WorkflowInstanceId);

        var readBack = await harness.Flow.GetAsync(ticket.TicketId);
        Assert.Equal(ApprovalTicketStatus.Approved, readBack.Status);
    }

    [Fact]
    public async Task DecideRejected_RecordsTheRejection()
    {
        // Arrange
        var harness = new Harness();
        var ticket = await harness.Flow.RequestAsync(Request());

        // Act
        var decided = await harness.Flow.DecideAsync(ticket.TicketId, ApprovalDecision.Rejected, "lars");

        // Assert
        Assert.Equal(ApprovalTicketStatus.Rejected, decided.Status);
        var entry = Assert.Single(harness.Collector.Snapshot(), candidate =>
            candidate.EventName == "approval-decided");
        Assert.Contains("rejected by lars", entry.Message);
    }

    [Fact]
    public async Task Decide_UnknownTicket_Refused()
    {
        // Arrange
        var harness = new Harness();
        var unknown = Guid.NewGuid();

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Flow.DecideAsync(unknown, ApprovalDecision.Approved, "lars"));

        // Assert
        Assert.Contains(unknown.ToString(), exception.Message);
    }

    [Fact]
    public async Task Decide_Twice_RefusedAndFirstDecisionStands()
    {
        // Arrange
        var harness = new Harness();
        var ticket = await harness.Flow.RequestAsync(Request());
        await harness.Flow.DecideAsync(ticket.TicketId, ApprovalDecision.Approved, "lars");

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.DecideAsync(ticket.TicketId, ApprovalDecision.Rejected, "someone-else"));

        // Assert
        Assert.Contains("already decided", exception.Message);
        var readBack = await harness.Flow.GetAsync(ticket.TicketId);
        Assert.Equal(ApprovalTicketStatus.Approved, readBack.Status);
        Assert.Equal("lars", readBack.DecidedBy);
    }

    [Fact]
    public async Task Request_BlankSubject_Refused()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.RequestAsync(Request(subject: "  ")));

        // Assert
        Assert.Contains("subject", exception.Message);
        Assert.Empty(harness.Store.ListPending(null));
    }

    [Fact]
    public async Task ListPending_ScopesToTheTenant()
    {
        // Arrange
        var harness = new Harness();
        var tenantTicket = await harness.Flow.RequestAsync(Request(tenantId: TenantA));
        var sharedTicket = await harness.Flow.RequestAsync(Request(subject: "publish setup matrix v2"));

        // Act
        var tenantPending = await harness.Flow.ListPendingAsync(TenantA);
        var allPending = await harness.Flow.ListPendingAsync(null);

        // Assert
        Assert.Equal(tenantTicket.TicketId, Assert.Single(tenantPending).TicketId);
        Assert.Equal(2, allPending.Count);

        // Act: once decided, the ticket leaves the pending list.
        await harness.Flow.DecideAsync(tenantTicket.TicketId, ApprovalDecision.Approved, "lars");
        tenantPending = await harness.Flow.ListPendingAsync(TenantA);
        allPending = await harness.Flow.ListPendingAsync(null);

        // Assert
        Assert.Empty(tenantPending);
        Assert.Equal(sharedTicket.TicketId, Assert.Single(allPending).TicketId);
    }

    [Fact]
    public async Task Decide_WritesTheDecisionToTheExecutionJournal()
    {
        // Arrange
        var harness = new Harness();
        var ticket = await harness.Flow.RequestAsync(Request());

        // Act
        await harness.Flow.DecideAsync(ticket.TicketId, ApprovalDecision.Approved, "lars");

        // Assert: the journal for the run shows the human task blocking
        // and the decision resuming it, in strictly increasing sequence.
        var page = await harness.Journal.FindManyAsync(
            new WorkflowExecutionLogRecordFilter { WorkflowInstanceId = ticket.WorkflowInstanceId },
            new PageArgs());
        var records = page.Items.OrderBy(record => record.Sequence).ToList();

        Assert.NotEmpty(records);
        Assert.All(records, record => Assert.Equal(ticket.WorkflowInstanceId, record.WorkflowInstanceId));
        Assert.Contains(records, record => (record.Message ?? string.Empty).Contains("Waiting for the approval decision"));
        Assert.Contains(records, record =>
            (record.Message ?? string.Empty).Contains($"Approval decided: ticket {ticket.TicketId} Approved by lars"));
        for (var index = 1; index < records.Count; index++)
        {
            Assert.True(records[index].Sequence > records[index - 1].Sequence);
        }
    }

    [Fact]
    public async Task Get_UnknownTicket_Refused()
    {
        // Arrange
        var harness = new Harness();
        var unknown = Guid.NewGuid();

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Flow.GetAsync(unknown));

        // Assert
        Assert.Contains(unknown.ToString(), exception.Message);
    }

    [Fact]
    public async Task Materializer_RebuildsTheApprovalWorkflow()
    {
        // Arrange: the materializer rebuilds the approval workflow, which
        // is what a replica cold start or definition reload goes through.
        var harness = new Harness();
        var materializers = harness.Services.GetRequiredService<IEnumerable<IWorkflowMaterializer>>();
        var materializer = Assert.Single(materializers, candidate =>
            candidate.Name == ApprovalWorkflowMaterializer.MaterializerName);

        // Act
        var workflow = await materializer.MaterializeAsync(new WorkflowDefinition
        {
            DefinitionId = ApprovalFlowWorkflowBuilder.DefinitionId,
            Version = ApprovalFlowWorkflowBuilder.Version
        });

        // Assert: the rebuilt graph matches the approval flow.
        Assert.Equal(ApprovalFlowWorkflowBuilder.DefinitionId, workflow.Identity.DefinitionId);
        Assert.Equal(ApprovalFlowWorkflowBuilder.Version, workflow.Identity.Version);
        Assert.Equal("*", workflow.Identity.TenantId);
        Assert.NotNull(workflow.Root);

        // Act: another definition id is a hard failure, not a silent
        // default.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            materializer.MaterializeAsync(new WorkflowDefinition
            {
                DefinitionId = "something-else",
                Version = 1
            }).AsTask());
    }
}
