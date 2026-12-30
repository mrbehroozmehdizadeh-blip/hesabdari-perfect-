# Stage 8 — Batch 47: queued report-run cancellation

## Delivered
- Added an authenticated cancellation endpoint for analytics report runs.
- Cancellation is limited to a run requested by the current actor and still in the QUEUED state.
- The endpoint reuses report/run access checks, including report sensitivity and source permissions.
- The transition records terminal lifecycle timestamps and an audit event in the same transaction.
- Running, succeeded, failed, cancelled, and other users' runs cannot be cancelled through this endpoint.
- Added PostgreSQL lifecycle invariants for queued cancellation and terminal immutability.
- Added API authentication boundary tests and wired the database invariant into .NET CI.

## API
POST /api/companies/{companyId}/analytics/reports/runs/{runId}/cancel

Success returns the run ID, report ID, and CANCELLED state. A run that is no longer queued returns a conflict. A run that is not owned by the requesting actor is not disclosed.

## Verification boundary
This batch is implemented but not accepted until all .NET and Web push/PR workflows pass on the exact final commit. Cancellation is currently for queued runs only; the synchronous report execution path does not provide a separately cancellable background worker. Background execution, retry policy, scheduling, and operational monitoring remain outstanding Stage 8 work.
