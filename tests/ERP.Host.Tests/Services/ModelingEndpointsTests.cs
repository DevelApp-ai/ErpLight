using System.Text;
using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.Host.Services.Modeling;
using ERP.ModelingPrimitives;
using Microsoft.AspNetCore.Http;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the modeling HTTP surface (TDS v3.0 section 6,
/// milestone M16): the status preview and legal-target contracts,
/// taxonomy category adds and breadcrumbs, relationship, contact and
/// contract writes, the stale-fields view and propagation planning; the
/// 200/422/404/400 mapping with the engine's refusal reasons.
/// </summary>
public class ModelingEndpointsTests
{
    private static Stream Body(string json)
        => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static TaxonomyCategory Category(string name = "Laptops", string path = "electronics.laptops")
        => new() { Id = Guid.NewGuid(), Name = name, Path = path };

    // Status preview and legal targets.

    [Fact]
    public async Task PreviewStatusAsync_ValidBody_ReturnsDecision()
    {
        // Arrange
        var status = new Mock<IStatusService>();
        status
            .Setup(service => service.PreviewAsync(
                "Orders", "Order", "draft", "active", It.IsAny<JsonObject?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StatusPreview(
                new StatusDecision(true, "has-carrier"),
                new[] { "active" },
                new[] { "notify-carrier" }));
        using var body = Body("""{"from":"draft","to":"active","instance":{"carrier":"DHL"}}""");

        // Act
        var result = await ModelingEndpoints.PreviewStatusAsync(status.Object, "Orders", "Order", body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        status.Verify(service => service.PreviewAsync(
            "Orders", "Order", "draft", "active",
            It.Is<JsonObject?>(instance => (string?)instance!["carrier"] == "DHL"),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task PreviewStatusAsync_MissingStatuses_ReturnsBadRequest()
    {
        // Arrange
        var status = new Mock<IStatusService>();
        using var body = Body("""{"from":"draft"}""");

        // Act
        var result = await ModelingEndpoints.PreviewStatusAsync(status.Object, "Orders", "Order", body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        status.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewStatusAsync_InvalidJson_ReturnsBadRequest()
    {
        // Arrange
        var status = new Mock<IStatusService>();
        using var body = Body("not json");

        // Act
        var result = await ModelingEndpoints.PreviewStatusAsync(status.Object, "Orders", "Order", body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        status.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewStatusAsync_UnknownMachine_ReturnsNotFound()
    {
        // Arrange
        var status = new Mock<IStatusService>();
        status
            .Setup(service => service.PreviewAsync(
                "Orders", "Order", "draft", "active", It.IsAny<JsonObject?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("no status machine is registered for 'Orders.Order'"));
        using var body = Body("""{"from":"draft","to":"active"}""");

        // Act
        var result = await ModelingEndpoints.PreviewStatusAsync(status.Object, "Orders", "Order", body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetLegalTargetsAsync_ReturnsTargets()
    {
        // Arrange
        var status = new Mock<IStatusService>();
        status
            .Setup(service => service.GetLegalTargetsAsync("Orders", "Order", "draft", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "active" });

        // Act
        var result = await ModelingEndpoints.GetLegalTargetsAsync(status.Object, "Orders", "Order", "draft");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    // Taxonomy.

    [Fact]
    public async Task AddCategoryAsync_ValidBody_ReturnsCategory()
    {
        // Arrange
        var parentId = Guid.NewGuid();
        var taxonomy = new Mock<ITaxonomyService>();
        taxonomy
            .Setup(service => service.AddCategoryAsync(
                "Laptops", parentId, false, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Category());
        using var body = Body($$"""{"name":"Laptops","parentId":"{{parentId}}"}""");

        // Act
        var result = await ModelingEndpoints.AddCategoryAsync(taxonomy.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task AddCategoryAsync_MissingName_ReturnsBadRequest()
    {
        // Arrange
        var taxonomy = new Mock<ITaxonomyService>();
        using var body = Body("""{"parentId":null}""");

        // Act
        var result = await ModelingEndpoints.AddCategoryAsync(taxonomy.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        taxonomy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddCategoryAsync_MalformedParentId_ReturnsBadRequest()
    {
        // Arrange
        var taxonomy = new Mock<ITaxonomyService>();
        using var body = Body("""{"name":"Laptops","parentId":"not-a-guid"}""");

        // Act
        var result = await ModelingEndpoints.AddCategoryAsync(taxonomy.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        taxonomy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddCategoryAsync_SealedParentRefusal_ReturnsUnprocessableEntity()
    {
        // Arrange
        var parentId = Guid.NewGuid();
        var taxonomy = new Mock<ITaxonomyService>();
        taxonomy
            .Setup(service => service.AddCategoryAsync(
                "Subsidiaries", parentId, false, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "category 'Legal Entities' is sealed; new children require an unseal approval first"));
        using var body = Body($$"""{"name":"Subsidiaries","parentId":"{{parentId}}"}""");

        // Act
        var result = await ModelingEndpoints.AddCategoryAsync(taxonomy.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetBreadcrumbAsync_UnknownCategory_ReturnsNotFound()
    {
        // Arrange
        var taxonomy = new Mock<ITaxonomyService>();
        taxonomy
            .Setup(service => service.GetBreadcrumbAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("category 'x' does not exist"));

        // Act
        var result = await ModelingEndpoints.GetBreadcrumbAsync(taxonomy.Object, Guid.NewGuid());

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetBreadcrumbAsync_ReturnsBreadcrumbAndPath()
    {
        // Arrange
        var id = Guid.NewGuid();
        var taxonomy = new Mock<ITaxonomyService>();
        taxonomy
            .Setup(service => service.GetBreadcrumbAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TaxonomyBreadcrumb("Electronics > Laptops", "electronics.laptops"));

        // Act
        var result = await ModelingEndpoints.GetBreadcrumbAsync(taxonomy.Object, id);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    // Relationships.

    [Fact]
    public async Task AddRelationshipAsync_ValidBody_ParsesRelationship()
    {
        // Arrange
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        Relationship? captured = null;
        var relationships = new Mock<IRelationshipService>();
        relationships
            .Setup(service => service.AddRelationshipAsync(It.IsAny<Relationship>(), It.IsAny<CancellationToken>()))
            .Callback<Relationship, CancellationToken>((relationship, _) => captured = relationship)
            .ReturnsAsync(new PartyRelationship
            {
                Id = Guid.NewGuid(),
                FromPartyRef = from,
                ToPartyRef = to,
                TypeCode = "supplier-of",
                ValidFrom = new DateOnly(2026, 1, 1),
                AttributesJson = """{"share":50}""",
            });
        using var body = Body(
            """{"fromPartyRef":"{from}","toPartyRef":"{to}","typeCode":"supplier-of","validFrom":"2026-01-01","attributes":{"share":50}}"""
                .Replace("{from}", from.ToString())
                .Replace("{to}", to.ToString()));

        // Act
        var result = await ModelingEndpoints.AddRelationshipAsync(relationships.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        Assert.NotNull(captured);
        Assert.Equal(from, captured!.FromPartyRef);
        Assert.Equal(to, captured.ToPartyRef);
        Assert.Equal("supplier-of", captured.TypeCode);
        Assert.Equal(new DateOnly(2026, 1, 1), captured.ValidFrom);
        Assert.Null(captured.ValidTo);
        Assert.Equal(50, (int)captured.Attributes!["share"]!);
    }

    [Fact]
    public async Task AddRelationshipAsync_MissingValidFrom_ReturnsBadRequest()
    {
        // Arrange
        var relationships = new Mock<IRelationshipService>();
        using var body = Body(
            $$"""{"fromPartyRef":"{{Guid.NewGuid()}}","toPartyRef":"{{Guid.NewGuid()}}","typeCode":"supplier-of"}""");

        // Act
        var result = await ModelingEndpoints.AddRelationshipAsync(relationships.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        relationships.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddRelationshipAsync_OverlapRefusal_ReturnsUnprocessableEntity()
    {
        // Arrange
        var relationships = new Mock<IRelationshipService>();
        relationships
            .Setup(service => service.AddRelationshipAsync(It.IsAny<Relationship>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "the party pair already holds a 'supplier-of' relationship overlapping this period"));
        using var body = Body(
            $$"""{"fromPartyRef":"{{Guid.NewGuid()}}","toPartyRef":"{{Guid.NewGuid()}}","typeCode":"supplier-of","validFrom":"2026-01-01"}""");

        // Act
        var result = await ModelingEndpoints.AddRelationshipAsync(relationships.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task AddRelationshipAsync_UnregisteredType_ReturnsNotFound()
    {
        // Arrange
        var relationships = new Mock<IRelationshipService>();
        relationships
            .Setup(service => service.AddRelationshipAsync(It.IsAny<Relationship>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("relationship type 'ghost-of' is not registered"));
        using var body = Body(
            $$"""{"fromPartyRef":"{{Guid.NewGuid()}}","toPartyRef":"{{Guid.NewGuid()}}","typeCode":"ghost-of","validFrom":"2026-01-01"}""");

        // Act
        var result = await ModelingEndpoints.AddRelationshipAsync(relationships.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusCode.StatusCode);
    }

    [Fact]
    public async Task ListEffectiveRelationshipsAsync_MalformedDay_ReturnsBadRequest()
    {
        // Arrange
        var relationships = new Mock<IRelationshipService>();

        // Act
        var result = await ModelingEndpoints.ListEffectiveRelationshipsAsync(
            relationships.Object, Guid.NewGuid(), "12/12/2026");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        relationships.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListEffectiveRelationshipsAsync_ReturnsList()
    {
        // Arrange
        var relationships = new Mock<IRelationshipService>();
        var day = new DateOnly(2026, 12, 12);
        relationships
            .Setup(service => service.ListEffectiveAsync(It.IsAny<Guid>(), day, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new PartyRelationship
                {
                    Id = Guid.NewGuid(),
                    TypeCode = "supplier-of",
                    ValidFrom = day,
                },
            });

        // Act
        var result = await ModelingEndpoints.ListEffectiveRelationshipsAsync(
            relationships.Object, Guid.NewGuid(), "2026-12-12");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    // Contact mechanisms.

    [Fact]
    public async Task AddContactMechanismAsync_ValidBody_ParsesMechanismAndConsent()
    {
        // Arrange
        var partyRef = Guid.NewGuid();
        ContactMechanism? captured = null;
        var contacts = new Mock<IContactMechanismService>();
        contacts
            .Setup(service => service.AddAsync(partyRef, It.IsAny<ContactMechanism>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ContactMechanism, CancellationToken>((_, mechanism, _) => captured = mechanism)
            .ReturnsAsync(new PartyContactMechanism
            {
                Id = Guid.NewGuid(),
                PartyRef = partyRef,
                Type = "email",
                Value = "ops@example.com",
                IsPrimary = true,
                ConsentBasis = "legitimate-interest",
            });
        using var body = Body(
            """{"partyRef":"{partyRef}","type":"email","value":"ops@example.com","isPrimary":true,"consent":{"basis":"legitimate-interest","grantedOn":"2026-01-01","source":"signup form"}}"""
                .Replace("{partyRef}", partyRef.ToString()));

        // Act
        var result = await ModelingEndpoints.AddContactMechanismAsync(contacts.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        Assert.NotNull(captured);
        Assert.Equal("email", captured!.Type);
        Assert.Equal("ops@example.com", captured.Value);
        Assert.True(captured.IsPrimary);
        Assert.Equal("legitimate-interest", captured.Consent?.Basis);
        Assert.Equal(new DateOnly(2026, 1, 1), captured.Consent?.GrantedOn);
        Assert.Equal("signup form", captured.Consent?.Source);
    }

    [Fact]
    public async Task AddContactMechanismAsync_InvalidGrantedOn_ReturnsBadRequest()
    {
        // Arrange
        var contacts = new Mock<IContactMechanismService>();
        using var body = Body(
            """{"partyRef":"{partyRef}","type":"email","value":"ops@example.com","consent":{"grantedOn":"January 1st"}}"""
                .Replace("{partyRef}", Guid.NewGuid().ToString()));

        // Act
        var result = await ModelingEndpoints.AddContactMechanismAsync(contacts.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        contacts.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddContactMechanismAsync_FormatRefusal_ReturnsUnprocessableEntity()
    {
        // Arrange
        var contacts = new Mock<IContactMechanismService>();
        contacts
            .Setup(service => service.AddAsync(It.IsAny<Guid>(), It.IsAny<ContactMechanism>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("'not-an-email' is not a valid email address"));
        using var body = Body(
            $$"""{"partyRef":"{{Guid.NewGuid()}}","type":"email","value":"not-an-email"}""");

        // Act
        var result = await ModelingEndpoints.AddContactMechanismAsync(contacts.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    // Contracts.

    [Fact]
    public async Task AddContractAsync_ValidBody_ParsesContract()
    {
        // Arrange
        var id = Guid.NewGuid();
        var relationshipRef = Guid.NewGuid();
        Contract? captured = null;
        var contracts = new Mock<IContractService>();
        contracts
            .Setup(service => service.AddContractAsync(It.IsAny<Contract>(), It.IsAny<CancellationToken>()))
            .Callback<Contract, CancellationToken>((contract, _) => captured = contract)
            .ReturnsAsync(new LegalContract
            {
                Id = id,
                RelationshipRef = relationshipRef,
                ValidFrom = new DateOnly(2026, 1, 1),
                ValidTo = new DateOnly(2027, 12, 31),
                AutoRenew = true,
                RenewalNoticeDays = 30,
            });
        using var body = Body(
            $$"""{"id":"{{id}}","relationshipRef":"{{relationshipRef}}","validFrom":"2026-01-01","validTo":"2027-12-31","autoRenew":true,"renewalNoticeDays":30}""");

        // Act
        var result = await ModelingEndpoints.AddContractAsync(contracts.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        Assert.NotNull(captured);
        Assert.Equal(id, captured!.Id);
        Assert.Equal(relationshipRef, captured.RelationshipRef);
        Assert.Equal(new DateOnly(2026, 1, 1), captured.ValidFrom);
        Assert.Equal(new DateOnly(2027, 12, 31), captured.ValidTo);
        Assert.True(captured.AutoRenew);
        Assert.Equal(30, captured.RenewalNoticeDays);
    }

    [Fact]
    public async Task AddContractAsync_PeriodRefusal_ReturnsUnprocessableEntity()
    {
        // Arrange
        var contracts = new Mock<IContractService>();
        contracts
            .Setup(service => service.AddContractAsync(It.IsAny<Contract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the contract validity period ends before it starts"));
        using var body = Body(
            """{"validFrom":"2027-01-01","validTo":"2026-01-01"}""");

        // Act
        var result = await ModelingEndpoints.AddContractAsync(contracts.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetDueObligationsAsync_ReturnsDueObligations()
    {
        // Arrange
        var contracts = new Mock<IContractService>();
        var day = new DateOnly(2026, 12, 12);
        var contractRef = Guid.NewGuid();
        contracts
            .Setup(service => service.FindDueObligationsAsync(day, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new Obligation(contractRef, "delivery-confirmation", DueOn: day.AddDays(-1)),
            });

        // Act
        var result = await ModelingEndpoints.GetDueObligationsAsync(contracts.Object, "2026-12-12");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task GetDueObligationsAsync_MalformedDay_ReturnsBadRequest()
    {
        // Arrange
        var contracts = new Mock<IContractService>();

        // Act
        var result = await ModelingEndpoints.GetDueObligationsAsync(contracts.Object, "tomorrow");

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        contracts.VerifyNoOtherCalls();
    }

    // Ownership.

    [Fact]
    public async Task FindStaleFieldsAsync_ValidBody_ParsesCopies()
    {
        // Arrange
        IReadOnlyList<DerivedCopy>? captured = null;
        var ownership = new Mock<IDataOwnershipService>();
        ownership
            .Setup(service => service.FindStaleCopiesAsync(
                "party.legalName", "Acme A/S", It.IsAny<IReadOnlyList<DerivedCopy>>(), It.IsAny<CancellationToken>()))
            .Callback<string, string?, IReadOnlyList<DerivedCopy>, CancellationToken>((_, _, copies, _) => captured = copies)
            .ReturnsAsync(new[] { "invoice.customerName" });
        using var body = Body(
            """{"sourcePath":"party.legalName","sourceValue":"Acme A/S","copies":[{"targetPath":"order.displayName","targetValue":"Acme A/S"},{"targetPath":"invoice.customerName","targetValue":"Acme"}]}""");

        // Act
        var result = await ModelingEndpoints.FindStaleFieldsAsync(ownership.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
        Assert.NotNull(captured);
        Assert.Equal(2, captured!.Count);
        Assert.Equal("order.displayName", captured[0].TargetPath);
        Assert.Equal("Acme A/S", captured[0].TargetValue);
        Assert.Equal("invoice.customerName", captured[1].TargetPath);
        Assert.Equal("Acme", captured[1].TargetValue);
    }

    [Fact]
    public async Task FindStaleFieldsAsync_MissingSourcePath_ReturnsBadRequest()
    {
        // Arrange
        var ownership = new Mock<IDataOwnershipService>();
        using var body = Body("""{"sourceValue":"Acme A/S"}""");

        // Act
        var result = await ModelingEndpoints.FindStaleFieldsAsync(ownership.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        ownership.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task FindStaleFieldsAsync_CopyWithoutTargetPath_ReturnsBadRequest()
    {
        // Arrange
        var ownership = new Mock<IDataOwnershipService>();
        using var body = Body(
            """{"sourcePath":"party.legalName","copies":[{"targetValue":"Acme A/S"}]}""");

        // Act
        var result = await ModelingEndpoints.FindStaleFieldsAsync(ownership.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        ownership.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PropagateAsync_ValidBody_ReturnsPlan()
    {
        // Arrange
        var ownership = new Mock<IDataOwnershipService>();
        ownership
            .Setup(service => service.PropagateAsync("party.legalName", "Acme A/S", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new PropagationTarget("party.legalName", "order.displayName", "upper-case"),
            });
        using var body = Body("""{"sourcePath":"party.legalName","sourceValue":"Acme A/S"}""");

        // Act
        var result = await ModelingEndpoints.PropagateAsync(ownership.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status200OK, statusCode.StatusCode);
    }

    [Fact]
    public async Task PropagateAsync_MissingSourcePath_ReturnsBadRequest()
    {
        // Arrange
        var ownership = new Mock<IDataOwnershipService>();
        using var body = Body("""{}""");

        // Act
        var result = await ModelingEndpoints.PropagateAsync(ownership.Object, body);

        // Assert
        var statusCode = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, statusCode.StatusCode);
        ownership.VerifyNoOtherCalls();
    }
}
