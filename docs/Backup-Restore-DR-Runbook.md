# ErpLight - Backup, Restore and Disaster Recovery Runbook

PRT-4 #49, Production-Readiness-TODO Phase 4. Targets (v0.1): RPO 1 hour,
RTO 4 hours, verified by a quarterly restore drill on staging.

## What is backed up

| Component | How | Where |
| --- | --- | --- |
| PostgreSQL, all schemas (identity, outbox, jobs, per-plugin) | Production (Talos): CloudNativePG scheduled backups (base backup + WAL archiving). Rig (k3s): pg_dump cron against the StatefulSet | CNPG backup storage (S3-compatible); rig backup PVC |
| OpenBao (secrets, incl. the erplight/host/db DSN secret) | «bao operator raft snapshot save\ (HA, Shamir 3-of-5 unseal) | OpenBao snapshot storage plus an offline copy held by DevelApp |
| Plugins PVC («/app/plugins\) | Not backed up: plugin DLLs are recoverable from the pinned NuGet packages; the PVC is restaged on deploy | n/a |
| Deployment configuration | Git: Helm values, kustomize overlays, this docs/ tree | DevelApp-ai/ErpLight repo |

Manual database backup (any environment):

«BQ\«BQ\«BQ\bash
pg_dump -h <host> -U erplight -Fc -d erplight -f erplight-$(date -u +%Y%m%dT%H%M%SZ).dump
«BQ\«BQ\«BQ\

## Backup schedule

- Production: CNPG daily base backup + continuous WAL archiving (RPO <= 1 h).
  The daily ops check verifies the Backup CR and that WAL segments upload.
- Staging (rig): pg_dump every 6 h to the backup PVC, retained 7 days.
- OpenBao: raft snapshot daily and after every secrets change batch; unseal
  keys follow the Shamir 3-of-5 split and are never stored with the cluster.

## Restore procedure (database)

1. Stop the host to prevent writes: «kubectl -n erplight scale deploy/erplight-erplight --replicas=0\.
2. Restore into a fresh database (preferred) or the same one after dropping it:
   CNPG: «kubectl cnpg restore\ from the chosen backup; manual:
   «pg_restore -d erplight --clean <dump>\.
3. Start the host with «Persistence:AutoMigrate=true\ (the default outside
   Development): EF migrations are idempotent and converge the schema.
4. Verify: «/health/live\ then «/health/ready\ 200; spot-check the «outbox\ and
   «jobs\ schemas still have their rows.
5. Re-stage plugins onto the PVC from the pinned NuGet packages if the PVC was
   lost.
6. Run the release-checklist smoke test, then resume traffic.

## Disaster recovery (full cluster loss)

Single region today; DR means rebuilding the cluster from scratch:

1. Provision the cluster; install the platform operators (ingress-nginx,
   CloudNativePG, External Secrets, OpenBao HA) per the deploy README
   production flow.
2. «kubectl apply -k deploy/kustomize/overlays/talos\ (infra tier), restore
   OpenBao from the raft snapshot and unseal (3-of-5).
3. Restore PostgreSQL from the CNPG backup into the new cluster.
4. «helm install erplight deploy/helm/erplight -n erplight -f prod-values.yaml\
   with the digest-pinned image of the last known good release; stage plugins
   from the pinned packages.
5. Verify per the restore procedure; recovery is done when the smoke test
   passes.

RTO budget: steps 1-2 (cluster provisioning) are the long pole; keep values and
runbooks in git so steps 3-5 take under 1 hour.

## Drills

- Quarterly restore drill on the staging rig: restore the latest backup, run
  the smoke test, record the actual RPO/RTO in an issue.
- Before the first production cutover: one full DR rebuild rehearsal (#51
  covers the staging load/failover side).
