# ErpLight - DevOps & CI/CD Guide

This document explains the DevOps setup for ErpLight, including CI/CD pipelines, cross-platform support, and NuGet packaging.

## 🚀 CI/CD Pipeline

The project uses GitHub Actions for continuous integration and deployment:

### Pipeline Features
- ✅ **Multi-platform builds**: Ubuntu, Windows, macOS
- ✅ **Automated testing**: 21 tests across 6 test projects
- ✅ **NuGet packaging**: Automatic package creation
- ✅ **Container image**: `ghcr.io/develapp-ai/erplight-host:v{version}` on main pushes and releases (M13)
- ✅ **Deploy manifest lint**: `helm lint`/`helm template` + `kubectl kustomize` on every trigger (M13)
- ✅ **Code coverage**: CodeCov integration
- ✅ **Release automation**: Auto-publish on GitHub releases

### Pipeline Workflow

1. **Build & Test** (on all platforms)
   - Restore dependencies
   - Build solution in Release mode
   - Run all unit tests
   - Generate code coverage reports

2. **Deploy Manifest Lint** (parallel with the matrix)
   - `helm lint` + `helm template` on the erplight chart
   - `kubectl kustomize` on the k3s and Talos overlays

3. **Container Image** (after build+test)
   - PRs: build the image, never push
   - Main pushes/releases: publish `ghcr.io/develapp-ai/erplight-host:v{version}` (SharedKernel package version; `:latest` is never rendered)

4. **Package** (Ubuntu only)
   - Create NuGet packages for all plugins
   - Upload packages as build artifacts
   - Publish to NuGet.org on releases

## 🔧 Local Development

### Prerequisites
- .NET 8.0 SDK
- Git

### Quick Setup
```bash
git clone https://github.com/DevelApp-ai/ErpLight.git
cd ErpLight
dotnet restore
dotnet build
dotnet test
```

### Run Plugin Demo
```bash
dotnet run --project src/ERP.Host
```

### Run NuGet Demo
```bash
dotnet run --project src/ERP.NuGetDemo
```

## 🌍 Cross-Platform Support

### Supported Platforms
- **Windows** (x64, arm64)
- **Linux** (x64, arm64)
- **macOS** (x64, arm64)

### Platform-Specific Considerations
- Path separators handled automatically by .NET
- Plugin loading uses cross-platform compatible paths
- No platform-specific dependencies

### Verified Environments
- ✅ Ubuntu 20.04+ 
- ✅ Windows 10/11
- ✅ macOS 12+
- ✅ Docker containers

## 📦 NuGet Package Management

### Package Structure
```
packages/
├── ERP.SharedKernel.1.0.0.nupkg
├── ERP.Plugin.Finance.1.0.0.nupkg
├── ERP.Plugin.Inventory.1.0.0.nupkg
├── ERP.Plugin.Products.1.0.0.nupkg
└── ERP.Plugin.Orders.1.0.0.nupkg
```

### Package Metadata
- **Version**: Semantic versioning (1.0.0)
- **License**: MIT
- **Author**: DevelApp.ai
- **Dependencies**: Minimal external dependencies
- **Symbols**: Debug symbols included (.snupkg)

### Publishing Process
1. Create GitHub release with tag (e.g., `v1.0.0`)
2. CI pipeline automatically builds packages
3. Packages published to NuGet.org
4. Symbols published to SymbolSource

## 🧹 Build Artifacts Management

### .gitignore Coverage
- ✅ Binary files (*.dll, *.exe, *.pdb)
- ✅ Build outputs (bin/, obj/)
- ✅ NuGet packages (*.nupkg)
- ✅ Plugin runtime directories
- ✅ IDE files (.vs/, .vscode/)

### Clean Build Process
```bash
# Clean all build artifacts
dotnet clean

# Restore dependencies
dotnet restore

# Build from scratch
dotnet build --no-restore
```

## 🔍 Quality Assurance

### Test Coverage
- **~18 tests** across host, shared kernel, and 4 plugin modules
- **Unit tests** for domain events (Finance, Inventory, Orders, Products plugins)
- **Integration tests** for host health/readiness and correlation headers
- **Cross-platform validation**

### Code Quality
- Nullable reference types enabled
- Static analysis via .NET analyzers
- Consistent coding standards
- Documentation requirements

## 🚀 Deployment Strategies

### Kubernetes Deployment (M13, TDS v2.0 §4.11)

The production deployment path is the container image plus the two-layer
packaging in [`deploy/`](../deploy/):

- **Image**: `ghcr.io/develapp-ai/erplight-host:v{version}` — non-root
  container (UID 1654 `app`), port 8080, plugins PVC-mounted at
  `/app/plugins`, never baked into the image. Built from the prebuilt
  framework-dependent publish layout (no SDK or NuGet credentials inside the
  image layers).
- **Application tier**: Helm chart `deploy/helm/erplight` — Deployment,
  Service, startup/liveness/readiness probes, least-privilege RBAC
  (pods `create/get/list`, `pods/exec` `create`+`get`, jobs CRUD; no
  wildcards), default-deny workload NetworkPolicy with explicit allows,
  optional Zitadel wiring and ESO ExternalSecret.
- **Infra tier**: kustomize tree `deploy/kustomize` — namespace, namespace-wide
  default-deny, OpenBao, ESO SecretStore, Zitadel (unmodified upstream image);
  PostgreSQL per overlay (k3s StatefulSet on the rig, CloudNativePG on Talos).
- **Health probes (G4)**: `/health/live` is DB-free, `/health/ready` gates on
  the database + plugin system, `/health` keeps the aggregate view. Anonymous
  access is opt-in default-off (`ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES` /
  `Health:AllowAnonymousProbes`); the Deployment sets the opt-in so kubelet
  probes work.
- **Environments**: the k3s rig (`develapp-k8s-testkit`) for dev/CI
  validation, then the three Talos production clusters (org decision #9).

See [`deploy/README.md`](../deploy/README.md) for the full rig and
production flows.

### Docker Deployment (local/manual)

The repository `Dockerfile` assembles the image from a prebuilt publish
layout (the same pattern the CI image lane uses):

```bash
dotnet publish src/ERP.Host/ERP.Host.csproj -c Release -o publish/container
docker build -f ./Dockerfile -t erplight-host:local .
docker run --rm -p 8080:8080 \
  -e ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES=true \
  erplight-host:local
```

### NuGet-based Deployment
```bash
# Install core package
dotnet add package ERP.SharedKernel

# Add desired plugins
dotnet add package ERP.Plugin.Finance
dotnet add package ERP.Plugin.Inventory
```

### Self-contained Deployment
```bash
# Publish for specific platform
dotnet publish -c Release -r linux-x64 --self-contained
```

## 📊 Monitoring & Observability

### Build Metrics
- Build duration: ~2-3 minutes
- Test execution: ~15 seconds
- Package creation: ~5 seconds

### Performance Benchmarks
- Plugin loading: <100ms
- Event publishing: <10ms
- Service resolution: <1ms

## 🔐 Security Considerations

### Package Security
- No secrets in source code
- Secure dependency management
- Regular security updates
- Code signing for releases

### Pipeline Security
- Secure environment variables
- Limited API key permissions
- Audit trail for all releases
- Branch protection rules

---

For issues or questions about the DevOps setup, please create an issue in the [ErpLight repository](https://github.com/DevelApp-ai/ErpLight/issues).