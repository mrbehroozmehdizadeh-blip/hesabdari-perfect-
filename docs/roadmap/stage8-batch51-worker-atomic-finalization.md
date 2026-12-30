# Stage 8 — Batch 51: atomic worker finalization

## Delivered

- Added lease-owner guarded success and failure functions for asynchronous analytics report workers.
- Successful completion validates tenant context, worker identity, active lease ownership, result shape, and the 1,000-row cap.
- Result JSON insertion, SUCCEEDED state, result metadata, lease release, and completion audit are committed atomically within one database transaction.
- Failure finalization validates a bounded machine-readable error code, marks the run FAILED, releases the lease, and records an audit event atomically.
- Stale workers, wrong workers, duplicate completion, and terminal-run mutation are rejected by lease/status checks and the existing transition guard.
- Added SQL invariants for success, failure, result persistence, and duplicate finalization; wired migration and tests into .NET CI.

## Boundary

These database contracts are ready for a hosted worker to call. The HTTP report endpoint still contains synchronous report execution, so this batch does not claim that the .NET background worker or end-to-end asynchronous execution has been completed.
