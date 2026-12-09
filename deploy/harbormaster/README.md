# Harbormaster chain catalog for ErpLight (M14 / ErpLight#26, TDS v2.0 §4.8 R11)

Human-authored **HarborChain** CRs for the five ErpLight chain classes named in
`docs/TDS-Data-Model-Resource-Expansion.md` §4.8:

| File | Chain class | `decisionClass` | Blast |
|---|---|---|---|
| `chains/erplight-plugin-rollout.yaml` | Plugin rollout (drain slot → deploy version → verify health → report; idempotent per plugin+version) | `erplight.plugin-rollout` | reversible |
| `chains/erplight-db-migration.yaml` | DB migration (pre-check → advisory-locked migrate → verify → rollback plan) | `erplight.db-migration` | needs-approval |
| `chains/erplight-etl-refresh.yaml` | ETL/DW refresh (PJR batch/v1 run → row-count verify → report) | `erplight.etl-refresh` | reversible |
| `chains/erplight-health-event.yaml` | Health-event chain, HM-9 shape (drain → diagnose → file incident → scale) | `erplight.health-event` | reversible |
| `chains/erplight-predictive-scaling.yaml` | Predictive scaling + scaling policy, HM-8/HM-7, for host/Postmaster/PJR | `erplight.predictive-scaling` | needs-approval |

## Status: catalog only, not deployed

These manifests are **deliberately not wired into the kustomize overlays** under
`deploy/kustomize/`. They become live only when the Harbormaster operator and the
`HarborChain`/`HarborTask`/`HarborPolicy` CRDs land (Harbormaster LOP3, still
open). Once the CRD bundle is installed on a cluster, apply with:

```bash
kubectl apply -f deploy/harbormaster/chains/
```

(One Harbormaster operator per cluster manages both ErpLight and LaunchMobile
workloads, TDS §4.8.)

## Semantics (per Harbormaster TDS §2–§3)

- Every chain starts `environments: [test]`. Promotion to production is earned in
  test (replay clean against fixtures + recorded incidents) and then flipped by a
  human approval in `HarborPolicy`; the operator auto-executes in production only
  for promoted classes the policy allows.
- `blast: irreversible` never auto-executes, in any environment; `needs-approval`
  chains (DB migration, predictive scaling) additionally require a human per
  production occurrence.
- Every step declares an idempotency key; the operator replays deterministically
  and journals chain hash + step records.
- The exact `spec.environments` field name is aligned with Harbormaster TDS §2.4
  ("environment-scoped"); if the LOP3 CRD settles on a different field, adjust
  these five files in the same PR that wires the CRD.

## Telemetry inputs (already produced by the ErpLight stack)

Host OTel metrics, `/health/*` outcomes, K8s events, PJR job outcomes,
OpenBao/Zitadel operational logs — the watch list from the Harbormaster TDS §4.1.
