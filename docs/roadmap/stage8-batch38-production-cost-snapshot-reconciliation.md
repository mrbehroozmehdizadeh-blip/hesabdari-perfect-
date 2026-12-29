# Stage 8 — Batch 38: enforce production cost snapshot reconciliation

Status: implementation committed; migration sequence corrected; CI verification pending.

## Objective

Prevent an immutable production cost-variance snapshot from being recorded with figures that differ from its authoritative, applied WIP valuation and finished-goods receipt.

## Delivered

- Added migration `0092_production_cost_snapshot_reconciliation.sql`.
- Replaced the prior append-only trigger function with a stricter insert guard; updates and deletes remain prohibited.
- On snapshot insertion, the database now verifies:
  - The WIP batch belongs to the same tenant, company and production order as the snapshot.
  - The WIP batch is already applied.
  - The execution run matches the WIP batch.
  - Planned material cost and planned output quantity match the production order.
  - Actual material, labor, overhead and total manufacturing cost match the applied WIP valuation.
  - Good output and scrap quantities match the finished-goods receipt.
  - Material variance and output quantity variance are derived from those source records.
  - Yield rate and actual unit cost reconcile to the source quantities and WIP total, rounded to the persisted eight-decimal scale.
- Added a rollback-only database invariant test that verifies required reconciliation predicates, active row-level INSERT/UPDATE/DELETE trigger coverage, and tenant RLS policy; wired it into the PostgreSQL 18 CI validation workflow.
- Assigned the migration the next unique sequence number (`0092`) after confirming that the repository already contains migrations through `0091`; this avoids colliding with the existing payroll migration `0044`.

## Accounting boundary

This closes a database-level gap between snapshot values and their source WIP/production records. It does not by itself prove that the underlying WIP valuation is fully reconciled to every inventory movement and posted labor/overhead journal, nor does it complete reversal/period-boundary testing, currency/UOM compatibility or reporting UI integration.

## Acceptance evidence

- Migration `0092` and the strengthened invariant test are committed on the Batch 38 feature branch.
- CI must pass on the exact latest head before the batch is called CI-verified.
- No changes to `main`; no PR merge is performed.
