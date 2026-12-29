# Stage 8 — Batch 39: reconcile WIP to posted source ledgers

Status: implementation committed; CI verification pending.

## Objective

Prevent a production WIP batch from being applied unless its material, labor and overhead values reconcile to the authoritative posted source records.

## Delivered

- Added migration `0093_production_wip_source_ledger_reconciliation.sql`.
- Material cost is recomputed from immutable production material-consumption lines associated with the same production order and execution run, restricted to posted inventory ISSUE documents.
- Labor and overhead totals are recomputed from production actual-cost links, their cost transactions and the matching posted journal entries.
- The journal must identify the same source cost transaction; tenant, company, order and execution-run scope are enforced in the query.
- The inventory valuation adjustment must reference the WIP batch's inventory document, warehouse, item and stock quantity snapshot.
- The existing two-posted-WIP-journal requirement and immutable DRAFT-to-APPLIED lifecycle remain enforced.
- Added a PostgreSQL invariant test for each source reconciliation predicate and active row-level trigger coverage.

## Acceptance boundary

This validates WIP totals against posted material, labor and overhead source records. It does not prove that every inventory movement or journal line is economically correct, and it does not close currency/UOM conversion, reversal, period-boundary or reporting UI work. CI must pass on the exact latest head before Batch 39 is called CI-verified.

No changes to `main`; no PR merge is performed.
