# Stage 8 — Batch 36: production and cost reporting contract

Status: design and acceptance contract. This document does not claim that production-report APIs, SQL sources, UI, or automated tests have been implemented.

## Objective

Add read-only, allowlisted reporting over production execution and costing records. Reports must reconcile to production, inventory, payroll/labor, fixed-asset/overhead and general-ledger source modules. Do not introduce a second costing ledger or calculate from mutable planning data when posted/approved actuals are available.

## Required report families

1. Material consumption — planned/standard quantity versus posted actual issue and return quantity by company, production order, product, material, warehouse, lot/serial where applicable, unit of measure and period.
2. Work in process (WIP) — opening WIP, actual material, direct labor, applied overhead, transfers to finished goods, scrap/rework adjustments and closing WIP by production order and cost object.
3. Finished-goods actual cost — completed quantity and cost transferred from production, unit actual cost, currency and cost-period; retain links to originating production orders and posted inventory receipts.
4. Direct labor — approved/posted labor cost allocated to production orders or cost centers, with no employee-level personal details in general reporting.
5. Manufacturing overhead — actual and applied overhead by approved allocation basis, cost center, production order and period; show under/over-absorption separately.
6. Material and yield variance — standard/target versus actual consumption, production output, accepted/rejected quantity, scrap and rework. Variance must identify the approved standard/version and effective period used.
7. Production-to-ledger reconciliation — compare posted production/inventory cost events and payroll/overhead allocations with corresponding journal entries; surface unmatched, duplicated, reversed and out-of-period items.

## Source and calculation rules

- Source only posted/approved immutable operational events for actuals. Draft orders, unapproved time, provisional receipts and mutable forecasts must be explicitly labelled or excluded.
- Preserve exact decimal arithmetic; never use binary floating-point for quantities, rates or monetary amounts.
- Never sum different currencies. Currency is a required dimension for monetary reports unless an explicitly approved consolidation/translation contract is used.
- Quantity aggregation requires compatible units of measure. Convert only through a versioned, approved unit-conversion definition; otherwise group by unit.
- As-of reporting must respect event/effective dates and reversal events. A reversal must negate the original contribution exactly once and retain lineage.
- Standard cost and allocation basis must be versioned and effective-dated. Historical reports must not silently recalculate using today's standard.
- Avoid double counting between production consumption, inventory issue, WIP capitalization, finished-goods receipt and general-ledger posting.
- Drill-through identifiers must be permission-checked at every source module boundary.

## Security and privacy

- Enforce tenant and company isolation in API and database RLS.
- Introduce dedicated source permissions, proposed names PRODUCTION_READ and COSTING_READ; confirm names against the existing permission registry before implementation.
- Direct labor and payroll-derived totals must not expose employee-level data. Require the existing payroll permission and an appropriate confidential sensitivity when payroll-derived measures are included.
- Apply source permissions consistently to catalog discovery, authoring, publication, execution, stored results, exports, KPI, alerts, dashboards and drill-through.
- Audit actor, tenant, company, report version, source, as-of date and execution outcome without logging sensitive row values.

## Proposed acceptance scenarios

| ID | Scenario | Expected result |
|---|---|---|
| PR-01 | Posted material issue and subsequent posted return | Net actual consumption equals issue less return; both source references remain traceable. |
| PR-02 | Draft or unposted material issue | Excluded from actual consumption. |
| PR-03 | Same material used in different units | Kept in separate unit groups unless an approved effective-dated conversion is applied. |
| PR-04 | Production order has partial completion | WIP and transferred finished-goods cost are split without duplication. |
| PR-05 | Rejected output and rework | Accepted, rejected and rework quantities/costs are separately visible under the approved costing policy. |
| PR-06 | Standard cost changes during a period | Each transaction/report uses the effective standard version; historical results remain reproducible. |
| PR-07 | Labor record is pending approval | Excluded from actual direct labor. |
| PR-08 | Overhead applied differs from actual overhead | Under/over-absorption is shown separately and reconciles to the approved allocation basis. |
| PR-09 | Production event is reversed | Original and reversal net to zero exactly once; audit lineage remains. |
| PR-10 | Different currencies or incompatible units | No invalid cross-currency or cross-unit total is emitted. |
| PR-11 | User lacks production/costing/payroll source permission | Denied consistently across report and downstream access paths. |
| PR-12 | Tenant/company identifier is changed by caller | No cross-tenant/company data is returned; RLS independently blocks access. |
| PR-13 | Production cost events versus posted journal entries | Matched, unmatched, duplicate, reversed and period-mismatch totals are separately identified. |
| PR-14 | Large production history | Query limits, timeout and performance evidence meet the repository's reporting standards. |

## Implementation sequence

1. Inspect existing production, inventory, quality, maintenance, payroll, cost-center and journal schemas and their posted-event/reversal semantics.
2. Map each report measure to one authoritative source and document its grain, unit, currency, effective date and permission.
3. Add database invariants and indexes only after the actual schema is verified; do not invent table or column names.
4. Implement fixed parameterized source queries and API contracts with mandatory as-of date, bounded result size and timeout.
5. Add source-level and API end-to-end reconciliation tests using real repository fixtures.
6. Add report catalog/UI integration and guarded drill-through only after the source contracts pass.
7. Run PostgreSQL invariant tests, .NET CI, Web CI, tenant/sensitivity authorization tests and representative load tests on the exact PR head.

## Acceptance gate

Batch 36 is not accepted until implementation and automated evidence exist for all applicable scenarios, results reconcile to their source modules and posted journal entries, CI is green on the latest head, and finance, production, security and operations reviews are recorded.
