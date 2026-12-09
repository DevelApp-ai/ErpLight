# PRT-6 — Staging load and failover test plan (issue #51)

Status: plan committed 2026-12-09; **results pending the rig run** (Lars-side
LocalWork — GitHub-hosted runners cannot reach the staging rig). This doc plus
the executed results satisfy acceptance gate 4 ("staging load and failover
tests executed on the rig with results documented") in
[SLOs-NFRs-Acceptance-Gates.md](./SLOs-NFRs-Acceptance-Gates.md) and the Phase 8
item in [Production-Readiness-TODO.md](./Production-Readiness-TODO.md).

## What runs, and where

The load + failover leg is **kit suite 19** in DevelApp-ai/develapp-k8s-testkit
([PR #13](https://github.com/DevelApp-ai/develapp-k8s-testkit/pull/13),
`tests/19-erplight-load-failover.sh`), running on the staging rig (k3s). It
builds on suite 18 (topology, [kit PR #12](https://github.com/DevelApp-ai/develapp-k8s-testkit/pull/12)):
reuse a healthy kept deployment or deploy the two-layer topology itself
(kustomize k3s overlay + helm chart with `values-staging.yaml`, released image
tag).

Runbook (on the rig machine):

```bash
source ~/rig-creds.sh
ERLIGHT_KEEP=1 bash tests/18-erplight-topology.sh   # deploy + keep, or let 19 deploy
bash tests/19-erplight-load-failover.sh               # load + failover waves
# results: results/19-erplight-load-failover.json + results/logs/19-*/
```

Attach `results/19-erplight-load-failover.json` to issue #51 and fill the
results table below.

## Scenarios and gates

| Scenario | What suite 19 does | Gate (rig-grade) | Maps to |
|---|---|---|---|
| Clean load wave | 6 curl pods x 60 s against anonymous `/health/ready`; rps + p50/p95/p99 | 0 non-2xx; p95 < 1500 ms; >= 60 requests | SLO latency gate direction (prod gate: authenticated p95 < 500 ms, p99 < 2 s) |
| Host-pod kill under load | delete the single-replica host mid-wave | self-heal (rollout + `/health/ready` 200) within 300 s; post-recovery wave error-free | SLO pod readiness (200 within 60 s of start on prod hardware); availability 99.9% |
| PostgreSQL restart | sentinel row via psql, then `postgresql-0` deleted | sentinel row survives on the PVC; readiness recovers within 300 s; host container restartCount unchanged | Data NFR (PostgreSQL only, PVC durability); RPO/RTO drill seed |
| Zitadel outage | identity pod deleted for a 45 s window | `/health/live` stays 200 throughout; host pod + restartCount unchanged; readiness recovers after Zitadel returns | PRT-2 #53 Polly resilience on the Zitadel client; graceful degradation |

Env knobs (thresholds, wave size, durations, skip flags) are documented in the
suite header and kit README (Kit v25 section).

## Scope limits (honest)

- Load targets the anonymous readiness endpoint (DB + plugin system per
  request). The authenticated API latency SLO (p95 < 500 ms / p99 < 2 s) needs
  the SPA/Zitadel token wiring on the rig and stays a follow-up: point
  `ERLIGHT_LOAD_*` at an authenticated route with a token once scripted.
- Thresholds are rig-grade regression gates on shared Z13 hardware, not
  production SLOs; the SLO doc's v0.1 numbers get ratified against these real
  measurements.
- Single-replica rig: host-kill downtime is expected and measured; the prod
  topology (3x Talos, CNPG HA) is drilled separately below.

## Results (fill after the rig run)

| Field | Value |
|---|---|
| Run date / rig | |
| Image under test (tag) | |
| ErpLight ref | |
| Baseline wave: reqs / errors / rps / p50 / p95 / p99 | |
| Host kill: downtime s / kill-wave errors / post-wave errors | |
| PG restart: sentinel survived / readiness recovery s / host restarts | |
| Zitadel outage: liveness 200 / host restarts / readiness recovery s | |
| Verdict vs gates | |

## Before the first production cutover (beyond the rig)

1. CNPG primary-failover drill on a Talos cluster (sentinel + readiness, same
   shape as the PG scenario).
2. Rollback rehearsed on staging (release checklist gate 5,
   [Release-Checklist.md](./Release-Checklist.md); promote.yml supports
   `version` rollback input).
3. 3-cluster cutover rehearsal per [Environment-Promotion.md](./Environment-Promotion.md)
   (org decision #9).

References: TDS v2.0 §4.11 (topology), [SLOs-NFRs-Acceptance-Gates.md](./SLOs-NFRs-Acceptance-Gates.md),
kit suites 18/19, ErpLight #25 (M13) and #51 (PRT-6).
