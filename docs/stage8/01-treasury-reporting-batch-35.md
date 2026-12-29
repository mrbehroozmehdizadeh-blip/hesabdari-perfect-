# Stage 8 — Batch 35: Treasury analytics source

## Purpose
Add a read-only, tenant/company-scoped treasury reporting source to the governed analytics engine. This batch must not create payments, settlements, bank matches, journal entries, or mutate treasury records.

## Mandatory discovery before implementation
Inspect the current treasury schema and APIs on this branch. Identify the authoritative tables and status semantics for:
- bank accounts and imported bank statement balances/lines;
- cash and bank transactions, transfers and treasury instruments;
- invoice settlement allocations and maturity/exposure calculations;
- currency and effective-dated FX quote references.

Do not infer table names, status values, sign conventions, or whether a record is cleared/settled. Reuse existing treasury domain rules and exact decimal handling.

## Approved initial report contracts
1. **Cash and bank position**: latest authoritative posted/cleared balance per bank account, with account, bank, currency, as-of timestamp and source reference. Never sum balances across currencies.
2. **Treasury maturity and exposure**: incoming/outgoing maturity buckets, split by instrument class and currency. Exclude terminal states according to the treasury domain's existing state machine.
3. **Invoice-linked instrument allocation**: report face amount, allocated amount and unallocated amount separately; allocation must reconcile to invoice settlements and must not double-count the same instrument in cash-flow exposure.

Each report must require an explicit as-of date. Monetary reports must require one ISO 4217 currency or group by currency; cross-currency totals are forbidden unless a later, separately approved FX-converted report specifies rate source, rate type, effective timestamp and rounding policy.

## Security and data governance
- Require dedicated TREASURY_READ permission at catalog, version creation/publication, execution, result retrieval, export, KPI, alert and dashboard paths.
- Enforce tenant/company RLS and runtime least privilege. Do not rely on UI filtering.
- Report source SQL remains fixed and parameterized; no user SQL, dynamic identifiers or untrusted expressions.
- Apply the existing report sensitivity model. Treasury data defaults to INTERNAL; bank-account identifiers and instrument counterparties must be masked or omitted unless the report's sensitivity and caller permissions explicitly permit them.
- Results remain append-only, tenant/company-scoped and subject to existing row and execution-time limits.
- Audit report definition, publication, execution, result access and export.

## Reconciliation and acceptance
- Reconcile account positions to the treasury source's own balance calculation at the same as-of instant.
- Reconcile maturity totals to the existing cash-flow/maturity API, with per-currency equality.
- Reconcile instrument allocations to invoice settlement allocations; prove allocated amounts are excluded from unallocated cash-flow exposure exactly once.
- Test zero balances, reversed/cancelled/returned instruments, partial allocation, duplicate allocation prevention, date boundaries, currency isolation, tenant isolation, unauthorized source access and sensitivity escalation.
- Add SQL invariants and run them in PostgreSQL CI; add API end-to-end tests for catalog through export and KPI/dashboard use.
- Do not mark Stage 8 accepted until all tests and business/security/operations review pass.

## Implementation order
1. Inspect and document authoritative treasury tables, state transitions and sign conventions.
2. Add TREASURY_READ permission and database source invariants.
3. Add fixed allowlisted source specifications and mandatory parameter validation.
4. Enforce permission checks at every analytics access path.
5. Add reconciliation SQL/API tests and CI wiring.
6. Add the treasury report choices to the analytics workspace only after the backend contract is verified.
7. Update the Stage 8 architecture and roadmap with actual delivered scope and explicit remaining gaps.

## Scope boundary
This batch adds reporting only. Asynchronous workers, PDF export, dashboard designer, forecasting, consolidation and FX translation remain separate batches. No PR is merged and `main` is not changed by this branch.


## Batch 35A implementation update — treasury instrument maturity

