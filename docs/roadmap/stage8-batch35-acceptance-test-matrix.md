# Stage 8 — Batch 35 acceptance test matrix

This document defines the reconciliation and authorization evidence required before Batch 35 can be accepted. It is a test plan, not a claim that the tests have already passed.

## Treasury maturity reconciliation

| ID | Scenario | Expected result |
|---|---|---|
| TR-01 | Active instrument with no allocations | Face amount equals unallocated amount; allocated amount is zero. |
| TR-02 | Active instrument with partial active allocation | Face amount is split into active allocated and unallocated amounts without changing the face amount. |
| TR-03 | Instrument allocation reversed | Reversed allocation is excluded from active allocated exposure and the amount returns to unallocated exposure. |
| TR-04 | Instrument cleared, paid, bounced or cancelled | Instrument is excluded from active maturity exposure according to the source contract. |
| TR-05 | Multiple instruments with different currencies | Results remain separated by currency; no cross-currency sum is emitted. |
| TR-06 | Multiple instruments with same maturity date and type | Stable deterministic grouping and totals. |
| TR-07 | As-of date before/after instrument or allocation event | Only events effective on or before the requested as-of date affect the result. |

## Bank statement reconciliation

| ID | Scenario | Expected result |
|---|---|---|
| BK-01 | Several statements on different dates | The latest statement on or before the as-of date is selected. |
| BK-02 | Two statements share the same date | Deterministic tie-breaking selects one authoritative statement. |
| BK-03 | No statement exists on or before the as-of date | Source returns the documented empty/no-position outcome; it must not use a future statement. |
| BK-04 | Multiple bank accounts and currencies | Balances remain separated by account and currency. |
| BK-05 | Statement has invalid or inconsistent running balance | Invalid statement is rejected by source-module controls and is not reported as a valid position. |

## Authorization and tenant isolation

| ID | Scenario | Expected result |
|---|---|---|
| AU-01 | User has TREASURY_READ only | Treasury report source is available; bank source is denied. |
| AU-02 | User has BANK_READ only | Bank report source is available; treasury source is denied. |
| AU-03 | User has neither source permission | Both sources are denied at catalog, authoring, publication, execution, result, export, KPI and dashboard access paths. |
| AU-04 | User requests another tenant/company identifier | No cross-tenant/company data is returned; database RLS remains enforced. |
| AU-05 | User requests a currency not enabled for the company | Request is rejected or returns the documented validation error. |
| AU-06 | User lacks sensitivity clearance for a downstream report/KPI/dashboard | Access is denied even when the underlying report is published. |

## Performance and operational checks

- Exercise representative small, medium and high-volume datasets with the documented database timeout and row cap.
- Capture query duration, row counts, database plan and resource use for both sources.
- Verify cancellation/timeout behavior does not leave partial persisted report results.
- Verify audit records identify actor, tenant, company, report version, source and as-of date without leaking confidential values.
- Run the full PostgreSQL invariant suite and API end-to-end authorization suite on the exact PR head commit.

## Acceptance gate

Batch 35 remains **not accepted** until all applicable cases above have automated or documented evidence, CI is green on the latest PR head, and finance/security/operations review is recorded. Do not infer acceptance from the existence of this matrix or from an earlier green workflow.
