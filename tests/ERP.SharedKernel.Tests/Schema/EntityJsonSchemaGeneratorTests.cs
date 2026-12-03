using System.Text.Json.Nodes;
using ERP.SharedKernel.Schema;
using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Tests.Schema;

/// <summary>
/// Tests for <see cref="EntityJsonSchemaGenerator"/> (TDS v2.0 §4.3, R9,
/// milestone M7): the generated document must be a valid draft 2020-12 JSON
/// Schema whose constraints mirror the EF Core model — entity sets, CLR type
/// mappings, max length, required (NOT NULL) columns, enums and foreign-key
/// annotations.
/// </summary>
public class EntityJsonSchemaGeneratorTests
{
    private const string Module = "test";

    private static string GenerateSchema()
    {
        using var context = new SampleDbContext();
        return EntityJsonSchemaGenerator.Generate(Module, context.Model);
    }

    private static JsonObject Parse()
        => (JsonObject)JsonNode.Parse(GenerateSchema())!;

    /// <summary>
    /// Resolves a path of object keys under the given node; every hop must be
    /// an object (this is what the generator emits).
    /// </summary>
    private static JsonNode At(JsonNode node, params string[] path)
    {
        var current = node;
        foreach (var segment in path)
        {
            current = ((JsonObject)current)[segment]!;
        }

        return current;
    }

    [Fact]
    public void Generate_ProducesDraft202012DocumentWithModuleMetadata()
    {
        var schema = Parse();

        Assert.Equal("https://json-schema.org/draft/2020-12/schema",
            At(schema, "$schema").GetValue<string>());
        Assert.Equal("https://docs.erplight.org/schemas/test.json",
            At(schema, "$id").GetValue<string>());
        Assert.Equal("test module schema", At(schema, "title").GetValue<string>());
        Assert.Equal("object", At(schema, "type").GetValue<string>());
    }

    [Fact]
    public void Generate_DefinesEveryEntityTypeAndItsEntitySet()
    {
        var schema = Parse();

        var definitions = (JsonObject)schema["$defs"]!;
        Assert.NotNull(definitions["SampleCustomer"]);
        Assert.NotNull(definitions["SampleCategory"]);

        var properties = (JsonObject)schema["properties"]!;
        Assert.NotNull(properties["sampleCustomers"]);
        Assert.NotNull(properties["sampleCategories"]);

        Assert.Equal("#/$defs/SampleCustomer",
            At(schema, "properties", "sampleCustomers", "items", "$ref").GetValue<string>());
        Assert.Equal("#/$defs/SampleCategory",
            At(schema, "properties", "sampleCategories", "items", "$ref").GetValue<string>());
    }

    [Fact]
    public void Generate_MapsClrTypesToJsonTypesAndConstraints()
    {
        var schema = Parse();

        Assert.Equal("string",
            At(schema, "$defs", "SampleCustomer", "properties", "Id", "type").GetValue<string>());
        Assert.Equal("uuid",
            At(schema, "$defs", "SampleCustomer", "properties", "Id", "format").GetValue<string>());

        Assert.Equal("string",
            At(schema, "$defs", "SampleCustomer", "properties", "Name", "type").GetValue<string>());
        Assert.Equal(120,
            At(schema, "$defs", "SampleCustomer", "properties", "Name", "maxLength").GetValue<int>());

        Assert.Equal("string",
            At(schema, "$defs", "SampleCustomer", "properties", "Email", "type").GetValue<string>());
        Assert.Equal(200,
            At(schema, "$defs", "SampleCustomer", "properties", "Email", "maxLength").GetValue<int>());

        Assert.Equal("integer",
            At(schema, "$defs", "SampleCustomer", "properties", "Quantity", "type").GetValue<string>());
        Assert.Equal("number",
            At(schema, "$defs", "SampleCustomer", "properties", "Balance", "type").GetValue<string>());
        Assert.Equal("boolean",
            At(schema, "$defs", "SampleCustomer", "properties", "Active", "type").GetValue<string>());
        Assert.Equal("string",
            At(schema, "$defs", "SampleCustomer", "properties", "CreatedAt", "type").GetValue<string>());
        Assert.Equal("date-time",
            At(schema, "$defs", "SampleCustomer", "properties", "CreatedAt", "format").GetValue<string>());

        Assert.Equal("string",
            At(schema, "$defs", "SampleCustomer", "properties", "Status", "type").GetValue<string>());
        var enumValues = ((JsonArray)At(schema, "$defs", "SampleCustomer", "properties", "Status", "enum"))
            .Select(node => node!.GetValue<string>())
            .ToArray();
        Assert.Equal(new[] { "Open", "Shipped", "Closed" }, enumValues);
    }

    [Fact]
    public void Generate_MarksNotNullColumnsRequired_OmitsKeysAndNullableColumns()
    {
        var schema = Parse();

        var required = ((JsonArray)At(schema, "$defs", "SampleCustomer", "required"))
            .Select(node => node!.GetValue<string>())
            .ToArray();

        // NOT NULL, client-set columns mirror the database as required.
        Assert.Contains("Name", required);
        Assert.Contains("Quantity", required);
        Assert.Contains("Balance", required);
        Assert.Contains("Active", required);
        Assert.Contains("CreatedAt", required);
        Assert.Contains("Status", required);
        Assert.Contains("CategoryId", required);

        // Primary keys are store-identified; nullable columns are optional.
        Assert.DoesNotContain("Id", required);
        Assert.DoesNotContain("Email", required);
    }

    [Fact]
    public void Generate_AnnotatesForeignKeyColumns()
    {
        var schema = Parse();

        Assert.Equal("Foreign key to SampleCategory.",
            At(schema, "$defs", "SampleCustomer", "properties", "CategoryId", "description")
                .GetValue<string>());
    }

    [Fact]
    public void Generate_ThrowsOnNullModuleOrNullModel()
    {
        using var context = new SampleDbContext();

        Assert.Throws<ArgumentNullException>(
            () => EntityJsonSchemaGenerator.Generate(null!, context.Model));
        Assert.Throws<ArgumentNullException>(
            () => EntityJsonSchemaGenerator.Generate(Module, null!));
    }
}

/// <summary>Sample order status used for the enum mapping test.</summary>
public enum SampleStatus
{
    Open,
    Shipped,
    Closed
}

/// <summary>Sample entity covering the CLR types the generator maps.</summary>
public class SampleCustomer
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public int Quantity { get; set; }
    public decimal Balance { get; set; }
    public bool Active { get; set; }
    public DateTime CreatedAt { get; set; }
    public SampleStatus Status { get; set; }
    public Guid CategoryId { get; set; }
}

/// <summary>Sample principal entity for the foreign-key annotation test.</summary>
public class SampleCategory
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// Minimal Npgsql-mapped context: model building only, no connection is
/// ever opened (the generator reads metadata only).
/// </summary>
public class SampleDbContext : DbContext
{
    public DbSet<SampleCustomer> Customers => Set<SampleCustomer>();
    public DbSet<SampleCategory> Categories => Set<SampleCategory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SampleCustomer>(entity =>
        {
            entity.Property(customer => customer.Name).HasMaxLength(120);
            entity.Property(customer => customer.Email).HasMaxLength(200);
            entity.HasOne<SampleCategory>()
                .WithMany()
                .HasForeignKey(customer => customer.CategoryId);
        });

        modelBuilder.Entity<SampleCategory>(entity =>
            entity.Property(category => category.Name).HasMaxLength(60));
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            optionsBuilder.UseNpgsql("Host=localhost;Database=erplight_sharedkernel_schema_tests");
        }
    }
}
