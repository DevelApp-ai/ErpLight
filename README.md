# ErpLight

ErpLight is a **modular ERP platform** for .NET 8. A lean host shell assembles your
business system from independent, separately released modules: you run only the
modules you need, each module owns its PostgreSQL schema and its REST endpoints,
and new capabilities arrive as new modules rather than as a rewrite of the core.

- **Website**: [erplight.org](https://erplight.org) (product and executive/CFO introduction)
- **Documentation**: [docs.erplight.org](https://docs.erplight.org) (technical reference, rebuilt automatically from this repo and the plugin repo on every push to `main`)
- **Plugin library**: [DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin)
- **Roadmap and status**: [issue #12, ErpLight expansion to productized ERP](https://github.com/DevelApp-ai/ErpLight/issues/12) (TDS v2.0, milestones M1-M14)

## Modules

Seven business modules ship today. Each is a self-contained NuGet package
(`DevelApp.ErpLight.Plugin.<Name>`, published to GitHub Packages and NuGet.org,
code-signed per org decisions #38/#73) with its own database schema, a JSON Schema
provider for schema-driven forms, and REST endpoints behind a per-module
authorization policy:

| Module | Package | Capability |
| --- | --- | --- |
| Party | `DevelApp.ErpLight.Plugin.Party` | customers, suppliers, contacts, relationships |
| Products | `DevelApp.ErpLight.Plugin.Products` | catalog: categories, brands, specifications |
| Orders | `DevelApp.ErpLight.Plugin.Orders` | sales and purchase order lifecycle, fulfilment |
| Inventory | `DevelApp.ErpLight.Plugin.Inventory` | stock levels, shipment tracking, reorder-point alerts |
| Finance | `DevelApp.ErpLight.Plugin.Finance` | invoicing, payments, reporting, dunning jobs |
| HR | `DevelApp.ErpLight.Plugin.HR` | workforce records |
| Projects | `DevelApp.ErpLight.Plugin.Projects` | projects, phases, activities |

Plugin sources, tests and per-plugin reference docs live in
[DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin); the
host consumes pinned plugin package versions at runtime.

## Architecture

### Host (`src/ERP.Host`)
- ASP.NET Core 8: Blazor Server UI plus minimal APIs for the plugin-contributed endpoints
- Merged OpenAPI document at `GET /openapi/v1.json` covering host and plugin endpoints
- Health probes: `/health/live` (DB-free), `/health/ready` (database + plugins + configured backends), `/health` (aggregate). Anonymous probe access is opt-in and default-off (org G4): unauthenticated requests get `401` unless `ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES` or `Health:AllowAnonymousProbes` is set; the Kubernetes Deployment sets it for kubelet probes
- Correlation IDs on every response (`X-Correlation-ID`)

### Plugin loading
Plugins are discovered and loaded at runtime with
[`DevelApp.RuntimePluggableClassFactory`](https://github.com/DevelApp-ai/RuntimePluggableClassFactory)
**2.1.25** (`FilePluginLoader` over the plugins directory, security allowlist,
collectible `AssemblyLoadContext` per plugin, hot-swap). The plugin directory
resolves from `ERPLIGHT_PLUGIN_DIRECTORY`, then `PluginSettings:Directory`, then
`./plugins` under the content root, and is always absolute.

### SharedKernel contract (`DevelApp.ErpLight.SharedKernel`, currently 1.4.0)
The published package every plugin references (never a project reference):
- `IPluginModule` module contract and capability interfaces: `IDataModule` (per-plugin EF Core persistence), `ISchemaProvider` (draft 2020-12 JSON Schema generated from the EF model), `IEndpointContributor` (per-plugin minimal-API endpoints under `/api/{module}`)
- `IEventBus`: in-process domain events plus the PostgreSQL outbox with a background dispatcher (at-least-once), with an optional external-adapter leg (Postmaster transport, opt-in)
- PluginJobRunner-aligned timed-job contract (`IJobExecutor`, job ledger; org decision #89); the host drives cron/interval schedules through Quartz.NET

### Persistence and events (PostgreSQL)
One PostgreSQL database, one schema per plugin, created/migrated at host startup
outside Development (`Persistence:AutoMigrate`). Integration events are persisted
in the outbox schema and dispatched in the background; with the `Postmaster`
section configured, dispatched events are also published to Postmaster
service-to-group messages and consumed back over SignalR (ESB-lite, M12).

### Identity and secrets
Login via Zitadel when `Zitadel:Authority` is configured (roles-claim shape
`urn:zitadel:iam:org:project:roles`, per-plugin policies `Plugin-{module}`); a local
JWT scheme covers development. Secrets come from OpenBao when `OpenBao:Enabled`
is set (Kubernetes service-account auth in cluster, fail-fast on partial
resolution).

### Frontend glue
[Postmaster](https://github.com/DevelApp-ai/Postmaster) fronts the host: JWT
validation and reverse proxy, REST aggregation, schema gateway, SignalR realtime.
Its React SPA renders data-entry forms with
[json-subschema-form](https://github.com/DevelApp-ai/json-subschema-form) from each
plugin's published JSON Schema, so forms validate against the database model.

## Quick start

Prerequisites: .NET 8 SDK, Git, and a local PostgreSQL (the default connection
string is `Host=localhost;Port=5432;Database=erplight;Username=postgres;Password=postgres`).

```bash
git clone https://github.com/DevelApp-ai/ErpLight.git
cd ErpLight
dotnet restore ErpLight.sln
dotnet build ErpLight.sln -c Release
dotnet test ErpLight.sln -c Release --no-build
```

Run the host and open <http://localhost:5181> (https profile: <https://localhost:7068>):

```bash
dotnet run --project src/ERP.Host
```

Stage the modules you want into the host's plugin directory (pinned package
versions, e.g. Finance 1.3.0):

```bash
pkg=~/.nuget/packages/develapp.erplight.plugin.finance/1.3.0/lib/net8.0
mkdir -p src/ERP.Host/plugins
cp "$pkg"/ERP.Plugin.Finance.dll "$pkg"/ERP.Plugin.Finance.deps.json src/ERP.Host/plugins/
```

Or point `ERPLIGHT_PLUGIN_DIRECTORY` at any absolute folder containing plugin
assemblies. Loaded plugins, their metadata and their contributed endpoints show up
in the UI and in the merged OpenAPI document.

A console demo of NuGet-based plugin discovery and loading:

```bash
dotnet run --project src/ERP.NuGetDemo
```

Health endpoints: `http://localhost:5181/health/live`, `/health/ready`, `/health`.

## Project structure

```
src/
├── ERP.Host/            # ASP.NET Core 8 host: UI, APIs, auth, health, plugin lifecycle
├── ERP.SharedKernel/    # contract package source (DevelApp.ErpLight.SharedKernel)
└── ERP.NuGetDemo/       # console demo: plugin discovery/loading from NuGet packages
tests/
├── ERP.Host.Tests/
└── ERP.SharedKernel.Tests/
deploy/                  # Kubernetes packaging (M13): Helm chart (app tier) + kustomize (infra tier)
docs/                    # host guides, published to docs.erplight.org
.github/workflows/       # ci-cd.yml, codeql.yml, docs-notify.yml
```

Business modules are not in this repo; they live one folder per module in
[DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin)
(`plugins/<Name>/ERP.Plugin.<Name>/`, `tests/`, `docs/<name>/`).

## Kubernetes deployment (M13)

The host ships as a container image plus a two-layer packaging (Helm chart for
the app tier, kustomize for infra); see [`deploy/README.md`](deploy/README.md) and
the [DevOps Guide](docs/DevOps-Guide.md):

- Image `ghcr.io/develapp-ai/erplight-host:v{version}` (CI image lane, never `:latest`); plugins are staged into `/app/plugins` by the deployment, never baked into the image
- Probes: DB-free `/health/live`, gated `/health/ready` (G4 opt-in anonymous)
- Least-privilege RBAC, default-deny NetworkPolicies
- OpenBao + Zitadel + External Secrets Operator in-cluster; PostgreSQL via CNPG in production
- Validation on the k3s rig (`develapp-k8s-testkit`), then 3x Talos (org decision #9)

## Documentation

The [docs/](docs/) folder holds the host guides (DevOps & CI/CD, NuGet packages,
production readiness) and the expansion TDS v2.0. The published site
[docs.erplight.org](https://docs.erplight.org) is assembled by
[DevelApp-ai/ErpLight-Website](https://github.com/DevelApp-ai/ErpLight-Website)
from this repo's `docs/` and ErpLight-Plugin's `docs/`, and rebuilds on every push
to `main` of either source repo (`.github/workflows/docs-notify.yml` sends a
`repository_dispatch` there) plus on manual dispatch. The marketing site
[erplight.org](https://erplight.org) carries a sitemap index that references the
docs sitemap.

## Plugin development

Modules are developed in
[DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin):

```
plugins/<Name>/ERP.Plugin.<Name>/     plugin project
tests/ERP.Plugin.<Name>.Tests/        xUnit tests (plain Assert, org rule)
docs/<name>/README.md                 per-plugin reference, feeds docs.erplight.org
```

Plugins reference the published `DevelApp.ErpLight.SharedKernel` package (the
contract), not a project reference. Each plugin is packed, signed and published
to GitHub Packages, GitHub Releases and NuGet.org by the plugin repo's
`.github/workflows/ci-cd.yml`; implement `IPluginModule` plus the capability
interfaces you need (`IDataModule`, `ISchemaProvider`, `IEndpointContributor`).

## Status

Milestones M1-M13 of the productization tracker are merged (identity/secrets,
PostgreSQL persistence, plugin repo split, docs site, data modules, plugin API
surface, Postmaster glue, frontend, ESB-lite + timed jobs, Kubernetes topology);
M14 (Harbormaster ops chains + paid packaging) is in progress. See
[issue #12](https://github.com/DevelApp-ai/ErpLight/issues/12).

## Contributing

1. Fork the repository
2. Create a feature branch
3. Implement your changes (docs live in `docs/`; plugin changes go to ErpLight-Plugin)
4. Add tests
5. Submit a pull request

## License

MIT License, copyright DevelApp.ai ApS. See the [LICENSE](LICENSE) file for details.
