using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using ERP.Host.Data;
using ERP.Host.Services.Modeling;
using ERP.Host.Services.Workflows;
using ERP.ModelingPrimitives;
using ERP.SharedKernel.Legal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M17 part 5 tests (TDS v3.0 section 6.7): the obligation monitoring
/// flow on Elsa 3.11 over the M16 obligation register, behind the
/// SharedKernel IObligationFlow seam. Each test builds a non hosted
/// service provider with in-memory persistence and drives the flow
/// only through the seam and the M16 contract service: a due
/// obligation enters monitoring, the human confirmation closes the
/// register entry and resumes the run, and the evidence pack plus the
/// execution journal carry the trace end to end.
/// </summary>
public class ObligationFlowTests
{
    private static readonly DateOnly Today = new(2026, 12, 14);

    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private sealed class Harness
    {
        public WorkflowEvidenceCollector Collector { get; } = new();

        public ObligationWatchStore Store { get; } = new();

        public IServiceProvider Services { get; }

        public Harness()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<ModelingDbContext>(options =>
                options.UseInMemoryDatabase("obligations-" + Guid.NewGuid().ToString("N")));
            services.AddElsa(elsa =>
            {
                elsa.UseWorkflowManagement();
                elsa.UseWorkflowRuntime();
                elsa.AddActivity<WaitObligationFulfillmentActivity>();
            });
            services.AddWorkflowsProvider<ObligationWorkflowProvider>();
            services.AddScoped<IWorkflowMaterializer, ObligationWorkflowMaterializer>();
            services.AddSingleton(Collector);
            services.AddSingleton(Store);
            services.AddScoped<IContractService, ContractService>();
            services.AddScoped<IObligationFlow, ElsaObligationFlow>();
            Services = services.BuildServiceProvider();

            // Import the obligation monitoring workflow into the
            // definition store; hosted applications run this as an
            // Elsa startup task.
            Services.GetRequiredService<IRegistriesPopulator>().PopulateAsync().GetAwaiter().GetResult();
        }

        public IObligationFlow Flow => Services.GetRequiredService<IObligationFlow>();

        public IContractService Contracts => Services.GetRequiredService<IContractService>();

