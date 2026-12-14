# Floot → Samaneh migration gap analysis

Audit basis: Floot source snapshot at `migration/floot-integration` (121 source files; 63 endpoints, 20 helpers/specs, 28 pages/styles, 10 architecture and planning documents) compared with the current application branch `feature/treasury-invoice-allocation` at c5d3fb8827c478f1ff0920b0d9ecdee05b5648fa.

This is a code-presence and architecture mapping, not a claim that every source behavior has been ported or verified. The Floot snapshot is reference-only and is deliberately not copied into the ASP.NET runtime.

## Destination architecture

- Backend: ASP.NET Core / C# .NET 10 minimal APIs.
- Persistence: PostgreSQL with ordered SQL migrations, tenant-scoped keys, row-level security and explicit authorization.
- Frontend: React + TypeScript.
- Current integration target: `feature/treasury-invoice-allocation`, not `main`.

## Module mapping

| Floot area | Floot source evidence | Current destination evidence | Assessment |
|---|---|---|---|
| Account coding | `pages/accounts.tsx`, `helpers/accountCoding.tsx` | `AccountsWorkspace.tsx`, account API and migrations 0001–0023 | Implemented core; validate behavioral parity and missing edge cases |
| Journals / vouchers | `pages/journal.tsx`, `pages/vouchers.tsx`, `voucher_POST.ts` | `JournalWorkspace.tsx`, `JournalEndpoints.cs`, approval workflow | Core implemented; compare source voucher suggestion, attachment and edit flows |
| Ledger / trial balance | `pages/trial-balance.tsx`, `trial_balance_GET.ts` | `LedgerWorkspace.tsx`, `LedgerEndpoints.cs` | Core ledger exists; trial-balance/report parity needs explicit verification |
| Bank / reconciliation | `pages/banks.tsx`, bank account/statement/reconciliation endpoints | `BankReconciliationWorkspace.tsx`, `BankRulesWorkspace.tsx`, bank endpoints | Core bank reconciliation exists; import formats and matching rules require parity review |
| Parties | `pages/parties.tsx`, party endpoints | `BusinessPartnerTreasuryWorkspace.tsx`, partner/treasury endpoints | Core partner and cheque workflow exists; compare full party master-data fields |
| Invoices / settlement | Floot snapshot has no dedicated invoice page in the captured page list | `InvoiceWorkspace.tsx`, invoice and settlement endpoints | Destination has a more explicit invoice workflow |
| Fiscal close | `pages/period-close.tsx`, `periodClose_GET.ts` | `YearEndClosingWorkspace.tsx`, fiscal-period and closing APIs | Core controls exist; compare complete close checklist and period reopen restrictions |
| Inventory | `pages/inventory.tsx`, inventory GET/POST endpoints | Navigation placeholder only; no inventory API, persistence migration or workspace | **Missing; high-priority port candidate** |
| Fixed assets | `pages/fixed-assets.tsx`, fixed-assets GET/POST endpoints | No corresponding operational API or workspace found | **Missing; port candidate** |
| Budget | `pages/budget.tsx`, budget GET/POST endpoints | No corresponding operational API or workspace found | **Missing; port candidate** |
| Cost accounting | `pages/cost.tsx`, cost and costAdvanced endpoints | No corresponding operational API or workspace found | **Missing; port candidate** |
| Production | `pages/production.tsx`, production plan and production endpoints | Navigation placeholder only; no operational API/workspace found | **Missing; port candidate** |
| Payroll | `pages/payroll.tsx`, payroll GET/POST endpoints | No corresponding operational API or workspace found | **Missing; port candidate** |
| Tax | `pages/tax.tsx`, tax GET/POST endpoints | No corresponding operational API or workspace found | **Missing; port candidate** |
| Import/export | `pages/import-export.tsx`, importExport GET/POST endpoints | No corresponding operational module found | **Missing; port candidate; security-sensitive** |
| Controls / audit | `pages/controls.tsx`, `controls_GET.ts` | Membership governance, audit events and DB invariants exist; no equivalent unified control workspace | Partial foundations; requires domain-by-domain control mapping |
| Reconciliation | `pages/reconciliation.tsx`, `reconciliation_GET.ts` | Bank reconciliation and carry-forward reconciliation exist | Partial/overlapping; determine scope before port |
| Management reports | `pages/reports.tsx`, `dashboard_GET.ts` | Dashboard still contains explicit sample figures; no complete report workspace | **Missing; sample figures must never be treated as live financial data** |
| Control tower | `pages/control-tower.tsx` | No equivalent command-center workspace found | Missing |
| AI / Harvey agent | `pages/harvey.tsx`, agent endpoints/helpers | No equivalent application agent module found | Missing; do not port tool execution without a new permission and audit model |
| Academy | `pages/academy.tsx` | No equivalent | Optional product capability; not accounting-core priority |
| Messaging / attachments | messages endpoints and agent attachment helpers | No equivalent module found in current runtime tree | Missing; needs file-access, malware and tenant-isolation design |
| Realtime | `_realtime/token_POST.ts` | No equivalent realtime feature found | Missing; defer until a concrete workflow requires it |

