using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.Host.Services.Modeling;
using ERP.ModelingPrimitives;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the host modeling services (TDS v3.0 section 6,
/// milestone M16): taxonomy adds, ltree paths and the retire check;
/// relationship rules (overlap, cardinality, inverses); contact format
/// and primary rules; the status machine preview/apply contract with
/// fail-closed guards and outbox side effects; the ownership write guard
/// and propagation; and the contract expiry and renewal rules.
/// </summary>
public class ModelingServiceTests
{
    private static readonly DateOnly Today = new(2026, 12, 12);

    private sealed class FakeStatusGuard(string name, bool satisfied) : IStatusGuard
    {
        public string Name { get; } = name;

        public StatusGuardResult Evaluate(JsonObject? instance)
            => satisfied ? StatusGuardResult.Pass() : StatusGuardResult.Fail("the guard is not satisfied");
    }

    private sealed class Harness
    {
        public DbContextOptions<ModelingDbContext> Options { get; }

        public ModelingDbContext Database { get; }

        public Mock<IIntegrationEventBus> EventBus { get; }

        public List<IntegrationEvent> Published { get; }

        public TaxonomyService Taxonomy { get; }

        public RelationshipService Relationships { get; }

        public ContactMechanismService Contacts { get; }

        public DataOwnershipService Ownership { get; }

        public ContractService Contracts { get; }

        public StatusService StatusFor(params IStatusGuard[] guards)
            => new(Database, EventBus.Object, guards, NullLogger<StatusService>.Instance);

        public Harness()
        {
            Options = new DbContextOptionsBuilder<ModelingDbContext>()
                .UseInMemoryDatabase("modeling-" + Guid.NewGuid().ToString("N"))
                .Options;
            Database = new ModelingDbContext(Options);
            EventBus = new Mock<IIntegrationEventBus>();
            Published = new List<IntegrationEvent>();
            EventBus
                .Setup(bus => bus.PublishAsync(It.IsAny<IntegrationEvent>(), It.IsAny<CancellationToken>()))
                .Callback<IntegrationEvent, CancellationToken>((integrationEvent, _) => Published.Add(integrationEvent))
                .Returns(Task.CompletedTask);
            Taxonomy = new TaxonomyService(Database, NullLogger<TaxonomyService>.Instance);
            Relationships = new RelationshipService(Database, NullLogger<RelationshipService>.Instance);
            Contacts = new ContactMechanismService(Database, NullLogger<ContactMechanismService>.Instance);
            Ownership = new DataOwnershipService(Database, EventBus.Object, NullLogger<DataOwnershipService>.Instance);
            Contracts = new ContractService(Database, NullLogger<ContractService>.Instance);
        }
    }

    // Taxonomy.

    [Fact]
    public async Task Taxonomy_AddCategory_BuildsPathAndBreadcrumb()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var root = await harness.Taxonomy.AddCategoryAsync("Electronics");
        var mid = await harness.Taxonomy.AddCategoryAsync("Laptop Computers", root.Id);
        var leaf = await harness.Taxonomy.AddCategoryAsync("Gaming", mid.Id);
        var breadcrumb = await harness.Taxonomy.GetBreadcrumbAsync(leaf.Id);

        // Assert
        Assert.Equal("electronics.laptop_computers.gaming", leaf.Path);
        Assert.Equal("Electronics > Laptop Computers > Gaming", breadcrumb.Breadcrumb);
        Assert.Equal(leaf.Path, breadcrumb.Path);
    }

    [Fact]
    public async Task Taxonomy_AddCategory_SealedParentRefused()
    {
        // Arrange
        var harness = new Harness();
        var parent = await harness.Taxonomy.AddCategoryAsync("Legal Entities", isSealed: true);

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Taxonomy.AddCategoryAsync("Subsidiaries", parent.Id));
        Assert.Contains("sealed", error.Message);
    }

    [Fact]
    public async Task Taxonomy_AddCategory_DuplicateNameUnderParentRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Taxonomy.AddCategoryAsync("Electronics");
        await harness.Taxonomy.AddCategoryAsync("Laptops");

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Taxonomy.AddCategoryAsync("Laptops"));
        Assert.Contains("already exists", error.Message);
    }

    [Fact]
    public async Task Taxonomy_AddCategory_UnknownParentThrows()
    {
        // Arrange
        var harness = new Harness();
        var unknown = Guid.NewGuid();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Taxonomy.AddCategoryAsync("Orphan", unknown));
    }

    [Fact]
    public async Task Taxonomy_Retire_WithChildrenRefused()
    {
        // Arrange
        var harness = new Harness();
        var root = await harness.Taxonomy.AddCategoryAsync("Electronics");
        await harness.Taxonomy.AddCategoryAsync("Laptops", root.Id);

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Taxonomy.RetireCategoryAsync(root.Id));
        Assert.Contains("child", error.Message);
    }

    [Fact]
    public async Task Taxonomy_Retire_WithUsageRefused()
    {
        // Arrange
        var harness = new Harness();
        var root = await harness.Taxonomy.AddCategoryAsync("Electronics");
        root.UsageCount = 5;
        await harness.Database.SaveChangesAsync();

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Taxonomy.RetireCategoryAsync(root.Id));
        Assert.Contains("referenced", error.Message);
    }

    [Fact]
    public async Task Taxonomy_Retire_UnreferencedLeafRemovesRow()
    {
        // Arrange
        var harness = new Harness();
        var root = await harness.Taxonomy.AddCategoryAsync("Electronics");

        // Act
        var retired = await harness.Taxonomy.RetireCategoryAsync(root.Id);

        // Assert
        Assert.Equal(root.Id, retired.Id);
        using var fresh = new ModelingDbContext(harness.Options);
        Assert.Empty(fresh.Categories);
    }

    // Relationships.

    [Fact]
    public async Task Relationships_Add_PersistsRow()
    {
        // Arrange
        var harness = new Harness();
        await harness.Relationships.RegisterTypeAsync("parent-of", "child-of");
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();

        // Act
        var row = await harness.Relationships.AddRelationshipAsync(
            new Relationship(from, to, "parent-of", Today));

        // Assert
        Assert.Equal("parent-of", row.TypeCode);
        using var fresh = new ModelingDbContext(harness.Options);
        var stored = Assert.Single(fresh.Relationships);
        Assert.Equal(from, stored.FromPartyRef);
        Assert.Equal(to, stored.ToPartyRef);
    }

    [Fact]
    public async Task Relationships_Add_SelfRelationshipRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Relationships.RegisterTypeAsync("parent-of", "child-of");
        var party = Guid.NewGuid();

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Relationships.AddRelationshipAsync(
                new Relationship(party, party, "parent-of", Today)));
        Assert.Contains("itself", error.Message);
    }

    [Fact]
    public async Task Relationships_Add_UnregisteredTypeThrows()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Relationships.AddRelationshipAsync(
                new Relationship(Guid.NewGuid(), Guid.NewGuid(), "ghost-of", Today)));
    }

    [Fact]
    public async Task Relationships_Add_OverlappingPeriodRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Relationships.RegisterTypeAsync("supplier-of");
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        await harness.Relationships.AddRelationshipAsync(
            new Relationship(from, to, "supplier-of", Today, Today.AddDays(30)));

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Relationships.AddRelationshipAsync(
                new Relationship(from, to, "supplier-of", Today.AddDays(30))));
        Assert.Contains("overlapping", error.Message);
    }

    [Fact]
    public async Task Relationships_Add_CardinalityMaximumRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Relationships.RegisterTypeAsync("primary-carrier-of", maxCardinality: 2);
        var from = Guid.NewGuid();
        await harness.Relationships.AddRelationshipAsync(
            new Relationship(from, Guid.NewGuid(), "primary-carrier-of", Today));
        await harness.Relationships.AddRelationshipAsync(
            new Relationship(from, Guid.NewGuid(), "primary-carrier-of", Today.AddDays(400)));

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Relationships.AddRelationshipAsync(
                new Relationship(from, Guid.NewGuid(), "primary-carrier-of", Today.AddDays(800))));
        Assert.Contains("maximum", error.Message);
    }

    [Fact]
    public async Task Relationships_ListEffective_ReturnsOnlyEffectiveRows()
    {
        // Arrange
        var harness = new Harness();
        await harness.Relationships.RegisterTypeAsync("supplier-of");
        var party = Guid.NewGuid();
        await harness.Relationships.AddRelationshipAsync(
            new Relationship(party, Guid.NewGuid(), "supplier-of", Today.AddDays(-10), Today.AddDays(-1)));
        var active = await harness.Relationships.AddRelationshipAsync(
            new Relationship(party, Guid.NewGuid(), "supplier-of", Today));

        // Act
        var effective = await harness.Relationships.ListEffectiveAsync(party, Today);

        // Assert
        var row = Assert.Single(effective);
        Assert.Equal(active.Id, row.Id);
    }

    [Fact]
    public async Task Relationships_GetInverse_ReturnsRegistryInverse()
    {
        // Arrange
        var harness = new Harness();
        await harness.Relationships.RegisterTypeAsync("parent-of", "child-of");

        // Act
        var inverse = await harness.Relationships.GetInverseAsync("parent-of");

        // Assert
        Assert.Equal("child-of", inverse);
    }

    // Contact mechanisms.

    [Fact]
    public async Task Contacts_Add_InvalidEmailRefused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Contacts.AddAsync(Guid.NewGuid(), new ContactMechanism("email", "not-an-email")));
        Assert.Contains("not a valid email", error.Message);
    }

    [Fact]
    public async Task Contacts_Add_DuplicatePrimaryRefused()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        await harness.Contacts.AddAsync(party, new ContactMechanism("email", "ops@example.com", IsPrimary: true));

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Contacts.AddAsync(party, new ContactMechanism("email", "sales@example.com", IsPrimary: true)));
        Assert.Contains("only one primary", error.Message);
    }

    [Fact]
    public async Task Contacts_Add_WithConsentPersistsConsentColumns()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        var grantedOn = Today.AddDays(-30);

        // Act
        await harness.Contacts.AddAsync(
            party,
            new ContactMechanism(
                "email",
                "ops@example.com",
                IsPrimary: true,
                Consent: new ChannelConsent("legitimate-interest", grantedOn, "signup form")));

        // Assert
        using var fresh = new ModelingDbContext(harness.Options);
        var row = Assert.Single(fresh.ContactMechanisms);
        Assert.Equal("legitimate-interest", row.ConsentBasis);
        Assert.Equal(grantedOn, row.ConsentGrantedOn);
        Assert.Equal("signup form", row.ConsentSource);
    }

    [Fact]
    public async Task Contacts_List_ReturnsPartyMechanisms()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        var other = Guid.NewGuid();
        await harness.Contacts.AddAsync(party, new ContactMechanism("email", "ops@example.com"));
        await harness.Contacts.AddAsync(other, new ContactMechanism("email", "info@example.org"));

        // Act
        var mechanisms = await harness.Contacts.ListAsync(party);

        // Assert
        var row = Assert.Single(mechanisms);
        Assert.Equal("ops@example.com", row.Value);
    }

    // Status machines.

    private static IReadOnlyList<StatusTransition> OrderMachine() => new[]
    {
        new StatusTransition("draft", "active", "has-carrier", new[] { "notify-carrier", "sync-warehouse" }),
        new StatusTransition("active", "archived"),
    };

    [Fact]
    public async Task Status_Preview_LegalGuardedTransitionCarriesEffects()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor(new FakeStatusGuard("has-carrier", satisfied: true));
        await status.RegisterTransitionsAsync("Orders", "Order", OrderMachine());

        // Act
        var preview = await status.PreviewAsync(
            "Orders", "Order", "draft", "active", new JsonObject { ["carrier"] = "DHL" });

        // Assert
        Assert.True(preview.Decision.Allowed);
        Assert.Equal("has-carrier", preview.Decision.Guard);
        Assert.Equal(new[] { "notify-carrier", "sync-warehouse" }, preview.EffectKeys);
        Assert.Equal(new[] { "active" }, preview.LegalTargets);
    }

    [Fact]
    public async Task Status_Preview_IllegalTransitionReasonListsLegalTargets()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor();
        await status.RegisterTransitionsAsync("Orders", "Order", OrderMachine());

        // Act
        var preview = await status.PreviewAsync("Orders", "Order", "draft", "archived");

        // Assert
        Assert.False(preview.Decision.Allowed);
        Assert.Contains("legal targets from draft: active", preview.Decision.Reason);
    }

    [Fact]
    public async Task Status_Preview_MissingGuardEvaluatorFailsClosed()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor(); // no guard registered
        await status.RegisterTransitionsAsync("Orders", "Order", OrderMachine());

        // Act
        var preview = await status.PreviewAsync("Orders", "Order", "draft", "active");

        // Assert
        Assert.False(preview.Decision.Allowed);
        Assert.Equal("has-carrier", preview.Decision.Guard);
        Assert.Contains("fail closed", preview.Decision.Reason);
    }

    [Fact]
    public async Task Status_Preview_UnknownMachineThrows()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => status.PreviewAsync("Orders", "Order", "draft", "active"));
    }

    [Fact]
    public async Task Status_Register_DuplicateTransitionThrows()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor();
        var table = new[]
        {
            new StatusTransition("draft", "active"),
            new StatusTransition("draft", "active"),
        };

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => status.RegisterTransitionsAsync("Orders", "Order", table));
    }

    [Fact]
    public async Task Status_Register_ReplacesExistingMachine()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor();
        await status.RegisterTransitionsAsync("Orders", "Order", OrderMachine());

        // Act
        await status.RegisterTransitionsAsync("Orders", "Order", new[] { new StatusTransition("draft", "review") });
        var preview = await status.PreviewAsync("Orders", "Order", "draft", "review");
        var replaced = await status.PreviewAsync("Orders", "Order", "draft", "active");

        // Assert
        Assert.True(preview.Decision.Allowed);
        Assert.False(replaced.Decision.Allowed);
    }

    [Fact]
    public async Task Status_Apply_EmitsOneEventPerEffectKey()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor(new FakeStatusGuard("has-carrier", satisfied: true));
        await status.RegisterTransitionsAsync("Orders", "Order", OrderMachine());
        var recordId = Guid.NewGuid();

        // Act
        var preview = await status.ApplyTransitionAsync(
            "Orders", "Order", recordId, "draft", "active", new JsonObject { ["carrier"] = "DHL" });

        // Assert
        Assert.True(preview.Decision.Allowed);
        var events = harness.Published.OfType<StatusSideEffectEvent>().ToList();
        Assert.Equal(2, events.Count);
        Assert.All(events, emitted => Assert.Equal(recordId, emitted.RecordId));
        Assert.Equal(
            new[] { "notify-carrier", "sync-warehouse" },
            events.Select(emitted => emitted.EffectKey).OrderBy(key => key, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Status_Apply_RefusedTransitionThrowsAndEmitsNothing()
    {
        // Arrange
        var harness = new Harness();
        var status = harness.StatusFor();
        await status.RegisterTransitionsAsync("Orders", "Order", OrderMachine());

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => status.ApplyTransitionAsync("Orders", "Order", Guid.NewGuid(), "draft", "archived"));
        Assert.Empty(harness.Published);
    }

    // Data ownership.

    [Fact]
    public async Task Ownership_ValidateWrite_DerivedFieldRefusedWithOwningPath()
    {
        // Arrange
        var harness = new Harness();
        await harness.Ownership.RegisterOwnerAsync(new DataOwner("party.service", "service owner", "party"));
        await harness.Ownership.RegisterDerivationAsync(new Derivation(
            "party.legalName", new[] { "order.displayName", "invoice.customerName" }));

        // Act
        var refused = await harness.Ownership.ValidateWriteAsync("order.displayName");
        var allowed = await harness.Ownership.ValidateWriteAsync("party.note");

        // Assert
        Assert.False(refused.Allowed);
        Assert.Contains("party.legalName", refused.Reason);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public async Task Ownership_ValidateDerivedFrom_UnregisteredSourceRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Ownership.RegisterDerivationAsync(new Derivation("party.legalName", new[] { "order.displayName" }));

        // Act
        var refused = await harness.Ownership.ValidateDerivedFromAsync("party.ghost");
        var allowed = await harness.Ownership.ValidateDerivedFromAsync("party.legalName");

        // Assert
        Assert.False(refused.Allowed);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public async Task Ownership_Propagate_EmitsOneEventPerTarget()
    {
        // Arrange
        var harness = new Harness();
        await harness.Ownership.RegisterDerivationAsync(new Derivation(
            "party.legalName", new[] { "order.displayName", "invoice.customerName" }, Transform: "upper-case"));

        // Act
        var plan = await harness.Ownership.PropagateAsync("party.legalName", "Acme A/S");

        // Assert
        Assert.Equal(2, plan.Count);
        var events = harness.Published.OfType<FieldPropagationPlannedEvent>().ToList();
        Assert.Equal(2, events.Count);
        Assert.All(events, emitted => Assert.Equal("Acme A/S", emitted.SourceValue));
        Assert.All(events, emitted => Assert.Equal("upper-case", emitted.Transform));
        Assert.Equal(
            new[] { "invoice.customerName", "order.displayName" },
            events.Select(emitted => emitted.TargetPath).OrderBy(path => path, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Ownership_Propagate_WithoutRegisteredSourcePlansNothing()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var plan = await harness.Ownership.PropagateAsync("party.legalName", "Acme A/S");

        // Assert
        Assert.Empty(plan);
        Assert.Empty(harness.Published);
    }

    [Fact]
    public async Task Ownership_FindStaleCopies_ReportsMismatchedAndMissingCopies()
    {
        // Arrange
        var harness = new Harness();
        await harness.Ownership.RegisterDerivationAsync(new Derivation(
            "party.legalName", new[] { "order.displayName", "invoice.customerName" }));
        var copies = new[]
        {
            new DerivedCopy("order.displayName", "Acme A/S"),
            new DerivedCopy("invoice.customerName", "Acme"),
        };

        // Act
        var stale = await harness.Ownership.FindStaleCopiesAsync("party.legalName", "Acme A/S", copies);

        // Assert
        Assert.Equal(new[] { "invoice.customerName" }, stale);
    }

    // Contracts.

    [Fact]
    public async Task Contracts_Add_PeriodEndingBeforeStartRefused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Contracts.AddContractAsync(new Contract(
                Guid.NewGuid(), null, null, Today, Today.AddDays(-1))));
        Assert.Contains("ends before it starts", error.Message);
    }

    [Fact]
    public async Task Contracts_AddObligation_UnknownContractThrows()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Contracts.AddObligationAsync(
                Guid.NewGuid(), new Obligation(Guid.NewGuid(), "delivery-confirmation")));
    }

    [Fact]
    public async Task Contracts_DueObligations_ReturnOnlyOpenDueEntries()
    {
        // Arrange
        var harness = new Harness();
        var contract = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(30)));
        await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "delivery-confirmation", DueOn: Today.AddDays(-1)));
        await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "annual-review", DueOn: Today.AddDays(30)));
        await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "settled-item", DueOn: Today.AddDays(-1), Status: "settled"));

        // Act
        var due = await harness.Contracts.FindDueObligationsAsync(Today);

        // Assert
        var obligation = Assert.Single(due);
        Assert.Equal("delivery-confirmation", obligation.ObligationType);
    }

    [Fact]
    public async Task Contracts_GetObligation_UnknownObligationThrows()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var unknown = Guid.NewGuid();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Contracts.GetObligationAsync(unknown));
    }

    [Fact]
    public async Task Contracts_FulfillObligation_ClosesTheRegisterEntry()
    {
        // Arrange
        var harness = new Harness();
        var contract = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(30)));
        var obligation = await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "delivery-confirmation", DueOn: Today.AddDays(-1)));

        // Act
        var fulfilled = await harness.Contracts.FulfillObligationAsync(obligation.Id);

        // Assert: the closed entry leaves the due-obligation query.
        Assert.Equal("fulfilled", fulfilled.Status);
        Assert.Empty(await harness.Contracts.FindDueObligationsAsync(Today));
    }

    [Fact]
    public async Task Contracts_FulfillObligation_NotOpenRefused()
    {
        // Arrange
        var harness = new Harness();
        var contract = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(30)));
        var obligation = await harness.Contracts.AddObligationAsync(
            contract.Id, new Obligation(contract.Id, "delivery-confirmation", DueOn: Today.AddDays(-1)));
        await harness.Contracts.FulfillObligationAsync(obligation.Id);

        // Act + Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Contracts.FulfillObligationAsync(obligation.Id));
        Assert.Contains("is not open", exception.Message);
    }

    [Fact]
    public async Task Contracts_ValidateActiveOperation_ExpiredContractRefused()
    {
        // Arrange
        var harness = new Harness();
        var expired = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(-1)));
        var active = await harness.Contracts.AddContractAsync(
            new Contract(Guid.NewGuid(), null, null, Today.AddDays(-10), Today.AddDays(30)));

        // Act
        var refused = await harness.Contracts.ValidateActiveOperationAsync(expired.Id, Today);
        var allowed = await harness.Contracts.ValidateActiveOperationAsync(active.Id, Today);

        // Assert
        Assert.False(refused.Allowed);
        Assert.Contains("expired on", refused.Reason);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public async Task Contracts_EvaluateRenewal_NoticeWindowRules()
    {
        // Arrange
        var harness = new Harness();
        var inside = await harness.Contracts.AddContractAsync(new Contract(
            Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(10), AutoRenew: true, RenewalNoticeDays: 30));
        var before = await harness.Contracts.AddContractAsync(new Contract(
            Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(100), AutoRenew: true, RenewalNoticeDays: 30));
        var manual = await harness.Contracts.AddContractAsync(new Contract(
            Guid.NewGuid(), null, null, Today.AddDays(-365), Today.AddDays(10)));

        // Act
        var insideWindow = await harness.Contracts.EvaluateRenewalAsync(inside.Id, Today);
        var beforeWindow = await harness.Contracts.EvaluateRenewalAsync(before.Id, Today);
        var notRenewing = await harness.Contracts.EvaluateRenewalAsync(manual.Id, Today);

        // Assert
        Assert.True(insideWindow.Allowed);
        Assert.False(beforeWindow.Allowed);
        Assert.Contains("notice window opens on", beforeWindow.Reason);
        Assert.False(notRenewing.Allowed);
        Assert.Contains("does not renew automatically", notRenewing.Reason);
    }
}
