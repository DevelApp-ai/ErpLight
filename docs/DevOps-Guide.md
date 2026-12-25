# ErpLight - DevOps & CI/CD Guide

This document explains the DevOps setup for ErpLight: CI/CD pipelines, packaging,
cross-platform support, and deployment.

## CI/CD pipeline

The repo uses GitHub Actions (`.github/workflows/`):

- `ci-cd.yml` on pushes to `main`/`develop`, PRs and releases: build + test
  as v5 local-first race pairs (CI-Template lane policy): Linux and Windows
  each run LOCAL-FIRST on the z13 machines (`z13-a-linux` / `z13-a`) with a
  GitHub-hosted fallback lane (`ubuntu-latest` / `windows-latest`) that
  follows its local sibling and stands down when the local lane carries;
  either lane green = pair green in `all_ok`. On main pushes and releases the
  pipeline packs, Certum-signs and publishes the host packages
  (`DevelApp.ErpLight.SharedKernel` and friends) in the fixed #73 order
  (GitHub Packages, GitHub Release, NuGet.org; stable only on NuGet.org),
  with package, sign and publish as the same kind of local-first pair; the
  M13 deploy-manifest lint lane (`helm lint`/`helm template` + `kubectl
  kustomize`) and the container image lane (publishing
  `ghcr.io/develapp-ai/erplight-host:v{version}` on main pushes and releases;
  PRs build the image but never push; `:latest` is never rendered) stay on
  hosted runners (docker/Trivy/helm/kubectl tooling)
