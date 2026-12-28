# Stage 8 — Reporting, business intelligence and intelligent analysis

## Scope and guardrails
Stage 8 builds governed reporting on top of authoritative operational and ledger data. Reports must never become a second source of accounting truth. Financial reports must reconcile to posted journal lines and respect period locks, company scope, tenant scope, and row-level access.

## Batch 1 — Governed report catalog foundation (implemented as schema)
- Tenant/company-scoped report definitions with stable report codes, category, sensitivity, owner and lifecycle.
- Immutable report versions with JSON query specifications, parameter schemas and output schemas.
- Report execution registry with queued/running/succeeded/failed/cancelled lifecycle, parameter snapshots and result-storage references.
- Published report versions are immutable; execution request fields are immutable; invalid lifecycle reversals are rejected.
- Forced row-level security and restricted runtime grants apply to every analytics table.

## Batch 2 — Safe query planner and approved data source (implemented, intentionally narrow)
- The API accepts only a structured JSON specification for the approved `general_ledger` source; arbitrary SQL, joins, predicates, identifiers and expressions are rejected.
- The first allowlisted shape supports account grouping and debit/credit/net measures only. Every query is parameterized and forcibly scoped to the authenticated tenant and company.
- A required `asOfDate` parameter is schema-validated before execution. Query execution has a 15-second database statement timeout and a 1,000-row cap.
- The planner emits fixed SQL templates; it never concatenates user-supplied SQL or identifiers.

## Batch 3 — Report authoring, validation and publication (initial API implemented)
- APIs create report definitions, create draft versions, list versions and publish a draft version.
- Publishing freezes the version and updates the active version pointer. The catalog records owner, sensitivity, category, creator and publication actor/time.
- The initial schema validator permits only the first general-ledger report parameter and known output columns; broader source-specific schemas and regression fixtures remain to be added.

## Batch 4 — Execution and result retrieval (first synchronous executor implemented)
- A report run is registered, moved through queued/running to succeeded or failed, and audited.
- Results are persisted in a tenant/company-scoped append-only result table and can be retrieved through an authorized API.
- Execution is synchronous in the API request in this first cut; it is bounded by statement timeout and row cap. A distributed worker, cancellation, retry policy, result retention/cleanup, object storage and export formats are not yet implemented.

## Batch 5 — KPI and dashboard governance (foundation/API implemented)
- KPI definitions bind to a specific published report version and an approved measure (debit, credit or net); evaluation snapshots are immutable and traceable to a successful report run and period.
- Dashboard definitions are versioned; widgets can reference only active, same-company reports or KPIs. Published dashboard versions are immutable.
- KPI snapshots are append-only and all KPI/dashboard tables enforce tenant RLS and least-privilege runtime grants.
- Dashboard rendering in the web client, scheduled KPI refresh, alert thresholds, cross-company consolidation and advanced visualization are not yet complete.

## Batch 6 — Trend analysis and integrity hardening
- A bounded general-ledger trend endpoint aggregates monthly debit, credit and net movement for a caller-supplied range capped at three years; month-over-month percentages are calculated with explicit null handling for a zero prior period.
- KPI evaluations are accepted only when the chosen measure exists in the exact published report version and the KPI period end matches that report run's as-of date.
- Database triggers now reject update/delete operations on persisted report results and KPI snapshots, in addition to restricted runtime grants.

## Batch 7 — KPI alert rules (implementation added)
- KPI definitions may have company-scoped ABOVE/BELOW threshold rules with INFO/WARNING/CRITICAL severity.
- Successful KPI evaluation creates an immutable evidence-linked alert event when a rule is breached; event records retain observed value, threshold, KPI snapshot and source rule.
- Alert events support only OPEN → ACKNOWLEDGED → CLOSED. Each transition appends immutable history and an audit event.
- Read/manage permissions and tenant/company RLS are separate from KPI read/manage permissions.

## Explicit non-goals of batch 1
- No arbitrary SQL execution from user-provided report definitions.
- No report rendering, query compiler, scheduler, export, dashboard designer, or BI engine is claimed complete.
- Result storage is a reference only; the storage adapter and retention policy remain to be implemented.
- Query specifications must be compiled by a server-side allowlisted query planner. They must never be concatenated into SQL.

## Planned batches
2. Safe query planner and approved data-source registry, with company/tenant and row-scope enforcement.
3. Report authoring, validation, approval, publication, version comparison and regression fixtures.
4. Execution workers, timeout/resource controls, result storage, exports and audit trail.
5. Dashboards, KPI definitions, period-over-period trends and variance analysis.
6. Consolidated reports and governed drill-down to source records.
7. OCR/document extraction and predictive alerts only after data-quality, explainability, human-review and privacy controls exist.

## Stage 8 exit criteria
- Every published report has an owner, sensitivity classification, version, approved source specification and test fixture.
- Financial outputs reconcile to ledger/source documents within defined tolerances.
- Tenant/company and row-level security are verified under the runtime role.
- Execution is bounded, observable, cancellable, auditable and recoverable.
- No report engine or AI output can post accounting entries or modify operational source records.
