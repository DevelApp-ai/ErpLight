# ErpLight Documentation

This folder contains the technical documentation for the ErpLight modular ERP system.

## Technical Design Specification (TDS)

The complete Technical Design Specification for the modular ERP system with .NET 8 plugin architecture can be found in:
- [A Modular ERP System with a.NET 9 Plugin Architecture.docx](./A%20Modular%20ERP%20System%20with%20a.NET%209%20Plugin%20Architecture.docx)
- [ErpLight Expansion TDS v2.0](./TDS-Data-Model-Resource-Expansion.md) (2026-12-02): the plan to move ErpLight from an RPCF demonstration to a productized ERP — Data Model Resource Book Vol. 1 models, plugins in [ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin), Postmaster as the frontend/backend glue with json-subschema-form schema-driven forms, PluginJobRunner (decision #89) for timed jobs, Harbormaster as the operations plane, Kubernetes on Talos, Zitadel for login and OpenBao for secrets, and docs.erplight.org / erplight.org for documentation and web.

## Guides

- [DevOps & CI/CD guide](./DevOps-Guide.md)
- [NuGet packages](./NuGet-Guide.md)
- [Production readiness checklist](./Production-Readiness-TODO.md)
- [Vulnerability scanning policy](./Vulnerability-Scanning-Policy.md)

## Production operations (PRT-4 #49)

- [SLOs, NFRs and acceptance gates](./SLOs-NFRs-Acceptance-Gates.md)
- [Release checklist (security, test, migration, rollback)](./Release-Checklist.md)
- [Consistency model and transactional boundaries](./Consistency-Model.md)
- [Backup, restore and DR runbook](./Backup-Restore-DR-Runbook.md)
- [Operations runbook (runbook, on-call, incident process)](./Operations-Runbook.md)
- [Configuration matrix (all environments)](./Configuration-Matrix.md)

## Architecture Overview

ErpLight is a modular monolith:

1. **Host application shell** - ASP.NET Core 8 (Blazor Server + minimal APIs) managing the plugin lifecycle with RuntimePluggableClassFactory 2.1.22
2. **Shared Kernel** - the published «DevelApp.ErpLight.SharedKernel\ NuGet contract: plugin interfaces and capability interfaces («IDataModule\, «ISchemaProvider\, «IEndpointContributor\), the event bus with PostgreSQL outbox, and the PluginJobRunner-aligned job contract
3. **Plugin modules** - self-contained business capabilities (Party, Products, Orders, Inventory, Finance, HR, Projects), developed in [ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin), each with its own PostgreSQL schema, JSON Schema provider and REST endpoints

## Event Bus (M12, TDS v2.0 §4.6)

«IEventBus\ (SharedKernel) is the single publish facade over the transport legs:

1. **In-process leg** — «IEventPublisher\ (domain events to registered in-process handlers).
2. **Outbox leg** — «OutboxEventBus\ persists integration events in the PostgreSQL outbox schema; the background «OutboxDispatcher\ delivers them to in-process «IIntegrationEventHandler<T>\ handlers.
3. **Postmaster transport** — after the in-process handlers, the dispatcher hands every integration event to the registered «IOutboxExternalPublisher\ adapters. The host's «PostmasterTransport\ (opt-in via the «Postmaster\ config section) publishes events to Postmaster service-to-group messages («POST /rt/notify/group/{group}\), persisting them for offline consumers and fanning out to connected SignalR clients. A background consumer holds the hub connection open and routes inbound messages to plugin «IPostmasterMessageProcessor\s by message type.

Message convention: the Postmaster «Metadata\ field carries «{"messageType":"...","correlationId":"..."}\; the event/message JSON travels in «Content\; the correlation id also rides the «X-Correlation-ID\ header. Delivery is at-least-once — adapters and processors must be idempotent.

## Timed Jobs — PluginJobRunner alignment (M12, TDS v2.0 §4.7)

Per org decision #89 the timed-job substrate mirrors the blessed PluginJobRunner contract (v1.0.13): «IJobExecutor\ (sync «ExecuteJob\ returning status/data/error), the blessed «IJobExecutionContext\, Job rows in the «jobs\ schema (job data, schedule metadata, next/last fire times), and the «DevelApp.PluginJobRunner\ OpenTelemetry activity source with the «pjr.job.*\ tags — a job emitted by one host and executed by another links into one trace. ErpLight hosts on net8.0 and adopts the contract shape (the Taskhandler pattern) rather than referencing PJR's net10.0 packages; ErpLight's job ledger is its own per-host job source.

Flow: Quartz.NET cron/interval schedules (the «Jobs:Schedules\ config) fire «QuartzEmissionJob\, which emits one pending Job row per fire; the SharedKernel «JobDispatcher\ claims pending rows and executes them through the «IJobExecutor\ implementations the plugins registered. Executed failures are recorded on the row; the schedule emits the next run.

«BQ\«BQ\«BQ\json
"Jobs": {
  "Schedules": [
    {
      "Name": "dunning-nightly",
      "JobExecutor": "FinanceDunning",
      "CronExpression": "0 0 2 * * ?",
      "JobData": "\{"level":1"}"
    },
    {
      "Name": "reorder-point",
      "JobExecutor": "InventoryReorderPoint",
      "IntervalSeconds": 900
    }
  ]
}
«BQ\«BQ\«BQ\

«Jobs:Enabled\ follows the outbox convention: on outside Development, off in Development and tests unless set explicitly. The optional «KubernetesJobExecutor\ (PJR #19, idempotent «batch/v1\ Jobs off Quartz schedules) is an opt-in, default-off executor on the PJR side (org G4) — ErpLight only records the seam; no K8s executor ships here.

## Project Structure

«BQ\«BQ\«BQ\text
src/
├── ERP.Host/                    # Main host application
├── ERP.SharedKernel/           # Shared contracts and interfaces (DevelApp.ErpLight.SharedKernel package)
├── ERP.NuGetDemo/               # NuGet-based plugin loading demo
└── tests/
    ├── ERP.Host.Tests/
    └── ERP.SharedKernel.Tests/

Plugins live in DevelApp-ai/ErpLight-Plugin (plugins/<Name>/).
«BQ\«BQ\«BQ\

## Getting Started

1. Clone the repository
2. Ensure .NET 8 SDK is installed
3. Build the solution: «dotnet build ErpLight.sln\
4. Run the host application: «dotnet run --project src/ERP.Host\

See the [README](../README.md) for the full quick start, including staging pinned
plugin packages into the host's plugin directory.

## Public documentation

The product site is [erplight.org](https://erplight.org). The published technical
site is built from the «docs/\ folders of both
[DevelApp-ai/ErpLight](https://github.com/DevelApp-ai/ErpLight) and
[DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin) and is
released on GitHub Pages at «https://docs.erplight.org/\ on every push to «main\ of
either repository (see §7 of the expansion TDS and «.github/workflows/docs-notify.yml\).
