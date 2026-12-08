using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using DevelApp.RuntimePluggableClassFactory;
using DevelApp.Utility.Model;
using ERP.Host.Services;
using ERP.Host.Services.Jobs;
using ERP.SharedKernel.Contracts;
using ERP.SharedKernel.Events;
using ERP.SharedKernel.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Quartz;
using IJobExecutionContext = ERP.SharedKernel.Jobs.IJobExecutionContext;

namespace ERP.Host.Tests;

/// <summary>
/// PRT-3 (#48) regression tests for the critical business workflows, at
/// host level: the order lifecycle (plugin endpoint -> domain event -> all
/// cross-plugin handlers, with auth and correlation id), the inventory
/// reorder timed job (Quartz fire -> job ledger row -> dispatcher ->
/// executor) and finance dunning (cron fire -> ledger -> executor ->
/// dunning domain event). These lock in the host-side contracts the
/// plugin modules rely on (TDS v2.0 §4.6/§4.7, milestones M8/M12).
/// </summary>
public class CriticalWorkflowRegressionTests
{
    private const string TestJwtKey = "prt3-workflow-test-signing-key-0123456789abcdef";
    private const string TestIssuer = "https://prt3-test.erplight.local";

    public sealed record OrderRequest(string OrderId, string Sku, int Quantity);

    private sealed class OrderPlaced : DomainEvent
    {
        public string OrderId { get; init; } = string.Empty;
        public string Sku { get; init; } = string.Empty;
        public int Quantity { get; init; }
    }

    private sealed class DunningNoticeIssued : DomainEvent
    {
        public string CustomerId { get; init; } = string.Empty;
        public int Level { get; init; }
    }

    private sealed class WorkflowRecorder
    {
        public List<string> Entries { get; } = new();
    }

    private sealed class InventoryReservationHandler : IEventHandler<OrderPlaced>
    {
        private readonly WorkflowRecorder _recorder;

        public InventoryReservationHandler(WorkflowRecorder recorder)
        {
            _recorder = recorder;
        }

        public Task HandleAsync(OrderPlaced domainEvent)
        {
            _recorder.Entries.Add($"reserved:{domainEvent.Sku}x{domainEvent.Quantity}");
            return Task.CompletedTask;
        }
    }

    private sealed class FinanceInvoiceHandler : IEventHandler<OrderPlaced>
    {
        private readonly WorkflowRecorder _recorder;

        public FinanceInvoiceHandler(WorkflowRecorder recorder)
        {
            _recorder = recorder;
        }

        public Task HandleAsync(OrderPlaced domainEvent)
        {
            _recorder.Entries.Add($"invoice:{domainEvent.OrderId}");
            return Task.CompletedTask;
        }
    }

    private sealed class FailingOrderHandler : IEventHandler<OrderPlaced>
    {
        public Task HandleAsync(OrderPlaced domainEvent)
            => Task.FromException(new InvalidOperationException("finance backend down"));
    }

    private sealed class DunningNoticeHandler : IEventHandler<DunningNoticeIssued>
    {
        private readonly WorkflowRecorder _recorder;

        public DunningNoticeHandler(WorkflowRecorder recorder)
        {
            _recorder = recorder;
        }

        public Task HandleAsync(DunningNoticeIssued domainEvent)
        {
            _recorder.Entries.Add($"dunning:{domainEvent.CustomerId}:L{domainEvent.Level}");
            return Task.CompletedTask;
        }
    }

    private sealed class OrdersTestPlugin : IPluginModule, IEndpointContributor
    {
        public IdentifierString Name => "OrdersTestPlugin";
        public NamespaceString Module => "ErpLightTests";
        public string? Description => "PRT-3 fake orders plugin contributing the order endpoint";
        public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);
        public string ModuleId => "orders";
        public string DisplayName => "Orders Test Plugin";

        public void ConfigureServices(IServiceCollection services) { }
        public void Configure(IApplicationBuilder app) { }
        public Task InitializeAsync(IServiceProvider serviceProvider) => Task.CompletedTask;
        public Task ShutdownAsync() => Task.CompletedTask;
        public Task<HealthStatus> CheckHealthAsync() => Task.FromResult(HealthStatus.Healthy);

