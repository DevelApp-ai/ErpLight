# ErpLight - Configuration Matrix (all environments)

PRT-4 #49, Production-Readiness-TODO Phase 8. Sources of truth:
`src/ERP.Host/appsettings.json` (defaults), environment variables, and the Helm
chart `deploy/helm/erplight/values.yaml` (which renders the container's env).
Precedence: environment variables > `appsettings.{Environment}.json` >
`appsettings.json`; in Kubernetes the chart-rendered values win.

Environments: **dev** = local `dotnet run` (launchSettings ports 5181/7068,
ASPNETCORE_ENVIRONMENT=Development), **staging** = the k3s rig
(develapp-k8s-testkit), **prod** = the three Talos clusters (org decision #9).
The promotion flow dev -> staging -> prod is PRT-5 #50: `promote.yml` into GitHub environments staging/prod with per-environment Helm values (`deploy/helm/erplight/values-staging.yaml` / `values-prod.yaml`); runbook `docs/Environment-Promotion.md`.

## Application configuration keys

| Key | dev (local) | staging (k3s rig) | prod (Talos) |
| --- | --- | --- | --- |
| ConnectionStrings:DefaultConnection | localhost:5432 default from appsettings.json | OpenBao `{placeholder}` template filled from secret/erplight/host/db | same, against prod OpenBao HA |
| ASPNETCORE_ENVIRONMENT | Development | Staging | Production |
| Listen addresses | 5181 (http), 7068 (https) via launchSettings | 8080 in the container | 8080 in the container; ingress-nginx + TLS in front |
| ERPLIGHT_PLUGIN_DIRECTORY | unset, falls back to PluginSettings:Directory | /app/plugins (PVC mount) | /app/plugins (PVC mount) |
| PluginSettings:Directory | `plugins` | rendered to /app/plugins by the chart | same |
| PluginSettings:AllowedModules | Party, Products, Orders, Inventory, Finance, HR, Projects, ProfessionalServices, Manufacturing, FinancialServices, Insurance, HealthCare, Telecommunications, DigitalInfrastructure, ECommerce, Travel, KnowledgeActivation | same 17 | same 17 (module set per environment via PVC staging) |
| PluginSettings:SupportedPluginVersions | 1.0.0 - 1.3.0 | same | same; extend only with a release |
| PluginSettings:EnforceAllowList | false | true | true |
| Knowledge:Enabled | false (default off, org decision #111) | opt-in, staged with the KnowledgeActivation module rollout | opt-in, staged with the KnowledgeActivation module rollout |
| Knowledge:Provider | mistral (EU-hosted, defaults) | mistral or local-openai-compatible per rollout | same |
| Zitadel:Authority / ProjectId / ApiAudience | empty (local JWT scheme runs) | rig Zitadel project | prod Zitadel project per environment (PRT-5 #50) |
| Zitadel:InClusterAddress | empty | http://zitadel:8080 | http://zitadel:8080 |
| Jwt:Key / Issuer / Audience / ExpireMinutes | dev values in appsettings.json | superseded by Zitadel | unused (Zitadel); kept as the dev fallback |
| OpenBao:Enabled | false | true | true |
| OpenBao:Address | (unset) | http://openbao:8200 | http://openbao:8200 (HA) |
| OpenBao:KubernetesAuthRole | (unset) | erplight-host | erplight-host |
| OpenBao:KubernetesAuthTokenPath | /var/run/secrets/kubernetes.io/serviceaccount/token | same | same |
| OpenBao:KvMount / PathPrefix | secret / erplight | same | same |
| Health:AllowAnonymousProbes | false | true (chart health.allowAnonymousProbes, so kubelet probes work) | true |
| ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES | unset | set by the Deployment | set by the Deployment |
| Persistence:AutoMigrate | false in Development (convention) | true | true (fail-fast) |
| Outbox:AutoDispatch | false in Development (convention) | true | true |
| Jobs:Enabled | false in Development (convention) | true | true |
| Jobs:PollInterval / BatchSize | 5 s / 20 | same | same |
| Jobs:Schedules | empty by default; examples: dunning-nightly cron `0 0 2 * * ?`, reorder-point interval 900 s | rig set | prod set (per module rollout) |
| Postmaster:Enabled / BaseUrl / HubPath / BearerToken / Group / ReconnectDelaySeconds | disabled | opt-in | opt-in |

## Helm chart values (application tier, deploy/helm/erplight/values.yaml)

| values.yaml key | staging | prod |
| --- | --- | --- |
| image.tag | v{SharedKernel package version} | v{version} |
| image.digest | empty | pinned digest, mandatory; `:latest` is never rendered |
| ingress.enabled / hosts / tls | false | true (nginx + TLS) |
| openbao.enabled / address / kubernetesAuthRole | true / http://openbao:8200 / erplight-host | same, against HA OpenBao |
| connectionString.template / existingSecret | OpenBao template / empty | same |
| zitadel.enabled / authority / projectId | rig project | prod project (PRT-5 #50) |
| externalSecret.enabled | false | optional (ESO sync of erplight/host/db) |
| plugins.persistence | enabled, 1Gi PVC at /app/plugins | same, sized per module count |
| health.allowAnonymousProbes / probes | true; live/ready/startup paths | same |
| jobs.enabled / outbox.autoDispatch | true | true |
| networkPolicy | default-deny + allows (postgres, openbao, apiServerCidr 10.43.0.0/16 on k3s) | same, patched to the Talos service CIDR |
| rbac | pods create/get/list, pods/exec create+get, jobs CRUD | same |
| resources | rig-sized | prod requests/limits set |

## Infra tier (deploy/kustomize)

- `base`: namespace, namespace-wide default-deny, OpenBao, ESO SecretStore,
  Zitadel.
- `overlays/k3s`: PostgreSQL StatefulSet (rig). `overlays/talos`: CloudNativePG.
