using System.Diagnostics;
using ERP.Host.Services;
using ERP.SharedKernel.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.Measurements.Suites;

/// <summary>
/// Issue #6 item 3: in-process event dispatch latency and throughput of the
/// host EventPublisher with DI-resolved IEventHandler subscribers, sequential
/// and under parallel load, plus handler error isolation.
/// </summary>
public class EventBusSuite : IMeasurementSuite
{
    public string Name => "event-bus";

    private sealed class BenchEvent : DomainEvent
    {
        public int Payload { get; set; }
    }

    private sealed class BenchHandler : IEventHandler<BenchEvent>
    {
        public static long Count;

        public Task HandleAsync(BenchEvent domainEvent)
        {
            Interlocked.Increment(ref Count);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingBenchHandler : IEventHandler<BenchEvent>
    {
        public Task HandleAsync(BenchEvent domainEvent) => throw new InvalidOperationException("BenchHandler: deliberate handler failure");
    }

    private sealed class BenchCorrelationIdService : ICorrelationIdService
    {
        public string? CurrentCorrelationId => "bench-correlation";
    }

    public async Task<object> RunAsync(bool quick)
    {
        var scenarios = new List<object>
        {
            await LatencyScenarioAsync(handlerCount: 1, quick),
            await LatencyScenarioAsync(handlerCount: 4, quick),
            await ThroughputScenarioAsync(quick),
            await ParallelLoadScenarioAsync(quick),
            await HandlerErrorIsolationScenarioAsync()
        };

        return new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["description"] = "In-process event dispatch over the host EventPublisher with DI-resolved handlers. Latency per publish (1 and 4 handlers), sequential throughput, parallel-load throughput, and a throwing-handler isolation check. The PostgreSQL outbox leg is out of scope for this suite.",
            ["scenarios"] = scenarios
        };
    }

    private static EventPublisher CreatePublisher(IServiceProvider rootProvider)
    {
        return new EventPublisher(rootProvider, NullLogger<EventPublisher>.Instance, new BenchCorrelationIdService());
    }

    private static ServiceProvider BuildProvider(int goodHandlers, bool includeThrowing)
    {
        var services = new ServiceCollection();
        for (var i = 0; i < goodHandlers; i++)
        {
            services.AddTransient<IEventHandler<BenchEvent>, BenchHandler>();
        }
        if (includeThrowing)
        {
            services.AddTransient<IEventHandler<BenchEvent>, ThrowingBenchHandler>();
        }
        return services.BuildServiceProvider();
    }

    private static async Task<object> LatencyScenarioAsync(int handlerCount, bool quick)
    {
        using var provider = BuildProvider(handlerCount, includeThrowing: false);
        var publisher = CreatePublisher(provider);
        var warmup = quick ? 100 : 300;
        var samples = quick ? 200 : 1000;

        for (var i = 0; i < warmup; i++)
        {
            await publisher.PublishAsync(new BenchEvent { Payload = i });
        }

        var latenciesMicros = new List<double>();
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < samples; i++)
        {
            stopwatch.Restart();
            await publisher.PublishAsync(new BenchEvent { Payload = i });
            latenciesMicros.Add(stopwatch.Elapsed.TotalMicroseconds);
        }

        return new Dictionary<string, object?>
        {
            ["scenario"] = "dispatch-latency-" + handlerCount + "-handlers",
            ["publishes"] = samples,
            ["latencyMicros"] = Stats.Summarize(latenciesMicros),
            ["rawFirst50Micros"] = latenciesMicros.Take(50).Select(Stats.Round).ToList()
        };
    }

    private static async Task<object> ThroughputScenarioAsync(bool quick)
    {
        using var provider = BuildProvider(4, includeThrowing: false);
        var publisher = CreatePublisher(provider);
        var publishesPerRun = quick ? 5000 : 20000;
        var runs = quick ? 1 : 3;

        for (var i = 0; i < 200; i++)
        {
            await publisher.PublishAsync(new BenchEvent { Payload = i });
        }

        var perRun = new List<object>();
        for (var run = 1; run <= runs; run++)
        {
            var stopwatch = Stopwatch.StartNew();
            for (var i = 0; i < publishesPerRun; i++)
            {
                await publisher.PublishAsync(new BenchEvent { Payload = i });
            }
            stopwatch.Stop();
            perRun.Add(new Dictionary<string, object?>
            {
                ["run"] = run,
                ["publishes"] = publishesPerRun,
                ["totalMs"] = Stats.Round(stopwatch.Elapsed.TotalMilliseconds),
                ["eventsPerSecond"] = Stats.Round(publishesPerRun / stopwatch.Elapsed.TotalSeconds)
            });
        }

        return new Dictionary<string, object?>
        {
            ["scenario"] = "sequential-throughput",
            ["handlers"] = 4,
            ["runs"] = perRun
        };
    }

    private static async Task<object> ParallelLoadScenarioAsync(bool quick)
    {
        using var provider = BuildProvider(4, includeThrowing: false);
        var publisher = CreatePublisher(provider);
        var publishers = quick ? 2 : 4;
        var publishesPerTask = quick ? 1000 : 5000;

        Interlocked.Exchange(ref BenchHandler.Count, 0);
        var stopwatch = Stopwatch.StartNew();
        var tasks = new List<Task>();
        for (var p = 0; p < publishers; p++)
        {
            var offset = p;
            tasks.Add(Task.Run(async () =>
            {
                for (var i = 0; i < publishesPerTask; i++)
                {
                    await publisher.PublishAsync(new BenchEvent { Payload = offset * 1000000 + i });
                }
            }));
        }
        await Task.WhenAll(tasks);
        stopwatch.Stop();
        var delivered = Interlocked.Read(ref BenchHandler.Count);
        var expected = 4L * publishers * publishesPerTask;

        return new Dictionary<string, object?>
        {
            ["scenario"] = "parallel-load-throughput",
            ["handlers"] = 4,
            ["concurrentPublishers"] = publishers,
            ["publishesPerPublisher"] = publishesPerTask,
            ["totalPublishes"] = publishers * publishesPerTask,
            ["handlerDeliveries"] = delivered,
            ["deliveriesMatchExpected"] = delivered == expected,
            ["totalMs"] = Stats.Round(stopwatch.Elapsed.TotalMilliseconds),
            ["eventsPerSecond"] = Stats.Round((publishers * publishesPerTask) / stopwatch.Elapsed.TotalSeconds)
        };
    }

    private static async Task<object> HandlerErrorIsolationScenarioAsync()
    {
        using var provider = BuildProvider(3, includeThrowing: true);
        var publisher = CreatePublisher(provider);
        Interlocked.Exchange(ref BenchHandler.Count, 0);

        var publisherThrew = false;
        try
        {
            for (var i = 0; i < 100; i++)
            {
                await publisher.PublishAsync(new BenchEvent { Payload = i });
            }
        }
        catch
        {
            publisherThrew = true;
        }
        var delivered = Interlocked.Read(ref BenchHandler.Count);

        return new Dictionary<string, object?>
        {
            ["scenario"] = "handler-error-isolation",
            ["handlers"] = "3 good + 1 throwing",
            ["publishes"] = 100,
            ["publisherThrew"] = publisherThrew,
            ["goodHandlerDeliveries"] = delivered,
            ["expectedGoodHandlerDeliveries"] = 300,
            ["goodHandlersUnaffected"] = delivered == 300
        };
    }
}