        public void MapEndpoints(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPost("/place", async (HttpContext http) =>
            {
                var request = await http.Request.ReadFromJsonAsync<OrderRequest>();
                if (request is null || string.IsNullOrWhiteSpace(request.OrderId))
                {
                    return Results.BadRequest(new { error = "orderId is required" });
                }

                var publisher = http.RequestServices.GetRequiredService<IEventPublisher>();
                await publisher.PublishAsync(new OrderPlaced
                {
                    OrderId = request.OrderId,
                    Sku = request.Sku,
                    Quantity = request.Quantity
                });

                return Results.Json(
                    new { orderId = request.OrderId, status = "placed" },
                    statusCode: StatusCodes.Status201Created);
            });
        }
    }

    private sealed class FakePluginManager : PluginManager
    {
        private readonly IReadOnlyList<IPluginModule> _plugins;

        public FakePluginManager(IReadOnlyList<IPluginModule> plugins)
            : base(
                NullLogger<PluginManager>.Instance,
                new ServiceCollection().BuildServiceProvider(),
                new ConfigurationBuilder().Build())
        {
            _plugins = plugins;
        }

        public override IReadOnlyList<IPluginModule> LoadedPlugins => _plugins;
    }

    private static WebApplicationFactory<Program> CreateFactory(WorkflowRecorder recorder) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Jwt:Key"] = TestJwtKey,
                    ["Jwt:Issuer"] = TestIssuer,
                    ["Jwt:Audience"] = TestIssuer
                });
            });
            host.ConfigureServices(services =>
            {
                services.RemoveAll<PluginManager>();
                services.AddSingleton<PluginManager>(
                    new FakePluginManager(new IPluginModule[] { new OrdersTestPlugin() }));
                services.AddSingleton(recorder);
                services.AddScoped<IEventHandler<OrderPlaced>, InventoryReservationHandler>();
                services.AddScoped<IEventHandler<OrderPlaced>, FinanceInvoiceHandler>();
            });
        });

    private static string CreateBearerToken()
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtKey));
        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestIssuer,
            claims: new[] { new Claim(ClaimTypes.NameIdentifier, "prt3-test-user") },
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task OrderLifecycle_AuthenticatedPlaceOrder_RoutesEventToAllPluginHandlers()
    {
        // Arrange
        var recorder = new WorkflowRecorder();
        using var factory = CreateFactory(recorder);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateBearerToken());
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "corr-prt3-order-1");

        // Act
        var response = await client.PostAsJsonAsync(
            "/api/orders/place", new OrderRequest("ORD-1001", "SKU-42", 3));

        // Assert: 201, both cross-plugin handlers ran, correlation id echoed
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("reserved:SKU-42x3", recorder.Entries);
        Assert.Contains("invoice:ORD-1001", recorder.Entries);
        Assert.True(response.Headers.TryGetValues("X-Correlation-ID", out var values));
        Assert.Equal("corr-prt3-order-1", Assert.Single(values));
    }

    [Fact]
    public async Task OrderLifecycle_AnonymousPlaceOrder_IsRejectedAndPublishesNothing()
    {
        // Arrange
        var recorder = new WorkflowRecorder();
        using var factory = CreateFactory(recorder);
        using var client = factory.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync(
            "/api/orders/place", new OrderRequest("ORD-1002", "SKU-42", 1));

        // Assert: the Plugin-orders policy blocks anonymous callers (401, not 404)
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(recorder.Entries);
    }

    [Fact]
    public async Task OrderLifecycle_OneHandlerFails_HealthyHandlersStillRunAndPublishThrows()
    {
        // Arrange: a failing finance-side handler must not hide the
        // inventory-side effect, and the publish must surface the failure.
        var recorder = new WorkflowRecorder();
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        services.AddScoped<IEventHandler<OrderPlaced>, InventoryReservationHandler>();
        services.AddScoped<IEventHandler<OrderPlaced>, FailingOrderHandler>();
        var provider = services.BuildServiceProvider();
        var publisher = new EventPublisher(
            provider, NullLogger<EventPublisher>.Instance, Mock.Of<ICorrelationIdService>());

        // Act + Assert
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => publisher.PublishAsync(
            new OrderPlaced { OrderId = "ORD-1003", Sku = "SKU-1", Quantity = 1 }));

        Assert.Contains("reserved:SKU-1x1", recorder.Entries);
    }

    private sealed class ScriptedJobStore : IJobStore
    {
        private readonly List<Job> _batch = new();

        public List<Job> Enqueued { get; } = new();

        public List<(Job Job, bool Success, string? ReturnedJobData, string? Message)> Outcomes { get; } = new();

        public void ScriptNextBatch(params Job[] jobs)
        {
            _batch.Clear();
            _batch.AddRange(jobs);
        }

        public Task EnqueueAsync(Job job, CancellationToken cancellationToken = default)
        {
            Enqueued.Add(job);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Job>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Job>>(_batch.Take(maxBatchSize).ToList());

        public Task MarkOutcomeAsync(Job job, bool success, string? returnedJobData, string? message, TimeSpan duration, CancellationToken cancellationToken = default)
        {
            Outcomes.Add((job, success, returnedJobData, message));
            return Task.CompletedTask;
        }

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private sealed class InventoryReorderExecutor : IJobExecutor
    {
        public List<string> ReceivedJobData { get; } = new();

        public IdentifierString Name => "InventoryReorderPoint";
        public NamespaceString Module => "ErpLightTests";
        public string Description => "PRT-3 fake reorder executor";
        public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);

        public (bool success, string returnedJobData, string error) ExecuteJob(
            IJobExecutionContext jobExecutionContext, string jobData)
        {
            ReceivedJobData.Add(jobData);
            jobExecutionContext.Log.Add("reorder evaluated");
            return (true, "{\"reordered\":2}", string.Empty);
        }
    }

    private sealed class FinanceDunningExecutor : IJobExecutor
    {
        private readonly IEventPublisher _publisher;

        public FinanceDunningExecutor(IEventPublisher publisher)
        {
            _publisher = publisher;
        }

        public IdentifierString Name => "FinanceDunning";
        public NamespaceString Module => "ErpLightTests";
        public string Description => "PRT-3 fake dunning executor";
        public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);

        public (bool success, string returnedJobData, string error) ExecuteJob(
            IJobExecutionContext jobExecutionContext, string jobData)
        {
            // The executor contract is synchronous; the fake blocks on the
            // async publish to model the event the real dunning job emits.
            _publisher.PublishAsync(new DunningNoticeIssued { CustomerId = "CUST-7", Level = 1 })
                .GetAwaiter().GetResult();
            jobExecutionContext.Log.Add("dunning notice issued");
            return (true, "{\"notices\":1}", string.Empty);
        }
    }

    private static Mock<Quartz.IJobExecutionContext> CreateQuartzContext(
        JobDataMap map, string triggerName, DateTimeOffset? nextFireAtUtc)
    {
        var trigger = new Mock<ITrigger>();
        trigger.Setup(t => t.Key).Returns(new TriggerKey(triggerName));
        trigger.Setup(t => t.GetNextFireTimeUtc()).Returns(nextFireAtUtc);

        var context = new Mock<Quartz.IJobExecutionContext>();
        context.Setup(c => c.MergedJobDataMap).Returns(map);
        context.Setup(c => c.Trigger).Returns(trigger.Object);
        context.Setup(c => c.CancellationToken).Returns(CancellationToken.None);
        return context;
    }

    private static JobDataMap MergedMapOf(IJobDetail detail)
    {
        var map = new JobDataMap();
        foreach (var pair in detail.JobDataMap)
        {
            map.Put(pair.Key, pair.Value);
        }

        return map;
    }

    [Fact]
    public async Task InventoryReorder_ScheduleFire_EmitsLedgerRowThenDispatchesToExecutor()
    {
        // Arrange: the configured interval schedule -> the Quartz job
        // detail carries the executor identity and schedule metadata.
        var schedule = new JobScheduleOptions
        {
            Name = "reorder",
            JobExecutor = "InventoryReorderPoint",
            IntervalSeconds = 900,
            JobData = "{\"warehouse\":\"DK-1\"}"
        };
        var detail = QuartzJobScheduler.BuildJobDetail(schedule);
        var nextFire = new DateTimeOffset(2026, 12, 9, 0, 15, 0, TimeSpan.Zero);

        var store = new ScriptedJobStore();
        var services = new ServiceCollection();
        services.AddSingleton<IJobStore>(store);
        await using var provider = services.BuildServiceProvider();
        var emissionJob = new QuartzEmissionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<QuartzEmissionJob>.Instance);

        // Act: the Quartz fire emits exactly one pending ledger row.
        await emissionJob.Execute(
            CreateQuartzContext(MergedMapOf(detail), "reorder.trigger", nextFire).Object);

        var job = Assert.Single(store.Enqueued);
        Assert.Equal("InventoryReorderPoint", job.JobExecutor);
        Assert.Equal(JobStatus.Pending, job.JobStatus);
        Assert.Equal(QuartzEmissionJob.EmittedBy, job.EmittedBy);
        Assert.Equal("reorder.trigger", job.TriggerId);
        Assert.Equal("interval:900s", job.TriggerExpression);
        Assert.Equal("{\"warehouse\":\"DK-1\"}", job.JobData);
        Assert.Equal(nextFire.UtcDateTime, job.NextFireAtUtc);
        Assert.False(string.IsNullOrEmpty(job.CorrelationId));

        // Act: the dispatcher claims the row and runs the plugin executor.
        var executor = new InventoryReorderExecutor();
        var dispatchServices = new ServiceCollection();
        dispatchServices.AddSingleton<IJobStore>(store);
        dispatchServices.AddSingleton<IJobExecutor>(executor);
        dispatchServices.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        dispatchServices.AddErpLightJobs(options => options.Enabled = true);
        await using var dispatchProvider = dispatchServices.BuildServiceProvider();
        store.ScriptNextBatch(job);

        var executed = await dispatchProvider.GetRequiredService<JobDispatcher>().DispatchDueOnceAsync();

        // Assert: the executor ran with the emitted payload, outcome recorded.
        Assert.Equal(1, executed);
        Assert.Equal("{\"warehouse\":\"DK-1\"}", Assert.Single(executor.ReceivedJobData));
        var outcome = Assert.Single(store.Outcomes);
        Assert.Same(job, outcome.Job);
        Assert.True(outcome.Success);
        Assert.Equal("{\"reordered\":2}", outcome.ReturnedJobData);
        Assert.Equal("reorder evaluated", outcome.Message);
    }

    [Fact]
    public async Task FinanceDunning_CronFire_EmitsRowDispatchesExecutorAndPublishesDunningEvent()
    {
        // Arrange: the nightly cron schedule -> Quartz job detail for FinanceDunning.
        var schedule = new JobScheduleOptions
        {
            Name = "dunning-nightly",
            JobExecutor = "FinanceDunning",
            CronExpression = "0 0 2 * * ?",
            JobData = "{\"level\":1}"
        };
        var detail = QuartzJobScheduler.BuildJobDetail(schedule);

        var store = new ScriptedJobStore();
        var recorder = new WorkflowRecorder();
        var services = new ServiceCollection();
        services.AddSingleton<IJobStore>(store);
        services.AddSingleton(recorder);
        services.AddScoped<IEventHandler<DunningNoticeIssued>, DunningNoticeHandler>();
        services.AddSingleton<IEventPublisher, EventPublisher>();
        services.AddSingleton(Mock.Of<ICorrelationIdService>());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        await using var provider = services.BuildServiceProvider();

        var emissionJob = new QuartzEmissionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<QuartzEmissionJob>.Instance);
        var nextFire = new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero);

        // Act: the cron fire emits one pending row carrying the cron expression.
        await emissionJob.Execute(
            CreateQuartzContext(MergedMapOf(detail), "dunning-nightly.trigger", nextFire).Object);

        var job = Assert.Single(store.Enqueued);
        Assert.Equal("FinanceDunning", job.JobExecutor);
        Assert.Equal("0 0 2 * * ?", job.TriggerExpression);

        // Act: dispatch runs the dunning executor, which publishes the
        // DunningNoticeIssued domain event to the registered handler.
        var dispatchServices = new ServiceCollection();
        dispatchServices.AddSingleton<IJobStore>(store);
        dispatchServices.AddSingleton<IJobExecutor>(
            new FinanceDunningExecutor(provider.GetRequiredService<IEventPublisher>()));
        dispatchServices.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        dispatchServices.AddErpLightJobs();
        await using var dispatchProvider = dispatchServices.BuildServiceProvider();
        store.ScriptNextBatch(job);

        var executed = await dispatchProvider.GetRequiredService<JobDispatcher>().DispatchDueOnceAsync();

        // Assert: outcome recorded and the dunning event reached its handler.
        Assert.Equal(1, executed);
        Assert.True(Assert.Single(store.Outcomes).Success);
        Assert.Contains("dunning:CUST-7:L1", recorder.Entries);
    }
}