        public IWorkflowExecutionLogStore Journal =>
            Services.GetRequiredService<IWorkflowExecutionLogStore>();
    }

    private static async Task<LegalObligation> DueObligationAsync(
        IContractService contracts,
        string obligationType = "delivery-confirmation",
        DateOnly? dueOn = null)
    {
        var contract = await contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(30)));
        return await contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, obligationType, DueOn: dueOn ?? Today.AddDays(-1)));
    }

    [Fact]
    public async Task Watch_DueObligation_StartsBlockedRunAndRecordsEvidence()
    {
        // Arrange
        var harness = new Harness();
        var obligation = await DueObligationAsync(harness.Contracts);

        // Act
        var watch = await harness.Flow.StartWatchAsync(
            new ObligationWatchRequest(obligation.Id, TenantA, "contracts-service", "confirm the delivery"),
            Today);

        // Assert: the watch is watching and tied to the run; the
        // evidence pack carries the start next to the watch.
        Assert.Equal(ObligationWatchStatus.Watching, watch.Status);
        Assert.Equal(obligation.ContractRef, watch.ContractRef);
        Assert.Equal("delivery-confirmation", watch.ObligationType);
        Assert.Equal(TenantA, watch.TenantId);
        Assert.False(string.IsNullOrWhiteSpace(watch.WorkflowInstanceId));

        var entry = Assert.Single(harness.Collector.Snapshot());
        Assert.Equal("obligation-watch-started", entry.EventName);
        Assert.Equal(watch.WorkflowInstanceId, entry.WorkflowInstanceId);
        Assert.Equal(TenantA.ToString(), entry.TenantId);

        var readBack = await harness.Flow.GetAsync(obligation.Id);
        Assert.Equal(watch.WorkflowInstanceId, readBack.WorkflowInstanceId);
    }

    [Fact]
    public async Task Fulfillment_EndToEnd_ClosesRegisterCompletesRunAndRecordsEvidencePack()
    {
        // Arrange: a contract with one due obligation enters monitoring.
        var harness = new Harness();
        var obligation = await DueObligationAsync(harness.Contracts);
        var watch = await harness.Flow.StartWatchAsync(
            new ObligationWatchRequest(obligation.Id, null, "contracts-service", "confirm the delivery"),
            Today);

        // Act: the human confirms the fulfillment through the seam.
        var fulfilled = await harness.Flow.FulfillAsync(obligation.Id, "lars");

        // Assert: the watch carries the confirmation on the run the
        // start began, and the register entry closed, so the M16
        // due-obligation query and the watch surface agree.
        Assert.Equal(ObligationWatchStatus.Fulfilled, fulfilled.Status);
        Assert.Equal("lars", fulfilled.FulfilledBy);
        Assert.NotNull(fulfilled.FulfilledAtUtc);
        Assert.Equal(watch.WorkflowInstanceId, fulfilled.WorkflowInstanceId);

        var closed = await harness.Contracts.GetObligationAsync(obligation.Id);
        Assert.Equal("fulfilled", closed.Status);
        Assert.Empty(await harness.Contracts.FindDueObligationsAsync(Today));
        Assert.Empty(await harness.Flow.ListWatchingAsync(null));

        // Assert: the evidence pack shows the start and the fulfillment
        // on one run id, in order.
        var entries = harness.Collector.Snapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("obligation-watch-started", entries[0].EventName);
        Assert.Equal("obligation-fulfilled", entries[1].EventName);
        Assert.Contains($"delivery-confirmation obligation {obligation.Id}", entries[0].Message);
        Assert.Contains($"obligation {obligation.Id} Fulfilled by lars", entries[1].Message);
        Assert.Equal(entries[0].WorkflowInstanceId, entries[1].WorkflowInstanceId);

        // Assert: the execution journal carries the blocking and the
        // fulfillment resume for the same run, in sequence.
        var page = await harness.Journal.FindManyAsync(
            new WorkflowExecutionLogRecordFilter { WorkflowInstanceId = watch.WorkflowInstanceId },
            new PageArgs());
        var records = page.Items.OrderBy(record => record.Sequence).ToList();
        Assert.Contains(records, record =>
            (record.Message ?? string.Empty).Contains($"Waiting for the fulfillment of obligation {obligation.Id}"));
        Assert.Contains(records, record =>
            (record.Message ?? string.Empty).Contains($"Obligation fulfilled: {obligation.Id} Fulfilled by lars"));
        for (var index = 1; index < records.Count; index++)
        {
            Assert.True(records[index].Sequence > records[index - 1].Sequence);
        }
    }

    [Fact]
    public async Task Watch_NotYetDueObligation_Refused()
    {
        // Arrange
        var harness = new Harness();
        var obligation = await DueObligationAsync(
            harness.Contracts, "annual-review", Today.AddDays(5));

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today));

        // Assert
        Assert.Contains("is not due until", exception.Message);
        Assert.Empty(harness.Store.ListWatching(null));
    }

    [Fact]
    public async Task Watch_ObligationWithoutDueDate_Refused()
    {
        // Arrange: the named rule has not computed the due day yet.
        var harness = new Harness();
        var contract = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-30), Today.AddDays(335)));
        var obligation = await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "invoicing", DueRule: "net-30"));

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today));

        // Assert
        Assert.Contains("has no due date yet", exception.Message);
    }

    [Fact]
    public async Task Watch_NotOpenObligation_Refused()
    {
        // Arrange
        var harness = new Harness();
        var contract = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(30)));
        var obligation = await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "settled-item", DueOn: Today.AddDays(-1), Status: "settled"));

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today));

        // Assert
        Assert.Contains("is not open", exception.Message);
    }

    [Fact]
    public async Task Watch_UnknownObligation_Refused()
    {
        // Arrange
        var harness = new Harness();
        var unknown = Guid.NewGuid();

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Flow.StartWatchAsync(new ObligationWatchRequest(unknown), Today));

        // Assert
        Assert.Contains(unknown.ToString(), exception.Message);
    }

    [Fact]
    public async Task Watch_Twice_Refused()
    {
        // Arrange
        var harness = new Harness();
        var obligation = await DueObligationAsync(harness.Contracts);
        await harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today));

        // Assert
        Assert.Contains("already being watched", exception.Message);
        Assert.Single(harness.Store.ListWatching(null));
    }

    [Fact]
    public async Task Fulfill_UnknownWatch_Refused()
    {
        // Arrange
        var harness = new Harness();
        var unknown = Guid.NewGuid();

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Flow.FulfillAsync(unknown, "lars"));

        // Assert
        Assert.Contains(unknown.ToString(), exception.Message);
    }

    [Fact]
    public async Task Fulfill_Twice_RefusedAndFirstStands()
    {
        // Arrange
        var harness = new Harness();
        var obligation = await DueObligationAsync(harness.Contracts);
        await harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today);
        await harness.Flow.FulfillAsync(obligation.Id, "lars");

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.FulfillAsync(obligation.Id, "someone-else"));

        // Assert: the register entry already closed, so the second
        // confirmation is refused; the first stands everywhere.
        Assert.Contains("is not open", exception.Message);
        var watch = await harness.Flow.GetAsync(obligation.Id);
        Assert.Equal(ObligationWatchStatus.Fulfilled, watch.Status);
        Assert.Equal("lars", watch.FulfilledBy);
    }

    [Fact]
    public async Task Fulfill_BlankConfirmer_RefusedWithoutMutation()
    {
        // Arrange
        var harness = new Harness();
        var obligation = await DueObligationAsync(harness.Contracts);
        await harness.Flow.StartWatchAsync(new ObligationWatchRequest(obligation.Id), Today);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Flow.FulfillAsync(obligation.Id, "  "));

        // Assert: neither the register nor the watch mutated.
        Assert.Contains("confirmer must be non-empty", exception.Message);
        Assert.Equal("open", (await harness.Contracts.GetObligationAsync(obligation.Id)).Status);
        var watch = await harness.Flow.GetAsync(obligation.Id);
        Assert.Equal(ObligationWatchStatus.Watching, watch.Status);
    }

    [Fact]
    public async Task ListWatching_ScopesToTheTenant()
    {
        // Arrange
        var harness = new Harness();
        var tenantObligation = await DueObligationAsync(harness.Contracts, "delivery-confirmation");
        var sharedObligation = await DueObligationAsync(harness.Contracts, "annual-review");
        await harness.Flow.StartWatchAsync(new ObligationWatchRequest(tenantObligation.Id, TenantA), Today);
        await harness.Flow.StartWatchAsync(new ObligationWatchRequest(sharedObligation.Id), Today);

        // Act
        var tenantWatching = await harness.Flow.ListWatchingAsync(TenantA);
        var allWatching = await harness.Flow.ListWatchingAsync(null);

        // Assert
        Assert.Equal(tenantObligation.Id, Assert.Single(tenantWatching).ObligationId);
        Assert.Equal(2, allWatching.Count);

        // Act: once fulfilled, the watch leaves the watching list.
        await harness.Flow.FulfillAsync(tenantObligation.Id, "lars");
        tenantWatching = await harness.Flow.ListWatchingAsync(TenantA);
        allWatching = await harness.Flow.ListWatchingAsync(null);

        // Assert
        Assert.Empty(tenantWatching);
        Assert.Equal(sharedObligation.Id, Assert.Single(allWatching).ObligationId);
    }

    [Fact]
    public async Task Get_UnknownWatch_Refused()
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
    public async Task Materializer_RebuildsTheObligationWorkflow()
    {
        // Arrange: the materializer rebuilds the obligation monitoring
        // workflow, which is what a replica cold start or definition
        // reload goes through.
        var harness = new Harness();
        var materializers = harness.Services.GetRequiredService<IEnumerable<IWorkflowMaterializer>>();
        var materializer = Assert.Single(materializers, candidate =>
            candidate.Name == ObligationWorkflowMaterializer.MaterializerName);

        // Act
        var workflow = await materializer.MaterializeAsync(new WorkflowDefinition
        {
            DefinitionId = ObligationWorkflowBuilder.DefinitionId,
            Version = ObligationWorkflowBuilder.Version
        });

        // Assert: the rebuilt graph matches the monitoring flow.
        Assert.Equal(ObligationWorkflowBuilder.DefinitionId, workflow.Identity.DefinitionId);
        Assert.Equal(ObligationWorkflowBuilder.Version, workflow.Identity.Version);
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
