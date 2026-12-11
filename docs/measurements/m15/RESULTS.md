# M15 schema registry benchmark report (TDS v3.0 section 5.6 item (f))

First full run of `benchmarks/ERP.SchemaRegistry.Measurements`, posted by
the `Measurements (M15 schema registry)` workflow to issue #61 (run 7,
[workflow run](https://github.com/DevelApp-ai/ErpLight/actions/runs/48896001827),
merged with PR #91). Raw JSON: `2026-12-11-full-ubuntu.json`.

Environment: GitHub ubuntu-latest runner, .NET 8.0.34, 4 vCPU, shared
virtualized CPU (order-of-magnitude honesty applies; every raw run is in
the JSON).

## Results

| Suite | Scenario | p50 | p95 | Notes |
|---|---|---|---|---|
| composition | 200 properties, 0 overlays | 0.73 ms | 0.89 ms | mean 1.35 ms pulled up by first-run JIT outliers (max 19.4 ms) |
| composition | 200 properties, 1 overlay | 0.81 ms | 1.13 ms | attribution for 220 properties produced |
| composition | 200 properties, 3 overlays | 0.95 ms | 1.28 ms | conflict-free; merge cost stays sub-millisecond |
| compile | 200 properties, core alone | 2.11 ms | 8.50 ms | build-once cost of the draft 2020-12 pipeline |
| compile | 200 properties, core + industry | 2.11 ms | 3.60 ms | |
| validation-cost-per-write | valid document (20 properties) | 0.22 ms | 0.29 ms | ~4.4K validations/s |
| validation-cost-per-write | violating document (20 properties) | 0.23 ms | 0.30 ms | ~4.1K validations/s, 2 issues reported |
| validation-cost-per-write | cold path (compose + compile + validate) | 1.12 ms | - | the price a cache miss pays once, before warm serving |

## Reading

- The warm write-path validation is about 0.22 ms per document at 20
  properties, comfortably inside the host write path; the cold path costs
  about 1.1 ms once per (tenant, module, entity) and is what the PR 3/4
  cache amortizes.
- Composition is sub-millisecond even at 200 properties with three overlays,
  so recomposing on invalidation is cheap.
- The `pg_jsonschema` database variant and the database-scale items of
  section 5.6 (expression indexes, GIN containment, ltree, rollups, RLS)
  remain for the experiment platform runs against a seeded database (local
  Z-13 via LocalWork or the test cluster).
