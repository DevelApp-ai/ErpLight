# Issue 6 measurement results: 2026-12-08 full run

Canonical raw JSON: `2026-12-08-full-ubuntu.json` in this directory. Recorded by the
`Measurements (issue 6)` workflow on `main` after PR #75 (squash d054c33), posted to
issue #6 as comment 7531716455 and attached to the workflow run as
`issue6-measurements-12`.

Environment: GitHub-hosted `ubuntu-latest` runner, 4 vCPU, Ubuntu 26.04.1,
.NET 8.0.34, SharedKernel 1.4.0 (assembly version), RuntimePluggableClassFactory
2.1.22 (assembly version 2.0.0.0). Shared, virtualized hardware: the numbers
indicate orders of magnitude and relative scaling, not dedicated-host peaks.
Every raw run is in the JSON.

## Key numbers

| Measurement | Result |
|---|---|
| Discovery (20 plugins) | 12.4 ms mean (4.3 ms at 5, 8.4 ms at 1) |
| Load into contexts (20 plugins) | 10.4 ms mean (2.9 ms at 5) |
| Instantiate + init (20 plugins) | 0.5 ms mean, ~0.03 ms per plugin |
| Plugin-manager startup, 1 -> 20 plugins | 3.3 ms -> 33.1 ms mean (roughly linear, ~1.6 ms per plugin marginal) |
| Unload of 20 contexts | 13-46 ms |
| Event dispatch latency, 1 handler | p50 1.7 us, p95 2.2 us, max 12.8 us |
| Event dispatch latency, 4 handlers | p50 2.0 us, p95 2.5 us, max 18.9 us |
| Sequential throughput (4 handlers) | 397k-452k events/s |
| Parallel throughput (4 publishers x 4 handlers) | 886k events/s, 80000/80000 deliveries verified |
| Handler error isolation | Publisher never threw; all 3 good handlers delivered 300/300 |
| Hot-plug auto-detect (PluginWatcher) | 751 ms in 2 of 3 iterations; 1 of 3 needed the documented manual RefreshPluginsAsync fallback (no restart in any case) |
| Ctor-throwing plugin | GetInstance returned null, 3/3 healthy plugins loaded, host fully functional |
| InitializeAsync-throwing plugin | Caught by PluginManager, host continues, healthy plugins registered |
| Dependency conflict | Two plugins with private copies of the same lib at 1.0.0 and 2.0.0 load side by side, each observes its own version |
| Version policy gate | SupportedPluginVersions [9.9.9] rejects all 1.0.0 plugins (0 loaded); without the gate the same plugins load (2/2) |

## Honest negative finding: plugin assemblies are not reclaimed after unload

The isolation suite's two-phase leak check shows that after `UnloadAllPlugins` plus
three full GC cycles, and additionally after dropping every reference to the loader,
the factory, and the discovered plugin tuples (which carry Type references), all 10
plugin assemblies remained reachable (`assembliesReclaimedAfterFactoryRelease: false`).
This matches the code comment in `PluginManager` that with RPCF 2.1.22's
metadata-only security validation, validated plugins stay unloadable. Any article
claim must therefore be scoped to: unload APIs do not throw and hot-swap works, but
plugin assemblies remain resident in the 2.1.22 security-validated configuration.

ALC-count metrics are recorded as unavailable (`alcMetricsAvailable: false`): a
netstandard2.0 shim of System.Runtime.Loader wins resolution in this project graph,
so the suite reads `AllAlcs` via a corelib type lookup and degrades to null when
absent (it was absent on the runner).

## Reproduction
