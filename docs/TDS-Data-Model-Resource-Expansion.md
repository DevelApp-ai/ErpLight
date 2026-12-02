# ErpLight Expansion TDS — Data Model Resource models, PluginJobRunner timed execution, Kubernetes

| Field | Value |
| --- | --- |
| Version | 1.0 (draft for review) |
| Date | 2026-12-02 |
| Author | Vibe, for Lars Buch (DevelApp) |
| Status | Draft — review, then milestone M1 merge |
| Related | [ErpLight](https://github.com/DevelApp-ai/ErpLight), [Data-Model-Resource](https://github.com/DevelApp-ai/Data-Model-Resource) (internal), [RuntimePluggableClassFactory](https://github.com/DevelApp-ai/RuntimePluggableClassFactory), [PluginJobRunner](https://github.com/DevelApp-ai/PluginJobRunner), [develapp-k8s-testkit](https://github.com/DevelApp-ai/develapp-k8s-testkit), DevelApp-Repo-Global decision [#89](https://github.com/DevelApp-ai/DevelApp-Repo-Global/issues/89) |

## 1. Purpose and scope

Move ErpLight from a RuntimePluggableClassFactory 2.0.1 **demonstration** to a **working
ERP**: real per-plugin persistence derived from the licensed Data Model Resource Book
Volume 1 models (internal `Data-Model-Resource` repo), plugin-contributed APIs, a
formalized integration (ESB) layer, timed/scheduled execution via PluginJobRunner (org
decision #89), and first-class Kubernetes deployment.

Non-goals: replacing the modular-monolith host with microservices; any public exposure of
licensed model content; multi-tenancy; exactly-once event delivery.

## 2. As-is (verified in the repo on 2026-12-02)

- **Host** (`src/ERP.Host`): ASP.NET Core 8 Blazor Server app (interactive server
  components), JWT bearer + Identity, `/health/live` + `/health/ready`, correlation-ID
  middleware, `MapRazorComponents` only — no controllers are mapped by the host.
- **Plugin runtime**: `DevelApp.RuntimePluggableClassFactory` **2.0.1**,
  `FilePluginLoader` over `src/ERP.Host/plugins`, `PluginClassFactory<IPluginModule>`,
  per-plugin collectible `AssemblyLoadContext` (`PluginLoadContext`).
- **Plugins** (`src/plugins/{Finance,Inventory,Products,Orders}`): plain class libraries
  (`Microsoft.NET.Sdk`) containing only the module class (`IPluginModule` +
  `INavigationProvider`), `Services/` and `Events/`.
  - **Plugins contain neither UI nor API endpoints today.** No Razor components and no
    controllers exist in any plugin project (repo-wide code search: the only "controller"
    hit is a README next-step TODO, "Plugin-contributed API controllers"). The UI is owned
    by the host (`Components/Pages`, `Layout/DynamicNavMenu.razor` renders the
    plugin-contributed `NavigationItem` metadata). Plugins expose business services via DI
    (`ConfigureServices`) and may hook middleware (`Configure(IApplicationBuilder)`), but
    none map routes today.
  - The "enterprise service bus" form ErpLight already has is the **in-process
    domain-event bus**: `IEventPublisher` / `EventPublisher` publishes `DomainEvent`s to
    all `IEventHandler<T>` handlers resolved from DI. In-process only — no persistence,
    no external transport.
- **Persistence**: none per plugin (demo in-memory services); Identity uses a SQL Server
  LocalDB default connection.
- **Packaging/deploy**: plugins are packable NuGet (`DevelApp.ErpLight.Plugin.*`); the
  DevOps guide sketches Docker but there is **no Dockerfile**; CI = `ci-cd.yml` +
  `codeql.yml`.
- **Docs**: `docs/` holds the .docx TDS, DevOps guide and a mostly-unchecked
  `Production-Readiness-TODO.md`.

## 3. Requirements

Functional:

- **R1** Per-plugin relational persistence with EF Core migrations (schema per plugin).
- **R2** DMR Volume 1–derived entities for party, product, order, shipment, invoice,
  accounting, HR and projects (mapping in §5).
- **R3** Plugin-contributed API endpoints (minimal APIs + OpenAPI per plugin).
- **R4** Integration events across plugins and to external systems (ESB-lite, §4.3).
- **R5** Scheduled/timed jobs (cron) on the PluginJobRunner substrate, including
  Kubernetes `batch/v1` Jobs for heavy work.
- **R6** Containerized Kubernetes deployment (k3s for dev/CI validation, 3 Talos clusters
  for production) with probes, RBAC and plugin hot-loading.
- **R7** License compliance: no raw DMR content in the public ErpLight repo (§6).

Non-functional: health probes, correlation IDs + OpenTelemetry, CI green (`ci-cd.yml`,
`codeql.yml` + org PR checks), one PR per milestone squash-merged, no commercial-license
test dependencies (FluentAssertions rule, PJR #33), PostgreSQL as the org-standard
database (PJR #29 precedent).

## 4. Target architecture

### 4.1 Runtime and plugin contract v2

- Upgrade `DevelApp.RuntimePluggableClassFactory` 2.0.1 → **2.1.22**: `IPluginSecurityValidator`
  allowlist, `UnloadPlugin`/`PluginWatcher` hot-swap, and the
  `DevelApp.RuntimePluggableClassFactory.Containerized.Kubernetes` package.
- Keep **in-process** loading for interactive modules; add optional **containerized**
  execution for batch/integration plugins via the Kubernetes package (hybrid execution
  model; measured on the k3s rig: cold pod create ≈ 2.0 s, `ExecuteAsync` dispatch ≈ 35 ms).
- `IPluginModule` stays the base contract. Add optional capability interfaces in
  `ERP.SharedKernel/Contracts`:
  - `IDataModule` — schema name, `DbContext` registration, migrations assembly.
  - `IEndpointContributor` — `MapEndpoints(IEndpointRouteBuilder)`; this is where plugin
    APIs come from (answers R3). UI stays host-owned for now; a Razor-class-library
    micro-frontend option is a later milestone.
  - `INavigationProvider` — unchanged (navigation metadata; the host renders it).
  - `IJobExecutor` (PJR `PluginInterface`, module `JobExecutor`) — timed work hosted by
    PluginJobRunner per decision #89.

### 4.2 Data layer from Data Model Resource

- Source of truth: the internal `DevelApp-ai/Data-Model-Resource` repo (Wiley Vol 1
  CD-ROM). Use `reports/*.htm` for entity/attribute/relationship semantics (88 subject
  areas), `data model diagrams/` for ER views, `sql server/logicaldm` for structure.
- Per plugin: EF Core entities mapped from the assigned subject areas; **schema per
  plugin** (`party`, `products`, `orders`, `inventory`, `finance`, `hr`, `projects`) in
  PostgreSQL; one migrations assembly per plugin; startup **auto-migrate** with a
  PostgreSQL advisory lock before Kestrel accepts requests, fail-fast if the DB is
  unreachable within the configured budget (the PJR #31 pattern).
- Switch the default database from SQL Server LocalDB to **PostgreSQL (Npgsql)** — the
  org direction (PJR #29); keep a SQL Server provider option behind config for dev.
- Keep domain model vs persistence model separated per plugin (PJR open todo as a lesson).

### 4.3 Integration / ESB-lite

Formalize the current in-process event bus into an `IEventBus` with two transports:

1. `InProcessEventBus` — today's `EventPublisher` behavior, default for same-host plugin
   events.
2. `OutboxEventBus` — integration events written to a PostgreSQL **outbox table in the
   same transaction** as the state change, then dispatched by a background dispatcher to
   in-process handlers and to external adapters (HTTP webhooks first; a message broker can
   come later).

Correlation ID on every event; trace via an `ActivitySource` aligned with PJR's
`DevelApp.PluginJobRunner` tags so job-path traces join up across hosts.

**Timed execution** rides PluginJobRunner (decision #89): Quartz.NET cron/interval jobs
defined in `JobExecutorModel`, executed by `JobExecutor` plugins. ErpLight modules emit
jobs (payment dunning, reorder-point checks, ETL refresh of the DMR data-warehouse star
schemas, report generation). The optional `KubernetesJobExecutor` (PJR #19) materializes
Quartz schedules as `batch/v1` Jobs — opt-in and **default-off** (org G4), deterministic
Job names (idempotent re-schedules), status/terminal reason written back to the Job row,
`KubeConfigPath`/`KubeContext` travel with the workload across clusters.

### 4.4 Security

- Keep JWT bearer + Identity; add per-plugin authorization policies; plugin trust
  allowlist via RPCF's `IPluginSecurityValidator` (approved plugin names + version
  compatibility).
- API-key header pattern for service-to-service calls (PJR style, key from env); anonymous
  `/health` probes only via opt-in env (`AllowAnonymousHealthProbes`, org G4, default-off).
- Secrets via environment / Kubernetes Secrets (External Secrets later); nothing in the
  repo.

### 4.5 Observability

Keep the correlation-ID middleware; wire a real OpenTelemetry exporter (AspNetCore, EF
Core, Http instrumentation packages are already referenced) and align activity-source
names with `DevelApp.PluginJobRunner` for job-path correlation.

### 4.6 Kubernetes

- **Images**: `ghcr.io/develapp-ai/erplight-host` (ERP.Host + SharedKernel, plugins baked
  into `/app/plugins` or mounted from a PVC); optional per-plugin images for containerized
  execution. Dockerfile + release pipeline modeled on PJR (container image + NuGet
  packages + self-contained binaries).
- **Plugin directory resolution** like PJR #21: env `ERPLIGHT_PLUGIN_DIRECTORY` → config
  key → `./plugins`, always resolved absolute (avoids the `UriFormatException` crashloop
  class of bugs found by the rig).
- **Manifests** (kustomize or Helm): Deployment (replicas, resources, HPA), Service,
  Ingress, ConfigMap, Secrets; probes `/health/live` (process + plugin loader, DB-free)
  and `/health/ready` (DB + plugin system), anonymous exemption opt-in; PostgreSQL via
  CloudNativePG or managed; startup auto-migration (§4.2); graceful plugin shutdown via
  the existing `ApplicationStopping` hook.
- **RBAC** least privilege for the containerized-plugin and job paths: pods
  create/get/list, `pods/exec` **create and get** (WebSocket exec authorizes with `get`,
  k8s issue 78741 — rig lesson), jobs create/get/list/update; no wildcards.
- **Environments**: k3s single-node (develapp-k8s-testkit rig) for dev/CI validation; three
  Talos clusters for production parity; workload moves carry `KubeConfigPath`/`KubeContext`
  with the workload (PJR #19) so triggers keep firing after a move.
- **Validation**: extend `develapp-k8s-testkit` with an ErpLight suite (image pull,
  health probes, plugin discovery/load, event publish, job dispatch, chaos restart), with
  the rig's lessons baked in (jsonpath not `get -o json`, deletion polls for destroys,
  command-bearing exec configurations, regcred pull secrets for ghcr).

## 5. DMR Volume 1 → ErpLight mapping

Subject areas and sample entities are taken from `reports/Subject data areas and entities
and figures for data models.htm` in the internal model repo.

| DMR Vol 1 subject areas | ErpLight plugin | Sample entities | Notes |
| --- | --- | --- | --- |
| 2-1 … 2-13 Party (organization, person, party definition/roles/relationships, addresses, contact mechanisms, communication events) | new `ERP.Plugin.Party` (CRM core) | PARTY, PERSON, ORGANIZATION, PARTY ROLE, CUSTOMER, POSTAL ADDRESS, CONTACT MECHANISM, COMMUNICATION EVENT | Shared kernel already has Entities/; party is referenced by orders, invoicing, HR |
| 3-1 … 3-10 Product (definition, category, identification, features, suppliers, inventory storage, pricing, cost, components) | `ERP.Plugin.Products` | PRODUCT, GOOD, SERVICE, PRODUCT CATEGORY, PRODUCT FEATURE, BRAND, BASE PRICE, PRODUCT COMPONENT | Extends the current demo catalog |
| 4-1 … 4-16 Orders (standard order model, order items, roles, adjustments, status/terms, quotes, agreements, pricing) | `ERP.Plugin.Orders` | ORDER, ORDER ITEM, SALES ORDER, PURCHASE ORDER, QUOTE, AGREEMENT, AGREEMENT ITEM | Order→invoice events feed Finance |
| 5-1 … 5-7 Shipment (shipment, detail, receipts, item issuance, documents, routes) | `ERP.Plugin.Inventory` (split a Shipping plugin later if it grows) | SHIPMENT, SHIPMENT ITEM, BILL OF LADING, INVENTORY ITEM, ITEM ISSUANCE | Stock levels + low-stock alerts already exist |
| 6-1 … 6-12 Work effort (requirements, efforts, time tracking, assignments, rates, results) | new `ERP.Plugin.Projects` | ACTIVITY / WORK EFFORT, PROJECT, PHASE, TIME ENTRY, WORK REQUIREMENT | Time entries bill via 7-6 |
| 7-1 … 7-9 Invoicing (invoice/items, roles, billing account, status/terms, payments, financial accounts) | `ERP.Plugin.Finance` | INVOICE, INVOICE ITEM, SALES INVOICE, PURCHASE INVOICE, PAYMENT, PAYMENT APPLICATION, BILLING ACCOUNT | Replaces demo InvoiceService |
| 8-1 … 8-11 Accounting (chart of accounts, accounting transactions, GL associations, depreciation, budgets) | `ERP.Plugin.Finance` | GENERAL LEDGER ACCOUNT, ACCOUNTING TRANSACTION, BUDGET, BUDGET ITEM, DEPRECIATION, AMORTIZATION | GL is the posting target for invoices/payments |
| 9-1 … 9-13 HR (employment, position, payroll, benefits, skills, performance) | new `ERP.Plugin.HR` | EMPLOYEE, EMPLOYMENT, POSITION, PAY CHECK, PARTY SKILL, BENEFIT TYPE | Party roles (EMPLOYEE) link to 2-x |
| `starschema/` + `datawarehouse/` | reporting/BI + ETL | star schemas per subject area | Refreshed by PJR scheduled jobs, optionally as K8s batch Jobs |
| Volume 2 / Volume 3 (industry- and system-specific) | manual additions later | — | Not in this licensed Vol 1 copy; add manually under separate license into the internal model repo, same pipeline |

## 6. License compliance design

`Data-Model-Resource` is internal and `LICENSE.TXT` (Wiley Limited Use License) forbids
copying/distribution and redistribution of derivative works. Rules for this expansion:

1. Raw `.drp`/`.ind`/`.tab` model files, diagrams and `reports/` HTML never leave the
   internal repo — no pasting into public ErpLight, issues, PRs, wikis, chat or third-party
   tools.
2. ErpLight (public) contains only original DevelApp code and docs. Generated EF entities
   are DevelApp code derived under the license for internal commercial use; document the
   derivation in the internal repo, and never commit raw model files to ErpLight.
3. Volume 2/3 content is added only to the internal repo under its own license.
4. Access to the model repo is need-to-know inside DevelApp.

## 7. Milestones (one PR per milestone, squash merge, CI green before merge)

- **M1** Docs: this TDS + the `Data-Model-Resource` README update (this change).
- **M2** RPCF 2.0.1 → 2.1.22 upgrade; security-validator allowlist; hot-swap (`PluginWatcher`) tests.
- **M3** Persistence foundation: PostgreSQL switch, schema-per-plugin, EF Core +
  migrations per plugin, startup auto-migrate (advisory lock, fail-fast), real
  `IUnitOfWork`/`TransactionManager`.
- **M4** DMR wave 1: Party (new plugin), Products, Orders get DMR-derived entities;
  cross-plugin domain events.
- **M5** DMR wave 2: Inventory/Shipping, Finance (invoicing + GL + budgets), HR,
  Projects; outbox event bus.
- **M6** Plugin API surface: `IEndpointContributor` minimal APIs + per-plugin OpenAPI +
  auth policies.
- **M7** ESB-lite completion (outbox dispatcher, external adapters) + PJR substrate
  adoption for scheduled ErpLight jobs (decision #89).
- **M8** Kubernetes: Dockerfile + image pipeline, manifests, probes/RBAC, k8s-testkit
  ErpLight suite on k3s, Talos 3-cluster parity, containerized batch plugins via RPCF
  `Containerized.Kubernetes`.

## 8. Testing and verification

- Unit/integration tests per plugin (xUnit + plain `Assert`; **no FluentAssertions** —
  commercial license, PJR #33 / org rule); host integration tests for probes and
  correlation IDs (existing pattern).
- CI lanes `.github/workflows/ci-cd.yml` and `codeql.yml` stay green; org PR checks apply.
- K8s: new `develapp-k8s-testkit` ErpLight suite on k3s; later the 3x Talos runs.
- Local gate before every push: `dotnet build -c Release` 0 errors, `dotnet test` green.

## 9. Risks and open decisions

- **License interpretation**: stay conservative — raw model content stays internal (§6).
- RPCF always serves the newest plugin version (PJR open todo) — pin per deployment if a
  plugin must stay on an older version.
- SQL Server → PostgreSQL switch is an intentional breaking change for dev databases
  (LocalDB default) — fresh DB, no in-place migration.
- Blazor Server UI is host-owned; it does not containerize per plugin. Micro-frontends
  (Razor class libraries) are a later milestone.
- RPCF containerized edge cases (#56/#57/#59) are fixed in v2.1.22 — keep the kit suites
  green and re-measure on each release.
- Event delivery starts at-least-once via the outbox; exactly-once is out of scope for M7.

## 10. References

- [ErpLight](https://github.com/DevelApp-ai/ErpLight) — README, `docs/`, `src/`
- [Data-Model-Resource](https://github.com/DevelApp-ai/Data-Model-Resource) (internal) —
  `LICENSE.TXT`, `reports/`, `sql server/`, `oracle/`, `odbc/`, `data model diagrams/`
- [RuntimePluggableClassFactory](https://github.com/DevelApp-ai/RuntimePluggableClassFactory) —
  v2.1.22, `Containerized.Kubernetes`, issues
  [#52](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/52),
  [#56](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/56),
  [#57](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/57),
  [#59](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/59)
- [PluginJobRunner](https://github.com/DevelApp-ai/PluginJobRunner) — v1.0.13, decision
  [#89](https://github.com/DevelApp-ai/DevelApp-Repo-Global/issues/89), issues
  [#18](https://github.com/DevelApp-ai/PluginJobRunner/issues/18),
  [#19](https://github.com/DevelApp-ai/PluginJobRunner/issues/19),
  [#21](https://github.com/DevelApp-ai/PluginJobRunner/issues/21),
  [#29](https://github.com/DevelApp-ai/PluginJobRunner/issues/29),
  [#31](https://github.com/DevelApp-ai/PluginJobRunner/issues/31)
- [develapp-k8s-testkit](https://github.com/DevelApp-ai/develapp-k8s-testkit) — rig suites
  00–15, k3s + Talos plan
- Wiley, *The Data Model Resource Book, Volume 1* (revised edition)
