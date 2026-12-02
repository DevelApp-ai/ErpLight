# ErpLight Expansion TDS v2.0 — from RPCF demo to productized ERP

Data Model Resource models · Postmaster frontend/backend glue · PluginJobRunner timed
execution · Harbormaster operations plane · Kubernetes · Zitadel + OpenBao · docs.erplight.org

| Field | Value |
| --- | --- |
| Version | 2.0 (draft for review) — supersedes v1.0 in this file |
| Date | 2026-12-02 |
| Author | Vibe, for Lars Buch (DevelApp) |
| Status | Draft — review, then milestone merge |
| Related | [ErpLight](https://github.com/DevelApp-ai/ErpLight), [ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin) (new), [ErpLight-Website](https://github.com/DevelApp-ai/ErpLight-Website), [Data-Model-Resource](https://github.com/DevelApp-ai/Data-Model-Resource) (internal), [Harbormaster](https://github.com/DevelApp-ai/Harbormaster), [Postmaster](https://github.com/DevelApp-ai/Postmaster), [json-subschema-form](https://github.com/DevelApp-ai/json-subschema-form), [RuntimePluggableClassFactory](https://github.com/DevelApp-ai/RuntimePluggableClassFactory), [PluginJobRunner](https://github.com/DevelApp-ai/PluginJobRunner), [develapp-k8s-testkit](https://github.com/DevelApp-ai/develapp-k8s-testkit), [CloudSphereAcademy](https://github.com/DevelApp-ai/CloudSphereAcademy) (Zitadel/OpenBao reference stack) |

## 1. Purpose and scope

Evolve ErpLight from a RuntimePluggableClassFactory 2.0.1 **demonstration** into a
**productized, working ERP** (paid software, same resale position as LaunchMobile):

1. Real per-plugin persistence derived from the licensed **Data Model Resource Book
   Volume 1** models (internal `Data-Model-Resource` repo); Volumes 2/3 added manually
   later under separate license.
2. Plugins moved to their own repo, **[ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin)**,
   packaged as NuGet.
3. **[Postmaster](https://github.com/DevelApp-ai/Postmaster)** as the glue between
   frontend and backend (auth proxy, REST aggregation, SignalR realtime, message
   routing, schema gateway), with **[json-subschema-form](https://github.com/DevelApp-ai/json-subschema-form)**
   rendering data-entry forms from plugin-exposed JSON Schema so the database schema is
   validated in the frontend.
4. **[PluginJobRunner](https://github.com/DevelApp-ai/PluginJobRunner)** (org decision
   [#89](https://github.com/DevelApp-ai/DevelApp-Repo-Global/issues/89)) for timed execution.
5. **[Harbormaster](https://github.com/DevelApp-ai/Harbormaster)** evolved from the
   LaunchMobile ops agent into the **operational system for ErpLight as well** (and
   LaunchMobile), shipped as paid software.
6. **Zitadel** for login (directly or as auth proxy in front of the backends) and
   **OpenBao** for secrets — the same stack CloudSphereAcademy already runs on Talos.
7. First-class **Kubernetes** deployment (k3s rig for validation, 3 Talos clusters in
   production).
8. Public documentation site **docs.erplight.org** (GitHub Pages) aggregating docs from
   ErpLight + ErpLight-Plugin, rebuilt on every push to `main` of either repo; the
   marketing site **erplight.org** ([ErpLight-Website](https://github.com/DevelApp-ai/ErpLight-Website))
   carries a sitemap covering the doc site.

Non-goals: microservices split of the host; public exposure of licensed model content;
multi-tenancy; exactly-once event delivery.

## 2. As-is baseline (verified 2026-12-02)

### 2.1 ErpLight (public, MIT)

- Host `src/ERP.Host`: ASP.NET Core 8 Blazor Server, local JWT settings + Identity on a
  SQL Server LocalDB default, `/health/live` + `/health/ready`, correlation-ID
  middleware, `MapRazorComponents` only.
- Runtime: `DevelApp.RuntimePluggableClassFactory` **2.0.1**, `FilePluginLoader` over
  `src/ERP.Host/plugins`, per-plugin collectible ALC.
- Plugins `src/plugins/{Finance,Inventory,Products,Orders}`: plain class libraries with
  only the module class (`IPluginModule` + `INavigationProvider`), `Services/`, `Events/`.
  **Plugins contain neither UI nor API endpoints today** — the UI is host-owned (Blazor
  pages + `DynamicNavMenu.razor` rendering plugin nav metadata); the "ESB form" is the
  in-process domain-event bus (`EventPublisher` → `IEventHandler<T>` via DI). No
  per-plugin persistence (demo in-memory services). No Dockerfile. CI = `ci-cd.yml` +
  `codeql.yml`. Docs in `docs/` (docx TDS, DevOps guide, Production-Readiness-TODO).

### 2.2 Harbormaster (internal) — ops agent today, product tomorrow

- `docs/HARBORMASTER_TDS.md` v0.1: Orlogiq-supported operations agent; Kubernetes operator
  with CRDs **HarborTask / HarborChain / HarborPolicy**; deterministic, idempotent chains
  **promoted test → production on human approval**; irreversible steps never auto-execute;
  IaC changes via Golem with dry-run/plan gates; milestones LOP1–LOP6.
- Open issues: LOP1–LOP6 ([#2](https://github.com/DevelApp-ai/Harbormaster/issues/2)–[#8](https://github.com/DevelApp-ai/Harbormaster/issues/8))
  plus HM-7 (HarborPolicy scaling-policy extension, [#9](https://github.com/DevelApp-ai/Harbormaster/issues/9)),
  HM-8 (predictive scaling, [#10](https://github.com/DevelApp-ai/Harbormaster/issues/10)),
  HM-9 (health-event chain, [#11](https://github.com/DevelApp-ai/Harbormaster/issues/11)).
- Resale position (LaunchMobile): ships with the product, self-contained; no org-hosted
  inference dependency.

### 2.3 Postmaster (public, MIT) — messaging demo, to become the glue

- C# ASP.NET Core 8 **SignalR** backend (`backend/Postmaster.Api`: `MessageHub`,
  `RuntimeMessageHandler` with runtime-registered processors, `JwtPermissionHandler`)
  + **React 18 + TypeScript + XState** frontend; file-based `DiskMessageStore`
  (user/service/group routing, inbound/outbound). JWT auth. Last push 2026-11-08.

### 2.4 json-subschema-form (public) — schema-driven forms, done

- TS core + 6 adapters (React, Vue, Svelte, Solid, Web Components, Angular) + C#/Blazor
  port; **all milestones M1–M12 delivered and merged 2026-12-02** (main `b5a09be`):
  engine, 19-fixture conformance suite, UISchema, array ops. This is the form engine for
  ErpLight data entry: a JSON Schema in, validated form out, in the frontend.

### 2.5 ErpLight-Plugin (public, MIT) — created 2026-12-02

- Currently just `LICENSE` + a README stub ("Pluging Library for ErpLight"), single
  `main` branch. This is where the plugin sources move (§6).

### 2.6 ErpLight-Website (internal) — marketing site

- One workflow `.github/workflows/static.yml` (static Pages deploy). General site on
  **erplight.org** with a sitemap referencing the doc site; domain decided as
  erplight.org (Lars, 2026-12-02) and the repo README aligned (§10).

### 2.7 Org baseline for identity & secrets (CloudSphereAcademy, private)

- **Zitadel v4 self-hosted** — AGPL, so **unmodified upstream image only** (org decision
  [#70](https://github.com/DevelApp-ai/DevelApp-Repo-Global/issues/70)); OIDC logins, JWT
  bearer scheme `ZitadelJwt`, roles claim `urn:zitadel:iam:org:project:roles` with a
  claims transformation, SCIM v2 / Management v1 client, roles→policies
  (Administrator/ContentEditor/Learner), `ZitadelHealthCheck` via OIDC discovery.
- **OpenBao** — HA, manual Shamir 3-of-5 unseal, audit device; per-workload K8s SA →
  token → policy; KV paths like `cloudsphere/sql-server` with `{sa-password}`-style
  placeholders filled by `OpenBaoSecrets.FillPlaceholders` at startup; `OpenBaoHealthCheck`
  on `/v1/sys/health`; `OpenBao:Enabled=false` for local dev only, fail-fast in prod.
- Platform pattern: Talos + kustomize infra + Helm chart for apps, Cilium CNI,
  default-deny NetworkPolicies with explicit allows (apps→openbao:8200, apps→zitadel:8080,
  zitadel→postgres, ingress-nginx sole public entry, DNS), OTel collector + Prometheus +
  Grafana. Harbormaster's TDS already watches OpenBao/Zitadel operational logs — ErpLight
  lands on the same stack, so one ops plane serves both products.

## 3. Requirements

- **R1** Per-plugin relational persistence, EF Core migrations, schema per plugin.
- **R2** DMR Vol 1–derived entities for party, product, order, shipment, invoice,
  accounting, HR, projects (§5).
- **R3** Plugin-contributed API endpoints (minimal APIs + OpenAPI per plugin).
- **R4** Integration events across plugins and to external systems (ESB-lite, §4.6).
- **R5** Scheduled/timed jobs on the PluginJobRunner substrate incl. K8s `batch/v1` Jobs.
- **R6** Zitadel login for all ErpLight surfaces (direct OIDC, or Postmaster as the auth
  proxy), roles mapped to authorization policies.
- **R7** OpenBao for all secrets (DB DSNs, Zitadel client secrets, API keys, signing
  keys); no secrets in repo or appsettings; ESO/CSI sync in K8s.
- **R8** Postmaster as the frontend↔backend glue: JWT validation/proxy, REST
  aggregation, SignalR realtime, message routing, schema gateway (§4.4).
- **R9** Schema-driven data entry: plugins expose JSON Schema per entity set; the
  frontend renders forms with json-subschema-form, validating against the DB schema (§4.5).
- **R10** Plugins live in ErpLight-Plugin, packaged as NuGet (§6).
- **R11** Harbormaster operates ErpLight deployments (HarborChains for rollout, migration,
  ETL, health events, scaling) and ships as paid software alongside (§4.8).
- **R12** Containerized K8s deployment: k3s validation, 3 Talos clusters in production,
  probes, RBAC, NetworkPolicies (§4.11).
- **R13** docs.erplight.org on GitHub Pages, aggregated from ErpLight + ErpLight-Plugin,
  rebuilt on `main` pushes to either; erplight.org carries a sitemap for it (§7).
- **R14** License compliance: no raw DMR content in any public repo or doc (§5, §10).

Non-functional: health probes, correlation IDs + OTel, CI green on every repo, one PR
per milestone squash-merged, no commercial-license test dependencies (FluentAssertions
rule, PJR #33), PostgreSQL as org-standard DB (PJR #29 precedent), AGPL components only
as unmodified upstream images (decision #70).

## 4. Target architecture

### 4.1 Runtime and plugin contract v2

- Upgrade `DevelApp.RuntimePluggableClassFactory` 2.0.1 → **2.1.22**: `IPluginSecurityValidator`
  allowlist, `UnloadPlugin`/`PluginWatcher` hot-swap, `Containerized.Kubernetes` package.
- In-process loading for interactive modules; optional containerized execution for
  batch/integration plugins (hybrid model; k3s-measured: cold pod create ≈ 2.0 s,
  `ExecuteAsync` dispatch ≈ 35 ms).
- `IPluginModule` stays the base; optional capability interfaces in SharedKernel:
  `IDataModule` (schema, DbContext, migrations assembly), `IEndpointContributor`
  (`MapEndpoints(IEndpointRouteBuilder)` — where plugin APIs come from), `INavigationProvider`
  (unchanged), `ISchemaProvider` (expose the module's JSON Schema, R9), `IJobExecutor`
  (PJR contract, module `JobExecutor`).

### 4.2 Identity (Zitadel) and secrets (OpenBao)

- **Zitadel v4 self-hosted, unmodified upstream image** (decision #70). One Zitadel
  project `erplight` per environment (dev/staging/prod), roles `Administrator`,
  `Manager`, `Employee` mapped onto the host's existing `RequireAdmin`/`RequireManager`
  policies via the `urn:zitadel:iam:org:project:roles` claims transformation (CSA
  `ZitadelRolesClaimsTransformation` pattern, scheme `ZitadelJwt`).
- Clients: `erplight-host` (Blazor, OIDC authorization-code), `postmaster-spa` (React
  public client + PKCE), `postmaster-api` (service account, client credentials),
  `pluginjobrunner` (keeps its API-key header; token from Zitadel if exposed publicly).
- Two login topologies, both supported:
  1. **Direct**: each backend (ERP.Host, Postmaster.Api, PJR) validates Zitadel-issued
     JWTs itself (OIDC discovery, `ZitadelHealthCheck`).
  2. **Proxy**: the SPA logs in at Zitadel and calls **only Postmaster**; Postmaster
     validates the JWT and reverse-proxies to the plugin APIs, injecting identity
     headers (`X-User-Id`, `X-User-Roles`). This is the recommended default for the
     public site; backends still validate tokens themselves (defense in depth).
- **OpenBao** (HA, Shamir 3-of-5, audit device — CSA pattern). KV layout
  `erplight/<workload>/{db,zitadel,apikeys,signing}` with per-workload policies for the
  K8s service accounts `erplight-host`, `postmaster-api`, `pluginjobrunner`,
  `harbormaster`. DSN templates keep `{placeholder}` tokens filled at startup
  (`OpenBaoSecrets.FillPlaceholders` pattern). Secrets covered: PostgreSQL DSNs,
  Zitadel client secrets, PJR `JOBRUNNER_API_KEY`, JWT keys (removed from appsettings),
  plugin signing keys, OpenBao PKI-issued internal TLS certs (optional).
- In K8s: **External Secrets Operator** (or the OpenBao CSI driver) syncs KV → K8s
  Secrets; NetworkPolicies allow apps→openbao:8200 and apps→zitadel:8080 only
  (CSA default-deny pattern); ingress-nginx is the sole public entry; Zitadel gets a
  public login route.
- Local dev: Zitadel + `openbao server -dev`; `OpenBao:Enabled=false`/`Zitadel:Authority`
  empty = local no-op auth; production fails fast on missing secrets.

### 4.3 Data layer from Data Model Resource (+ JSON Schema exposure)

- Source of truth: internal `Data-Model-Resource` (Wiley Vol 1 CD-ROM). Semantics from
  `reports/*.htm` (88 subject areas), ER views from `data model diagrams/`, structure from
  `sql server/logicaldm`.
- Per plugin: EF Core entities mapped from the assigned subject areas; **schema per
  plugin** (`party`, `products`, `orders`, `inventory`, `finance`, `hr`, `projects`) in
  PostgreSQL; one migrations assembly per plugin; startup auto-migrate with advisory lock,
  fail-fast within budget (PJR #31 pattern). SQL Server LocalDB default is replaced by
  PostgreSQL (org direction, PJR #29); SQL Server remains an optional dev provider.
- **JSON Schema per module (R9)**: at build time, generate JSON Schema from each plugin's
  EF model (JsonSchema.Net / the org's JsonSchemaBuilder); the plugin serves it via
  `ISchemaProvider` at `GET /api/{module}/schema` and Postmaster re-serves it at
  `/schemas/{module}.json` (§4.4). The schema carries the DB constraints (required, max
  length, patterns, enums, FK references) so frontend validation mirrors the database.

### 4.4 Postmaster as the frontend↔backend glue (R8)

Evolve Postmaster from messaging demo to ErpLight's **gateway/BFF** (`Postmaster.Api`):

1. **Auth**: validate Zitadel JWTs (or terminate the login proxy flow, §4.2 topology 2);
   inject identity headers upstream.
2. **REST aggregation**: reverse-proxy to ERP.Host plugin endpoints
   (`IEndpointContributor`); merged OpenAPI document for the SPA.
3. **SignalR realtime**: notifications, event-bus fan-out (e.g. `OrderCreated` → UI),
   PJR job status/progress, plugin health changes.
4. **Message routing** (existing user/service/group model): the external transport leg of
   the ESB — service-to-service messages between plugins and external systems
   (§4.6). `RuntimeMessageHandler`'s runtime-registered processors become the
   RPCF-loaded message-plugin extension point.
5. **Schema gateway**: serve `/schemas/{module}.json` from the plugins (§4.3) to the
   frontend.
- Storage: `DiskMessageStore` → **PostgreSQL** (org standard), same connection via OpenBao.
- Postmaster gets its own Zitadel client and OpenBao policy; deployed next to ERP.Host in
  K8s behind the same ingress.

### 4.5 Frontend with json-subschema-form (R9)

- Primary ErpLight UI: the **Postmaster React SPA** (XState), with data-entry forms
  rendered by the **json-subschema-form React adapter** from the plugin-exposed JSON
  Schema: field types, required, max length, patterns, enums, array ops all validated in
  the browser against the same schema that constrains the database.
- The Blazor host remains as the admin/backoffice UI (nav metadata from plugins); longer
  term, micro-frontends via Razor class libraries.
- Demo apps of json-subschema-form already show per-adapter hosting; ErpLight uses the
  React adapter in the SPA and (optionally) the Blazor port inside the admin host.

### 4.6 Integration / ESB-lite (R4)

`IEventBus` with three legs:

1. `InProcessEventBus` — today's `EventPublisher`, default for same-host plugin events.
2. `OutboxEventBus` — integration events in a PostgreSQL outbox table, same transaction,
   background dispatcher to in-process handlers and external adapters.
3. **Postmaster transport** — service/group message routing for cross-system integration
   (external systems publish/consume via Postmaster messages; processors are plugins).

Correlation ID on every event/message; `ActivitySource` aligned with
`DevelApp.PluginJobRunner` tags for job-path correlation.

### 4.7 Timed execution — PluginJobRunner (R5, decision #89)

- PJR (v1.0.13) is the shared scheduled-job substrate: Quartz.NET cron/interval jobs in
  `JobExecutorModel`, executed by `JobExecutor` plugins (module `JobExecutor`), blessed
  `IJobExecutionContext`, schedule metadata on the Job row, OTel tags.
- ErpLight emits jobs: payment dunning, reorder-point checks, ETL refresh of the DMR
  star schemas, report generation. Optional `KubernetesJobExecutor` (PJR #19) turns
  Quartz schedules into idempotent `batch/v1` Jobs (opt-in, default-off, org G4);
  kubeconfig travels with the workload across clusters.

### 4.8 Operations plane — Harbormaster for ErpLight (R11)

- Harbormaster (HarborTask/HarborChain/HarborPolicy CRDs, deterministic idempotent chains
  promoted test→production on approval, irreversible never auto-executes) becomes the
  **operational system for ErpLight as well as LaunchMobile**: one operator per cluster
  manages both products' workloads.
- ErpLight-specific chain classes (authored as HarborChain CRs, earned in test first):
  - **Plugin rollout**: drain slot → deploy new plugin version → verify health/readiness → report (idempotent per plugin+version).
  - **DB migration chain**: pre-check → advisory-locked migrate → verify → rollback plan.
  - **ETL/DW refresh chain**: run PJR ETL job as batch/v1 → verify row counts → report.
  - **Health-event chain** (HM-9 shape): drain → diagnose → file incident → scale.
  - **Predictive scaling** (HM-8) and **scaling policy** (HM-7) for the host/Postmaster/PJR deployments.
- Telemetry input for ErpLight: host OTel metrics, health checks, K8s events, PJR job
  outcomes, OpenBao/Zitadel logs (already watched per the Harbormaster TDS).
- **Paid software packaging**: Harbormaster ships with the ErpLight product ops stack,
  self-contained (LaunchMobile resale position): operator image + CRD bundle + ErpLight
  chain catalog, deployed via the product's Helm chart. AGPL constraint honored by using
  unmodified upstream images only (decision #70); commercial licensing handled at the
  product level, not by modifying AGPL components.

### 4.9 Security

- Zitadel JWT everywhere (§4.2); per-plugin authorization policies; RPCF
  `IPluginSecurityValidator` allowlist (approved plugin names + versions).
- API-key header for service-to-service where JWT is impractical (PJR pattern, key from
  OpenBao, not config files); anonymous `/health` probes only via opt-in env (org G4).
- OpenBao for all secrets (§4.2); CORS fail-closed with explicit origins (CSA
  `AddCloudSphereCors` pattern, no credentials-with-origins); AllowedHosts per
  environment; NetworkPolicies default-deny.

### 4.10 Observability

- Correlation-ID middleware stays; OTel exporter wired (packages already referenced);
  activity sources aligned with `DevelApp.PluginJobRunner`; metrics/alerts into the
  shared Prometheus/Grafana (CSA monitoring namespace pattern); Harbormaster journals
  ops decisions.

### 4.11 Kubernetes topology (R12)

- Images (ghcr.io/develapp-ai): `erplight-host`, `erplight-postmaster-api`,
  `erplight-spa` (static), `pluginjobrunner` (existing), per-plugin images optional for
  containerized execution, `harbormaster` operator, plus infra images `zitadel`
  (unmodified upstream), `openbao` (upstream), `external-secrets`, `cloudnative-pg`.
- Packaging: Helm chart `erplight` (apps) + kustomize infra base (CSA two-layer pattern);
  digest-pinned releases; `:latest` never renders.
- Workloads: ERP.Host (plugins baked into `/app/plugins` or PVC-mounted; env
  `ERPLIGHT_PLUGIN_DIRECTORY` → config → `./plugins`, always absolute — PJR #21 lesson),
  Postmaster.Api, PJR, PostgreSQL (CNPG), Zitadel, OpenBao, ESO, Harbormaster operator
  (+CRDs), ingress-nginx.
- Probes `/health/live` (process + plugin loader, DB-free) and `/health/ready` (DB +
  plugin system), anonymous exemption opt-in (G4); RBAC least privilege: pods
  create/get/list, `pods/exec` **create and get** (k8s issue 78741 rig lesson), jobs
  CRUD for the PJR executor and Harbormaster; no wildcards.
- Environments: k3s single-node rig (`develapp-k8s-testkit`, extend with an ErpLight
  suite) for dev/CI; **3 Talos clusters** in production; workload moves carry
  `KubeConfigPath`/`KubeContext` (PJR #19) so triggers keep firing.

## 5. DMR Volume 1 → ErpLight plugin mapping (R2)

Subject areas and sample entities from `reports/Subject data areas and entities and
figures for data models.htm` (internal model repo).

| DMR Vol 1 subject areas | Plugin (ErpLight-Plugin) | Sample entities | Notes |
| --- | --- | --- | --- |
| 2-1 … 2-13 Party | `ERP.Plugin.Party` (new, CRM core) | PARTY, PERSON, ORGANIZATION, PARTY ROLE, CUSTOMER, POSTAL ADDRESS, CONTACT MECHANISM, COMMUNICATION EVENT | referenced by orders, invoicing, HR |
| 3-1 … 3-10 Product | `ERP.Plugin.Products` | PRODUCT, GOOD, SERVICE, PRODUCT CATEGORY, PRODUCT FEATURE, BRAND, BASE PRICE, PRODUCT COMPONENT | extends demo catalog |
| 4-1 … 4-16 Orders | `ERP.Plugin.Orders` | ORDER, ORDER ITEM, SALES ORDER, PURCHASE ORDER, QUOTE, AGREEMENT | order→invoice events feed Finance |
| 5-1 … 5-7 Shipment | `ERP.Plugin.Inventory` (Shipping split later) | SHIPMENT, SHIPMENT ITEM, BILL OF LADING, INVENTORY ITEM, ITEM ISSUANCE | stock + low-stock alerts exist |
| 6-1 … 6-12 Work effort | `ERP.Plugin.Projects` (new) | WORK EFFORT/ACTIVITY, PROJECT, PHASE, TIME ENTRY | time entries bill via 7-6 |
| 7-1 … 7-9 Invoicing | `ERP.Plugin.Finance` | INVOICE, INVOICE ITEM, PAYMENT, PAYMENT APPLICATION, BILLING ACCOUNT | replaces demo InvoiceService |
| 8-1 … 8-11 Accounting | `ERP.Plugin.Finance` | GENERAL LEDGER ACCOUNT, ACCOUNTING TRANSACTION, BUDGET, DEPRECIATION | GL posts invoices/payments |
| 9-1 … 9-13 HR | `ERP.Plugin.HR` (new) | EMPLOYEE, EMPLOYMENT, POSITION, PAY CHECK, PARTY SKILL | EMPLOYEE party role links to 2-x |
| `starschema/` + `datawarehouse/` | reporting/BI + ETL | star schemas per subject area | refreshed by PJR jobs, optionally batch/v1 |
| Volume 2 / Volume 3 | manual additions later | — | not in the licensed Vol 1 copy; add manually under separate license into the internal repo |

## 6. Plugin repository split — ErpLight-Plugin (R10)

- `DevelApp-ai/ErpLight-Plugin` (public, MIT) hosts all plugin sources:
  `plugins/<Name>/ERP.Plugin.<Name>.csproj` + code + tests + `docs/` per plugin.
- `ERP.SharedKernel` is published as NuGet `DevelApp.ErpLight.SharedKernel`; plugins
  reference the **package**, replacing the `Private=false`/`ExcludeAssets=runtime`
  project-reference hack.
- CI per plugin: build + test + pack + sign (Certum, org-standard pipeline like PJR) →
  GitHub Packages + NuGet.org; semver per plugin; the host pins versions per deployment
  (RPCF serves the newest — known limitation).
- Consumption: ERP.Host loads plugins via RPCF's NuGet loader or from DLLs in the plugin
  directory; K8s image bakes the pinned plugin set or mounts them from a PVC.
- Migration: move Finance, Inventory, Products, Orders out of ErpLight `src/plugins/`
  into ErpLight-Plugin; ErpLight keeps host + SharedKernel + host tests; contract via the
  SharedKernel package. One PR per plugin, CI green on both repos.
- Docs: each plugin's `docs/` feeds docs.erplight.org (§7).
- License hygiene: public repo — only original DevelApp code; **no raw DMR files or
  report dumps** (generated entities are our code; raw models stay internal).

## 7. Documentation and web presence (R13)

- **docs.erplight.org** — GitHub Pages site, custom domain `docs.erplight.org`
  (CNAME → `develapp-ai.github.io`). Source: docs aggregated from **ErpLight** `docs/`
  and **ErpLight-Plugin** `docs/` (per-plugin docs included), built with MkDocs Material
  (the pattern already used by `software-field-guide-toolkit`).
- Hosting repo: `DevelApp-ai/ErpLight-Docs` (new; one Pages site per repo, so docs get
  their own repo rather than sharing ErpLight-Website's site).
- **Trigger on commits to main of both source repos**: add `docs-notify.yml` to ErpLight
  and ErpLight-Plugin — on `push` to `main`, POST `repository_dispatch`
  (event type `erplight-docs-update`) to `DevelApp-ai/ErpLight-Docs` using a PAT
  (`secrets.DOCS_DISPATCH_PAT`, `repo` scope) — the built-in `GITHUB_TOKEN` cannot
  trigger workflows in another repo. ErpLight-Docs' `pages.yml` runs on its own `main`
  pushes **and** on `repository_dispatch`: it checks out ErpLight@main and
  ErpLight-Plugin@main, merges their `docs/` trees under `erplight/` and
  `erplight-plugins/`, builds, deploys to Pages.
- **Sitemap**: the docs build generates `sitemap.xml` (MkDocs sitemap plugin) at
  `https://docs.erplight.org/sitemap.xml`. The marketing site
  ([ErpLight-Website](https://github.com/DevelApp-ai/ErpLight-Website), served by its
  existing `static.yml` on **erplight.org**) carries a root `sitemap.xml` that is a
  **sitemap index** referencing `https://docs.erplight.org/sitemap.xml` plus its own
  pages, so search engines see both.
- Content rules for all public docs: no raw DMR model content, diagrams or report dumps
  (license §10); reference the internal repo by name only; no secrets, no internal
  hostnames.

## 8. Milestones (one PR per milestone, squash merge, CI green)

- **M1** Docs baseline: DMR README + this TDS (done 2026-12-02).
- **M2** RPCF 2.0.1 → 2.1.22; security allowlist; hot-swap tests.
- **M3** Identity & secrets: Zitadel project/clients/roles for ErpLight; OpenBao policies +
  ESO sync in K8s; local dev fallbacks.
- **M4** Persistence foundation: PostgreSQL, schema-per-plugin, migrations, auto-migrate.
- **M5** ErpLight-Plugin repo split: move the 4 plugins, SharedKernel package, packaging
  pipeline, host consumes packages.
- **M6** Web & docs: ErpLight-Docs repo + Pages + CNAME, `docs-notify.yml` dispatch in
  both repos, sitemap on erplight.org; domain fixed as erplight.org (decided 2026-12-02).
- **M7** DMR wave 1 (Party, Products, Orders entities) + JSON Schema generation per plugin.
- **M8** DMR wave 2 (Inventory/Shipping, Finance, HR, Projects) + outbox event bus.
- **M9** Plugin API surface: `IEndpointContributor` + per-plugin OpenAPI + auth policies.
- **M10** Postmaster glue v1: JWT validate/proxy, REST aggregation, schema gateway,
  SignalR realtime, PostgreSQL message store.
- **M11** Frontend: React SPA + json-subschema-form forms from plugin schemas.
- **M12** ESB-lite via Postmaster transport + PJR timed jobs wired (dunning, reorder,
  ETL).
- **M13** Kubernetes full topology (§4.11): Helm+kustomize, images, probes/RBAC/NetPols,
  Zitadel+OpenBao+Harbormaster in-cluster, k8s-testkit ErpLight suite, Talos 3-cluster
  parity, containerized batch plugins.
- **M14** Harbormaster ops chains for ErpLight (rollout, migration, ETL, health, scaling)
  + paid packaging of the ops stack.

## 9. Testing and verification

- xUnit + plain `Assert` everywhere (no FluentAssertions — PJR #33/org rule); host
  integration tests for probes/correlation; 401/403 authz tests with the real
  controllers and the Zitadel roles-claim shape (CSA `Authorization.Tests` pattern).
- Postmaster: SignalR hub tests, routing tests on PG store, proxy tests with a fake
  upstream; json-subschema-form: reuse its 19-fixture conformance suite against the
  plugin schemas (schema fixtures generated from EF models).
- CI: every repo keeps its lanes green; org PR checks apply; docs site build is itself a
  CI gate (link check + sitemap validation).
- K8s: `develapp-k8s-testkit` ErpLight suite on k3s (image pull, probes, plugin load,
  event publish, job dispatch, chaos restart, Harbormaster chain rehearsal in staging);
  then 3x Talos. Rig lessons baked in (jsonpath, deletion polls, command-bearing exec,
  `pods/exec` create+get, regcred).
- Local gate before every push: `dotnet build -c Release` 0 errors, `dotnet test` green.

## 10. Risks and open decisions

- **License**: raw DMR content stays in the internal repo only; public repos and docs
  carry original code and name-only references. Conservative reading of the Wiley
  Limited Use License (no redistribution, no redistributed derivatives).
- **Domain decided: erplight.org** (Lars, 2026-12-02). The marketing site is
  erplight.org, the docs site docs.erplight.org; ErpLight-Website's README updated from
  erplight.eu, and DNS/CNAME/Pages custom domains must be aligned to erplight.org.
- **Zitadel AGPL** (decision #70): unmodified upstream image only — fine for paid resale,
  but no forks/patches; upgrades via upstream releases.
- **Cross-repo docs trigger** needs a PAT secret (`DOCS_DISPATCH_PAT`); rotation runbook
  required.
- **Postmaster maturity**: file store → PostgreSQL migration, XState frontend rewrite to
  the ErpLight shell; keep Postmaster's own repo CI green throughout.
- **Two UIs** (Blazor admin + React SPA) — deliberate phase; converge later via RCL
  micro-frontends.
- RPCF serves the newest plugin version — pin per deployment until RPCF supports pinned
  versions.
- SQL Server → PostgreSQL is an intentional breaking change for dev databases.
- Harbormaster paid packaging: license the product, never modify AGPL components; chains
  catalog ships with the product chart.

## 11. References

- [ErpLight](https://github.com/DevelApp-ai/ErpLight), [ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin), [ErpLight-Website](https://github.com/DevelApp-ai/ErpLight-Website)
- [Data-Model-Resource](https://github.com/DevelApp-ai/Data-Model-Resource) (internal): `LICENSE.TXT`, `reports/`, `sql server/`, `oracle/`, `odbc/`, `data model diagrams/`
- [Harbormaster](https://github.com/DevelApp-ai/Harbormaster): [TDS v0.1](https://github.com/DevelApp-ai/Harbormaster/blob/main/docs/HARBORMASTER_TDS.md), issues [#2](https://github.com/DevelApp-ai/Harbormaster/issues/2)–[#11](https://github.com/DevelApp-ai/Harbormaster/issues/11)
- [Postmaster](https://github.com/DevelApp-ai/Postmaster)
- [json-subschema-form](https://github.com/DevelApp-ai/json-subschema-form) (M1–M12 merged 2026-12-02)
- [RuntimePluggableClassFactory](https://github.com/DevelApp-ai/RuntimePluggableClassFactory) v2.1.22, issues [#52](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/52)/[#56](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/56)/[#57](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/57)/[#59](https://github.com/DevelApp-ai/RuntimePluggableClassFactory/issues/59)
- [PluginJobRunner](https://github.com/DevelApp-ai/PluginJobRunner) v1.0.13, decision [#89](https://github.com/DevelApp-ai/DevelApp-Repo-Global/issues/89), issues [#18](https://github.com/DevelApp-ai/PluginJobRunner/issues/18)/[#19](https://github.com/DevelApp-ai/PluginJobRunner/issues/19)/[#21](https://github.com/DevelApp-ai/PluginJobRunner/issues/21)/[#29](https://github.com/DevelApp-ai/PluginJobRunner/issues/29)/[#31](https://github.com/DevelApp-ai/PluginJobRunner/issues/31)
- [CloudSphereAcademy](https://github.com/DevelApp-ai/CloudSphereAcademy) — Zitadel v4 + OpenBao reference stack (decisions [#70](https://github.com/DevelApp-ai/DevelApp-Repo-Global/issues/70))
- [develapp-k8s-testkit](https://github.com/DevelApp-ai/develapp-k8s-testkit) — rig suites 00–15, k3s + Talos plan
- Wiley, *The Data Model Resource Book, Volume 1* (revised edition)
