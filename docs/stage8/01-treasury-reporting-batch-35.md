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
