# Stage 8 — Reporting, business intelligence and intelligent analysis

## Scope and guardrails
Stage 8 builds governed reporting on top of authoritative operational and ledger data. Reports must never become a second source of accounting truth. Financial reports must reconcile to posted journal lines and respect period locks, company scope, tenant scope, and row-level access.

## Batch 1 — Governed report catalog foundation (implemented as schema)
- Tenant/company-scoped report definitions with stable report codes, category, sensitivity, owner and lifecycle.
- Immutable report versions with JSON query specifications, parameter schemas and output schemas.
- Report execution registry with queued/running/succeeded/failed/cancelled lifecycle, parameter snapshots and result-storage references.
- Published report versions are immutable; execution request fields are immutable; invalid lifecycle reversals are rejected.
- Forced row-level security and restricted runtime grants apply to every analytics table.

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
