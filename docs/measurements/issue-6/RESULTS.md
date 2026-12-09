# Issue 6 measurement results: 2026-12-09 full run (run 17, RPCF 2.1.25)

Canonical raw JSON: `2026-12-09-full-ubuntu.json` in this directory. Recorded by the
`Measurements (issue 6)` workflow on `main` after PR #82 (squash fc36c00), posted to
issue #6 as comment 7555650185, workflow run
https://github.com/DevelApp-ai/ErpLight/actions/runs/48333082470, artifact
`issue6-measurements-17`.

Environment: GitHub-hosted `ubuntu-latest` runner, 4 vCPU, Ubuntu 26.04.1,
.NET 8.0.34, SharedKernel 1.4.0 (assembly version), RuntimePluggableClassFactory
2.1.25 (assembly version 2.0.0.0; metadata-only security validator since RPCF#51).
Shared, virtualized hardware: the numbers indicate orders of magnitude and relative
scaling, not dedicated-host peaks. Every raw run is in the JSON.

## Key numbers (run 17)

| Measurement | Result |
|---|---|
| Discovery (1 / 5 / 10 / 20 plugins) | ~4.9 / ~5.0 / ~14.2 / ~19.1 ms mean (the first run per count carries a ~15-20 ms warm-up) |
| Load into contexts (1 / 5 / 10 / 20) | ~1.8 / ~3.5 / ~7.0 / ~14.9 ms mean |
| Instantiate + init (20 plugins) | 0.6 ms mean, ~0.03 ms per plugin |
| Plugin-manager startup, 1 -> 20 plugins | ~2-6 ms -> ~26-32 ms (roughly linear, ~1.3 ms per plugin marginal) |
| Unload of 10 contexts (isolation suite) | 28.0 ms |
| Unload leak check | **0/10 plugin-assembly weak refs alive after the loader/factory refs are dropped: `assembliesReclaimedAfterFactoryRelease: true`** |
| Event dispatch latency, 1 handler | p50 1.8 us, p95 2.3 us, max 23.8 us |
| Event dispatch latency, 4 handlers | p50 2.2 us, p95 2.7 us, max 19 us |
| Sequential throughput (4 handlers) | 376k-427k events/s |
| Parallel throughput (4 publishers x 4 handlers) | 806k events/s, 80000/80000 deliveries verified |
| Handler error isolation | Publisher never threw; all 3 good handlers delivered 300/300 |
| Hot-plug auto-detect (PluginWatcher) | 751 ms in 2 of 3 iterations; 1 of 3 needed the documented manual RefreshPluginsAsync fallback (no restart in any case) |
| Ctor-throwing plugin | GetInstance returned null, 3/3 healthy plugins loaded, host fully functional |
| InitializeAsync-throwing plugin | Caught by PluginManager, host continues, healthy plugins registered |
| Dependency conflict | Two plugins with private copies of the same lib at 1.0.0 and 2.0.0 load side by side, each observes its own version |
| Version policy gate | SupportedPluginVersions [9.9.9] rejects all 1.0.0 plugins (0 loaded); without the gate the same plugins load (2/2) |

## Isolation correctness: clean unload verified (harness fix in PR #82)

The 2026-12-08 run (`2026-12-08-full-ubuntu.json`, kept here as the historical
record) reported `assembliesReclaimedAfterFactoryRelease: false` with 10/10 plugin
assemblies still resident. That was a **harness artifact, not a library leak**: the
unload-and-leak-check ran its phase-2 GC inside the same `async` method that created
the `FilePluginLoader`/`PluginClassFactory`, so the compiler-hoisted state-machine
fields kept the factory (which holds `Type` references into the collectible ALCs)
alive during the check, in every run regardless of RPCF version. PR #82 moved the
load/instantiate/unload leg into a helper method (`LoadUseAndUnloadAsync`) that
returns only weak references and counters; the phase-2 GC (`CollectAndCountAlive`)
now runs after that frame is gone. Run 17 shows
`pluginAssemblyWeakRefsAliveAfterFactoryReleased: 0`: with RPCF 2.1.25
(metadata-only validator since RPCF#51) the collectible `AssemblyLoadContext`s
reclaim all plugin assemblies after `UnloadAllPlugins` + GC. This matches RPCF's
own M5 harness (leak-free 30/30 cycles, `data/20261124_sandbox/` in
RuntimePluggableClassFactory).

ALC-count metrics remain unavailable (`alcMetricsAvailable: false`): a
netstandard2.0 shim of System.Runtime.Loader wins resolution in this project graph,
so the suite degrades to null when `AllAlcs` is absent.

## Reproduction

- Workflow: `.github/workflows/measurements.yml`, mode `full` on `main` pushes
  touching `benchmarks/**` (quick smoke on PRs) — posts the raw JSON to issue #6
  and attaches the artifact.
- Local: `dotnet run --project benchmarks/ERP.Measurements -- full`
  (writes to `measurements-results/`).
- Suites and scope limits: `docs/measurements/README.md`.
