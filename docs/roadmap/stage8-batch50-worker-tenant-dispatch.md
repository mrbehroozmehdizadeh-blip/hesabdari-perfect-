# Stage 8 — Batch 50: tenant-scoped worker dispatch

## Delivered

- Added `list_analytics_report_worker_scopes()` as a narrowly scoped database dispatch function.
- The function returns only distinct tenant/company identifiers with report runs that are currently QUEUED, due for processing, and below their retry limit.
- It does not expose report parameters, requester identities, report definitions, or result data.
- The function uses a fixed search path, disables row-security filtering for its trusted definer context, revokes PUBLIC execution, and grants execution only to `samaneh_runtime`.
- The worker is expected to set `app.tenant_id` for each returned scope and continue using the existing SECURITY INVOKER claim, heartbeat, and recovery functions. Tenant-scoped work remains protected by the existing RLS policies and lease ownership checks.
- Added a SQL invariant test for eligible scope discovery and delayed-retry exclusion, and wired the migration/test into .NET CI.

## Boundary

This batch supplies the cross-tenant dispatch boundary only. It does not claim that a hosted .NET worker or asynchronous report execution is implemented. Those are the next batch's responsibilities. The database function must be reviewed and validated by the complete CI pipeline before it is treated as accepted.
