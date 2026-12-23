# M23 E-Commerce and Travel (GS1 GTIN/GLN code lists, SCRDM touchpoints)

Milestone: M23 (#69), TDS v3.0 sections 7 and 7.2. This document is
the milestone summary of the E-Commerce and Travel modules: the GS1
GTIN/GLN code sets as built-in code lists, the UN/CEFACT
cross-industry profile-shaped catalog/order interchange that carries
the exit criterion, and the travel surface with the SCRDM touchpoints
and the itinerary rules.

The GS1 keys are public key structures validated with the public
check-digit algorithm: no licensed GS1 material is copied and no
certified conformance is claimed. The UN/CEFACT cross-industry
profiles are freely available material used as design guidance only.
This is the same posture as ISO 20022 (M20), FHIR (M21) and TMF
(M22). The specific industry models arrive later and the modules
will be amended for industry complexity handling then (Lars,
2026-12-23); this milestone ships the ways of working with the
public shapes first.

## What M23 ships

Part 1 (ErpLight-Plugin PR #23, `ERP.Plugin.ECommerce` 1.0.0,
module id `ECommerce`, schema `ecommerce`): the GS1-anchored catalog
and ordering anchors. `CatalogItem` (unique ItemNumber, GTIN, name,
Draft/Active/Retired), `TradingParty` (unique GLN as the business
key, name, logical ref to the Party schema for the trading
organization, Active/Inactive/Retired), `CommerceOrder` (unique
OrderNumber, Restrict FKs to its buyer and seller trading parties,
ordered day, Acknowledged/InProgress/Completed/Cancelled/Rejected)
and `CommerceOrderItem` (Restrict FKs to its order and catalog item,
quantity, unit price). `Gs1CodeListService` (pure domain singleton):
GTIN-8/12/13/14 and GLN-13 validation with the public GS1
check-digit algorithm; malformed keys are `ArgumentException`, an
invalid check digit is an `InvalidOperationException` naming the
violated rule. 7 read-only GET endpoints under `/api/ecommerce`;
9 data-module + 3 API + 8 code-list test cases; the plugin README
says fifteen modules ship.

Part 2 (ErpLight-Plugin PR #24): `UcefactInterchangeService`, the
pure domain interchange over public shapes (below). 12 tests; the
`CatalogInterchange_Demo_RoundTripsCatalogAndOrdering` test is the
exit criterion demo.

Part 3 (ErpLight-Plugin PR #25, `ERP.Plugin.Travel` 1.0.0, module id
`Travel`, schema `travel`): the SCRDM-shaped travel surface.
`TravelBooking` (unique BookingNumber, logical ref to the Party
schema for the traveling customer organization,
Requested/Confirmed/Completed/Cancelled), `Touchpoint` (unique
TouchpointNumber, name, Station/Airport/Port/Warehouse kind,
two-letter country code) and `BookingLeg` (Restrict FKs to its
booking and its from and to touchpoints, sequence, departure and
arrival times), plus the pure domain `ItineraryService` (below).
5 read-only GET endpoints under `/api/travel`; 9 data-module + 3
API + 9 itinerary test cases; the plugin README says sixteen
modules ship.

Part 4 (this PR): host wiring.
`PluginSettings:AllowedModules` gains `ECommerce` and `Travel`
(both 1.0.0, already inside `SupportedPluginVersions`), the
Configuration Matrix module row moves to 16, and this page
documents the milestone.

## The GTIN/GLN catalog and ordering interchange demo

The exit-criteria demo runs through the real interchange service
with no test shortcuts, in `UcefactInterchangeTests`
(ErpLight-Plugin PR #24):

1. A catalog item maps to its anchor through
   `ToCatalogItemAnchor` and a trading organization to its anchor
   through `ToTradingPartyAnchor`: every GTIN and GLN is validated
   through the built-in code lists, a blank business value is an
   `ArgumentException` and an invalid check digit is an
   `InvalidOperationException` naming the violated rule. A
   partyless trading party anchor is refused: the trading surface
   anchors on the Party schema.
2. The buyer, seller and order map through `ToOrderAnchor` and the
   order lines through `ToOrderItemAnchor`: in-memory anchors, so
   the later write services persist them.
3. The catalog line projects to the profile-shaped resource through
   `ToUcefactCatalogLine` (the public shapes only: the GTIN-identified
   item and the GLN-identified supplier, with the module-owned item
   number carried explicitly) and back through
   `FromUcefactCatalogLine`. The order with its buyer, seller and
   lines projects through `ToUcefactOrder` (buyer and seller GLNs,
   GTIN-identified order lines with quantity and unit price, with
   the module-owned order number carried explicitly) and back
   through `FromUcefactOrder`, asserting every module-owned field of
   the order and its lines. Every key is validated through the code
   lists on the way out and on the way back; the party number of
   the Party schema is deliberately never duplicated on the
   resources: the Party schema stays the source of truth and the
   party id is the join. A foreign supplier without a party id maps
   to an unlinked supplier instead of throwing.
4. Wrong shapes are refused with the reason: a resource without its
   buyer, without order lines, or with an unknown state never maps
   silently.

## The itinerary rules

The `ItineraryService` maps the booking, touchpoint and leg anchors
and validates one itinerary end to end: the legs must belong to the
booking, the sequences must be strictly increasing in the given
order, and each leg must continue where the previous leg ended (leg
continuity). The country code is a plain two-letter public shape:
trimmed and uppercased, with no ISO 3166 table copied and no
conformance claimed. Refusals name the violated rule
(`InvalidOperationException`); a blank or invalid business value
is an `ArgumentException`. The service is pure domain logic,
registered as a singleton, so the read-only API surface and the
later write services share one itinerary contract.

## Design notes

- The GS1 keys stay public key structures and the UN/CEFACT
  cross-industry profiles stay freely available design guidance:
  the modules keep anchor-level public shapes and the interchange
  maps the catalog and ordering deliberately instead of importing
  a whole industry model. The industry complexity handling follows
  with the specific industry models (Lars, 2026-12-23).
- Cross-schema references stay logical (party ids, not FKs) toward
  the Party schema; schema-internal references (order to its buyer
  and seller trading parties, order line to its order and catalog
  item, leg to its booking and its from and to touchpoints) are
  Restrict FKs, per the module template v1.
- The interchange and the itinerary rules are pure domain with no
  persistence, registered as singletons, so the read-only API
  surface and the later write services share one contract.
- The E-Commerce and Travel API surfaces keep their read-only
  GET-only design (TDS v2.0 §4.1/R3, milestone M9); the write
  services land with the persistence hardening pass.

## Exit criteria

- GTIN/GLN catalog demo: the
  `CatalogInterchange_Demo_RoundTripsCatalogAndOrdering` test in
  `UcefactInterchangeTests` (ErpLight-Plugin PR #24): a
  GS1-identified catalog with its GLN-identified supplier and a
  commerce order between two GLN-identified trading parties with
  GTIN-identified lines, out to the profile-shaped resources and
  back, every module-owned field asserted.
