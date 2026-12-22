# Database foundation

The initial schema is in `migrations/0001_financial_core.sql`; company membership authorization is added by `migrations/0002_company_memberships.sql`, journal-line company integrity by `migrations/0003_journal_line_company_integrity.sql`, journal idempotency fingerprints by `migrations/0004_journal_idempotency_fingerprint.sql`, approval lifecycle / immutability guards by `migrations/0005_journal_approval_lifecycle.sql`, append-only general-ledger storage by `migrations/0006_general_ledger.sql`, and database-side ledger provenance/completeness guards by `migrations/0007_ledger_provenance_guards.sql`, reversal lineage / distinct posting-actor enforcement by `migrations/0008_reversal_and_poster_controls.sql`, fiscal-period closure / opening-journal classification by `migrations/0009_fiscal_period_controls.sql`, and year-end closing safeguards by `migrations/0010_year_end_closing_guards.sql`. Apply them in numeric order to a new development database.

## Safety and execution status
- This migration set is a design baseline for a NEW development database.
- It has NOT been applied to Floot or to any production database.
- All numbered migrations and the rollback-only invariant suites are executed in CI against a fresh, ephemeral PostgreSQL 18 service database. This validates schema creation but is not a backup/restore rehearsal or a production deployment.
- Do not run it against existing data until a backup, restore rehearsal, schema comparison and explicit migration plan exist.

## Tenant isolation
The application must set tenant context inside every database transaction before querying tenant-scoped tables:

```sql
BEGIN;
SET LOCAL app.tenant_id = '00000000-0000-0000-0000-000000000000';
-- tenant-scoped statements
COMMIT;
```

Migration 0056 now creates the separate non-owner `samaneh_runtime` role for API access, forces row-level security on every tenant-scoped table, verifies that each has a tenant policy, and grants the runtime role CRUD only on tenant tables plus read-only access to the global authorization catalog. The `samaneh_migrator` role owns migrations and is never used by the API. CI exercises API integration requests with the runtime role and separately verifies cross-tenant read/write denial. Production still requires independently managed secrets, backup/restore rehearsal, provider configuration and deployment-specific privilege review.

