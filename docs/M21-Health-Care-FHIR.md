# M21 Health Care (FHIR anchors, strict AI tiers)

Milestone: M21 (#67), TDS v3.0 sections 7 and 10.4. This document is
the milestone summary of the Health Care module: the FHIR resource
anchors with the deliberate Party/Person mapping, the FHIR interchange
that carries the exit criterion, and the strict AI tiers with the
deployment-mode flag that keeps a human in the loop where assistant
outputs could feed clinical decision support.

HL7 FHIR is open: the module anchors to the public resource shapes
(Patient, Practitioner, Organization, Observation, Encounter) without
importing the whole resource model, per the TDS v3.0 section 7
guidance. The specific industry models arrive later and the module
will be amended for industry complexity handling then (Lars,
2026-12-17); this milestone ships the legislation posture and the
newer ways of working with the anchors first.

## What M21 ships

Part 1 (ErpLight-Plugin PR #17, `ERP.Plugin.HealthCare` 1.0.0, module
id `HealthCare`, schema `healthcare`): the FHIR anchor entities as
public shapes. `Patient` (unique PatientNumber, logical ref to the
Party schema Person, family/given, birth date, gender, active),
`Practitioner` (unique PractitionerNumber, logical Party ref),
`Organization` (unique OrganizationNumber, logical Party ref, legal
name, registration number), `Observation` (Restrict FK to its patient,
code, effective time, value + unit, Preliminary/Final/Cancelled) and
`Encounter` (unique EncounterNumber, Restrict FKs to its patient and
practitioner, period, Planned/InProgress/Finished/Cancelled). 10
read-only GET endpoints under `/api/healthcare`; 9 data-module + 3
API tests; module template v1 end to end; the plugin README says
twelve modules ship.

Part 2 (ErpLight-Plugin PR #18): `FhirInterchangeService`, the
deliberate Party/Person to Patient/Practitioner mapping in both
directions (`ToPatientAnchor` / `ToPractitionerAnchor`,
`ToPartyPerson`) plus the FHIR-shaped JSON resource projection both
ways via System.Text.Json.Nodes. The party number is deliberately
never duplicated on the anchors: the Party schema stays the source of
truth and the party id is the join. 12 tests; the two round-trip
tests are the exit criterion demo.

Part 3 (ErpLight-Plugin PR #19): the strict AI tiers with the
deployment-mode flag (below). 8 tests; the API surface grows to 11
read-only GET endpoints.

Part 4 (this PR): host wiring. `PluginSettings:AllowedModules` gains
`HealthCare` (1.0.0, already inside `SupportedPluginVersions`), the
Configuration Matrix module row moves to 12, and this page documents
the milestone.

## The Patient/Practitioner interchange demo

The exit-criteria demo runs through the real interchange service with
no test shortcuts, in `FhirInterchangeTests`:

1. A Party/Person is mapped to a Patient anchor through
   `ToPatientAnchor` and to a Practitioner anchor through
   `ToPractitionerAnchor`; incomplete names and empty party ids are
   refused with `InvalidOperationException` naming the violated
   rule.
2. The anchors project to FHIR-shaped JSON resources through
   `ToFhirPatient` / `ToFhirPractitioner`: the public resource shapes
   only (resource type, identifier, name, birth date, gender,
   active), with the ErpLight party id travelling as the
   `erplight-party-id` extension so the round trip keeps the
   deliberate mapping whole.
3. The resources map back through `FromFhirPatient` /
   `FromFhirPractitioner` and `ToPartyPerson`, asserting every field:
   the round trip is lossless for the anchor model. A foreign
   resource without the extension maps to an unlinked anchor, and the
   returned PartyPerson carries an empty PartyNumber on purpose: the
   Party schema stays the source of truth.
4. Wrong resource types and missing identifier values or name parts
   are refused with the reason.

## The strict AI tiers and the deployment-mode flag

The module's AI capability manifest sits on the three strict TDS
section 9.2 tiers: tier 1 answers questions from the records
(read-only), tier 2 drafts suggestions for human review, tier 3
executes inside a bounded playbook without step-by-step human
approval. Prohibited practices are never declared, mirroring the M18
AI register, which refuses prohibited capabilities outright.

The deployment-mode flag is read from
`ErpLight:HealthCare:DeploymentMode`: `clinical-safe` (the default) or
`full`. In clinical-safe mode exactly the autonomous tier is disabled,
because assistant outputs must not feed clinical decision support
without a human in the loop; the boundary is served with the
capability through `GET /api/healthcare/ai-capabilities`, never
hidden. An unknown mode value is refused naming the valid values. The
mode is a deployment posture: amending the capabilities later when the
specific industry models arrive does not change the flag's contract.

## Design notes

- FHIR is open; the module keeps anchor-level public shapes and maps
  Party/Person deliberately instead of importing the whole resource
  model. The industry complexity handling follows with the specific
  industry models (Lars, 2026-12-17).
- Cross-schema references stay logical (party ids, not FKs) toward
  the Party schema; schema-internal references (observation to
  patient, encounter to patient and practitioner) are Restrict FKs,
  per the module template v1.
- The interchange is pure domain with no persistence, registered as a
  singleton, so the read-only API surface and the later write
  services share one contract.
- The AI tier policy is pure domain too: it resolves the flag once at
  construction and never touches persistence, so the capability
  contract is stable across the deployment.

## Exit criteria

- Patient/Practitioner interchange demo: the two round-trip tests in
  `FhirInterchangeTests` (ErpLight-Plugin PR #18), Party/Person to
  anchor to FHIR resource and back, every field asserted.