## Source inventory captured

### Endpoints (63 files)
- Bank: account, statement line/list, transaction, reconciliation.
- Budget: GET/POST plus schemas.
- Cost: basic and advanced GET/POST.
- Fixed assets: GET/POST plus schemas.
- Inventory: GET/POST plus schemas.
- Parties: list and create plus schemas.
- Payroll: GET/POST plus schemas.
- Production: production and production-plan GET/POST.
- Tax: GET/POST.
- Treasury: cash and cheque operations.
- Journals/vouchers: journal query, voucher create/suggest, trial balance, period close.
- Other: dashboard, demo scenario, controls, reconciliation, import/export, agent lifecycle, messages and realtime token.

### Helpers (20 files)
Account coding, default account seeding, financial date/period/metrics, schema definitions, demo math, theme tests, agent core/system instructions/thread tools/tool executor/tools, attachment tests, and voucher schema tests.

### Pages (28 files)
`_index`, academy, accounts, banks (+ CSS), budget, control-tower, controls, cost, demo-scenario, fixed-assets, Harvey, import-export, inventory (+ CSS), journal, login, modules, parties, payroll, period-close, production, reconciliation, reports, tax, trial-balance, vouchers (+ CSS).

### Static reference documents (10 files)
Architecture ADRs, baseline/API-consumer audits, design principles, gap-remediation plan, system prompt and TODO list.

## Port rules

1. Reuse destination tenant identity, authorization, audit, idempotency, exact-decimal and transaction patterns. Never copy Floot's owner-user scoping as a substitute for company + tenant authorization.
2. Do not copy source TypeScript endpoints into the runtime. Reimplement business rules in C# and PostgreSQL; port the React user experience separately.
3. Do not port demo fixtures, sample balances, seeded fake transactions or dashboard numbers as production data.
4. Every new business module must include: SQL migration with tenant/company integrity and RLS; API authorization and audit; domain validation; React workspace; integration tests against PostgreSQL; and reconciliation/report tests where monetary effects exist.
5. Inventory movements that affect accounting must create balanced journal entries atomically with stock movement. No direct stock edits; no negative stock unless an explicit, audited company policy allows it. Transfer documents must have paired source/destination effects and immutable posted history.
6. Import/export must validate file size/type, schema, tenant scope, duplicate keys and preview/confirm semantics; no blind bulk writes.
7. Agent/tool execution requires allow-listed commands, per-company permissions, approval for sensitive actions and complete audit trails.

## Ordered implementation queue

1. Inventory foundation: warehouse/item masters, stock ledger, receipt/issue/transfer documents, valuation method, balanced accounting integration, audit and PostgreSQL integration tests.
2. Fixed assets: asset register, acquisition/disposal/depreciation schedule, period locks and generated journal drafts.
3. Budget: versions, dimensions, period allocation, commitments and actual-vs-budget reporting.
4. Cost accounting: cost centers/drivers, allocations, WIP and production cost roll-up.
5. Production: BOM/versioning, material issue/return, work orders, WIP and finished-goods receipt.
6. Tax and payroll: country-specific rules must be versioned and independently tested; never copy Floot calculations as authoritative legal advice.
7. Reports/control tower: derive from posted ledger and audited operational data only.
8. Import/export, attachments, messaging, realtime and AI agent after security and governance foundations.

## Explicitly out of scope for this snapshot task

- Floot live project access and any assertion that the 300 remaining source files have been retrieved.
- Production database or user-data transfer.
- Secrets, credentials, password hashes, sessions or tokens.
- Publishing, deployment, payments or production data mutation.
- Merging any existing pull request or changing `main`.

## Acceptance definition

A module is considered ported only after its C# API, PostgreSQL schema/constraints, React workflow and integration tests exist on a feature branch and CI passes. A matching page name or a reference file in GitHub is not sufficient.