## Important domain boundaries
- Account tree depth is capped at ten levels. A PostgreSQL trigger validates that each child has an immediate parent exactly one level above and that a posting account cannot be a parent.
- Account deletion must be evaluated in a consistent transaction and rejected when child accounts, a non-zero balance, or transaction references exist. Foreign keys provide an additional guard for referenced rows.
- Fixed and floating details are modeled separately; floating dimensions are not additional account-tree levels.
- Monetary values use PostgreSQL numeric(28,8), never binary floating point.
- A single journal entry uses one currency in this initial schema. The current draft API restricts the currency to the company's functional currency until explicit FX conversion and valuation workflows are implemented.
- Journal draft creation checks company membership, open fiscal period/date, active posting accounts, exact debit/credit equality, and writes the header, lines, and audit event in one transaction.
- The draft endpoint uses an idempotency key plus a SHA-256 request fingerprint; reusing a key for different content is rejected.
- Draft creation is separate from approval and posting. Submission freezes journal lines; approval requires a distinct user with the explicit `FINANCE_APPROVER` membership role and rechecks balance, account validity, and fiscal-period status.
- The API supports draft retrieval, creator-only submission, independent approval, and a separate posting permission (`FINANCE_POSTER`). Posting rechecks approval, maker-checker separation, open period, account validity and debit/credit balance.
- Database triggers enforce the permitted draft → pending → approved → posted state transitions and prevent journal-header mutation after posting. Journal lines become immutable as soon as a draft is submitted.
- Posting writes immutable general-ledger rows, updates the source journal to POSTED, and writes the audit event in one database transaction. A unique source-line constraint prevents duplicate ledger posting; update/delete triggers make ledger rows append-only.
- The general ledger is the accounting source of truth for posted movements. Read APIs now provide a period-specific trial balance and up to 500 chronological account-activity rows with running debit-net balance. Account balances and trial balance are derived from ledger rows; the journal header alone is not a posted balance.
- A reversal endpoint creates a new DRAFT in an open target period, copies the original posted lines with debit/credit swapped, links the new document to its source, and subjects it to the same submit/approve/post workflow. The original posted document is never edited. One reversal document per source is enforced.
- Database trigger validation requires every ledger row to match its approved source line exactly, and the POSTED transition is rejected unless all source lines have corresponding ledger rows posted by the same distinct posting actor. A reversal can be approved only if its lines exactly mirror its still-posted source document with debit and credit exchanged. `database/tests/ledger_invariants.sql` exercises successful posting, immutable posted rows/headers, and rejection of incomplete posting in a rollback-only CI transaction.
- The ledger account activity endpoint supports optional `fromDate`, `toDate`, and `fiscalPeriodId` filters plus bounded `page` / `pageSize` pagination. Running debit-net balance is calculated before the lower-date filter, so a date-window report retains the account's accumulated balance rather than restarting at zero. The response includes total row count and `hasMore`.
- A controlled carry-forward draft endpoint is available at `POST /api/companies/{companyId}/carry-forwards`. It requires `FINANCE_OPENING_MANAGER`, a LOCKED source period and an OPEN immediately contiguous target period. It requires a POSTED year-end closing journal in the source period and calculates cumulative posted-ledger balances through the source period end for ASSET, LIABILITY and EQUITY posting accounts in the company functional currency, rejects inactive accounts with balances and rejects an unbalanced result. It creates an OPENING DRAFT dated on the target period's first day, with an audit event; it does not bypass the ordinary submit → independent approve → distinct post workflow.
- Carry-forward opening journals record their source fiscal period in `opening_source_period_id`; migration 0011 enforces same-company provenance, distinct source/target periods, and at most one carry-forward per source period. Migration 0012 adds database triggers requiring a LOCKED source period, an OPEN target period, and exact date continuity. The API additionally requires a POSTED CLOSING journal before creating the carry-forward draft; this posted-closing prerequisite is currently enforced in the API layer.
- A controlled year-end closing draft endpoint is available at `POST /api/companies/{companyId}/year-end-closings`. It requires `FINANCE_YEAR_END_MANAGER`, aggregates posted general-ledger balances for active posting accounts classified as `REVENUE` or `EXPENSE`, creates reversing lines, and transfers the net profit/loss to an explicitly selected active posting `EQUITY` account. The result is a `CLOSING` DRAFT and must use the normal creator-submit → independent approval → distinct posting workflow. The request is idempotent; only one closing journal can exist per period. Period closure is database-rejected until every revenue/expense account has zero net balance. It does not automatically create the next fiscal period or its opening journal; carry-forward of permanent account balances remains a separate controlled step.
- A controlled opening-balance draft endpoint is available at `POST /api/companies/{companyId}/opening-balances`. It requires the `FINANCE_OPENING_MANAGER` company role, uses the first day of the target period and the company's functional currency, validates unique active/postable accounts and exact debit-credit equality, and creates a normal maker-checker DRAFT classified as `OPENING`. It is idempotent by request key and writes an audit event. The created journal then uses the existing submit → approve → post workflow; the creator cannot approve their own entry. Carry-forward automation, opening balance reconciliation against prior-year closing, and a user-facing form remain unimplemented.
- Fiscal periods now have database-enforced OPEN → CLOSED → LOCKED transitions. Migration 0010 also enforces at most one closing journal per period and rejects period closure while any revenue or expense account retains a non-zero net balance in the general ledger. A closing journal must therefore pass the ordinary submit → approve → post controls before the period can close. Closure is rejected while any DRAFT, PENDING, or APPROVED journal remains; reopening is not permitted. Journal header mutations serialize on the fiscal-period row and are rejected unless the period is OPEN, preventing a close-versus-create race. A journal classification column and a unique one-opening-journal-per-period index establish the database foundation for controlled opening balances. The opening-balance draft API and controlled carry-forward draft API are implemented. A read-only reconciliation endpoint compares every permanent-account balance through the source-period end with the target opening journal, including missing/extra accounts and debit/credit differences. It reports reconciled=true only after the opening journal is POSTED, the source remains LOCKED, the periods are contiguous, and every account and total matches. Automatic period creation and end-user UI forms remain unimplemented.
- FX valuation, fine-grained RBAC administration, production role hardening, and audit completeness remain required controls before production.
- Every tenant-scoped query must use the authenticated tenant context; never accept tenant identity from an untrusted request body as authorization.
- Company-scoped API access additionally requires an active `company_memberships` row for the authenticated user, tenant, and company. Role assignment is restricted to the independently reviewed membership-change workflow; JWT role claims are not authorization sources.

## Local Docker migration runner

The root `docker-compose.yml` includes a one-shot `migrate` service for a fresh local development volume. It creates `public.schema_migrations`, applies numbered SQL files in filename order, and records each successfully completed file. The SQL migration files themselves are transactional. This local runner is intentionally separate from the CI validation database and is not a production migration orchestrator.

The local Compose database uses a simplified development credential model. Do not copy its database role or exposed ports into a production deployment. Production must use a dedicated non-owner role without `BYPASSRLS`, explicit grants, verified `FORCE ROW LEVEL SECURITY` coverage, secrets management, backups, restore rehearsal and a reviewed migration plan.