- `all-ok.yml`: the single `all_ok` merge gate (org decision #100): a
  reconcile job on the local runner (hosted fallback) evaluates every check
  run on the PR head sha and writes one `all_ok` commit status; branch
  protection requires only that status. macOS is no longer part of PR CI
  (no local Mac hardware)
- `mac-release.yml`: the macOS build + test check, hosted-only, on main
  pushes and `v*` tags only
- `codeql.yml`: CodeQL analysis
- `docs-notify.yml`: on every push to `main` (and on manual dispatch), sends a
  `repository_dispatch` (`erplight-docs-update`) to DevelApp-ai/ErpLight-Website so
  [docs.erplight.org](https://docs.erplight.org) rebuilds from the current `main`
  of ErpLight and ErpLight-Plugin. The step fails on a missing/mis-scoped
  `DOCS_DISPATCH_PAT` secret or a non-204 response, so a broken docs release can
  never hide behind a green run
- `promote.yml`: manual environment promotion (staging/prod, #50). Dispatch
  it with `environment=staging|prod`; the job runs in the matching GitHub
  environment (prod requires reviewer approval), applies the kustomize
  overlay for that environment and helm-upgrades with the per-environment
  values file (`deploy/helm/erplight/values-staging.yaml` /
  `values-prod.yaml`); prod pins the resolved image digest. Runbook:
  `docs/Environment-Promotion.md`
- Codecov upload and the coverage-threshold gate on both Linux legs (local
  first, hosted fallback)

Plugin packages are NOT built here: they are packed, signed and published by
[ErpLight-Plugin](https://github.com/DevelApp-ai/ErpLight-Plugin)'s own
`ci-cd.yml` (`DevelApp.ErpLight.Plugin.<Name>` to GitHub Packages, GitHub
Releases and NuGet.org). The host consumes pinned plugin package versions.

## Local development

### Prerequisites
- .NET 8 SDK
- Git
- PostgreSQL (default connection string targets `localhost:5432`, database `erplight`)

### Quick setup
```bash
git clone https://github.com/DevelApp-ai/ErpLight.git
cd ErpLight
dotnet restore ErpLight.sln
dotnet build ErpLight.sln -c Release
dotnet test ErpLight.sln -c Release --no-build
```

### Run the host
```bash
dotnet run --project src/ERP.Host    # http://localhost:5181, https://localhost:7068
```

### Run the NuGet plugin-loading demo
```bash
dotnet run --project src/ERP.NuGetDemo
```

## Cross-platform support

PR CI runs local-first race pairs on Linux (`z13-a-linux` with an
`ubuntu-latest` fallback) and Windows (`z13-a` with a `windows-latest`
fallback); the macOS build + test check is hosted-only and runs on main
pushes and `v*` tags (`mac-release.yml`). Plugin loading uses cross-platform
compatible paths and the resolved plugin directory is always absolute.

## NuGet package management

This repo packs and publishes the host-side packages (currently
`DevelApp.ErpLight.SharedKernel`, version 1.4.0 at the time of writing; see
`src/ERP.SharedKernel/ERP.SharedKernel.csproj`):

```
DevelApp.ErpLight.SharedKernel.<version>.nupkg (+ .snupkg)
```

Metadata: semantic versioning, MIT license, author DevelApp.ai, symbol packages
included. Publishing: on main pushes and release events the pipeline packs once,
signs with the Certum cloud certificate and publishes GitHub Packages, then the
GitHub Release (tag `v{version}`, cut by the pipeline on main pushes), then
NuGet.org, failing loudly at every step (org decisions #38/#73).

The seven plugin packages (`DevelApp.ErpLight.Plugin.*`) are published the same
way from the ErpLight-Plugin repo. See the [NuGet guide](NuGet-Guide.md).

## Build artifacts

`.gitignore` covers binary files, `bin/`/`obj/`, `*.nupkg`, plugin runtime
directories and IDE files. Clean build:

```bash
dotnet clean ErpLight.sln
dotnet restore ErpLight.sln
dotnet build ErpLight.sln -c Release --no-restore
```

## Quality assurance

- xUnit tests with plain `Assert` (org rule, no FluentAssertions) in
  `tests/ERP.Host.Tests` and `tests/ERP.SharedKernel.Tests`: unit tests plus host
  integration tests for the health/readiness endpoints and correlation IDs
- Cross-platform validation on the Linux and Windows PR lanes, plus the
  hosted-only macOS lane on main pushes and tags
- Code coverage uploaded to Codecov; CodeQL on every push/PR
- Nullable reference types and .NET analyzers enabled

## Deployment

### Kubernetes (M13, TDS v2.0 §4.11)

The production deployment path is the container image plus the two-layer
packaging in [`deploy/`](../deploy/):

- **Image**: `ghcr.io/develapp-ai/erplight-host:v{version}`, non-root container
  (UID 1654 `app`), port 8080, plugins staged into `/app/plugins` by the
  deployment (PVC mount), never baked into the image
- **Application tier**: Helm chart `deploy/helm/erplight`: Deployment, Service,
  startup/liveness/readiness probes, least-privilege RBAC, default-deny workload
  NetworkPolicy, optional Zitadel wiring and ESO ExternalSecret
- **Infra tier**: kustomize tree `deploy/kustomize`: namespace, namespace-wide
  default-deny, OpenBao, ESO SecretStore, Zitadel; PostgreSQL per overlay (k3s
  StatefulSet on the rig, CloudNativePG on Talos)
- **Health probes (G4)**: `/health/live` is DB-free, `/health/ready` gates on the
  database + plugin system, `/health` keeps the aggregate view. Anonymous access
  is opt-in default-off (`ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES` /
  `Health:AllowAnonymousProbes`); the Deployment sets the opt-in so kubelet probes
  work
- **Environments**: the k3s rig (`develapp-k8s-testkit`) for dev/CI validation,
  then the three Talos production clusters (org decision #9)
- **Promotion**: dev (local) is gated by PR CI; staging (rig) and prod
  (Talos) are promoted by the `promote.yml` workflow into the GitHub
  environments `staging`/`prod` with per-environment Helm values; runbook
  `docs/Environment-Promotion.md`

See [`deploy/README.md`](../deploy/README.md) for the full rig and production
flows.

### Docker (local/manual)

```bash
dotnet publish src/ERP.Host/ERP.Host.csproj -c Release -o publish/container
docker build -f ./Dockerfile -t erplight-host:local .
docker run --rm -p 8080:8080 -e ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES=true erplight-host:local
```

### NuGet-based module staging

Stage pinned plugin packages into the host's plugin directory; see the
[NuGet guide](NuGet-Guide.md).

## Security

- No secrets in source code; configuration via environment variables and OpenBao
- Packages and releases code-signed (Certum); trusted publishing to NuGet.org
- CodeQL on every push/PR; branch protection with green-CI merge rules

---

For issues or questions about the DevOps setup, create an issue in the
[ErpLight repository](https://github.com/DevelApp-ai/ErpLight/issues).
