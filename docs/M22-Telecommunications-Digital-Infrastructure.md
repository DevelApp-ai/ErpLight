# M22 Telecommunications and Digital Infrastructure (TMF-shaped catalog, FinOps cost allocation)

Milestone: M22 (#68), TDS v3.0 sections 7 and 7.2. This document is
the milestone summary of the Telecommunications and Digital
Infrastructure/Software Hosting modules: the TMF-shaped product
catalog and ordering anchors, the TMF-shaped interchange that carries
the exit criterion, and the hosting surface with the FinOps
cost-allocation hooks.

The TM Forum Open API specifications are licensed: the modules anchor
to the public vocabulary as design guidance only (entity, field and
resource shape names), with no licensed material copied and
licensing deferred, the same posture as ISO 20022 (M20) and FHIR
(M21). The specific industry models arrive later and the modules
will be amended for industry complexity handling then (Lars,
2026-12-17); this milestone ships the ways of working with the
public shapes first.

## What M22 ships

Part 1 (ErpLight-Plugin PR #20, `ERP.Plugin.Telecommunications`
1.0.0, module id `Telecommunications`, schema `telecommunications`):
the TMF-shaped catalog and ordering anchors as public shapes.
`ProductSpecification` (unique SpecificationNumber, name,
Draft/Active/Retired), `ProductOffering` (unique OfferingNumber,
Restrict FK to its specification, monthly recurring + one-time
amounts, Active/Inactive/Retired), `ProductOrder` (unique
OrderNumber, logical ref to the Party schema for the customer,
ordered day, Acknowledged/InProgress/Completed/Cancelled/Rejected)
and `ProductOrderItem` (Restrict FKs to its order and offering,
quantity, Add/Modify/Remove). 7 read-only GET endpoints under
`/api/telecommunications`; 9 data-module + 3 API tests; module
template v1 end to end.

Part 2 (ErpLight-Plugin PR #21): `TmfInterchangeService`, the pure
domain interchange over public shapes (below). 12 tests; the
`ProductOrderInterchange_Demo_RoundTripsCatalogAndOrdering` test is
the exit criterion demo.

Part 3 (ErpLight-Plugin PR #22, `ERP.Plugin.DigitalInfrastructure`
1.0.0, module id `DigitalInfrastructure`, schema
`digitalinfrastructure`): the hosting surface.
`HostedTenant` (unique TenantNumber, logical ref to the Party
schema for the hosted organization, Active/Suspended/Offboarded),
`Subscription` (unique SubscriptionNumber, Restrict FK to its
tenant, plan name, valid-from/to window, Active/Suspended/
Terminated), `ResourcePool` (unique PoolNumber, Compute/Storage/
Network, capacity + unit), `ServiceLevelAgreement` (unique SlaNumber,
metric, target percent, measurement window, Active/Retired) and the
FinOps cost-allocation hook `CostAllocationRule` (unique RuleNumber,
Restrict FKs to its pool and tenant, Share/Fixed basis, weight,
fixed amount, Active/Retired), plus the pure domain
`FinOpsCostAllocationService` (below). 10 read-only GET endpoints
under `/api/digitalinfrastructure`; 9 data-module + 3 API + 9 FinOps
tests; the plugin README says fourteen modules ship.

Part 4 (this PR): host wiring.
`PluginSettings:AllowedModules` gains `Telecommunications` and
`DigitalInfrastructure` (both 1.0.0, already inside
`SupportedPluginVersions`), the Configuration Matrix module row
moves to 14, and this page documents the milestone.

## The catalog/ordering interchange demo

The exit-criteria demo runs through the real interchange service
with no test shortcuts, in `TmfInterchangeTests`
(ErpLight-Plugin PR #21):

1. A catalog specification maps to an offering anchor through
   `ToOfferingAnchor`; blank business values are `ArgumentException`
   and unnamed specifications are refused with
   `InvalidOperationException` naming the violated rule.
2. The customer maps to an order anchor through `ToOrderAnchor` and
   the order to its items through `ToOrderItemAnchor`: in-memory
   anchors, so the later write services persist them.
3. The order with its items projects to a TMF-shaped productOrder
   resource through `ToTmfProductOrder` (the public shapes only:
   id, state, order date, the related party and the order items
   with their offering links) and back through
   `FromTmfProductOrder`, asserting every module-owned field of the
   order and its items. The customer party travels as the TMF
   relatedParty shape through `ToEngagedParty` /
   `FromEngagedParty`; the party number is deliberately never
   duplicated on the resources: the Party schema stays the source of
   truth and the party id is the join.
4. Wrong shapes are refused with the reason: a resource without its
   related party, without order items, or with an unknown state
   never maps silently.

## The FinOps cost allocation

The `FinOpsCostAllocationService` splits one resource pool's period
cost across the subscribed tenants through the active
`CostAllocationRule` hooks. Fixed-basis rules are allocated first;
the remaining cost is split across the share-basis rules by relative
weight, and the last share absorbs the rounding residue so the
allocations always sum back to the pool period cost exactly.
Retired rules never allocate. Refusals name the violated rule
(`InvalidOperationException`); an invalid cost or rule value is an
`ArgumentException`. The service is pure arithmetic, registered as a
singleton, so the read-only API surface and the later billing
services share one allocation contract.

## Design notes

- The TMF Open API specifications are licensed: the modules keep
  anchor-level public shapes and the interchange maps the catalog
  and ordering deliberately instead of importing the whole TMF
  model. The industry complexity handling follows with the specific
  industry models (Lars, 2026-12-17).
- Cross-schema references stay logical (party ids, not FKs) toward
  the Party schema; schema-internal references (offering to
  specification, order item to order and offering, subscription to
  tenant, cost-allocation rule to pool and tenant) are Restrict
  FKs, per the module template v1.
- The interchange and the cost allocation are pure domain with no
  persistence, registered as singletons, so the read-only API
  surface and the later write/billing services share one contract.
- The Telecommunications API surface keeps its read-only GET-only
  design (TDS v2.0 §4.1/R3, milestone M9); the write services land
  with the persistence hardening pass.

## Exit criteria

- TMF-shaped catalog/ordering interchange demo: the
  `ProductOrderInterchange_Demo_RoundTripsCatalogAndOrdering` test
  in `TmfInterchangeTests` (ErpLight-Plugin PR #21), specification
  and offering to order with items, out to the TMF-shaped
  productOrder resource and back, every module-owned field
  asserted.