- Migration 0015 adds a tenant-scoped membership role-change request queue with pending/approved/rejected states, independent reviewer metadata, one-pending-request-per-target uniqueness, RLS, and separate request/review permissions. It seeds distinct membership manager and reviewer roles; FINANCE_ADMIN receives the new permissions.
- Migration 0016 prohibits a reviewer from reviewing a request targeting their own user and excludes FINANCE_ADMIN from the ordinary request workflow.
- The membership-change API provides a permission-checked request queue, request creation, independent approval/rejection, transactional membership upsert, and audit events. Target-user identity is currently an opaque GUID from the trusted identity token; external identity-directory verification and administrator provisioning remain future work.
- Migration 0014 adds a validated foreign key from every company membership to the centralized role catalog, prevents deleting or renaming a role while referenced, and adds a company/role/active lookup index.
- Migration 0013 introduces a centralized global role/permission catalog. API authorization resolves permissions from active membership + active role + role_permissions on every protected request. Role assignments are not accepted from request payloads or JWT role claims.
- The initial role catalog separates finance viewing, accountant preparation, independent approval, independent posting, period close/lock, opening/carry-forward management, year-end closing and membership governance. The accountant role cannot approve or post; the approver role cannot post; the poster role cannot approve.
- `database/tests/rbac_invariants.sql` and the membership governance SQL suites are rollback-only CI checks. Fine-grained authorization is enforced for account, dimension, journal, ledger, fiscal-period, opening-balance, year-end, carry-forward, reconciliation and membership routes.

- Migration 0017 prohibits a membership manager from requesting a role change for their own identity; a second reviewer is required for any target membership change.
- Migration 0018 stores the reviewer's decision rationale separately from the original request reason. Rejected requests require a non-empty reviewer reason, and the API returns that field in the request queue. Approval rationale remains optional.
- `database/tests/membership_review_audit_invariants.sql` checks the requester/target separation and review-rationale schema constraints in PostgreSQL CI.


## Business partners and treasury instruments (migration 0027)
- Company-scoped customer/supplier master data is stored in `business_partners`; a partner can be a customer, supplier, or both. Active national IDs and partner codes are unique within a company.
- `treasury_instruments` records received and payable cheque instruments with exact `numeric(28,8)` amounts, currency, issue date, due date, linked partner, and controlled status.
- Source instrument details are immutable after creation. Database triggers enforce direction-specific status transitions; status changes are audited.
- `PARTNERS_READ / PARTNERS_MANAGE` and `TREASURY_READ / TREASURY_MANAGE` permissions are added. Viewer and accountant roles receive least-privilege grants; finance administrators inherit the full catalog.
- Due-date summaries are grouped by instrument type, status, and currency. Currency amounts are never combined across currencies.
- This is a cheque register and expected-obligation tracker only. It does not initiate payments, connect to bank payment rails, or create/post journal entries. Journal integration remains a separately approved workflow.
- Migration and rollback-only invariant tests are included in PostgreSQL CI. Apply migration 0027 after 0026 on a new development database; this is not a production migration instruction.


## Invoice register, settlements and aging (migration 0028)
- `invoice_documents` stores issued sales/purchase invoices against active customer/supplier partners; invoice source fields and line items are immutable.
- `invoice_lines` stores quantity, unit price, discount, tax rate, tax and total at exact numeric precision. API rejects values with more precision than the database scale.
- `invoice_settlements` is append-only. A database trigger locks the invoice row and rejects any settlement that would exceed its outstanding balance, including concurrent attempts.
- Aging report buckets outstanding balances as not due, 1–30, 31–60, 61–90, and 90+ days; totals remain separated by currency.
- This module records commercial documents and allocations only. It does not create or post journal entries, perform FX conversion, or initiate bank payments.
- CI applies migration 0028 after 0027 and runs rollback-only invoice/settlement invariant tests.


## Journal source-document traceability (migration 0030)
- Source-generated journals expose a read-only origin endpoint at `GET /api/companies/{companyId}/journal-entries/{journalId}/source-document`. It returns the linked invoice, invoice settlement, treasury instrument, or imported bank-statement line metadata under the same tenant/company scope as the journal.
- Journal list rows include the source type and source identifier. The approval inbox displays the source category and loads the origin summary beside the journal's maker-checker timeline.
- Migration 0030 enforces at most one source origin per journal and prevents changing or removing source provenance after journal creation. Manual journals remain valid with no source link.
- The endpoint is read-only. It does not change invoice/cheque statuses, initiate payments, approve journals, or post to the general ledger.
- PostgreSQL CI applies migration 0030 and checks the source-origin exclusivity and immutability guards in `source_document_journal_invariants.sql`.
