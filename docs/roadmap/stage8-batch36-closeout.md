# Stage 8 — Batch 36 closeout record

## Scope delivered

Batch 36 delivers the production-cost reporting baseline on top of the existing production lifecycle and WIP accounting implementation. The scope includes:

- Production order and bill-of-material planning, release and reservation foundations.
- Production execution lifecycle and append-only execution events.
- Actual material issue/return capture with source inventory document linkage.
- Finished-goods receipt and production output/scrap quantities.
- Actual labor and overhead cost links to cost transactions and journal entries.
- WIP finalization, journal application and inventory valuation adjustment linkage.
- Order-level cost-analysis API and immutable cost-variance snapshots with idempotency, tenant RLS and audit trail.
- Reporting contract, implementation inventory and acceptance criteria.

## Repository artifacts

- Migrations: `0037_production_planning_reservations.sql` through `0043_production_cost_variance_snapshots.sql`.
- API: `ProductionEndpoints`, `ProductionExecutionEndpoints`, `ProductionMaterialConsumptionEndpoints`, `ProductionFinishedGoodsEndpoints`, `ProductionWipEndpoints`, `ProductionCostAnalysisEndpoints`.
- Database invariant scripts: `production_planning`, `production_execution`, `production_material_consumption`, `production_finished_goods`, `production_actual_cost`, `production_wip_accounting`, and `production_cost_variance`.
- Detailed contract and remaining Stage 8 expansion work: `stage8-batch36-production-cost-reporting-contract.md`.

## Verification evidence observed

For the Batch 36 head before this closeout documentation commit, GitHub Actions reported:
- .NET restore: passed.
- .NET build: passed.
- .NET test step: passed.
- Web CI build: passed.
- API container image build: passed in the pull-request run.
- Docker Compose configuration validation: passed in the pull-request run.
- Full Compose smoke tests: cancelled before completion.
- PostgreSQL 18 full migration validation: skipped because the job was cancelled before that step.

The cancelled/skipped steps are not recorded as passing. A fresh workflow run must complete the full smoke and migration-validation steps before technical acceptance can be marked green.

## Batch boundary and remaining Stage 8 work

The production-cost reporting implementation baseline described above is the Batch 36 delivery. It is not a declaration that all of Stage 8 is complete. Stage 8 still requires:
1. Full reporting-catalog/versioned execution integration and saved-result access controls.
2. Dedicated API-level PostgreSQL tests for cost-analysis totals, snapshot idempotency/conflicts and cross-tenant/company access.
3. Reconciliation evidence covering material movements, posted labor/overhead journals, WIP and finished-goods valuation, including reversals and period boundaries.
4. Currency and unit-of-measure compatibility validation.
5. Reporting UI integration, exports/background processing as needed, and performance evidence.

## Acceptance state

**Delivery:** Batch 36 implementation baseline and documentation delivered on this branch.

**Technical acceptance:** Pending a fresh, complete CI run and the outstanding evidence listed above.

**Production readiness:** Not claimed.

No changes to `main` are made by this record. The pull request remains draft until the acceptance evidence is available.
