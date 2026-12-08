# ErpLight TDS v3.0: JSON Schema-First Model Architecture for an Industry-Verticalized, AI-Assisted ERP

**Status:** Approved by Lars, 2026-12-08. Builds on TDS v2.0 (section 4.3 data model, schema-per-plugin), the M7 `ISchemaProvider` capability, the M9 endpoint architecture, the M11 `json-subschema-form` frontend work, and the Postmaster BFF.
**Scope:** The model architecture for validating ErpLight data in the frontend, adapting it per company and per industry, keeping PostgreSQL enforcement and speed, and making the whole estate AI-assistant-ready under EU compliance.
**Method:** Architecture proposal grounded in ErpLight's shipped capabilities, the FOCUS Methodology and The Software Field Guide conventions, and public research and standards inspected for this document (see Source Notes).
**Revision 2 (2026-12-08):** incorporates Lars's decisions: evaluate Elsa Workflows for direct use as the T3 engine, customer contracts (Legaldesk) interacting with all areas, field-level data ownership with correction-at-source propagation, per-module workflow-exposed MCP tools, build-time SBOB for plugins, overlay merge proposal adopted with error-inspection tooling, standards licensing deferred, and the experiment platform (local Z-13 via LocalWork or test cluster).

---

## 1. Vision and problem statement

ErpLight today generates a draft 2020-12 JSON Schema per entity from the EF Core model (`EntityJsonSchemaGenerator.Generate(module, IModel)`, SharedKernel 1.1.0) and publishes it at `/api/{module}/schema`. Postmaster maps plugin APIs behind one authenticated gateway, and the frontend already renders and validates forms from JSON Schema through `json-subschema-form`. That is the seed of a schema-first architecture, but three gaps block the industry strategy:

1. **One-way generation.** The schema is a read-only projection of C# code. A company cannot add an attribute, an industry module cannot overlay a richer variant, and nothing validates data against the schema at write time.
2. **No layering.** All entities sit at the same level. There is no contract that separates what every company gets (core ERP), what an industry gets (Manufacturing vs Health Care), what one company configures, and what one user ad-hoc adds.
3. **No governance.** Schemas are unversioned, unregistered, and carry no metadata for UI, AI assistance, or compliance (personal data flags, retention, audit).

The goal of this TDS is to make **JSON Schema the single contract for every ErpLight entity**, composed from layered sources, enforced at every tier (frontend, BFF, host, database), queryable at PostgreSQL speed, and annotated so the same contract drives forms, API validation, AI tool descriptions, and compliance reporting.

### Design stance (the one-sentence answer)

Write the **core and industry models in C#/EF Core and generate their canonical JSON Schema with a drift gate** (keeps types, migrations, relational integrity, and speed), write **company overlays and user fields as pure JSON Schema with no code** (keeps per-company flexibility), enforce both in a **layered validation pipeline**, and store overlay data in **JSONB columns alongside typed core columns** with a promotion path to real columns when a field earns it.

This is the composition leg of the FOCUS BBEC framework: Buy nothing, Build the core, Extend via plugins, Compose industry and company variants from registered contracts, per The Agile Enterprise Playbook (Foundation & Sourcing) ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).

---

## 2. Design principles

