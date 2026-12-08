# ErpLight measurements

Measurement suites backing the quantitative claims for ErpLight issue #6
(measurements for the `modular-monolith-plugin-architecture` article in
DevelApp-ai/Research-article-builder).

## What runs

The benchmark project `benchmarks/ERP.Measurements` is a console app that emits
synthetic plugins with Roslyn and exercises the real RuntimePluggableClassFactory
(2.1.22), PluginManager, and EventPublisher code paths:

| Suite | Issue item |
|---|---|
| plugin-load-scaling | Plugin load/unload latency, ALC overhead, 1/5/10/20 plugins |
| plugin-manager-startup | Host startup (plugin subsystem) as a function of plugin count |
| isolation-correctness | Failing plugins cannot corrupt the host; unload without assembly leaks |
| event-bus | In-process event dispatch latency and throughput, under parallel load |
| hot-plug | Adding a plugin to a running host without restart, with transcript |
| versioning-and-dependency-conflicts | Per-plugin dependency copies; SupportedPluginVersions policy |

## How to run

- On a PR touching `benchmarks/**` or this workflow: the `measurements.yml`
  workflow runs a quick smoke pass (small plugin counts, few repetitions) that
  must succeed.
- For recorded results: dispatch the `Measurements (issue 6)` workflow with mode
  `full`. The run posts the raw JSON to issue #6 and attaches it as a run
  artifact. Canonical copies are committed under `docs/measurements/issue-6/`.

Local run: `dotnet run --project benchmarks/ERP.Measurements -- full` (writes to
`measurements-results/`).

## Scope limits (honesty discipline)

- The event suite measures the in-process leg (EventPublisher with
  DI-resolved handlers). The PostgreSQL-backed outbox leg is not measured here.
- The startup suite measures the plugin-dependent portion of host startup
  (discovery plus load). Full host boot also includes PostgreSQL, OpenBao, and
  Zitadel wiring, which is environment-bound.
- Numbers come from GitHub-hosted CI runners (shared, virtualized CPUs). They
  indicate orders of magnitude; every raw run is included in the JSON.

Per the measure-or-remove policy (Research-article-builder#27), a number only
enters the article after the matching issue #6 item closes with committed data:
benchmark code (this project), raw results (JSON committed or attached), and a
reproducible environment (the workflow plus this README).
