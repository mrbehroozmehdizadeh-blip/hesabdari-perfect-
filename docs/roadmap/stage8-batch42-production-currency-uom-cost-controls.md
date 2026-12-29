# Stage 8 — Batch 42: Production currency and unit-of-measure controls

## Scope delivered

- Cost transactions retain source currency, source amount, company functional currency, exact immutable FX quote, and applied exchange rate.
- The ledger amount remains denominated in the company's functional currency. Foreign-currency cost posting requires a quote with the exact source/functional pair and an effective timestamp no later than the transaction date.
- Functional-currency cost transactions are constrained to a unit rate, no FX quote, and equal source/ledger amounts.
- Source and functional currencies must both be active in the company currency catalog.
- Production material consumption records retain entered quantity/unit, normalized stock quantity, conversion factor, conversion record, and functional currency.
- Item-specific UOM conversions are effective-dated, append-only, target the item's stock unit, and reject overlapping validity periods.
- The production consumption API accepts an optional unit code, resolves the effective item conversion for the document date, and uses the normalized stock quantity for reservations, physical stock, issue documents, and costing.
- A deferred constraint trigger requires the source issue document to be POSTED at transaction commit, matching the API's single-transaction draft-to-post lifecycle.
- WIP batches retain an immutable snapshot of the company functional currency.
- Existing callers remain compatible: omitted source currency defaults to the functional currency; omitted consumption unit defaults to the item's stock unit.

## Database safeguards

- Tenant isolation is enabled for item UOM conversion records.
- Conversion records cannot be updated or deleted; corrections require a new effective-dated record.
- Production material quantity must equal the entered quantity multiplied by the effective conversion factor, rounded to the existing eight-decimal stock precision.
- A conversion must be valid on the posted inventory document date and must point to the inventory item's stock unit.
- FX quotes are linked by tenant, company, exact currency pair, and quote ID; the posting trigger recomputes/validates the functional amount.
- Existing cost transaction posting workflow and append-only controls remain in force.

## API changes

- `CostTransactionInput` adds optional `SourceCurrencyCode`, `SourceAmount`, and `FxRateQuoteId`.
- For foreign-currency costs, `Amount` may be zero (server-calculated) or must equal the calculated functional amount. The source amount and quote are mandatory.
- `ProductionMaterialConsumptionLineInput` adds optional `UnitCode`; the supplied quantity is interpreted in that unit, then normalized to the stock unit before stock/reservation checks.
- Inventory APIs expose tenant-scoped listing and creation of item-specific conversions, with admin permission, audit event, validity window and supporting reference.
- Cost transaction listing includes source/functional currency and FX provenance.

## Verification

- Added `database/tests/production_currency_uom_cost_controls_invariants.sql`.
- The .NET CI workflow applies all numbered migrations to the PostgreSQL 18 API integration database and executes the new invariant test.
- CI results must be checked against the exact final commit before this batch is called verified.

## Boundaries / follow-up

- This batch adds database and API support; no dedicated currency/UOM administration screens or FX quote-entry UI are included.
- FX quotes continue to be created through the existing exchange-rate foundation; this batch does not invent an external rate provider.
- No merge to `main` or production deployment is authorized by this change.
