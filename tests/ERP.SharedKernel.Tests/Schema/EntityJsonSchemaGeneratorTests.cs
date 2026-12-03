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

    [Fact]
    public void Generate_ProducesDraft202012DocumentWithModuleMetadata()
    {
        var schema = JsonNode.Parse(GenerateSchema())!;

        Assert.Equal("https://json-schema.org/draft/2020-12/schema",
            schema["$schema"]!.GetValue<string>());
        Assert.Equal("https://docs.erplight.org/schemas/test.json",
            schema["$id"]!.GetValue<string>());
        Assert.Equal("test module schema", schema["title"]!.GetValue<string>());
        Assert.Equal("object", schema["type"]!.GetValue<string>());
    }

    [Fact]
    public void Generate_DefinesEveryEntityTypeAndItsEntitySet()
    {
        var schema = JsonNode.Parse(GenerateSchema())!;

        var definitions = (JsonObject)schema["$defs"]!;
        Assert.True(definitions.ContainsKey("SampleCustomer"));
        Assert.True(definitions.ContainsKey("SampleCategory"));

        var properties = (JsonObject)schema["properties"]!;
        Assert.Contains("sampleCustomers", (IDictionary<string, JsonNode?>)properties);
        Assert.Equal("#/$defs/SampleCustomer",
            schema["properties"]!["sampleCustomers"]!["items"]!["$ref"]!.GetValue<string>());
        Assert.Equal("#/$defs/SampleCategory",
            schema["properties"]!["sampleCategories"]!["items"]!["$ref"]!.GetValue<string>());
    }

    [Fact]
    public void Generate_MapsClrTypesToJsonTypesAndConstraints()
    {
        var schema = JsonNode.Parse(GenerateSchema())!;
        var customer = schema["$defs"]!["SampleCustomer"]!["properties"]!;

        Assert.Equal("string", customer["Id"]!["type"]!.GetValue<string>());
        Assert.Equal("uuid", customer["Id"]!["format"]!.GetValue<string>());

        Assert.Equal("string", customer["Name"]!["type"]!.GetValue<string>());
        Assert.Equal(120, customer["Name"]!["maxLength"]!.GetValue<int>());

        Assert.Equal("string", customer["Email"]!["type"]!.GetValue<string>());
        Assert.Equal(200, customer["Email"]!["maxLength"]!.GetValue<int>());

        Assert.Equal("integer", customer["Quantity"]!["type"]!.GetValue<string>());
        Assert.Equal("number", customer["Balance"]!["type"]!.GetValue<string>());
        Assert.Equal("boolean", customer["Active"]!["type"]!.GetValue<string>());
        Assert.Equal("string", customer["CreatedAt"]!["type"]!.GetValue<string>());
        Assert.Equal("date-time", customer["CreatedAt"]!["format"]!.GetValue<string>());

        Assert.Equal("string", customer["Status"]!["type"]!.GetValue<string>());
        var enumValues = ((JsonArray)customer["Status"]!["enum"]!)
            .Select(node => node!.GetValue<string>())
            .ToArray();
        Assert.Equal(new[] { "Open", "Shipped", "Closed" }, enumValues);
    }

    [Fact]
    public void Generate_MarksNotNullColumnsRequired_OmitsKeysAndNullableColumns()
    {
        var schema = JsonNode.Parse(GenerateSchema())!;

        var required = ((JsonArray)schema["$defs"]!["SampleCustomer"]!["required"]!)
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
        var schema = JsonNode.Parse(GenerateSchema())!;

        Assert.Equal("Foreign key to SampleCategory.",
            schema["$defs"]!["SampleCustomer"]!["properties"]!["CategoryId"]!["description"]!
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
