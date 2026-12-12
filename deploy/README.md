# ErpLight Kubernetes deployment (M13, TDS v2.0 §4.11)

Two-layer packaging (CSA pattern, TDS §4.11):

| Layer | Location | Contents |
| --- | --- | --- |
| Application tier | `helm/erplight/` | Helm chart: ERP.Host Deployment + Service, probes, RBAC, workload NetworkPolicy, plugins PVC, optional ESO ExternalSecret |
| Infra tier | `kustomize/` | Namespace, namespace-wide default-deny, OpenBao, ESO SecretStore, Zitadel, monitoring stack; PostgreSQL per overlay (k3s StatefulSet vs Talos CNPG) |
| Monitoring (M13, #25) | `kustomize/base/monitoring/` | Namespace `monitoring`: OTel collector (OTLP 4317/4318 -> Prometheus exporter :8889), Prometheus (alert rules), Grafana (provisioned dashboard) |

CI gates both layers statically on every push/PR: `helm lint`, `helm
template` (default values), and `kubectl kustomize` on both overlays.
**Live validation runs on Lars's k3s rig via develapp-k8s-testkit** (queue
item filed in DevelApp-Repo-LocalWork, label `Postponed` until the rig work
resumes), then on the three Talos production clusters (org decision #9).

## Topology (TDS §4.11)

- **Image**: `ghcr.io/develapp-ai/erplight-host:v{version}` cut by the CI
  image lane on main pushes and releases; the version is the SharedKernel
  package version. `:latest` is never rendered; production pins digests
  (`image.digest` in the chart).
- **ERP.Host**: non-root container (UID 1654 `app`), port 8080, plugins
  PVC-mounted at `/app/plugins` (never baked into the image), DSN template
  with `{placeholder}` tokens filled from OpenBao at startup.
- **Probes (G4)**: `/health/live` is DB-free (process + plugin loader),
  `/health/ready` gates on the database + plugin system. Anonymous access is
  opt-in default-off at the application level; the Deployment sets
  `ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES=true` for kubelet probes.
- **RBAC (least privilege, no wildcards)**: pods `create/get/list`,
  `pods/exec` `create` AND `get` (kubernetes#78741: the WebSocket exec
  handshake is an HTTP GET), jobs CRUD for batch/integration plugin runs.
- **NetworkPolicies**: namespace-wide default-deny; explicit allows only
  (apps → openbao:8200, apps → zitadel:8080, app → PostgreSQL, app →
  Kubernetes API, DNS). k3s exempts node→pod kubelet probe traffic from
  enforcement.
- **In-cluster infra**: OpenBao (upstream image), Zitadel v4 (unmodified
  upstream image, org decision #70), External Secrets Operator, PostgreSQL
  (CNPG in production), and the monitoring stack in `kustomize/base/monitoring/`
  (namespace `monitoring`: otel-collector-contrib 0.116.0, Prometheus v2.53.1,
  Grafana 11.1.0, tags pinned). Harbormaster lands with M14 (#26).
- **Telemetry (M13, #25)**: the host initializes OpenTelemetry from the
  `Telemetry` config section (PR #86); the chart sets `Telemetry__*` env in
  values-staging/values-prod and points OTLP at
  `http://otel-collector.monitoring.svc.cluster.local:4318`. The collector
  converts OTLP metrics to a Prometheus scrape endpoint (:8889); Prometheus
  evaluates `kustomize/base/monitoring/rules/erplight-alerts.yml`; Grafana
  provisions `kustomize/base/monitoring/dashboards/erplight-overview.json`.
  Workload NetworkPolicy allows egress to the `monitoring` namespace when
  telemetry is enabled; the monitoring namespace is default-deny with explicit
  allows only. Verify: `kubectl -n monitoring port-forward svc/grafana 3000:3000`.

## Rig flow (k3s)

```bash
# 0. Infra layer
kubectl apply -k deploy/kustomize/overlays/k3s

# 1. Bootstrap secrets (dev-mode rig values; production comes from OpenBao)
kubectl -n erplight create secret generic openbao-dev-root --from-literal=token=<rig-token>
kubectl -n erplight create secret generic erplight-postgres --from-literal=password=<rig-password>
kubectl -n erplight create secret generic zitadel-masterkey --from-literal=masterkey=<32-char-key>

# 2. OpenBao: enable Kubernetes auth + roles (erplight-host, erplight-eso),
#    write the KV data the host's DSN template reads:
#    secret/erplight/host/db = {host, port, database, username, password}
#    See "OpenBao bootstrap" below.

# 3. Application tier
helm install erplight deploy/helm/erplight -n erplight

# 4. Stage plugins onto the PVC (module set per environment)
kubectl -n erplight cp <plugin-folder> deploy/erplight-erplight-0:/app/plugins
```

### OpenBao bootstrap (rig)

```bash
# in the openbao pod, with BAO_DEV_ROOT_TOKEN set:
bao auth enable kubernetes
bao write auth/kubernetes/config kubernetes_host=https://kubernetes.default.svc
bao write auth/kubernetes/role/erplight-host \
  bound_service_account_names=erplight-erplight \
  bound_service_account_namespaces=erplight \
  policies=erplight-host token_ttl=1h
bao policy write erplight-host - <<EOF
path "secret/data/erplight/host/*" { capabilities = ["read"] }
EOF
bao kv put secret/erplight/host/db \
  host=postgresql.erplight.svc.cluster.local port=5432 \
  database=erplight username=erplight password=<rig-password>
```

The base ships `openbao-rbac.yaml` (ServiceAccount `openbao` bound to the
`system:auth-delegator` ClusterRole) so the kubernetes auth method can run
TokenReview against the API server; without it `bao auth enable kubernetes`
and the role writes above fail with permission denied (ErpLight#25).

The ESO role (`erplight-eso`) follows the same shape bound to the
external-secrets controller service account; needed only when the chart's
`externalSecret.enabled` is set for workloads without a native OpenBao
client.

### Verify

```bash
kubectl -n erplight rollout status deploy/erplight-erplight
kubectl -n erplight exec deploy/erplight-erplight -- \
  wget -qO- http://localhost:8080/health/live    # 200
kubectl -n erplight exec deploy/erplight-erplight -- \
  wget -qO- http://localhost:8080/health/ready  # 200 once plugins + DB up
kubectl -n erplight get role erplight-erplight -o yaml   # RBAC verbs
kubectl -n erplight get networkpolicy  # default-deny + allows
# Anonymous probes from OUTSIDE the workload require the G4 opt-in: without
# ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES the endpoints answer 401.
```

## Production flow (3x Talos)

1. Install platform operators per cluster (pin current chart versions):
   `ingress-nginx`, CloudNativePG (`cnpg/cloudnative-pg`), External Secrets
   (`external-secrets/external-secrets --install-crds=true`), OpenBao HA via
   the upstream chart (Shamir 3-of-5 + audit device).
2. `kubectl apply -k deploy/kustomize/overlays/talos` (infra tier).
3. `helm install erplight deploy/helm/erplight -n erplight -f prod-values.yaml`
   with digest-pinned `image.digest`, Zitadel wired (`zitadel.enabled=true`),
   ingress + TLS on, and the workload moves carrying
   `KubeConfigPath`/`KubeContext` (PJR #19) for scheduled triggers.

## Promotion flow (dev → staging → prod, PRT-5 #50)

Environments: **dev** = local `dotnet run` (gated by PR CI), **staging** =
this k3s rig, **prod** = the three Talos clusters (org decision #9). Promotion
is driven by `.github/workflows/promote.yml` (manual dispatch) into the
matching **GitHub environment** (`staging` / `prod`), which holds the
per-cluster `KUBE_CONFIG` secret and `RUNNER` variable (staging needs a
self-hosted runner on the rig machine; GitHub-hosted runners cannot reach the
rig):

- staging (rig): dispatch "Promote (staging → prod)" with environment=staging
- prod (Talos): dispatch with environment=prod; the prod environment's required
  reviewers approve the run

The workflow applies the matching kustomize overlay (`overlays/k3s` /
`overlays/talos`), then runs `helm upgrade --install` with the
per-environment values file (`helm/erplight/values-staging.yaml` /
`values-prod.yaml`) and the image
`ghcr.io/develapp-ai/erplight-host:v{version}`; on prod it additionally pins
the resolved `image.digest` (mandatory; `:latest` is never rendered). The
version defaults to the SharedKernel package version on `main`; pass the
`version` input to roll back to an older image. Rollout status plus
`/health/live` and `/health/ready` smoke checks run in the same job.

Full setup and operation runbook (GitHub environments, required reviewers,
Zitadel project per environment, rollback): `docs/Environment-Promotion.md`.

## Operations plane: Harbormaster chain catalog (M14, #26)

`deploy/harbormaster/chains/` holds the five ErpLight HarborChain CRs from TDS
v2.0 §4.8 (plugin rollout, DB migration, ETL/DW refresh, health-event HM-9,
predictive scaling HM-7/8). They are **not** part of the kustomize overlays and
are not applied by the promote workflow; they go live only once the Harbormaster
operator + CRD bundle (LOP3) is installed on a cluster — see
`deploy/harbormaster/README.md`. All chains start environment-scoped to
`test`; production requires HarborPolicy promotion plus human approval.
