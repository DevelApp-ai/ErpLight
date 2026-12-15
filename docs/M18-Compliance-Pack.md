# M18 Compliance Pack Generator (T2)

Milestone: M18 (#64), TDS v3.0 section 10. This document is the milestone
summary of the compliance pack generator: the GDPR surfaces, the
NIS2/DORA registers, the AI register, and the export bundle that turns
them into one regulator-ready document.

## What M18 ships

Part 1 (PR #106, ERP.Compliance 1.8.0): the compliance primitives
library. `PersonalDataMapBuilder` walks the `x-erplight.personal-data`
annotations of the M15 schema registry; `RetentionPolicyTable` and
`RetentionClock` resolve a record's retention class to its DueOn
deletion date; `ErasurePlanner` builds the per-subject erasure plan
(contact fields anonymized, identifier payloads tombstoned, sensitive
fields deleted, legal holds retaining whole surfaces).

Part 2 (PR #108, host GDPR integration): the `compliance` schema in the
host (retention policies, legal holds, erasure requests, audit
entries), `DataMapService` generating the record-of-processing map from
the live registry, `ErasureService` running the erasure drill over the
M16 party surfaces with the audit trail and `SubjectErasedEvent` for
the secondary stores, `RetentionService`, `AuditService` and 10
endpoints behind RequireAuthorization.

Part 3 (PR #109, NIS2/DORA/AI registers): one incident register
carrying both regulation field sets. Registration computes the NIS2
Article 21 clock (early warning +24h, notification +72h, final report
+1 month) and the DORA initial-notification clock when a classification
is given; the reporting steps advance in order and the overdue query
lists the first pending NIS2 step plus the pending DORA notification
independently. The module risk register and control self-assessments
(the Article 21(2)(a) and (f) measures), the ICT services register
linked to the M16 contract register, and the AI register where a
prohibited tier is refused outright. 13 endpoints behind
RequireAuthorization; every write lands in the audit store.

Part 4 (this PR): `CompliancePackService` assembles the whole
compliance state into one export bundle: the data map, the retention
policy table, the legal holds, the erasure evidence records, the
incident register with the overdue steps evaluated on the export day,
the risk register, the control assessments, the ICT services, the AI
capabilities and the audit summary (total, per-action counts and the
recent trail). The pack is generated live on demand, never persisted,
and served as one JSON file download through
`GET /api/compliance/pack?tenantId=`.

## The GDPR erasure drill demo

The exit-criteria demo runs through the real services with no test
shortcuts:

1. A party with two contact mechanisms and one relationship is
   registered through the M16 surfaces.
2. A legal hold is added on the relationship surface with its reason.
3. `IErasureService.ExecuteErasureAsync` runs the drill: the contact
   mechanisms are anonymized (value replaced, consent columns cleared),
   the relationship attributes are retained by the hold with the
   reason recorded.
4. The request row stores the executed plan as the evidence document
   with the executed and retained step counts.
5. The audit trail carries the per-surface steps plus the
   `subject-erased` summary, and `SubjectErasedEvent` is published for
   the secondary stores (outbox history, backup restore windows).
6. The compliance pack export carries the erasure record and the
   audit summary, so the evidence ships with the register.

## The NIS2/DORA register export demo

The second exit-criteria demo fills the registers through the real
services and exports the pack:

1. An incident is registered with a DORA classification: both clocks
   are computed from the detection day.
2. The NIS2 early warning and notification steps are sent in order;
   the DORA initial notification is sent once.
3. A risk entry, a control assessment, an ICT service linked to a
   real M16 contract and an AI capability (transparency tier) are
   registered.
4. `GET /api/compliance/pack` returns one JSON document with the
   incident register, the overdue steps on the export day, the risk,
   control, ICT and AI sections and the audit summary.

## Design notes

- One incident register, not two incident systems: the NIS2 and DORA
  field sets live on the same row, per the section 10.3 design note.
  The exact-hour timelines and the RTS 2025/301 templates are
  export-time formatting concerns, not register state.
- The AI register answers the regulator question "which AI systems do
  you run?" honestly: transparency and high-risk tiers register, a
  prohibited tier is refused at registration because a prohibited
  system must never run.
- Every compliance write lands in the audit store through the part 2
  audit surface with actor, action, entity, payload and retention
  class, so the pack's audit summary is the single trail.
- The pack is generated, never persisted: an export always shows the
  current state, the same convention as the data map.

## Exit criteria

| Item | Result | Evidence |
| --- | --- | --- |
| GDPR erasure drill demo | Done | `CompliancePackTests.ErasureDrillDemo` through the real services, hold retained with reason, audit trail and `SubjectErasedEvent` |
| NIS2/DORA register export demo | Done | `CompliancePackTests.RegisterExportDemo` with both clocks walked in order, and the pack bundle asserting every register section |
| Compliance pack export | Done | `CompliancePackService` + `GET /api/compliance/pack` as one JSON file download |
| Regulator-ready bundle document | Done | This document |
