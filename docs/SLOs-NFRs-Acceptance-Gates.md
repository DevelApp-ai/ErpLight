# ErpLight - SLOs, NFRs and Acceptance Gates

Status: v0.1 proposal (2026-12-08, PRT-4 #49). The numeric targets are initial
values for the first single-region production cutover; they are ratified or
adjusted once the staging load and failover measurements (#51, depends on M13
#25) have real numbers behind them.

## Service level objectives (SLOs)

| Objective | Target (v0.1) | Measured via |
| --- | --- | --- |
| Host availability | 99.9% monthly on the authenticated API surface (5xx rate + readiness) | ingress-nginx access logs, Prometheus once the M13 collector lands (#25) |
| Pod readiness | `/health/ready` 200 on every pod within 60 s of start | kubelet probes, `kubectl rollout status` |
| Plugin API latency (authenticated) | p95 < 500 ms, p99 < 2 s | OpenTelemetry traces (host instruments ASP.NET Core, EF Core and HttpClient) |
| Job dispatch | due job rows claimed within Jobs:PollInterval (default 5 s); every executed row has an outcome | `jobs.jobs` (JobStatus, LastOutcomeAtUtc) |
| Integration event delivery | outbox rows dispatched within 60 s of persist (at-least-once) | `outbox.integration_events` (Status, NextAttemptAt) |

## Non-functional requirements (NFRs)

- **Security**: TLS at ingress-nginx; Zitadel JWT in staging/prod (the local dev
  JWT scheme is dev-only); secrets only from OpenBao with fail-fast startup;
  default-deny NetworkPolicies; non-root container (UID 1654); digest-pinned
  images in prod; per-plugin `Plugin-{module}` authorization policies on
  contributed endpoints; anonymous health probes opt-in default-off (G4).
- **Resilience**: per-backend Polly policy (10 s per-attempt timeout, 3 retries
  with exponential backoff + jitter, circuit breaker after 5 failures for 30 s)
  on every external HttpClient (Zitadel, OpenBao, Postmaster), PRT-2 #53;
  graceful plugin shutdown on SIGTERM.
- **Data**: PostgreSQL only, schema-per-plugin, auto-migrate at startup (M4);
  backups per the [backup/restore/DR runbook](./Backup-Restore-DR-Runbook.md);
  RPO 1 h, RTO 4 h (v0.1 targets, drilled quarterly).
- **Observability**: `X-Correlation-ID` on every response; OpenTelemetry
  exporters registered (Prometheus, Jaeger/Zipkin, OTLP, console; collector +
  Grafana dashboards land with M13 #25); PJR-aligned `pjr.job.*` trace tags on
  job executions (M12).
- **Scale**: 7 plugin modules today (Party, Products, Orders, Inventory,
  Finance, HR, Projects); host startup with all plugins loaded < 30 s, measured
  on staging in #51.

## Acceptance gates for the first production cutover

All of these must hold before the first production deploy:

1. Main CI fully green: 3-OS build+test, CodeQL, deploy-manifest lint, image
   lane, and the quality-gates lane (dependency review with no critical
   advisories, Trivy repo + image scans with no CRITICAL, `dotnet format`
   whitespace verify). See the [DevOps guide](./DevOps-Guide.md) and the
   [vulnerability scanning policy](./Vulnerability-Scanning-Policy.md).
2. Coverage at or above COVERAGE_THRESHOLD (50, ratcheted up from the measured
   57.5% on 2026-12-08).
3. Critical-workflow regression tests green (#48): order lifecycle, inventory
   reorder, finance dunning.
4. Staging load and failover tests executed on the rig with results documented
   (#51).
5. The [release checklist](./Release-Checklist.md) completed and signed off,
   including a rollback rehearsed on staging.
6. Digest-pinned image (`image.digest`) rendered by the chart; `:latest` is
   never used.
