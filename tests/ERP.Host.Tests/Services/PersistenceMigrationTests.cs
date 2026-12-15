using ERP.Host.Data;
using ERP.Host.Services.Persistence;
using ERP.SharedKernel.Contracts;
using ERP.SharedKernel.Events.Outbox;
using ERP.SharedKernel.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for PersistenceMigrationService (TDS v2.0 §4.3, milestone M4;
/// outbox migration TDS §4.6, milestone M8; schema registry migration TDS
/// v3.0 §4.3, milestone M15; modeling primitives migration TDS v3.0
/// section 6, milestone M16; compliance pack migration TDS v3.0 section 10,
/// milestone M18).
/// </summary>
public class PersistenceMigrationTests
{
    public class TestPluginContext : DbContext
    {
        public TestPluginContext(DbContextOptions<TestPluginContext> options) : base(options) { }
    }

    public interface IDataModulePlugin : IPluginModule, IDataModule { }

    private static PersistenceMigrationService CreateService(IServiceProvider provider)
        => new(provider, NullLogger<PersistenceMigrationService>.Instance);

    private static DbContextOptions<T> InMemoryOptions<T>(string name) where T : DbContext
        => new DbContextOptionsBuilder<T>()
            .UseInMemoryDatabase(name)
            .Options;

    [Fact]
    public void GetLockName_IsDeterministicPerContextType()
    {
        using var ctx1 = new TestPluginContext(InMemoryOptions<TestPluginContext>("a"));
        using var ctx2 = new TestPluginContext(InMemoryOptions<TestPluginContext>("b"));
        using var host = new ApplicationDbContext(InMemoryOptions<ApplicationDbContext>("h"));

        Assert.Equal(PersistenceMigrationService.GetLockName(ctx1), PersistenceMigrationService.GetLockName(ctx2));
        Assert.NotEqual(PersistenceMigrationService.GetLockName(ctx1), PersistenceMigrationService.GetLockName(host));
        Assert.Contains("erplight-migrations:", PersistenceMigrationService.GetLockName(ctx1));
    }

    [Fact]
    public void HasMigrations_ReturnsFalse_ForInMemory()
    {
        using var ctx = new TestPluginContext(InMemoryOptions<TestPluginContext>("inmem"));
        Assert.False(PersistenceMigrationService.HasMigrations(ctx));
    }

    [Fact]
    public void HasMigrations_ReturnsFalse_ForNpgsqlWithoutMigrations()
    {
        var options = new DbContextOptionsBuilder<TestPluginContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Username=u;Password=p;Timeout=1")
            .Options;
        using var ctx = new TestPluginContext(options);
        Assert.False(PersistenceMigrationService.HasMigrations(ctx));
    }

    [Fact]
    public async Task MigrateAsync_EnsureCreatedPath_IsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddDbContext<TestPluginContext>(o => o.UseInMemoryDatabase("ensure-created"));
        var provider = services.BuildServiceProvider();
        var migrator = CreateService(provider);

        await using var scope = provider.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TestPluginContext>();
        await migrator.MigrateAsync(ctx);
        await migrator.MigrateAsync(ctx);

        Assert.True(await ctx.Database.CanConnectAsync());
    }

    [Fact]
    public async Task MigrateAllAsync_MigratesHostOutboxAndPluginDataModules()
    {
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase("host-db"));
        services.AddDbContext<OutboxDbContext>(o => o.UseInMemoryDatabase("outbox-db"));
        services.AddDbContext<JobDbContext>(o => o.UseInMemoryDatabase("jobs-db"));
        services.AddDbContext<SchemaRegistryDbContext>(o => o.UseInMemoryDatabase("schema-registry-db"));
        services.AddDbContext<ModelingDbContext>(o => o.UseInMemoryDatabase("modeling-db"));
        services.AddDbContext<ComplianceDbContext>(o => o.UseInMemoryDatabase("compliance-db"));
        services.AddDbContext<TestPluginContext>(o => o.UseInMemoryDatabase("plugin-db"));
        var provider = services.BuildServiceProvider();
        var migrator = CreateService(provider);

        var plugin = new Mock<IDataModulePlugin>();
        plugin.SetupGet(p => p.ModuleId).Returns("TestPlugin");
        plugin.SetupGet(p => p.Schema).Returns("testplugin");
        plugin.SetupGet(p => p.DbContextType).Returns(typeof(TestPluginContext));
        plugin.SetupGet(p => p.MigrationsAssembly).Returns((string?)null);

        await migrator.MigrateAllAsync(new[] { plugin.Object });

        await using var scope = provider.CreateAsyncScope();
        Assert.True(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.IsInMemory());
        Assert.True(scope.ServiceProvider.GetRequiredService<OutboxDbContext>().Database.IsInMemory());
        Assert.True(scope.ServiceProvider.GetRequiredService<JobDbContext>().Database.IsInMemory());
        Assert.True(scope.ServiceProvider.GetRequiredService<SchemaRegistryDbContext>().Database.IsInMemory());
        Assert.True(scope.ServiceProvider.GetRequiredService<ModelingDbContext>().Database.IsInMemory());
        Assert.True(scope.ServiceProvider.GetRequiredService<ComplianceDbContext>().Database.IsInMemory());
        Assert.True(scope.ServiceProvider.GetRequiredService<TestPluginContext>().Database.IsInMemory());
    }

    [Fact]
    public async Task MigrateAsync_FailsFast_WhenDatabaseUnreachable()
    {
        var options = new DbContextOptionsBuilder<TestPluginContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Username=u;Password=p;Timeout=2")
            .Options;
        using var ctx = new TestPluginContext(options);
        var migrator = CreateService(new ServiceCollection().BuildServiceProvider());

        await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(ctx));
    }
}
