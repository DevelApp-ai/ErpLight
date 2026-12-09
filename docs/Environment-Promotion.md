# ErpLight - Environment promotion runbook (PRT-5 #50)

Production-Readiness-TODO Phase 7 item "environment promotion flow
(dev → staging → prod)". Parent issues: #44 (tracker), #12 (productization
TDS v2.0). Related: TDS v2.0 §4.2 (secrets/identity), §4.11 (deploy tree),
org decisions #9 (3x Talos prod), #70 (Zitadel v4 unmodified upstream image).

## Environment model

| Environment | What it is | GitHub environment | Promotion trigger |
| --- | --- | --- | --- |
| dev | local `dotnet run` (ports 5181/7068), local PostgreSQL, local JWT scheme | `dev` (no cluster deploy; exists for completeness) | PR CI green (ci-cd.yml) on main |
| staging | k3s rig via develapp-k8s-testkit | `staging` | `promote.yml` workflow_dispatch, environment=staging |
| prod | three Talos clusters | `prod` (required reviewers) | `promote.yml` workflow_dispatch, environment=prod |

Artifact promoted: `ghcr.io/develapp-ai/erplight-host:v{version}` cut by the
ci-cd.yml image lane on main pushes/releases ({version} = SharedKernel package
version). `:latest` is never rendered; prod pins `image.digest`.

## One-time setup (repo/org settings - not file-editable, done by a repo admin)

1. Create GitHub environments `dev`, `staging`, `prod` (Settings → Environments).
2. `prod`: add the release approvers as required reviewers (optionally a wait
   timer); `staging` may stay auto-approve. The reviewer gate is what makes
   prod a human decision.
3. Per target environment (staging, prod) set:
   - secret `KUBE_CONFIG`: kubeconfig allowed to apply the kustomize overlays
     and helm-upgrade in namespace `erplight` on that cluster. Never commit
     or log it; promote.yml writes it to a chmod-600 temp file only.
   - variable `RUNNER`: runner labels for the job. staging =
     `self-hosted,linux,erplight-rig` (self-hosted runner on the rig machine;
     GitHub-hosted runners cannot reach the k3s API). prod = a runner with
     network access to the Talos clusters (`ubuntu-latest` if they are
     internet-reachable).
   - optional secrets `ZITADEL_AUTHORITY` / `ZITADEL_PROJECT_ID` /
     `ZITADEL_API_AUDIENCE`: per-environment identity wiring passed to the
     deploy via `--set`.
4. Identity: one Zitadel project `erplight` per environment (TDS §4.2,
   decision #70) with roles `Administrator`, `Manager`, `Employee` mapped
   onto the host's RequireAdmin/RequireManager policies.
5. OpenBao: the `erplight-host` Kubernetes-auth role must exist on each
   cluster (bootstrap in deploy/README.md) and hold `secret/erplight/host/db`.

## Promote procedure

1. main CI green, including the image lane → `v{version}` on GHCR and the
   deploy-lint lane (which also renders `values-staging.yaml` /
   `values-prod.yaml`).
2. Actions → "Promote (staging → prod)" → Run workflow with
   environment=`staging` (empty version = current main version). The job runs
   on the rig runner, applies `deploy/kustomize/overlays/k3s`, helm-upgrades
   with `deploy/helm/erplight/values-staging.yaml`, waits for the rollout and
   smoke-checks `/health/live` + `/health/ready`.
3. On staging: stage the pinned plugin packages onto the plugins PVC
   (deploy/README.md step 4), run the staging smoke (one authenticated call
   per module) and the load/failover tests (PRT-6 #51) before prod.
4. Actions → "Promote (staging → prod)" → environment=`prod`. Required
   reviewers approve; the job applies `overlays/talos`, helm-upgrades with
   `values-prod.yaml` plus `--set image.tag=v{version} --set
   image.digest=<resolved sha256>` (digest pin mandatory on prod), waits for
   the rollout and smoke-checks the health endpoints.

The workflow fails loudly when the environment's `KUBE_CONFIG` secret is
missing or the image digest cannot be resolved, so a misconfigured environment
never deploys silently. Concurrent promotes to the same environment are
serialized via `concurrency`.

## Rollback

- Redeploy the previous image: re-dispatch `promote.yml` with the previous
  `version` input (prod re-pins that image's digest), or
  `helm rollback erplight -n erplight <revision>` on the cluster.
- Restage the previous plugin versions onto the PVC (they must be within
  `SupportedPluginVersions`).
- Schema changes are NOT rolled back (migrations are additive-only); data
  rollback = restore the pre-deploy backup into a fresh database per
  docs/Backup-Restore-DR-Runbook.md.
- Post-rollback: `/health/ready` 200, smoke test, job dispatcher draining
  (docs/Release-Checklist.md §6).

## CI gates covering this flow

- deploy-lint lane in ci-cd.yml: `helm lint`, `helm template` with default
  values AND each `deploy/helm/erplight/values-*.yaml`, plus
  `kubectl kustomize` on both overlays - on every push/PR.
- CodeQL (actions) analyzes promote.yml on every push/PR.
- docs-notify.yml rebuilds docs.erplight.org on main pushes.
