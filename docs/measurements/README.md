# ErpLight measurements

Measurement suites backing the quantitative claims for ErpLight issue #6
(measurements for the `modular-monolith-plugin-architecture` article in
DevelApp-ai/Research-article-builder).

## What runs

The benchmark project `benchmarks/ERP.Measurements` is a console app that emits
synthetic plugins with Roslyn and exercises the real RuntimePluggableClassFactory
(2.1.25), PluginManager, and EventPublisher code paths:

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

## M15 schema registry suite (`benchmarks/ERP.SchemaRegistry.Measurements`)

Console suite backing the M15 exit criterion "benchmark report published"
(issue #61, TDS v3.0 section 5.6 item (f)): the draft 2020-12 host validator
leg, plus the registry serving costs.

| Suite | TDS item |
|---|---|
| composition | Overlay merge cost as a function of property and overlay count (section 12) |
| compile | Draft 2020-12 build-once cost per effective schema (section 4.4) |
| validation-cost-per-write | Section 5.6 (f): warm validate latency for valid and violating documents, throughput, and the cold compose+compile+validate path |

- On a PR touching `benchmarks/ERP.SchemaRegistry.Measurements/**` or
  `src/ERP.SchemaRegistry/**`: the `measurements-m15.yml` workflow runs a
  quick smoke pass that must succeed.
- For recorded results: dispatch the `Measurements (M15 schema registry)`
  workflow with mode `full`; the run posts the raw JSON to issue #61 and
  attaches it as a run artifact. Canonical copies live under
  `docs/measurements/m15/`.

Local run: `dotnet run --project benchmarks/ERP.SchemaRegistry.Measurements -- full`.

### Scope limits (M15, honesty discipline)

- The suite measures the host validator leg of section 5.6 item (f). The
  `pg_jsonschema` database variant and the database-scale items (expression
  index equality, GIN containment, ltree hierarchies, rollup tables, RLS
  overhead) need the seeded database on the experiment platform (local
  Z-13 via LocalWork or the test cluster) and are not measured here.
- Numbers come from GitHub-hosted CI runners (shared, virtualized CPUs).
  They indicate orders of magnitude; every raw run is included in the JSON.
