# M20 Financial Services + Insurance (T2)

Milestone: M20 (#66), TDS v3.0 section 10.3. This document is the
milestone summary of the Financial Services and Insurance plugin
modules and the DORA deep pack: the ISO 20022 business vocabulary used
as design guidance only (public shapes and names, no licensed material
copied, licensing deferred), the insurance policy and claims model, and
the resilience-testing records plus DORA register export that complete
the compliance story of M18.

## What M20 ships

Part 1 (ErpLight-Plugin PR #15, `ERP.Plugin.FinancialServices` 1.0.0,
module id `FinancialServices`, schema `financialservices`): the payment
instruments model with `PaymentInstruction`, `CreditTransfer` and
`PaymentReturn`, and `PaymentFlowService` as a pure domain service
(validate, reject, settle, record a return; refusals are
`InvalidOperationException` with the reason). 4 read-only GET endpoints
under `/api/financialservices`; 31 tests, 19 of them the payment flow
demo of the exit criteria.

Part 2 (ErpLight-Plugin PR #16, `ERP.Plugin.Insurance` 1.0.0, module id
`Insurance`, schema `insurance`): `InsurancePolicy` (unique
PolicyNumber, customer party logical ref, product line, validity
window, Active/Lapsed/Cancelled), `Claim` (unique ClaimNumber, Restrict
FK to its policy, occurrence and reported days, claimed amount,
Received/UnderInvestigation/Decided/Settled/Closed lifecycle) and
`ClaimItem` (Restrict FK to its claim). 5 read-only GET endpoints under
`/api/insurance`; 12 tests. The plugin README now says eleven modules
ship.

Part 3 (host PR #112): the DORA deep pack. `ResilienceTestRow` (schema
`compliance`) carries one executed resilience-testing scenario with its
outcome (passed, partial, failed), findings and tester, and
`ResilienceTestService` records every test in the M18 audit store.
`DoraRegisterService.GenerateAsync` assembles the DORA register from
the live M18 register services so the export and the API surfaces can
never drift apart: the ICT risk register mapped from the module risk
entries, the register of ICT services with their contract links, the
DORA-classified incidents, the pending DORA initial notifications
overdue on the generation day, and the resilience-testing records. The
register is generated on demand and never persisted. Endpoints:
`POST/GET /api/compliance/resilience-tests` and
`GET /api/compliance/dora-register` (file download
`erplight-dora-register.json`), all behind RequireAuthorization.

Part 4 (this PR): host wiring. `PluginSettings:AllowedModules` gains
`FinancialServices` and `Insurance` (both 1.0.0, already inside
`SupportedPluginVersions`), so a host deployment loads the two new
modules through the same allow list as the other nine; the
Configuration Matrix module row moves to 11; and this page documents
the milestone.

## The payment flow demo

The exit-criteria demo runs through the real domain service with no
test shortcuts, in `PaymentFlowTests` (19 tests):

1. A payment instruction is validated against its amount, currency
   and party references; refusals name the violated rule.
2. The credit transfer is executed on a validated instruction and the
   instruction lifecycle follows the transfer state.
3. A payment return is recorded against a settled transfer and the
   settlement is reversed with the return reason preserved.
4. Every refusal path (invalid instruction, wrong lifecycle state,
   unknown transfer) raises `InvalidOperationException` with the
   reason, so the flow is auditable end to end.

## The DORA register demo

The exit-criteria demo runs through the real register services with no
test shortcuts, in
`ComplianceDoraServiceTests.DoraRegister_Demo_AssemblesThePackFromTheRealServices`:

1. A contract, an ICT service linked to it, a module risk entry, a
   DORA-classified incident (detected 2026-12-15, initial notification
   due 2026-12-16), a NIS2-only incident and a resilience test are
   registered through the M18 surfaces and the part 3 service.
2. `IDoraRegisterService.GenerateAsync` assembles the register live.
3. The export asserts each section: the risk register entry, the ICT
   service with its contract ref, only the DORA-classified incident as
   an ICT incident, the pending initial notification as the one
   overdue DORA step, and the resilience test record.

## Design notes

- ISO 20022 appears here as vocabulary and design guidance only:
  public message names and business components shaped the entity
  names. No licensed material is copied and no licensed schema is
  embedded; formal licensing is deferred per the kickoff decision.
- The DORA register reads every section through the M18 services
  (`IIncidentService`, `IRiskRegisterService`, `IIctRegisterService`)
  and `IResilienceTestService` instead of querying the tables
  directly, so the export, the API and the regulator view cannot drift
  apart. It is never persisted, so an export always shows the current
  state.
- The NIS2-only incidents stay out of the DORA register: only
  incidents with a DORA classification are ICT incidents, and only the
  `dora-initial-notification` step counts as an overdue DORA
  notification.
- The plugin modules stay read-only GET surfaces by design, like every
  data module; the write surfaces are the host compliance endpoints
  and the domain services tested directly.

## Exit criteria

- Payment flow demo: `PaymentFlowTests` in the Financial Services
  module (plugin PR #15), the validate, execute, return and refusal
  paths end to end.
- DORA register demo:
  `ComplianceDoraServiceTests.DoraRegister_Demo_AssemblesThePackFromTheRealServices`
  in the host (PR #112), the register assembled from the real services
  with every section asserted.
