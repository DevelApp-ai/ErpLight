# ErpLight - NuGet Package Guide

This guide explains the ErpLight NuGet packages: the SharedKernel contract the
host and plugins share, and the per-module plugin packages.

## Packages

| Package | Published from | Contents |
| --- | --- | --- |
| `DevelApp.ErpLight.SharedKernel` | [ErpLight](https://github.com/DevelApp-ai/ErpLight) (`src/ERP.SharedKernel`) | module contract (`IPluginModule`), capability interfaces (`IDataModule`, `ISchemaProvider`, `IEndpointContributor`), event bus + PostgreSQL outbox, PluginJobRunner-aligned job contract, EF-model JSON Schema generator |
| `DevelApp.ErpLight.Plugin.Party` | [ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin) | party master data (customers, suppliers, contacts) |
| `DevelApp.ErpLight.Plugin.Products` | ErpLight-Plugin | product catalog, categories, brands, specifications |
| `DevelApp.ErpLight.Plugin.Orders` | ErpLight-Plugin | sales/purchase orders, fulfilment |
| `DevelApp.ErpLight.Plugin.Inventory` | ErpLight-Plugin | stock levels, shipments, reorder alerts |
| `DevelApp.ErpLight.Plugin.Finance` | ErpLight-Plugin | invoicing, payments, reporting, dunning |
| `DevelApp.ErpLight.Plugin.HR` | ErpLight-Plugin | workforce records |
| `DevelApp.ErpLight.Plugin.Projects` | ErpLight-Plugin | projects, phases, activities |

All packages target .NET 8, are MIT-licensed, include symbol packages (.snupkg),
and are code-signed (Certum) and published in the fixed order GitHub Packages,
GitHub Release, NuGet.org on main pushes and releases (org decisions #38/#73).
Stable versions only on NuGet.org.

## Using the packages

The ErpLight host consumes pinned plugin package versions: stage the plugin
assemblies from the packages into the host's plugin directory
(`ERPLIGHT_PLUGIN_DIRECTORY`, default `./plugins`):

```bash
pkg=~/.nuget/packages/develapp.erplight.plugin.finance/1.3.0/lib/net8.0
cp "$pkg"/ERP.Plugin.Finance.dll "$pkg"/ERP.Plugin.Finance.deps.json src/ERP.Host/plugins/
```

To develop a new plugin against the contract:

```bash
dotnet add package DevelApp.ErpLight.SharedKernel
```

and reference only the package, never a project reference to the host. Plugin
sources live in [DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin).

## Plugin loading demo

`src/ERP.NuGetDemo` in the ErpLight repo shows discovery and type-safe loading of
plugins from NuGet packages with `DevelApp.RuntimePluggableClassFactory`:

```bash
dotnet run --project src/ERP.NuGetDemo
```

## More

- Host repository: [DevelApp-ai/ErpLight](https://github.com/DevelApp-ai/ErpLight)
- Plugin repository: [DevelApp-ai/ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin)
- Full documentation: [docs.erplight.org](https://docs.erplight.org)