Implemented on this branch:
- Added the fixed allowlisted `treasury_instruments` analytics source with mandatory `instrument_type`, `currency`, `maturity_bucket` and `instrument_status` dimensions.
- Reports only active instrument states already defined by the treasury state machine: `RECEIVED`, `DEPOSITED`, and `ISSUED`. Cleared, paid, bounced and cancelled instruments are excluded from active maturity exposure.
- Uses the existing immutable instrument and allocation tables. Reversed allocations are excluded by joining the append-only allocation-reversal ledger.
- Reports instrument count, face amount, active allocated amount and unallocated amount separately. Currency is always a grouping dimension; no cross-currency total is produced.
- Requires an explicit `asOfDate`; uses parameterized SQL, the existing 15-second statement timeout and 1,000-row cap.
- Enforces `TREASURY_READ` at version creation, publication, execution, catalog visibility and downstream report/KPI/dashboard access checks.
- Added migration 0089 for treasury analytics indexes and a PostgreSQL SQL-plan invariant test wired into .NET CI.

Explicitly not delivered in Batch 35A:
- Bank/cash position is not inferred from instrument face values. The next sub-batch must use the authoritative latest bank statement closing balance per bank account, with a deterministic tie-breaker and reconciliation against the bank reconciliation workspace.
- KPI measure units and alert thresholds for the new treasury measures still need explicit currency-safe validation.
- API end-to-end authorization, partial-allocation/reversal reconciliation, and load tests remain required before acceptance.
- The full report authoring/publishing/execution/export path is available through the existing analytics engine; no separate treasury-only execution path was introduced.

CI acceptance is pending for the latest branch head. This batch is not marked accepted or production-complete, and `main` remains untouched.


## Batch 35B implementation update — bank statement positions

- Added the fixed allowlisted `bank_statement_positions` source using `bank_statements.closing_balance` and `opening_balance`; it does not infer cash from cheque/instrument face values or unposted ledger activity.
- Selects the latest statement per bank account on or before the requested `asOfDate`, with deterministic tie-breaking by statement date, import timestamp and statement ID.
- Reports by bank, account title, currency and statement date; currency is mandatory and cross-currency totals are not produced.
- Enforces `BANK_READ` at report version creation, publication, execution, catalog visibility and downstream report/KPI/dashboard access.
- Added migration 0090 for the latest-statement lookup index and a PostgreSQL invariant query wired into .NET CI.

Remaining before acceptance:
- Reconciliation against the bank reconciliation workspace and tests for multiple statements on the same date, empty statement history, inactive accounts, currency isolation and tenant isolation.
- Sensitivity policy for displaying bank account identifiers; account numbers are currently omitted from output.
- KPI measure units and alert thresholds for bank balances and treasury amounts; API end-to-end authorization and performance/load tests.
- CI for the latest branch head must complete successfully. Stage 8 and Batch 35 are not yet accepted.


## KPI measure support update

- Extended the governed KPI measure catalog for instrument count, face/allocated/unallocated amounts, bank account count, opening balance and closing balance.
- Extended the persisted measure-code column to 32 characters so the full measure identifiers are stored without truncation.
- COUNT units are required for instrument/account counts; all monetary measures remain CURRENCY and must be interpreted within the report's mandatory currency grouping.

## Batch 35C security follow-up — KPI catalog source authorization

- Closed a source-visibility gap in the KPI catalog endpoint: KPI definitions backed by `treasury_instruments` now require `TREASURY_READ`, and definitions backed by `bank_statement_positions` require `BANK_READ`.
- The endpoint evaluates both permissions in the tenant/company transaction and filters unauthorized source-backed KPI definitions before returning catalog metadata.
- This complements the existing source permission checks during KPI creation, evaluation, snapshots and report access; it does not replace API end-to-end authorization tests.
- Commit: `6f561ee526d29b85ec01cd4f6227604d151f4063`.
- CI for this latest commit has not yet reported a run; this change is not accepted until CI and the remaining reconciliation/security tests pass.
