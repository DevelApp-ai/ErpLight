# Production Readiness TODO

This checklist tracks implementation progress from the production-readiness assessment.

## Phase 1 — Baseline & truth
- [x] Align docs with actual runtime/framework/testing state
- [x] Define production SLOs, non-functional requirements, and acceptance gates (docs/SLOs-NFRs-Acceptance-Gates.md, #49)
- [x] Create a release checklist for security, test, migration and rollback (docs/Release-Checklist.md, #49)

## Phase 2 — Architecture hardening
- [x] Introduce persistent storage and migration strategy per module — PostgreSQL, schema-per-plugin, auto-migrate at startup (M4, TDS v2.0 §4.3)
- [x] Define transactional boundaries and consistency model across plugins (design note docs/Consistency-Model.md, #49)
- [x] Replace demo-only in-memory flows with durable application services — per-plugin data modules with EF Core persistence (M7/M8)

## Phase 3 — Security
- [x] Add authentication and authorization end-to-end — Zitadel login + local dev JWT scheme (M3), per-plugin `Plugin-{module}` policies on contributed endpoints (M9)
- [x] Enforce plugin trust policy baseline (allowlist + version compatibility) — RPCF 2.1.22 security validator, factory allowlist (M2)
- [x] Add secret management and environment-based config hardening — OpenBao KV with placeholder-filled DSN, fail-fast (M3, TDS v2.0 §4.2)
- [x] Add dependency and container vulnerability scanning policy — quality-gates lane (dependency review + Trivy fs) and Trivy scan of PR-built images; policy in docs/Vulnerability-Scanning-Policy.md (#52)

## Phase 4 — Reliability
- [x] Add health checks, startup/readiness probes, and graceful shutdown validation baseline — /health/live + /health/ready + /health (M13, G4 opt-in anonymous)
- [x] Add retry/timeouts/circuit-breaker patterns for external operations — Polly policy (per-attempt timeout + backoff retry + circuit breaker, one per backend) on all external HttpClients (Zitadel, OpenBao, Postmaster); ResilienceService registered in DI (#53)
- [x] Define backup, restore, and disaster recovery runbooks (docs/Backup-Restore-DR-Runbook.md, #49)

## Phase 5 — Testing
- [x] Expand unit tests for host behavior (event routing)
- [x] Add integration tests for host readiness endpoints and request correlation
- [x] Add regression tests for critical business workflows (host-level order lifecycle, inventory reorder and finance dunning via CriticalWorkflowRegressionTests) (#48)
- [x] Add coverage thresholds and fail CI when below threshold — post-test gate on the cobertura report (COVERAGE_THRESHOLD=50 in ci-cd.yml; measured 57.5% on 2026-12-08, emitted as an annotation for ratcheting) (#52)

## Phase 6 — Observability
- [x] Add correlation IDs for request tracing baseline
- [ ] Add metrics/traces and dashboards for host + plugins — covered code+infra side by #86 (host OTel wiring, helm telemetry env), #93 (collector + Prometheus + Grafana stack in deploy/kustomize/base/monitoring/), #94 (job/outbox outcome metrics, DevelApp.* trace source); rig/Talos validation via kit suite 18 (Kit v26, develapp-k8s-testkit #14); tick after the runs, see #25
- [ ] Add alerting for load failures, event handling errors, and latency — covered by deploy/kustomize/base/monitoring/rules/erplight-alerts.yml (#93/#94: load failures, job/outbox event errors, latency, probe health) + HM-9 HarborChain (#83); chain application pending Harbormaster operator LOP3, see #26

## Phase 7 — CI/CD & Release
- [x] Add lint/static analysis quality gates and enforce branch protections — CodeQL + quality-gates lane (dependency review, Trivy, dotnet format verify) in CI; branch protection enforced as repo/org setting (decisions #28/#29) (#52)
- [x] Add environment promotion flow (dev → staging → prod) — promote.yml + GitHub environments staging/prod + per-environment Helm values (values-staging/values-prod); runbook docs/Environment-Promotion.md (#50)
- [x] Add automated versioning/changelog/release notes — release automation cuts the GitHub Release and publishes in the #73 order
- [x] Validate deployment artifact strategy (container or package-based) — container image + Helm/kustomize topology, M13 (TDS v2.0 §4.11); image lane in CI, rig validation via develapp-k8s-testkit

## Phase 8 — Operability
- [x] Create operational docs: runbook, on-call, incident process (docs/Operations-Runbook.md, #49)
- [x] Add configuration matrix for all environments (docs/Configuration-Matrix.md, #49)
- [ ] Perform staging load and failover tests before first production cutover — test assets ready: kit suite 19 (develapp-k8s-testkit #13) + plan docs/Load-Failover-Test-Plan.md (#85); rig run pending (attach results/19-erplight-load-failover.json), see #51
