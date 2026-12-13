using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Helpers;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using ERP.Host.Services.Modeling;
using ERP.Host.Services.Workflows;
using ERP.SharedKernel.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M17 part 3 spike tests (TDS v3.0 section 6.7): the decision table
/// review workflow on Elsa 3.11, driven through the real
/// DecisionTableUpdatedEvent outbox handler. Each test builds a non hosted
/// Elsa service provider with in-memory persistence, seeds the tenant
/// workflow catalog, imports it into the definition store through the
/// registries populator, and asserts on the evidence pack plus the Elsa
/// execution journal.
/// </summary>
public class WorkflowSpikeTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private sealed class Harness
    {
        public WorkflowEvidenceCollector Collector { get; } = new();
        public InMemoryWorkflowCatalog Catalog { get; } = new();
        public IServiceProvider Services { get; }

        public Harness(Action<InMemoryWorkflowCatalog>? seed = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddElsa(elsa =>
            {
                elsa.UseWorkflowManagement();
                elsa.UseWorkflowRuntime();
                elsa.AddActivity<RecordEvidenceActivity>();
                elsa.AddActivity<WaitOutboxEventActivity>();
            });
            services.AddWorkflowsProvider<TenantWorkflowProvider>();
            services.AddScoped<IWorkflowMaterializer, CatalogWorkflowMaterializer>();
            services.AddSingleton(Collector);
            services.AddSingleton<ITenantWorkflowCatalog>(Catalog);
            services.AddScoped<IIntegrationEventHandler<DecisionTableUpdatedEvent>, DecisionTableWorkflowTriggerHandler>();

            // Seed before population: the populator imports whatever the
            // catalog holds when it runs, so rows added after population
            // would never reach the definition store.
            seed?.Invoke(Catalog);

            Services = services.BuildServiceProvider();

            // Import the catalog backed provider into the definition store;
            // hosted applications run this as an Elsa startup task.
            Services.GetRequiredService<IRegistriesPopulator>().PopulateAsync().GetAwaiter().GetResult();
        }

        public DecisionTableWorkflowTriggerHandler Handler =>
            (DecisionTableWorkflowTriggerHandler)Services.GetRequiredService<IIntegrationEventHandler<DecisionTableUpdatedEvent>>();

        public IWorkflowExecutionLogStore Journal =>
            Services.GetRequiredService<IWorkflowExecutionLogStore>();

        /// <summary>Delivers one decision table updated event through the handler.</summary>
        public async Task FireAsync(Guid? tenantId, string code = "scrap-allowance", int version = 1)
        {
            await Handler.HandleAsync(new DecisionTableUpdatedEvent
            {
                Code = code,
                Version = version,
                TenantId = tenantId,
                IsPublished = true
            });
        }

        /// <summary>Seeds the shared base review workflow with two versions.</summary>
        public static void SeedBaseCatalog(InMemoryWorkflowCatalog catalog)
        {
            ArgumentNullException.ThrowIfNull(catalog);

            catalog.Add(new CatalogWorkflow(
                "decision-table-review",
                "dtr-v1",
                1,
                "Decision table review",
                null,
                "base review v1"));
            catalog.Add(new CatalogWorkflow(
                "decision-table-review",
                "dtr-v2",
                2,
                "Decision table review",
                null,
                "base review v2"));
        }

        /// <summary>Seeds a tenant A specific review workflow definition.</summary>
        public static void SeedTenantCatalog(InMemoryWorkflowCatalog catalog)
        {
            ArgumentNullException.ThrowIfNull(catalog);

            catalog.Add(new CatalogWorkflow(
                "decision-table-review-tenant-a",
                "dtr-a-v1",
                1,
                "Decision table review (tenant A)",
                TenantA,
                "tenant-A review v1"));
        }
    }

    [Fact]
    public async Task RegistryImport_StoresCatalogRowsWithLatestFlags()
    {
        // Arrange: base rows plus a tenant A row, seeded before population.
        var harness = new Harness(catalog =>
        {
            Harness.SeedBaseCatalog(catalog);
            Harness.SeedTenantCatalog(catalog);
        });

        // Act: read the definition store the populator filled from the
        // catalog backed provider.
        var store = harness.Services.GetRequiredService<IWorkflowDefinitionStore>();
        var definitions = (await store.FindManyAsync(new WorkflowDefinitionFilter
        {
            VersionOptions = VersionOptions.All
        })).ToList();

        // Assert: every catalog row became a stored definition version, and
        // the highest base row carries the latest flag the handler resolves.
        Assert.NotEmpty(definitions);
        Assert.Contains(definitions, definition =>
            definition.DefinitionId == "decision-table-review" && definition.Version == 1);
        Assert.Contains(definitions, definition =>
            definition.DefinitionId == "decision-table-review" && definition.Version == 2 && definition.IsLatest);
        Assert.Contains(definitions, definition =>
            definition.DefinitionId == "decision-table-review-tenant-a" && definition.Version == 1);
    }

    [Fact]
    public async Task Event_StartsReviewWorkflowAndRecordsEvidence()
    {
        // Arrange
        var harness = new Harness(Harness.SeedBaseCatalog);

        // Act
        await harness.FireAsync(null, code: "setup-matrix", version: 2);

        // Assert: one started entry from the base flow, and the latest
        // catalog version produced it.
        var entries = harness.Collector.Snapshot();
        var entry = Assert.Single(entries);
        Assert.Equal("table-review-started", entry.EventName);
        Assert.Equal("base review v2 started", entry.Message);
        Assert.Equal(string.Empty, entry.TenantId);
        Assert.False(string.IsNullOrWhiteSpace(entry.WorkflowInstanceId));
    }

    [Fact]
    public async Task Event_TenantEventUsesTenantCatalogRow()
    {
        // Arrange: a tenant A specific catalog row next to the shared base.
        var harness = new Harness(catalog =>
        {
            Harness.SeedBaseCatalog(catalog);
            Harness.SeedTenantCatalog(catalog);
        });

        // Act
        await harness.FireAsync(TenantA, code: "setup-matrix");

        // Assert: the tenant's own row ran, not the shared base flow, so
        // adjusting a tenant's workflow is a catalog change, not a deploy.
        var entries = harness.Collector.Snapshot();
        var entry = Assert.Single(entries);
        Assert.Equal("tenant-A review v1 started", entry.Message);
        Assert.Equal(TenantA.ToString(), entry.TenantId);
    }

    [Fact]
    public async Task SecondEvent_ResumesInFlightReviewSameInstance()
    {
        // Arrange
        var harness = new Harness(Harness.SeedBaseCatalog);
        await harness.FireAsync(null, code: "setup-matrix");

        // Act: a second registration while the first review is blocked.
        await harness.FireAsync(null, code: "scrap-allowance");

        // Assert: the same instance resumed; one review in flight per
        // tenant instead of one instance per event.
        var entries = harness.Collector.Snapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("table-review-started", entries[0].EventName);
        Assert.Equal("table-review-resumed", entries[1].EventName);
        Assert.Equal(entries[0].WorkflowInstanceId, entries[1].WorkflowInstanceId);
    }

    [Fact]
    public async Task ExecutionJournal_CapturesOrderedEvidenceAcrossTheFlow()
    {
        // Arrange
        var harness = new Harness(Harness.SeedBaseCatalog);
        await harness.FireAsync(null, code: "setup-matrix");
        await harness.FireAsync(null, code: "scrap-allowance");

        // Act: read the journal for the started instance.
        var instanceId = harness.Collector.Snapshot().First().WorkflowInstanceId;
        var page = await harness.Journal.FindManyAsync(
            new WorkflowExecutionLogRecordFilter { WorkflowInstanceId = instanceId },
            new PageArgs());
        var records = page.Items.OrderBy(record => record.Sequence).ToList();

        // Assert: journal completeness for the evidence pack: both spike
        // activity types appear, sequence numbers are strictly increasing,
        // and the evidence messages are captured.
        Assert.NotEmpty(records);
        Assert.All(records, record => Assert.Equal(instanceId, record.WorkflowInstanceId));
        Assert.Contains(records, record => record.ActivityType.Contains("RecordEvidence"));
        Assert.Contains(records, record => record.ActivityType.Contains("WaitOutboxEvent"));
        for (var index = 1; index < records.Count; index++)
        {
            Assert.True(records[index].Sequence > records[index - 1].Sequence);
        }

        Assert.Contains(records, record => (record.Message ?? string.Empty).Contains("Evidence: base review v2 started"));
        Assert.Contains(records, record => (record.Message ?? string.Empty).Contains("Waiting for outbox event"));
        Assert.Contains(records, record => (record.Message ?? string.Empty).Contains("Outbox event received"));
        Assert.Contains(records, record => (record.Message ?? string.Empty).Contains("Evidence: base review v2 resumed"));
    }

    [Fact]
    public async Task CatalogVersioning_LatestVersionWins()
    {
        // Arrange: two versions of the same definition in the catalog.
        var harness = new Harness(Harness.SeedBaseCatalog);

        // Act
        await harness.FireAsync(null, code: "setup-matrix");

        // Assert: the journal pins the executed definition and version
        // record, and the version record is v2, the latest catalog row.
        var instanceId = harness.Collector.Snapshot().Single().WorkflowInstanceId;
        var page = await harness.Journal.FindManyAsync(
            new WorkflowExecutionLogRecordFilter { WorkflowInstanceId = instanceId },
            new PageArgs());
        var records = page.Items.ToList();

        Assert.NotEmpty(records);
        Assert.All(records, record => Assert.Equal("decision-table-review", record.WorkflowDefinitionId));
        Assert.Contains(records, record => record.WorkflowDefinitionVersionId == "dtr-v2");
        Assert.DoesNotContain(records, record => record.WorkflowDefinitionVersionId == "dtr-v1");
    }

    [Fact]
    public async Task Materializer_RebuildsCatalogWorkflowByDefinitionAndVersion()
    {
        // Arrange: the materializer rebuilds from the catalog, which is
        // what a replica cold start or definition reload goes through.
        var harness = new Harness(Harness.SeedBaseCatalog);
        var materializers = harness.Services.GetRequiredService<IEnumerable<IWorkflowMaterializer>>();
        var materializer = Assert.Single(materializers, candidate =>
            candidate.Name == CatalogWorkflowMaterializer.MaterializerName);

        // Act
        var workflow = await materializer.MaterializeAsync(new WorkflowDefinition
        {
            DefinitionId = "decision-table-review",
            Version = 2
        });

        // Assert: the rebuilt graph matches the catalog row that version
        // points at.
        Assert.Equal("decision-table-review", workflow.Identity.DefinitionId);
        Assert.Equal(2, workflow.Identity.Version);
        Assert.Equal("*", workflow.Identity.TenantId);
        Assert.NotNull(workflow.Root);

        // Act: an unknown version is a hard failure, not a silent default.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            materializer.MaterializeAsync(new WorkflowDefinition
            {
                DefinitionId = "decision-table-review",
                Version = 3
            }).AsTask());
    }

    [Fact]
    public async Task Diagnostics_ResumeFindsTheOutboxBookmark()
    {
        // Arrange: TEMP CI diagnostics for the resume path; remove once
        // the resume tests are green.
        var harness = new Harness(Harness.SeedBaseCatalog);
        await harness.FireAsync(null, code: "setup-matrix");

        // Act: compare the stored bookmarks with the filter the typed
        // resumer builds for the same stimulus.
        var bookmarkStore = harness.Services.GetRequiredService<IBookmarkStore>();
        var bookmarks = (await bookmarkStore.FindManyAsync(new BookmarkFilter())).ToList();
        var stimulusHasher = harness.Services.GetRequiredService<IStimulusHasher>();
        var activityTypeName = ActivityTypeNameHelper.GenerateTypeName<WaitOutboxEventActivity>();
        var expectedHash = stimulusHasher.Hash(
            activityTypeName,
            DecisionTableWorkflowTriggerHandler.StimulusPayload(DecisionTableWorkflowTriggerHandler.OutboxEventName, string.Empty));

        // Assert: the stored bookmark matches the typed resume filter, and
        // the message shows both sides when it does not.
        var summary = "name=" + activityTypeName + " hash=" + expectedHash
            + " stored=[" + string.Join(" ; ", bookmarks.Select(bookmark => bookmark.Name + "#" + bookmark.Hash).Take(3)) + "]";
        Assert.True(
            bookmarks.Any(bookmark => bookmark.Name == activityTypeName && bookmark.Hash == expectedHash),
            summary);
    }
}
