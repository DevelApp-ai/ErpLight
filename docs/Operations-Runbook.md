# ErpLight - Operations Runbook (runbook, on-call, incident process)

PRT-4 #49, Production-Readiness-TODO Phase 8. Until M13 #25 / M14 #26 land
(OTel collector + Prometheus + Grafana, Harbormaster alert chains), this is the
manual baseline.

## Daily and continuous checks

- `/health/live` 200 on all pods (kubelet probes already enforce this).
- `/health/ready` 200 and the `/health` aggregate view shows database, plugin
  system and (when configured) zitadel + openbao checks healthy. Anonymous
  access is opt-in (G4): from outside the cluster, call with an authenticated
  token.
- Job ledger: recent outcomes are Success and nothing is stuck pending:
  ```sql
  SELECT "JobId", "JobExecutor", "JobStatus", "LastOutcomeAtUtc", "JobExecutionMessage"
  FROM jobs.jobs ORDER BY "Enqueued" DESC LIMIT 20;
  -- JobStatus: 0 Pending, 1 Running, 2 Success, 3 Failed; investigate Failed first.
  ```
- Outbox: rows drain within a minute; a growing backlog means the dispatcher is
  stuck: `SELECT "Status", COUNT(*) FROM outbox.integration_events GROUP BY "Status";`
- Main CI is green (quality gates + image lane); a red main blocks releases.

## Common operations

- Deploy/upgrade: follow the [release checklist](./Release-Checklist.md);
  `helm upgrade` with a digest-pinned image; watch `kubectl -n erplight rollout
  status deploy/erplight-erplight`.
- Rollback: previous digest + previous plugin versions (release checklist,
  section 6).
- Stage plugins: `kubectl -n erplight cp <plugin-folder>
  deploy/erplight-erplight-0:/app/plugins`.
- Logs: `kubectl -n erplight logs deploy/erplight-erplight -f`. Every response
  carries `X-Correlation-ID`; grep logs by correlation id to trace one request
  end to end (job executions add the `pjr.job.*` trace tags).
- Metrics/traces: the host initializes OpenTelemetry from the `Telemetry`
  config section (OTLP + in-pod Prometheus `/metrics` on :9464 + console in
  dev; PR #86) and pushes to the M13 collector
  (`otel-collector.monitoring:4318`, stack in `deploy/kustomize/base/monitoring/`).
  Prometheus evaluates `erplight-alerts.yml`; Grafana serves the provisioned
  ErpLight overview dashboard. Port-forward: `kubectl -n monitoring port-forward svc/grafana 3000:3000`, `svc/prometheus 9090:9090`.
- Secrets: rotate in OpenBao (`bao kv put secret/erplight/...`). The host reads
  the DSN secret only at startup, so a DSN rotation needs a pod restart. Never
  put secrets in Helm values or git.

## On-call

- Rotation: DevelApp engineering rota (primary: Lars Buch until M14 alerting
  lands); one primary plus one secondary at all times.
- Alert sources today: kubelet probe failures (pod restarts), red main CI,
  Failed job rows, a growing outbox backlog, an SLO breach on `/health/ready`.
  M14 #26 (Harbormaster HM-9 health-event chain) automates paging later.
- Handover: note open incidents and pending releases in the ops tracker issue.

## Incident process

1. Detect (alert, user report, probe failure). Declare severity:
   - SEV1: production down or data loss suspected (over 30 min, or any
     corruption).
   - SEV2: degraded (a module or job path failing, workaround exists).
   - SEV3: minor (cosmetic, single non-critical failure).
2. Mitigate first: roll back per the release checklist for SEV1/SEV2 deploys;
   scale to 0 and restore from backup if data corruption is suspected.
3. Communicate: post in the DevelApp incident channel with severity, start
   time, and the correlation ids of failing requests.
4. Diagnose with correlation ids, traces, and the jobs/outbox schemas. Do not
   hot-fix production directly; changes go through a PR (org rules #28/#29).
5. Recover: verify `/health/ready` plus the smoke test, then close the incident.
6. Postmortem within 5 business days for SEV1/SEV2: timeline, root cause,
   contributing factors, action items filed as issues and linked from the
   incident record.