1. **Composable ERP, modular monolith runtime.** Plugins remain the unit of industry extension; the host stays a modular monolith with reversible plugin execution seams, exactly the pattern shipped in The Software Field Guide's "Working Effectively with Modular Monoliths" and "Reversible Plugin Execution" chapters ([Leanpub](https://leanpub.com/thesoftwarefieldguide)). Industry modules are plugins, not forks.
2. **Schema as the only contract.** One registered schema per entity version is the source for: frontend form generation, Postmaster request validation, host write validation, database constraint derivation, MCP tool descriptions for AI agents, and the personal-data inventory for GDPR. Schema-driven UI from one source of truth is the established pattern for exactly this benefit ([LogRocket](https://blog.logrocket.com/stop-fighting-schema-driven-form-validation/)).
3. **Layered models.** L0 core, L1 industry, L2 company, L3 user (section 4). Flexibility comes from composition, never from weakening types at L0.
4. **Hybrid storage, never EAV.** Flexible attributes live in JSONB, not in an entity-attribute-value sprawl; the EAV pattern is measurably worse for typing, joins, and index use, while JSONB keeps single-scan retrieval and full GIN support ([BSWEN](https://docs.bswen.com/blog/2026-04-24-jsonb-vs-eav-postgresql/), [Evolveum](https://docs.evolveum.com/midpoint/projects/midscale/design/repo/repository-json-vs-eav/)).
5. **Compliance by annotation.** Personal-data flags, retention classes, audit levels, and AI-risk classes are schema annotations, so the compliance estate is generated, not hand-maintained (Ownership of Data and Security Posture volumes) ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).
6. **Compliant-by-default, AI-ready.** Zero Trust posture, structured autonomy for agents with human-in-the-loop escalation on high-risk actions, matching the Security Posture volume's framing ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).
7. **Drift-gated generated artifacts.** Following org decision #26 (used by SBOB-Forge), generated schemas are pinned by a `--check` CI gate; you regenerate, you never hand-edit generated files.
8. **PostgreSQL stays the enforcement engine.** Referential integrity, uniqueness, and status invariants are real constraints; JSON Schema complements them at the document level, it does not replace relational integrity.

---

## 3. Architecture overview

```mermaid
flowchart TD
  subgraph Authoring
    CSharp["L0/L1 entities in C# + EF Core"] --> Gen["ISchemaProvider generator"]
    Overlay["L2/L3 JSON Schema overlays"]
  end
  Gen --> Reg[("Schema Registry: versioned, drift-gated")]
  Overlay --> Reg
  Reg --> Compose["Composition Engine: allOf / if-then / oneOf"]
  Compose --> FE["Frontend forms + validation via json-subschema-form"]
  Compose --> BFF["Postmaster BFF validation"]
  Compose --> Host["Host write-path validation: .NET draft 2020-12"]
  Compose --> DB["PostgreSQL: typed columns + JSONB + CHECK + indexes"]
  Compose --> MCP["MCP tool contracts for AI assistants"]
  Compose --> Comp["Compliance generator: data map, retention, AI register"]
```

The composition engine produces, per (tenant, module, entity), one effective schema: core entity schema, merged with the active industry overlay, merged with the company overlay, extended by user field definitions. Every runtime tier validates against that same effective schema.

---

## 4. The layered model contract

### 4.1 Layer definitions

| Layer | Name | Authored as | Lives in | Example |
|---|---|---|---|---|
| L0 | Core ERP | C# entities + EF Core (Finance, Orders, Party, Products, Inventory, HR, Projects) | ErpLight-Plugin repo, schema-per-plugin | `Party`, `Order`, `Invoice` |
| L1 | Industry | C# plugin module (new plugin per industry, optionally reusing L0 modules) | ErpLight-Plugin repo | `WorkOrder` (Manufacturing), `Policy` (Insurance) |
| L2 | Company overlay | Pure JSON Schema overlay, admin-authored in UI | Tenant schema config in DB | "We track certificate number on every supplier party" |
| L3 | User fields | Pure JSON Schema fragments, per user/team scope | Same registry, scoped metadata | A project's extra status field |

Key rule: **L1 and L2 may add and constrain, never remove or retype L0.** Composition is additive (`allOf`, `if/then` conditional requirements, `oneOf` variants with `const` discriminators), which is exactly what draft 2020-12 is designed for; `$ref` across registered `$defs` registries composes cleanly under the 2020-12 `$id`/`$ref` resolution rules ([JsonMind](https://www.jsonmind.com/guides/json-schema-2020-12), [Lintify](https://lintify.dev/guides/json-schema-validation-architecture/)).

### 4.2 Authoring split and why

- **L0/L1 stay code-first.** EF Core needs CLR types for mappings, migrations, keys, and navigation for PostgreSQL speed; code-first keeps compile-time safety and the existing `EntityJsonSchemaGenerator` pipeline. The generated canonical schemas are checked into the repo under `schemas/{module}/` and **drift-gated in CI** (`--check` mode): if C# and the committed schema disagree, the build fails. The schema is authoritative as a contract even though code is its source, the same contract-first posture recommended for schema validation at service boundaries ([norbix.dev](https://norbix.dev/posts/json-schema/)).
- **L2/L3 are schema-first, code-free.** No C# is generated from overlays; they are data (rows in a registry table) validated at runtime. This is the deliberate asymmetry that answers "flexible without sacrificing enforcement": companies get real flexibility, but only in the sandboxed part of the model.
- **Revisit trigger:** if .NET source generators mature to the point that EF Core models can be generated from authored schemas with migrations, the authoring of L1 can flip to schema-first; the registry contract does not change.

### 4.3 Schema Registry

One registry service in the host (SharedKernel package, e.g. 1.4.0 `DevelApp.ErpLight.SchemaRegistry`):

- **Identity:** `$id` = `https://erplight.develapp.ai/schemas/{module}/{Entity}/{version}`; versions are additive-only (semver: additive changes are minor, incompatible changes are major with a deprecation window and dual-read migration).
- **Storage:** table `schema.registry` (module, entity, version, jsonb schema, status: draft/active/deprecated, checksum); tenant activation table `schema.activation` (tenant, module, entity, industry overlay version, company overlay version). Effective schemas are cached in memory and invalidated by outbox events (`schema.updated`), consistent with the existing transactional outbox pattern from The Software Field Guide ([Leanpub](https://leanpub.com/thesoftwarefieldguide)).
- **Annotation vocabulary** (unknown keywords are allowed and ignored by validators, so this is spec-legal):
  - `x-erplight.ui`: widget hints, section grouping, progressive-disclosure order, unit.
  - `x-erplight.personal-data`: category (identifier/contact/sensitive/special-category per GDPR), feeds the data map and erasure flows.
  - `x-erplight.retention`: retention class code resolved by policy tables.
  - `x-erplight.audit`: audit level (none/changes/full-with-before-after).
  - `x-erplight.ai`: exposure level (never-exposed / summary-only / full), assistant hints, and HITL risk tier.
  - `x-erplight.storage`: index hints (promote-to-column candidates, hot-path flags).
  - `x-erplight.data-owner`: owning role/team for the field, the source-of-truth anchor (see 6.8); optional `x-erplight.derived-from` marks fields propagated from an owner field.
- **Guard tests:** a CI workflow (same philosophy as the deploy guard scripts) fails if a committed schema misses required annotations on personal-data fields, references an unregistered `$ref`, or breaks additive-only evolution (a new major version must not remove a property without a deprecation record).

### 4.4 Validation pipeline (defense in depth)

1. **Frontend:** `json-subschema-form` renders from the effective schema; validation runs on blur per field (cheap checks) and on submit (full schema, `if/then` conditionals included). Backend-generated schemas driving runtime frontend validation is a proven pattern, with the UI running the same contract the server enforces ([Asher Cassetto Cohen](https://asherccohen.com/blog/schema-validation-for-runtime-form-validation-with-json-schema)).
2. **Postmaster BFF:** validates request bodies against the effective schema before proxying; rejects early, logs with correlation id.
3. **Host write path:** the module's save pipeline validates the entity document against the registry's effective schema before the transaction, using a .NET draft 2020-12 validator; violations are 422 with JSON-Pointer paths.
4. **Database:** typed columns enforce types/FKs/unique; CHECK constraints enforce critical invariants (e.g. status transitions, non-negative amounts); optionally `pg_jsonschema` for JSONB-side validation where defense in depth is required ([Jsonic](https://jsonic.io/guides/json-postgresql)).

The rule from contract-first validation applies at every tier: never trust incoming data, validate against the contract before business logic ([norbix.dev](https://norbix.dev/posts/json-schema/)).

---

## 5. Storage and PostgreSQL strategy

### 5.1 Hybrid row shape

Every L0/L1 entity table keeps this shape (per plugin schema):

```sql
CREATE TABLE manufacturing.work_order (
  id                uuid PRIMARY KEY,
  tenant_id         uuid NOT NULL,
  -- typed core columns (L0/L1, migration-managed)
  order_no          text NOT NULL,
  status            text NOT NULL,
  planned_start     timestamptz,
  -- flex payload (L2/L3)
  data              jsonb NOT NULL DEFAULT '{}',
  data_schema_ver   text NOT NULL,
  -- audit
  created_at        timestamptz NOT NULL,
  updated_at        timestamptz NOT NULL,
  row_version       integer NOT NULL
);
```

- Core attributes = columns. Flex attributes = `data`. `data_schema_ver` pins which effective schema version validated the row, enabling lazy revalidation and safe schema evolution.
- Tenant isolation: row-level security keyed on `tenant_id`, the Layer-2 database-enforced isolation from The Software Field Guide's multitenant chapter, plus tenant-bound envelope encryption for sensitive columns ([Leanpub](https://leanpub.com/thesoftwarefieldguide)).

### 5.2 Why JSONB and not EAV

EAV destroys types, multiplies joins, and cannot use indexes well; JSONB preserves types, retrieves in a single scan, and indexes fully with GIN ([BSWEN](https://docs.bswen.com/blog/2026-04-24-jsonb-vs-eav-postgresql/)). MidPoint's midscale study reached the same conclusion at 15M rows: JSONB extensions outperform EAV for realistic workloads ([Evolveum](https://docs.evolveum.com/midpoint/projects/midscale/design/repo/repository-json-vs-eav/)). Note the nuance from newer measurements: JSONB is not universally the fastest representation, so hot fields get promoted (next section), and the TDS ships with its own benchmark suite before any claim is trusted.

### 5.3 The promotion path (flexibility without speed loss)

A flex attribute is a candidate for promotion to a real column when it needs foreign keys, uniqueness, heavy filtering/joining, or appears in aggregation. Promotion is a scripted, additive migration: add column, backfill from `data`, add indexes, mark the overlay attribute `promoted` (schema keeps it for reading continuity). The `x-erplight.storage` annotation lets admins flag hot fields; the tooling generates the expression index:

```sql
CREATE INDEX work_order_cert_no_idx
  ON manufacturing.work_order ((data->>'certificateNo'))
  WHERE data ? 'certificateNo';
```

### 5.4 Indexing playbook

- **Containment/existence queries:** GIN with `jsonb_path_ops` (smaller and faster than `jsonb_ops` for path-heavy queries; choose per query mix) ([pgdba.dev](https://pgdba.dev/posts/indexing-jsonb-columns-postgresql)).
- **Equality on specific flex fields:** B-tree expression indexes on `(data->>'field')` with partial predicates.
- **Core columns:** normal B-tree/unique constraints; partial indexes for status-scoped worklists (e.g. open orders).
- **Full document validation fallback:** `pg_jsonschema` CHECK-style validation where a table's JSONB must self-defend ([Jsonic](https://jsonic.io/guides/json-postgresql)).

### 5.5 Query patterns and scale tactics

- **Hierarchies:** see 6.1 (adjacency list + ltree).
- **Aggregations:** rollup tables maintained by outbox consumers, plus materialized views for reporting; document lines partitioned by time (monthly) with partition pruning.
- **Listing screens:** list queries never `SELECT data` wholesale; list projections use typed columns plus explicitly allow-listed flex fields from `x-erplight.ui` (keep payloads lean, keep JSONB parse cost off list endpoints).
- **Tenant scale:** RLS on `tenant_id`; consider tenant hash partitioning only if per-tenant data volume justifies it (benchmark first).

### 5.6 Mandatory benchmark suite (M15 exit criterion)

A repeatable benchmark suite (checked into the repo, runs in CI against a seeded database): 10K/1M/50M row scales for (a) flex-field equality via expression index, (b) containment via GIN `jsonb_path_ops`, (c) hierarchy subtree via ltree vs `WITH RECURSIVE`, (d) rollup table vs live aggregate, (e) RLS on/off overhead, (f) validation cost per write (host validator, plus `pg_jsonschema` variant). The ltree-vs-recursive comparison is known to favor ltree for subtree reads at depth, and recursion for shallow/deepest-path questions; the benchmark makes the choice data-driven ([CYBERTEC](https://www.cybertec-postgresql.com/en/postgresql-ltree-vs-with-recursive/), [Encore](https://encore.dev/articles/threaded-comments-postgres)).

**Experiment platform (decided 2026-12-08):** experiments that identify seams and challenges (the benchmark suite, the Elsa spike, GraphRAG scale tests, MCP reliability drills, overlay merge stress cases) run either on the local Z-13 via LocalWork or on the test cluster, never against production. Each experiment files a written seam/challenge note against this TDS so the findings feed the design instead of dying in a chat log.

---

## 6. Modeling primitives

Each primitive below specifies: model (schema representation), storage, rules, and UI/UX with assistance. These ship as SharedKernel library capabilities so every industry module inherits them.

### 6.1 Hierarchies

- **Model:** every hierarchical entity gets `parentId` (adjacency list) plus a declarative annotation `x-erplight.hierarchy: {path: true, maxDepth: n, cycles: forbidden}`. JSON Schema enforces `maxDepth` and root rules structurally.
- **Storage:** adjacency list columns (`parent_id` referencing self) plus a generated `ltree` path column (`path ltree`, GiST index). Adjacency list is the write model (cheap moves), ltree is the read model (subtree in one indexed scan) ([CYBERTEC](https://www.cybertec-postgresql.com/en/postgresql-ltree-vs-with-recursive/)); of the four classic options (adjacency, materialized path, ltree, closure table), ltree-with-adjacency is the pragmatic hybrid ([drawdb](https://www.drawdb.app/blog/hierarchical-data-sql)).
- **Rules:** cycle prevention enforced by trigger (reject a move that would make an ancestor a descendant); depth limit enforced in schema and trigger.
- **UI/UX and assistance:** tree navigation with progressive disclosure (expand on demand, never render deep trees flat); drag-move with a validation preview ("this moves 43 items under X, confirm"); assistant answers hierarchy questions in natural language ("which sub-tree changed since last week?") backed by the same ltree queries.

### 6.2 Aggregations

- **Model:** aggregation definitions are data (registry entries): source entity, filter, grouping, measure, refresh policy (real-time outbox-driven or scheduled). They are versioned like schemas.
- **Storage:** rollup tables (`reporting.*` schema) maintained by outbox event consumers; materialized views for slower-moving reporting. The existing transactional outbox (SharedKernel 1.2.0) is the delivery mechanism, per the Field Guide's event-driven integration pattern ([Leanpub](https://leanpub.com/thesoftwarefieldguide)).
- **Rules:** rollup consumers are idempotent (event id + consumer dedup); a mismatch detector compares rollup vs live aggregate on schedule and alerts.
- **UI/UX and assistance:** all aggregate numbers are drillable to their source rows (trust through traceability); the assistant can explain any number ("this Q3 revenue figure is the sum of 412 invoiced orders, here they are"). Explain-the-number is the single most important UX rule for AI-assisted finance screens.

### 6.3 Peer-to-peer relationships

- **Model:** a first-class `Relationship` pattern: (fromPartyRef, toPartyRef, relationshipTypeRef, validFrom, validTo, attributes). Relationship types are registry data (typed taxonomy, not enum in code): supplier-of, partner-of, subsidiary-of, treats, refers-to. Temporal validity (date ranges) is mandatory.
- **Storage:** a `party.relationship` table with exclusion constraints preventing overlapping duplicates per type; cross-schema references stay logical Guids per the existing convention (no cross-plugin FKs).
- **Rules:** asymmetric types (e.g. parent-of) get an implicit inverse; cardinality constraints live in the relationship type registry.
- **UI/UX and assistance:** relationship editors render as a graph panel with type filters; "relationship health" hints (e.g. a partnership expiring in 30 days) surface proactively; the assistant can traverse ("show me all suppliers that also are customers"), which is precisely the knowledge-graph activation the Ownership of Data volume describes for governed data ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).

### 6.4 Types and categories

- **Model:** categories are **data, not schema**: a `taxonomy` registry (category nodes, hierarchy per 6.1, per-tenant roots possible), referenced by entities as `categoryRefs`. Where a type changes the entity's shape, use `oneOf` with `const` discriminators (e.g. `productType: "service" | "material" | "subscription"` each carrying a variant sub-schema).
- **Storage:** category tables + `ltree` path; entity tables store `category_ids uuid[]` with GIN index.
- **Rules:** a category can be declared "sealed" (no new children without approval); retire-with-usage-check refuses deleting a category in use.
- **UI/UX and assistance:** category pickers show the path breadcrumb and allow search within subtree; inline "suggest category" from the assistant (metadata enrichment), always applied as a suggestion the user confirms; code-list mapping to industry standards (GS1, ISO 20022 code sets) shown as tooltips.

### 6.5 Status of data

Two distinct status dimensions, modeled separately:

- **Lifecycle status (state machine):** `status` plus a registered transition table (from, to, guard rules, side effects). The schema constrains legal values; the transition table constrains legal changes; side effects emit outbox events.
- **Record state:** draft/active/archived/purged + data-quality status (complete, incomplete, needs-review) with schema-driven completeness evaluation (required fields per `x-erplight.ui` sections).

**UI/UX and assistance:** status changes render the transition explicitly (state machine shown as a compact path, not just a dropdown); the assistant pre-checks transition guards ("you cannot ship this order: it has no carrier set"); illegal transitions are prevented in the UI, not just rejected by the server. A time-machine view ("who set this status, when, why") comes from the audit log.

### 6.6 Contact mechanisms

- **Model:** reusable `ContactMechanism` component schema (type: email/phone/address/social/postal-box, plus `x-erplight.personal-data: contact` annotation), embedded via `$ref` in Party and anywhere else; per-industry overlays may add mechanism types (e.g. Health Care: provider secure messaging).
- **Storage:** own table (contact mechanisms are GDPR-erasure targets and must be individually addressable), never inline JSONB.
- **Rules:** format validation in schema; "primary" constraints per type per party; channel consent tracking (per mechanism: consent basis, date, source) to support GDPR and e-privacy rules.
- **UI/UX and assistance:** single edit component everywhere (consistency); duplicate detection on save ("this email is already used by Party X, link instead?"); erasure flows always include contact mechanisms with a preview of what will be anonymized.

### 6.7 Business rules (three tiers)

| Tier | What | Where enforced | Example |
|---|---|---|---|
| T1 Structural | JSON Schema keywords (`if/then`, `allOf`, bounds, patterns) | All tiers | "If productType is service, carrier must be empty" |
| T2 Decision logic | DMN-style decision tables, stored as registry data, evaluated server-side, exposed to the frontend for preview | Host + frontend preview | Discount matrix; credit-block rules |
| T3 Policy/workflow | Elsa Workflows processes (approvals, escalations, obligation monitoring), triggered by outbox events | Elsa engine embedded in the host | "Orders over 50K EUR require CFO approval" |

T2 uses decision tables (the DMN model: human- and machine-readable decision logic) as the format ([Apache KIE](https://kie.apache.org/drools/dmn/)); the TDS scope is a lightweight table evaluator, not a full DMN engine (evaluate a Drools/DMN integration only if non-tabular logic dominates).

**T3 engine decision (Lars, 2026-12-08): Elsa Workflows, adopted directly if the M17 spike passes the fitness bar.** Elsa is an open-source workflow and BPMN engine for .NET built for long-running, event-driven, integration-heavy processes ([Elsa Workflows](https://www.elsaworkflows.io/features)), and its fitness for this architecture is strong: Elsa 3 ships as a set of .NET libraries, so it embeds in the modular-monolith host with no separate server ([Elsa docs](https://docs.elsaworkflows.io/)); persistence goes through EF Core (PostgreSQL, dedicated `workflow` schema, with interrupted-workflow recovery) ([EF Core setup](https://docs.elsaworkflows.io/guides/persistence/efcore-setup)); tenant isolation was hardened across persistence and runtime state in Elsa 3.9 ([tenant isolation](https://www.elsaworkflows.io/blog/tenant-isolation-elsa-3-9-persistence)); and Elsa Studio provides the visual designer and monitoring surface, runnable as a single Blazor Server app ([Elsa Server + Studio](https://www.elsaworkflows.io/get-started/elsa-server-and-studio)). That combination is exactly what the flexibility and compliance overview need: flow visualization, easy per-tenant adjustment, and run-level evidence. The spike must confirm: (a) outbox-event triggering of workflow instances, (b) per-tenant workflow definition adjustment without code (L2-style overlays on workflow definitions), (c) execution-log completeness for evidence (who approved what, when, in which flow), and (d) workflow definition versioning. Fallback if the spike fails: hand-rolled outbox consumers behind the same `IApprovalFlow` seam, so the decision stays reversible.

**UI/UX and assistance:** T1 errors appear inline at the offending field with plain-language explanation; T2 outcomes shown as "why" panels ("discount 5%: tier B, order > 10K, from table 'Discount 2026.Q4'"); T3 approvals land in a human task list where the assistant summarizes what needs a decision and why, the standard human-in-the-loop escalation pattern for agentic actions ([Microsoft Foundry](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/when-ai-should-ask-for-help-human-in-the-loop-patterns-in-microsoft-foundry/4514357), [NeuralTrust](https://neuraltrust.ai/blog/human-in-the-loop-ai-agents)). The visual workflow definition doubles as the compliance overview: the flow picture, its guards, and each instance's execution log are the evidence pack an auditor gets.

### 6.8 Data ownership and correction-at-source propagation

Every field in the model declares who owns its truth, so corrections happen at the source and propagate downstream, never as local edits of copies.

- **Model:** `x-erplight.data-owner` (owning role/team) on every L0/L1 field (authored as C# attributes, flowing into the generated schema) and on every L2/L3 field (chosen in the field builder UI); entity-level owner as the fallback. `x-erplight.derived-from` marks fields that are projections of an owner field (same entity, another table, or another plugin).
- **Storage:** owner registry mapping owner ids to roles/parties (resolvable from org structures); derivation registry (source field path, target field paths, transform) versioned like schemas.
- **Propagation:** when a source-of-truth field changes, the outbox event drives idempotent propagation consumers that update derived copies in other fields, tables, and plugins; derived fields are read-only in every write path (API, MCP tools, forms). "Correct at the source": editing a derived field is refused with a link that navigates to the owning field and module.
- **Rules and guard tests:** no field without an owner at L0/L1; `derived-from` must reference a registered source; propagation runs are audited, re-runnable, and paired with a mismatch detector (like rollups); propagation lag is surfaced as a staleness indicator.
- **UI/UX and assistance:** field tooltips show the owner ("owned by Finance: master data"); the assistant warns "you are editing a derived value; the source is X, correct it there and 3 downstream fields update" with a preview of affected rows before propagation runs; a data-quality view lists fields whose source changed but whose copies have not caught up.

### 6.9 Customer contracts and obligations (cross-cutting)

Customer contracts interact with all areas: they are first-class entities, not PDF attachments.

- **Model:** `Contract` (parties via relationships 6.3, schema-constrained term structures, validity periods, renewal rules) plus an `Obligation` register (contract, party, obligationType, dueRule, status). Any module can reference a contract: orders to a framework agreement, SLAs in the Hosting module, treatment agreements in Health Care, ICT service clauses for DORA.
- **Storage:** contract and obligation tables in a Legal/Contracts plugin schema; the contract documents themselves are ingested through the Legaldesk pipeline (9.3), with clause-level graph links (Apache AGE) from contract text to parties, obligations, and transactions.
- **Rules:** renewal/expiry guards and obligation monitoring run as Elsa workflows (6.7): reminders, escalations, and blocked transitions (e.g. an order cannot ship against an expired contract). The compliance packs (section 10) read the contract register for the DORA register-of-ICT-services clause tracking and NIS2 supply-chain evidence.
- **UI/UX and assistance:** a contract timeline with obligations on a strip; the assistant answers from the contract corpus with clause citations ("what does our agreement with X say about liability?") and grounded planning help ("what happens if we miss this deadline?"); every obligation links to its Elsa instance and execution log, so the compliance overview and the flow overview are the same screen.

---

## 7. Industry verticalization (L1 modules)

### 7.1 Module template

Each industry ships as a plugin module following one template: `IPluginModule` + `IDataModule` (schema-per-plugin) + `ISchemaProvider` + `IEndpointContributor` (read-only minimal APIs first), plus: industry overlay schemas on core entities, new industry entities, industry category taxonomies, decision tables, compliance pack bindings (section 10), and UI metadata (`x-erplight.ui` section maps for the frontend). Reuse the M9 endpoint patterns; cross-plugin references stay logical Guids.

### 7.2 The ten initial modules and their anchoring standards

| Industry module | Anchor standard(s) | Notes |
|---|---|---|
| Manufacturing | ISA-95 Part 2 object model (equipment, material, personnel segments); B2MML as the XML expression at the ERP/MES boundary | Levels 3-4 boundary only; ErpLight is level 4, no MES ambitions ([SYMESTIC](https://www.symestic.com/en-us/blog/mes/isa95), [IACS Engineering](https://www.iacsengineering.com/erp-mes-integration-using-b2mml-xml-schemas/)) |
| Telecommunications | TM Forum Open APIs (TMF620 product catalog, TMF632 party, TMF622 service ordering) as interchange anchors | Check licensing: TM Forum specs generally require membership; anchor to the public API shapes, avoid copying proprietary material ([TM Forum](https://www.tmforum.org/open-digital-architecture/open-apis/product-catalog-management-api-TMF620/v5.0)) |
| Health Care | HL7 FHIR resource model (Patient, Practitioner, Organization, Observation, Encounter) for interoperability anchors | FHIR is open; map Party/Person to Patient/Practitioner deliberately, do not import the whole resource model ([HL7](https://www.hl7.org/fhir/overview.html)) |
| Insurance | ISO 20022 business concepts for payments/claims flows; national claim schemas | ISO 20022 repository licensing applies to commercial redistribution; use its business-model vocabulary as design guidance ([ISO 20022](https://www.iso20022.org/iso20022-repository/business-model)) |
| Financial Services | ISO 20022 Business Model (financial services concepts, message metamodel) | Same licensing note; the Business Model is explicitly "industry-agreed definitions of financial services concepts" ([ISO 20022](https://www.iso20022.org/iso20022-repository/business-model), [ISO](https://www.iso.org/standard/20022-1)) |
| Professional Services | No dominant standard; own model anchored on Projects/WorkEffort (existing TPH) + time/expense/billing | Ship first: it exercises the template with minimal standards risk |
| Travel | UN/CEFACT SCRDM (supply chain reference data model) for bookings/supply chain touchpoints | UN/CEFACT material is freely available ([UNECE](https://unece.org/fileadmin/DAM/cefact/documents/SCRDM_Project_deliverables.pdf)) |
| E-Commerce | GS1 code sets + UN/CEFACT cross-industry profiles for catalog/order interchange | GS1 keys (GTIN/GLN) as built-in code list ([GS1](https://ref.gs1.org/standards/uncefact-xml/archive)) |
| Digital Infrastructure / Software Hosting | Own model (tenants, subscriptions, resource pools, SLAs) + FinOps cost allocation hooks; TMF-shaped service/subscription patterns for interchange | Natural synergy with the multitenant/envelope-encryption patterns in the Field Guide ([Leanpub](https://leanpub.com/thesoftwarefieldguide)) |
| Knowledge Activation | Legaldesk substrate productized: pgvector + Apache AGE inside the ErpLight PostgreSQL; contracts and company knowledge ingested via the Legaldesk pipeline | The "activating knowledge" module: sections 6.9 and 9.3 |

Licensing (deferred, Lars 2026-12-08): for now ErpLight anchors to public API shapes and openly available material only, and no interchange feature promises certified conformance to a licensed standard; revisit licensing if and when a customer engagement demands it.

### 7.3 Company adaptation (L2 overlay workflow)

Admins compose per-company variants in a UI, not in code: pick industry module(s) (activatable per tenant), add overlay schemas (a field builder producing real JSON Schema), pick category taxonomy roots, adjust decision tables, tune statuses (narrow transitions, add company statuses as overlay `oneOf` variants). Each change is a registry version with audit; each tenant's effective schema is inspectable in the UI ("show me this entity's contract"), which doubles as the debugging tool.

---

## 8. Frontend and UX principles for AI-assisted work

### 8.1 Form-level principles (schema-driven)

1. **One contract, one rendering truth:** forms render from the effective schema via `json-subschema-form`; no field exists without a schema path, no schema path renders without UI metadata. This eliminates the form/logic drift class of bugs ([LogRocket](https://blog.logrocket.com/stop-fighting-schema-driven-form-validation/)).
2. **Progressive disclosure:** `x-erplight.ui` sections order fields (required first, advanced collapsed, industry sections after core); dense professional screens stay clean for casual users.
3. **Validate early, explain always:** field-level validation on blur, cross-field `if/then` on submit, every error rendered with the rule that produced it, in business language.
4. **Never a bare save failure:** server 422s map back to JSON-Pointer paths, so server and client errors are indistinguishable to the user.

### 8.2 Assistance-level principles (the AI layer)

1. **Assist, don't autopilot, by default:** every AI feature states its risk tier (from the Security Posture volume's structured-autonomy framing: autonomous only in the lowest tier) ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).
2. **Human-in-the-loop on consequential actions:** the assistant drafts, suggests, and explains; writes go through the same validated pipelines as human edits, and high-impact actions require explicit approval, the standard HITL escalation pattern ([Microsoft Foundry](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/when-ai-should-ask-for-help-human-in-the-loop-patterns-in-microsoft-foundry/4514357)).
3. **Agentic UX primitives:** streaming status, visible tool calls, approval cards, undo surfaces; these are the emerging standard frontend patterns for agent-driven interaction ([Zylos](https://zylos.ai/research/2026-05-28-agentic-ux-frontend-design-patterns-ai-agents/)).
4. **Transparency affordances:** AI involvement is always labeled, which satisfies and exceeds the AI Act Article 50 transparency duties that apply since 2 August 2026 ([European Commission](https://commission.europa.eu/news-and-media/news/safer-and-more-transparent-ai-2026-08-02_en)).
5. **Explain-the-number / show-the-rule / name-the-source:** every AI statement about data carries a link to the row, the rule version, or the document that grounds it. No ungrounded claims in finance-adjacent screens, full stop.
6. **AI literacy in-product:** tooltips and the assistant's "what can you do" surface include what the model cannot do and when it must defer to a human (aligns with the AI Act's AI-literacy duty in force since 2 February 2025) ([AI Act Service Desk](https://ai-act-service-desk.ec.europa.eu/en/ai-act/timeline/timeline-implementation-eu-ai-act)).

### 8.3 Per-area assistance map (summary)

| Area | Assistance the user gets | UX principle |
|---|---|---|
| Hierarchies | NL tree questions, move previews, change summaries | Preview before structural change |
| Aggregations | Explain-the-number drilldowns, anomaly flags | Traceability beats pretty dashboards |
| Relationships | Graph answers, expiry warnings, dedup suggestions | Suggest, human confirms |
| Categories | Category suggestion from content, standards tooltips | Enrichment is reversible |
| Status | Guard pre-checks, next-best-action, time machine | Prevent, don't reject |
| Contact | Dedup, consent state hints, erasure previews | Privacy is visible, not buried |
| Rules | Why-panels, table diffs, approval summaries | The rule is never a black box |
| Compliance | Control status, incident timers, retention clock | Regulator-ready evidence one click away |

---

## 9. AI assistance architecture

### 9.1 MCP tool surface: workflow-exposed, permission-aligned (decided 2026-12-08)

The registry is the machine-readable description of the business, so it is also the AI surface, but the surface is deliberately narrow:

- **One tool surface per module** (host tools plus one per plugin), generated from the registry per the MCP specification's tool-definition model ([Model Context Protocol](https://modelcontextprotocol.io/specification/2026-07-28)).
- **Workflows, not CRUD, are the exposure unit.** Tools primarily expose registered workflows (Elsa definitions, 6.7) and heavily validated operations: a tool's input schema is the workflow's input schema, its output is the workflow result, and full-schema validation plus business-rule pre-checks run before anything touches data. There is deliberately no generic "write any field" tool.
- **Permission alignment:** the per-session tool list is the intersection of the user's permissions (per-module policy claims from the M9 auth setup) and the module's exposed workflows. A tool the user could not invoke as a human does not exist in their tool schema at all. `x-erplight.ai` exposure levels additionally remove never-exposed fields from all tool inputs and outputs structurally.
- **Business rules covered twice:** workflow guards and decision tables re-run server-side at execution time, so even a malformed or adversarial tool call cannot bypass rules or status transitions; violations return as structured errors the agent must surface to the user, never silent retries.

### 9.2 Structured autonomy and guardrails

- **Risk tiers per capability** (mirroring the Security Posture volume's EU AI Act tiering): tier 1 read-only Q&A; tier 2 draft/suggest (writes require a human click); tier 3 autonomous execution within a bounded playbook (e.g. data cleanup) with full audit; nothing touches money movement or regulatory filings without human approval ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).
- **Automated decisions and GDPR Article 22:** any assistant output with legal or similarly significant effect on a person is designed as decision *support* with a human decision-maker on the critical path, keeping ErpLight deployers inside the Article 22 boundaries the book's ethical-audit chapters target ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).
- **Agent behavior permissioning (decided 2026-12-08: build-time SBOB):** each plugin's exposed tool surface is generated together with a signed behavior profile (SBOB lineage: permitted verbs per module and workflow, diff-gated in CI like org decision #26), so an assistant bundle's permitted verbs are a signed artifact rather than a prompt promise. A few explicitly declared exceptions may validate at runtime instead of build time; every exception must be named in the profile and re-approved on change.
- **Cost governance:** token accounting per tenant/module per the Connectivity volume's LLM-gateway cost discipline ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).

### 9.3 Knowledge activation module (Legaldesk substrate)

The Knowledge Activation module productizes what the internal Legaldesk repo already implements in production shape: a GraphRAG pipeline living entirely inside PostgreSQL on .NET 9, with cited answers ([DevelApp-ai/Legaldesk](https://github.com/DevelApp-ai/Legaldesk), README and TDS inspected 2026-12-08):

1. **Same-database GraphRAG:** the ErpLight PostgreSQL instance gains the two proven Legaldesk extensions: **pgvector** (vector similarity) and **Apache AGE** (property graph with Cypher traversal) alongside EF Core. Legaldesk's query flow (query embedding, pgvector search, AGE traversal, context assembly, LLM synthesis with citations) is the reference pattern; its answer synthesis works against Mistral or a local OpenAI-compatible runtime, which fits the EU data-residency posture.
2. **Ingestion pipeline reuse:** Legaldesk's ingestion stages (source detection, preprocessing, structure-aware chunking via MarkdownStructureChunker with local ONNX embeddings, graph construction, vector storage, versioned ingest with supersede and deletion sync) extend from legal documents to the full company corpus: contracts (6.9), policies, SOPs, and schema-aware chunks of entity data (field descriptions and enum vocabularies included), per bounded context, the Ownership of Data blueprint for accurate RAG ([Leanpub](https://leanpub.com/b/theagileenterpriseplaybook)).
3. **Contracts first:** the highest-value corpus is customer contracts (6.9): clause-level AGE links connect contract text to parties, obligations, and transactions, so "what does our agreement with X say about liability?" answers with citations and a jump link into the obligation register.
4. **Answer integrity:** retrieval answers always list sources; if grounding confidence is low the assistant says so instead of guessing, the single most important trust rule for enterprise RAG.
5. **Deployment heritage:** Legaldesk already documents both a Talos/Kubernetes production profile and a k3s single-node local runtime, matching the experiment platform decision (5.6); the module reuses those profiles rather than inventing new deployment machinery.

---

## 10. Compliance by design (EU pack)

The compliance generator derives most evidence from schema annotations and registry metadata. Facts cited per regulation; ErpLight's feature mapping follows.

### 10.1 GDPR

- **Data map as a build artifact:** personal-data annotations generate the record-of-processing inputs: which fields in which modules hold which categories. The deletion-architecture literature is blunt that a maintained data inventory is the prerequisite for everything else ([Aegontech](https://www.aegontech.dev/blog/data-privacy-engineering-gdpr-deletion-architecture-2026)).
- **Erasure and retention:** erasure workflows per party (anonymize contact mechanisms, tombstone references, keep legal-hold invoices), retention classes resolved by policy tables; every entity row carries retention state. Backups and outbox history get the same treatment, since erasure requests must reach secondary stores too, the hard 80% of deletion architecture ([Aegontech](https://www.aegontech.dev/blog/data-privacy-engineering-gdpr-deletion-architecture-2026)).
- **Pseudonymization by default** on analytics/ML surfaces: export views expose tokenized identifiers; only the Privacy module can re-link.
- **Article 22:** see 9.2; automated decision surfaces ship with human-in-the-loop paths.

### 10.2 NIS2 (cross-industry, all modules)

NIS2 Article 21(2) requires ten minimum measures, from risk-analysis policies to incident handling, supply-chain security, crypto policy, and MFA ([NIS2-Scoring](https://www.nis2scoring.eu/en/nis2-risk-management-measures/)); ErpLight maps as follows:

| NIS2 Art. 21(2) measure | ErpLight feature |
|---|---|
| (a) Risk analysis policies | Module-level risk register entries + control status |
| (b) Incident handling | Incident register with roles and timelines (24h early warning / 72h notification / 1-month final report), templates pre-filled from audit logs |
| (c) Business continuity, backup | Backup/restore runbooks per module; restore-test records |
| (d) Supply chain security | Supplier register with security clauses; SBOB profiles as software provenance evidence |
| (e) Secure development | Existing CI/CD gates + schema guard tests; vulnerability handling records |
| (f) Effectiveness assessment | Control self-assessment checklists per module |
| (g) Cyber hygiene / training | AI-literacy + hygiene training records (AI Act synergy) |
| (h) Cryptography policy | Key/algorithm inventory from the envelope-encryption layer |
| (i) HR security, access, assets | Role/access reviews from the auth plugin; asset inventory from module registry |
| (j) MFA / secure comms | Zitadel-based auth with MFA; emergency comms plan templates |

Incident-reporting clock support matters because NIS2 reporting windows are tight (24h/72h/1 month) ([ITSecOps](https://itsecops.cloud/whitepapers/nis2-compliance-guide/), [European Commission](https://digital-strategy.ec.europa.eu/en/policies/nis2-directive)).

### 10.3 DORA (Financial Services + Insurance modules)

DORA applies to financial entities and is supervised by authorities such as EIOPA for insurance ([EIOPA](https://www.eiopa.europa.eu/digital-operational-resilience-act-dora_en)); its incident reporting has formal templates under RTS 2025/301 ([Regulation-DORA.eu](https://www.regulation-dora.eu/pdf/rts-incident-reporting.html)) and regulators publish the major-incident reporting flow ([Central Bank of Ireland](https://www.centralbank.ie/regulation/digital-operational-resilience-act-dora/reporting-major-ict-related-incidents-and-significant-cyber-threats)). The FS and Insurance modules ship a DORA pack: ICT risk register (mapped to module risk entries), register of ICT services (third-party providers from the supplier register, contract clause tracking), an ICT incident capability (DORA classification/timeline fields on the incident register, distinct from NIS2 fields), resilience-testing records, and an audit trail dense enough to evidence all of the above. Design note: one incident entity with regulation-specific field sets via L2 overlays, not two incident systems.

### 10.4 EU AI Act

Timeline anchors (verified against the Commission service desk): transparency rules (Article 50) apply and enforcement started 2 August 2026; Annex III high-risk obligations apply from 2 December 2027; high-risk in regulated products (Annex I) from 2 August 2028 ([AI Act Service Desk](https://ai-act-service-desk.ec.europa.eu/en/ai-act/timeline/timeline-implementation-eu-ai-act)). Consequences for the TDS:

- The assistant suite is designed as **transparency-obligation territory, not high-risk**: no biometrics, no credit scoring, no employment decisions. Each capability is classified in an **AI register** (registry table: capability, tier, transparency artifact, evaluation record), so an ErpLight deployer can answer "which AI systems do you run?" in one export.
- **Transparency in UX is a hard requirement**, implemented as the labeling affordances in 8.2, aligned with the Commission's transparency guidelines ([European Commission](https://digital-strategy.ec.europa.eu/en/policies/guidelines-ai-transparency-obligations)).
- **Log every AI interaction** (prompt, tool calls, outputs, approval decisions) into the tenant-scoped audit store, with retention classes; this doubles as evaluation data.
- Health Care module caution: if a customer deploys assistant outputs into clinical decision support, that can cross into high-risk territory; the module ships a deployment-mode flag that disables autonomous tiers and documents the boundary.

---

## 11. Governance, versioning, and evolution

- **Additive-only evolution** within a major schema version; removals require a deprecation record, dual-read window, and a migration path for stored `data_schema_ver` values.
- **Drift gates** (org decision #26 pattern): committed L0/L1 schemas regenerate byte-identically in CI `--check` mode; L2/L3 overlays validate against the registry's structural rules on save.
- **Guard-test culture:** every hard invariant named in this TDS (annotations present on personal data, no unregistered `$ref`, cycle-free hierarchy moves, additive evolution, promotion backfills complete) gets a guard script or CI test, the same philosophy that hardened the deploy pipelines.
- **Registry sovereignty:** one host per installation owns its registry; cross-environment moves export/import as versioned, checksummed bundles.

---

## 12. Milestone plan (proposed, M15-M24)

| Milestone | Content | Exit criteria |
|---|---|---|
| M15 | Schema Registry + Composition Engine (SharedKernel 1.4.0): registry tables, versioning, overlay composition (most-restrictive-wins merge), annotation vocabulary incl. data-owner, .NET validator pipeline (full 2020-12 + JSON-Pointer), drift gate, effective-schema inspector (layer attribution, invalid-trace, correction), benchmark suite 5.6 | Core entity effective schemas served; inspector demo on a seeded merge conflict; benchmark report published; guard tests green |
| M16 | Modeling primitives library: hierarchies (ltree), categories, statuses (transition tables), contact mechanisms, relationships | All primitives shipped with tests + UI components + guard tests |
| M17 | Business rules T2 (decision tables + why-panels); T3 via the Elsa Workflows spike then rollout (approvals, escalations, obligation monitoring; per-tenant flow adjustment in Studio) | Spike report against the 6.7 fitness bar; Manufacturing pilot rules + one contract-obligation flow run end-to-end in Elsa; execution-log evidence pack demo |
| M18 | Compliance pack generator: data map, retention/erasure, audit store, NIS2/DORA registers, AI register | GDPR erasure drill + NIS2/DORA register export demo |
| M19 | Industry pilot: Professional Services (template shakedown), then Manufacturing (ISA-95 anchored) | Two live modules; template frozen v1 |
| M20 | Financial Services + Insurance (ISO 20022 vocabulary, DORA pack deep) | DORA register + ISO 20022 payment flow demo |
| M21 | Health Care (FHIR anchors, strict AI tiers) | Patient/Practitioner interchange demo |
| M22 | Telecommunications + Digital Infrastructure/Hosting | TMF-shaped catalog/ordering interchange demo |
| M23 | E-Commerce + Travel (GS1/SCRDM) | GTIN/GLN catalog demo |
| M24 | Knowledge Activation on the Legaldesk substrate (pgvector + Apache AGE, contracts-first ingest) + customer contracts Q&A with citations + AI assistant suite (per-module workflow-exposed MCP tools, copilot, HITL, AI register) | Tiered assistant live in pilot tenant; contract question answered with clause citations; AI Act transparency evidence pack |

Sequencing rationale: registry and primitives first (everything depends on them), compliance before the AI layer (the AI register and audit store must exist when the assistant lands), standards-heavy industries after the template is proven on Professional Services and Manufacturing.

---

## 13. Decisions taken (2026-12-08) and remaining research questions

**Decided by Lars:**

1. **Validator requirements confirmed:** full draft 2020-12 keyword support and JSON-Pointer error paths are hard requirements; candidate validators are benchmarked against that bar, not re-litigated.
2. **Overlay merge semantics adopted:** most restrictive constraint wins; an override requires an explicit, audited justification flag in the registry. Because merges will misbehave in production, the registry ships with an effective-schema inspector: per-property layer attribution (which layer contributed which keyword), layer-by-layer diffs, a "why is this invalid" trace naming the conflicting layers and rules, and a correction workflow (revert an overlay version, or add a justified override), all audited. The inspector is an M15 exit criterion.
3. **MCP tool surface:** per-module, permission-aligned, workflow-exposed with heavy validation (section 9.1).
4. **SBOB integration at build time** for the plugins, with a few explicitly declared runtime-validated exceptions (section 9.2).
5. **Standards licensing deferred:** anchor to public API shapes and openly available material only (section 7.2).
6. **Experiment platform:** local Z-13 via LocalWork, or the test cluster; never production (section 5.6).
7. **Elsa Workflows:** evaluate for direct use as the T3 engine; adopt if the M17 spike passes the fitness bar (section 6.7).
8. **Data ownership:** field-level owners with correction-at-source and downstream propagation are first-class requirements (section 6.8).
9. **Customer contracts** interact with all areas, powered by the Legaldesk GraphRAG substrate (sections 6.9, 9.3).

**Remaining open research questions:**

1. **`pg_jsonschema` in the write path:** measure per-row overhead vs host-only validation; decide whether DB-level validation is defense-in-depth or hot-path cost.
2. **ltree at scale:** subtree size limits and GiST bloat on very wide hierarchies (100K+ nodes) with frequent moves.
3. **RLS + partitioning interaction** at multi-tenant scale; benchmark before choosing tenant partitioning for any table.
4. **Agent reliability testing methodology** for workflow-exposed MCP tools (reliability drills on the experiment platform).
5. **Embedding refresh cost** and staleness windows for the Knowledge Activation module; per-tenant index isolation strategy.
6. **GDPR erasure in the outbox/event history:** event payloads contain erased data; decide between crypto-shredding (encrypt sensitive payload fields per data subject) or payload minimization in events; the audit trail must remain intact and meaningful.
7. **Apache AGE and pgvector operational limits** at ErpLight scale (graph size, Cypher vs recursive SQL cost) and extension versioning against the target PostgreSQL major, on the experiment platform.

---

## 14. Source Notes

| Source | Credibility | Last updated |
|---|---|---|
| [The Agile Enterprise Playbook bundle (FOCUS Methodology, 5 volumes) - Leanpub](https://leanpub.com/b/theagileenterpriseplaybook) | 5/5 (author's own framework) | 2026-10-21 |
| [The Software Field Guide - Leanpub](https://leanpub.com/thesoftwarefieldguide) | 5/5 (author's own framework) | 2026-11-19 |
| [NIS2 Article 21 measures - NIS2-Scoring](https://www.nis2scoring.eu/en/nis2-risk-management-measures/) | 4/5 | 2026 |
| [NIS2 Directive overview - European Commission](https://digital-strategy.ec.europa.eu/en/policies/nis2-directive) | 5/5 | - |
| [NIS2 compliance guide (24h/72h/1-month reporting) - ITSecOps](https://itsecops.cloud/whitepapers/nis2-compliance-guide/) | 3/5 | 2026 |
| [DORA overview - EIOPA](https://www.eiopa.europa.eu/digital-operational-resilience-act-dora_en) | 5/5 | - |
| [DORA incident reporting RTS 2025/301 templates](https://www.regulation-dora.eu/pdf/rts-incident-reporting.html) | 4/5 | 2025 |
| [DORA major incident reporting - Central Bank of Ireland](https://www.centralbank.ie/regulation/digital-operational-resilience-act-dora/reporting-major-ict-related-incidents-and-significant-cyber-threats) | 5/5 | - |
| [EU AI Act implementation timeline - AI Act Service Desk (EC)](https://ai-act-service-desk.ec.europa.eu/en/ai-act/timeline/timeline-implementation-eu-ai-act) | 5/5 | 2026 |
| [AI Act transparency obligations in effect 2 Aug 2026 - Cooley](https://www.cooley.com/news/insight/2026/2026-08-03-eu-ai-act-transparency-obligations-take-effect-2-august-2026) | 4/5 | 2026-08-03 |
| [Safer and more transparent AI - European Commission](https://commission.europa.eu/news-and-media/news/safer-and-more-transparent-ai-2026-08-02_en) | 5/5 | 2026-08-02 |
| [AI transparency guidelines - European Commission](https://digital-strategy.ec.europa.eu/en/policies/guidelines-ai-transparency-obligations) | 5/5 | - |
| [GDPR deletion architecture - Aegontech](https://www.aegontech.dev/blog/data-privacy-engineering-gdpr-deletion-architecture-2026) | 3/5 | 2026 |
| [ISO 20022 Business Model](https://www.iso20022.org/iso20022-repository/business-model) | 5/5 | - |
| [ISO 20022-1:2026 metamodel - ISO](https://www.iso.org/standard/20022-1) | 5/5 | 2026 |
| [TMF620 Product Catalog Management API v5.0 - TM Forum](https://www.tmforum.org/open-digital-architecture/open-apis/product-catalog-management-api-TMF620/v5.0) | 5/5 | 2025 |
| [TMF632 Party API swagger - tmforum-apis (GitHub)](https://github.com/tmforum-apis/Open_Api_And_Data_Model/blob/master/apis/TMF632_Party/swaggers/TMF632-Party-v4.0.0.swagger.json) | 4/5 | - |
| [HL7 FHIR overview (R5)](https://www.hl7.org/fhir/overview.html) | 5/5 | - |
| [ISA-95 MES/ERP integration - SYMESTIC](https://www.symestic.com/en-us/blog/mes/isa95) | 3/5 | 2026 |
| [ERP-MES integration with B2MML - IACS Engineering](https://www.iacsengineering.com/erp-mes-integration-using-b2mml-xml-schemas/) | 3/5 | - |
| [UN/CEFACT SCRDM public review deliverables - UNECE](https://unece.org/fileadmin/DAM/cefact/documents/SCRDM_Project_deliverables.pdf) | 5/5 | - |
| [GS1 UN/CEFACT XML profiles](https://ref.gs1.org/standards/uncefact-xml/archive) | 5/5 | - |
| [JSONB vs EAV for extensions - Evolveum MidPoint](https://docs.evolveum.com/midpoint/projects/midscale/design/repo/repository-json-vs-eav/) | 4/5 | 2022 |
| [JSONB vs EAV comparison - BSWEN](https://docs.bswen.com/blog/2026-04-24-jsonb-vs-eav-postgresql/) | 3/5 | 2026-04-24 |
| [JSONB GIN operator class guide - pgdba.dev](https://pgdba.dev/posts/indexing-jsonb-columns-postgresql) | 3/5 | - |
| [PostgreSQL JSON queries + pg_jsonschema - Jsonic](https://jsonic.io/guides/json-postgresql) | 3/5 | - |
| [JSON Schema draft 2020-12 practical guide - JsonMind](https://www.jsonmind.com/guides/json-schema-2020-12) | 3/5 | 2026-11-17 |
| [JSON Schema architecture guide - Lintify](https://lintify.dev/guides/json-schema-validation-architecture/) | 3/5 | 2026-03-15 |
| [Contract-first validation strategy - norbix.dev](https://norbix.dev/posts/json-schema/) | 3/5 | - |
| [Schema-driven form validation - LogRocket](https://blog.logrocket.com/stop-fighting-schema-driven-form-validation/) | 3/5 | 2026-03-16 |
| [Runtime form validation with backend schemas - A. C. Cohen](https://asherccohen.com/blog/schema-validation-for-runtime-form-validation-with-json-schema) | 3/5 | 2026-05-10 |
| [ltree vs WITH RECURSIVE - CYBERTEC](https://www.cybertec-postgresql.com/en/postgresql-ltree-vs-with-recursive/) | 4/5 | 2020 |
| [Recursive CTE vs ltree - Encore](https://encore.dev/articles/threaded-comments-postgres) | 3/5 | 2026-11-23 |
| [Storing trees in SQL - drawdb](https://www.drawdb.app/blog/hierarchical-data-sql) | 3/5 | - |
| [DMN decision tables - Apache KIE (Drools)](https://kie.apache.org/drools/dmn/) | 4/5 | - |
| [Human-in-the-loop patterns - Microsoft Foundry](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/when-ai-should-ask-for-help-human-in-the-loop-patterns-in-microsoft-foundry/4514357) | 4/5 | 2026 |
| [Human-in-the-loop AI agents guide - NeuralTrust](https://neuraltrust.ai/blog/human-in-the-loop-ai-agents) | 3/5 | 2026-10 |
| [Agentic UX frontend patterns - Zylos](https://zylos.ai/research/2026-05-28-agentic-ux-frontend-design-patterns-ai-agents/) | 3/5 | 2026-05-28 |
| [MCP specification 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28) | 5/5 | 2026-07-28 |
| [Multi-tenant custom fields architecture - Kopra](https://kopra.dev/blog/multi-tenant-custom-fields-architecture) | 3/5 | 2026-03-27 |
| [Headless ERP for modernization - Infor](https://www.infor.com/blog/headless-erp-digital-modernization) | 4/5 | 2025-12-24 |
| [Elsa Workflows features page](https://www.elsaworkflows.io/features) | 4/5 (vendor docs) | 2026 |
| [Elsa 3 documentation](https://docs.elsaworkflows.io/) | 4/5 (vendor docs) | 2026 |
| [Elsa EF Core persistence setup](https://docs.elsaworkflows.io/guides/persistence/efcore-setup) | 4/5 (vendor docs) | - |
| [Elsa 3.9 tenant isolation in persistence](https://www.elsaworkflows.io/blog/tenant-isolation-elsa-3-9-persistence) | 4/5 (vendor blog) | 2026-09-27 |
| [Elsa Server + Studio, Blazor Server](https://www.elsaworkflows.io/get-started/elsa-server-and-studio) | 4/5 (vendor docs) | 2026 |
| [DevelApp-ai/Legaldesk (internal repo; README and TDS inspected)](https://github.com/DevelApp-ai/Legaldesk) | 5/5 (own system, inspected) | 2026-12-08 |

**Caveats:** Third-party blog sources (3/5) informed technique comparisons, but the TDS mandates its own benchmarks before performance claims are trusted. Standards licensing is deferred by decision (2026-12-08); the section 7.2 licensing notes are flags, not clearance. Elsa Workflows claims come from vendor documentation; the M17 spike must verify event triggering, per-tenant definition adjustment, and execution-log completeness on the experiment platform before adoption is final. The author's Leanpub book pages describe volume scopes and were used for framework terminology (FOCUS, BBEC, structured autonomy), not for verbatim process prescriptions.

---

## 15. Decision log and remaining decisions

**Decided by Lars (2026-12-08):** validator requirements (full 2020-12 + JSON-Pointer paths); overlay merge proposal adopted, with effective-schema error inspection and correction tooling as an M15 exit criterion; MCP surface is per-module, permission-aligned, and workflow-exposed with heavy validation; SBOB at build time for plugins with declared exceptions; standards licensing deferred; experiments run on the local Z-13 via LocalWork or the test cluster; field-level data ownership with correction-at-source propagation is first-class; customer contracts interact with all areas on the Legaldesk substrate; evaluate Elsa Workflows for direct use as the T3 engine.

**Still to decide:**

1. **Pilot industry** (proposal: Professional Services first as template shakedown, Manufacturing as first standards-anchored module).
2. **Milestone numbering and fit** of M15-M24 against the current tracker.
3. **The SBOB exception list:** which tool capabilities, if any, validate at runtime instead of build time.
4. **Contract module placement:** own plugin (Legal/Contracts) for entities and obligations, with Knowledge Activation owning only ingestion/RAG (proposal), or everything in one module.