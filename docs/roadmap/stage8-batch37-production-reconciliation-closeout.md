# Stage 8 — Batch 37: production reporting reconciliation guardrails

Status: implementation delivered on this branch; automated CI verification pending.

## Objective

Strengthen the reporting acceptance gate for production cost lineage before adding new report calculations. The repository already has production actual-cost links, WIP accounting events, journal source provenance and immutable variance snapshots. Batch 37 makes these structural requirements executable in the PostgreSQL CI pipeline.

## Delivered

- Added `database/tests/production_reporting_reconciliation_invariants.sql`.
- The rollback-only invariant suite verifies required production/accounting source tables.
- It verifies row-level security on production actual-cost, WIP and variance-snapshot tables.
- It verifies same-tenant/company foreign-key provenance from actual-cost links to production orders, execution runs, cost transactions and journal entries.
- It verifies WIP event-to-journal linkage, unique journal provenance and inclusion of the WIP source in the journal single-origin guard.
- It verifies append-only guards on actual-cost links, WIP events and final variance snapshots.
- Added the invariant script to the PostgreSQL 18 migration-validation sequence in `.github/workflows/dotnet.yml`.

## Verification boundary

The new test is a **structural lineage and security invariant suite**. It does not claim that production totals have been reconciled against all posted inventory, labor, overhead, WIP and finished-goods journal amounts. It does not prove reversal and period-boundary arithmetic, unit/currency conversion correctness, or report UI integration. Those remain separate acceptance items and require source-level fixtures and API tests.

## Acceptance evidence

- Source files are committed to the Batch 37 feature branch.
- CI must complete on the exact latest branch head before this batch can be called CI-verified.
- No changes are made to `main`; no pull request is merged by this batch.
