# ErpLight - Release Checklist

Used for every production release (PRT-4 #49). A release is the CI image lane
output `ghcr.io/develapp-ai/erplight-host:v{version}` (the version is the
SharedKernel package version) plus the pinned plugin packages
`DevelApp.ErpLight.Plugin.<Name>`. Complete every section and attach evidence
(links to CI runs) in the release issue.

## 1. Code and CI gates

- [ ] PR squash-merged with commit title `Title (#N)`; main CI fully green:
      3-OS build+test, CodeQL, deploy-manifest lint, image lane, quality-gates
      lane (dependency review, Trivy repo + image, dotnet format verify)
- [ ] Coverage at or above COVERAGE_THRESHOLD (50) on the cobertura report
- [ ] Critical-workflow regression tests green (#48)
- [ ] docs-notify run green on the main push (docs.erplight.org rebuilt)

## 2. Security

- [ ] Dependency review: no open critical advisories against the release
- [ ] Trivy scan of the release image: no CRITICAL findings (highs triaged)
- [ ] No secrets in the repo or the image; the DSN template's `{placeholder}`
      tokens are filled from OpenBao at startup (fail-fast)
- [ ] No raw Data-Model-Resource content in public repos (TDS v2.0 section 10,
      Wiley Limited Use License)
- [ ] `PluginSettings:AllowedModules` and `SupportedPluginVersions` in
      appsettings.json cover the modules being deployed

## 3. Packaging and publish (#73 order)

- [ ] Packages packed and Certum-signed; published to GitHub Packages, then
      the GitHub Release (tag `v{version}`), then NuGet.org (stable only)
- [ ] Container image pushed as `v{version}`; production renders `image.digest`
      (never `:latest`)
- [ ] Plugin packages for all deployed modules published and pinned

## 4. Migration

- [ ] EF Core migrations reviewed; additive-only changes (no destructive
      alters or drops)
- [ ] Backup taken BEFORE the deploy (see the [backup/DR runbook](./Backup-Restore-DR-Runbook.md))
- [ ] Auto-migrate at startup exercised on staging with the release build
- [ ] Each plugin data module migrated its own schema on staging

## 5. Deploy (Talos production)

- [ ] Promotion executed via the Promote workflow (`promote.yml`, prod GitHub environment with required reviewers, per `docs/Environment-Promotion.md`): digest-pinned image, prod values (ingress + TLS on, Zitadel enabled)
- [ ] Plugins staged onto the plugins PVC from the pinned packages
- [ ] `kubectl rollout status` clean; `/health/live` and `/health/ready` 200
      on all pods
- [ ] Smoke test: one authenticated call per module (the `Plugin-{module}`
      policy), one order lifecycle, one test row in the job ledger

## 6. Rollback (rehearse on staging first)

- [ ] Rollback = redeploy the previous digest (`helm rollback` or set
      `image.digest` back) and restage the previous plugin versions (they must
      be within `SupportedPluginVersions`)
- [ ] Schema changes are not rolled back (migrations are additive-only); data
      rollback means restoring the pre-deploy backup into a fresh database and
      repointing the host
- [ ] Post-rollback verification: `/health/ready` 200, smoke test, job
      dispatcher draining cleanly
- [ ] If data corruption is suspected: scale the host to 0, restore from
      backup, mandatory postmortem
