# ErpLight - Consistency Model and Transactional Boundaries (design note)

PRT-4 #49, Production-Readiness-TODO Phase 2. This note defines how
consistency across plugin modules works today and the rules plugin authors
must follow.

## Storage layout

- One PostgreSQL instance, one database (`erplight`), schema-per-plugin (M4,
  TDS v2.0 section 4.3). Host-owned schemas: ASP.NET Core Identity, `outbox`
  (integration events, table `integration_events`), `jobs` (timed-job ledger,
  table `jobs`).
- Each plugin's data module (`IDataModule`) owns a DbContext scoped to its own
  schema. There are no cross-schema foreign keys; plugins reference each
  other's rows by id only.

## Transactional boundaries

- A transaction boundary is one plugin DbContext (one schema). The host's
  `ITransactionManager` (ERP.Host.Services.TransactionManager) can begin
  transactions on every registered DbContext and commits them all-or-nothing:
  if any commit fails, all remaining transactions are rolled back and an
  `AggregateException` is thrown.
- There is deliberately no two-phase commit. Cross-plugin atomicity uses the
  saga pattern instead: `ExecuteTransactionalWorkflowAsync` runs the steps and,
  on failure, runs the compensations of the completed steps in reverse order;
  `ExecuteWithCompensationAsync` wraps a single step with its compensation.
  Compensation failures are logged, never hidden.
- Rules for plugin code:
  1. Never open a transaction that spans two schemas; if a workflow needs two
     modules, use the saga API above.
  2. Do not touch another plugin's DbContext directly; publish an event
     instead.
  3. Keep event handlers idempotent (see below).

## Event-driven consistency (the default across plugins)

- In-process leg: `IEventPublisher` delivers a `DomainEvent` synchronously to
  all registered `IEventHandler<T>` within the publishing scope. A handler
  failure fails the publish (regression-locked in #48); healthy handlers still
  run.
- Outbox leg: `IEventBus.PublishAsync(IntegrationEvent)` persists the event in
  the `outbox` schema in the same database transaction as the business write,
  so the event can never be lost. The background `OutboxDispatcher` delivers
  persisted events at-least-once to in-process `IIntegrationEventHandler<T>`
  handlers and then to every registered `IOutboxExternalPublisher` adapter (the
  Postmaster transport is the first, opt-in via the Postmaster config section).
  Delivery is at-least-once, so handlers MUST be idempotent (key on the event
  id). At-least-once plus idempotent handlers gives effectively-once.
- Timed jobs (TDS v2.0 section 4.7, PJR contract): Quartz fires emit pending
  rows into the `jobs` schema; the `JobDispatcher` claims due rows and executes
  the plugin's `IJobExecutor`, recording success/failure on the row. A failed
  job does not roll anything back; the schedule emits the next run. Use jobs,
  not events, for work that must happen later or be retried on a schedule
  (dunning, reorder points, ETL).

## What this means for a business workflow

Example (the order lifecycle, regression-tested in #48): the Orders endpoint
writes the order in the orders schema and publishes `OrderPlaced` through the
outbox in the same transaction. Inventory and Finance consume the event
asynchronously, each writing in its own schema and transaction. If Finance is
down, the order still commits and the outbox guarantees later delivery; the
handler is idempotent, so redelivery is safe. If a step must be atomic across
modules within one request, use the saga API with explicit compensations.

## Known limits and direction

- Everything assumes the single PostgreSQL instance. If databases are ever split
  per module, the outbox + saga model still applies (the outbox moves with its
  owning schema), but cross-instance sagas need strict compensation discipline.
- TDS v3.0 (schema registry, section 6.8) adds correction-at-source propagation
  for data ownership; this note is revised when M15/M16 land.
