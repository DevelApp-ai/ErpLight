# M17 Elsa Workflows Spike Report (T3)

Milestone: M17 (#63), TDS v3.0 section 6.7. Spike scope: prove Elsa 3.11
can carry tier T3 process orchestration for ErpLight before committing to
it for the approval flow (part 4) and obligation monitoring (part 5).

Verdict: proceed with Elsa. Every fitness-bar item from #63 was verified
with a running workflow driven through the real outbox event. The
fallback (hand-rolled outbox consumers behind the IApprovalFlow seam) is
not needed for M17 and stays available if a later milestone hits a wall.

## What the spike ships

- Tenant workflow catalog (`ITenantWorkflowCatalog` + in-memory
  implementation): registry rows a review workflow is built from, with
  Elsa versioning semantics (stable DefinitionId, stable VersionId per
  version, highest Version wins, null TenantId means the shared base).
- `TenantWorkflowProvider` (`IWorkflowsProvider`): materializes catalog rows
  into Elsa definitions at registry population time, so tenant flows are
  registry data rather than code.
- `CatalogWorkflowMaterializer` (`IWorkflowMaterializer`): rebuilds a
  definition from the catalog when Elsa loads it for execution after a
  restart or replica cold start.
- Two spike activities: `RecordEvidenceActivity` (evidence pack plus
  execution journal entry) and `WaitOutboxEventActivity` (blocking bookmark
  on the decision table updated event, per tenant payload).
- `DecisionTableWorkflowTriggerHandler`: the outbox seam. The M17 part 2
  service already emits `DecisionTableUpdatedEvent` on registration; the
  handler resumes an in-flight review instance first, otherwise starts one
  from the tenant's catalog row (shared base as fallback).
- `WorkflowEvidenceCollector`: the in-process evidence pack.
- Host wiring behind the `Workflows:Enabled` convention (default off):
  EF Core PostgreSQL persistence for the Elsa management and runtime
  contexts with migrations at startup, provider, materializer, handler.
  CI and test hosts keep the pre-M17 shape and never touch the Elsa
  schemas.
- `WorkflowSpikeTests`: six tests running Elsa with in-memory persistence,
  driven only through the real outbox handler.

## Fitness bar from #63

| Item | Result | Evidence |
| --- | --- | --- |
| Outbox event triggering | Verified | Handler resume-first semantics; start and resume both driven by `DecisionTableUpdatedEvent` |
| Per-tenant definition adjustment without code | Verified | Tenant A catalog row runs instead of the shared base; same event, different flow |
| Execution-log completeness | Verified | Journal test: both activity types, strictly increasing sequence, evidence messages captured |
| Definition versioning | Verified | v1 and v2 rows under one DefinitionId; the run pins `dtr-v2` in the journal, latest wins |

## Key findings

- Definitions imported by a provider carry the materializer name, and
  `WorkflowDefinitionService` resolves execution through
  `IMaterializerRegistry`: an unregistered materializer means the
  definition imports but cannot run. The provider and materializer must
  ship as a pair; the materializer rebuilds from the catalog by definition
  id and version, which keeps the catalog the single source of truth and
  the rebuild deterministic.
- Providers must return a complete, deterministic snapshot with stable
  ids on every node; the populator updates latest and published flags for
  the same definition id and version and does not demote a newer version.
  The versioning test pins this behavior for catalog rows.
- The populator filters provider results to the current tenant or the
  tenant-agnostic tenant `"*"`. Tenant-agnostic catalog rows are set with
  the `"*"` tenant, so they always import; tenant-specific rows import
  under their tenant. A bridge from ErpLight's tenant resolution to Elsa's
  tenant accessor is a rollout item.
- Trigger indexing (custom trigger activities plus the trigger indexer)
  was evaluated for auto-start. Not shipped: the outbox handler plus the
  runtime client covers start and resume with less coupling and no
  additional schema surface in the spike. Revisit if trigger-driven
  auto-start for arbitrary events becomes a requirement.
- No Elsa API endpoints are registered in the spike; the workflow surface
  is programmatic only. Studio integration and a reviewed API surface are
  rollout items.
- EF Core PostgreSQL persistence is code-verified only: CI has no
  PostgreSQL service, so the spike runs on Elsa's in-memory stores. First
  run against a real database (migrations at startup, both contexts) is a
  Z-13 rig item.

## Evidence pack

The pack is a flat list of entries recorded by `RecordEvidenceActivity`:
workflow instance id, tenant, event name, message, UTC timestamp. Each
message also lands in the Elsa execution journal via
`AddExecutionLogEntry`, so the pack and the journal cross-check each
other. `WorkflowSpikeTests` demonstrates the four pack shapes that #63
asks for: a started base review, a started tenant review, a resumed
in-flight review (same instance id across start and resume), and the
journal with definition and version record pinned.

## Rollout items

1. Database-backed tenant workflow catalog (table plus migrations),
  replacing the in-memory implementation.
2. Flip `Workflows:Enabled` to the environment convention used by
  Jobs:Enabled and Outbox:AutoDispatch once the spike hardens.
3. Bridge ErpLight tenant resolution to Elsa's tenant accessor so
  tenant-scoped definitions resolve per request.
4. Persist the evidence pack (or derive the pack views from the journal).
5. Elsa API surface and Studio integration review, including a custom
  materializer context if Studio re-import matters.
6. First EF Core PostgreSQL run on the Z-13 rig: migrations for both Elsa
  contexts, execution under load, restart and cold-start resume checks.
