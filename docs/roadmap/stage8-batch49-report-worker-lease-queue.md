# Stage 8 — Batch 49: durable analytics report worker leases

## Implemented database foundation
- Added bounded attempt counters, worker identity, heartbeat, lease expiry, retry scheduling, and last-error metadata to report runs.
- Added a partial index for claimable queued runs and an index for expired running leases.
- Added an atomic claim function using `FOR UPDATE SKIP LOCKED`, scoped to the caller's tenant context.
- Added worker-owned lease heartbeat validation.
- Added expired-lease recovery: runs are requeued with bounded backoff while attempts remain, and become terminally FAILED when the attempt limit is exhausted.
- Preserved compatibility with the existing synchronous execution path, whose RUNNING rows do not yet carry worker lease metadata.

## Important boundary
This batch provides database primitives only. It does not yet register a hosted .NET worker or move report query execution out of the HTTP request. The next batch must implement the worker service, execution handoff, graceful shutdown, and end-to-end lifecycle tests before asynchronous execution can be considered operational.

## Verification
The migration and SQL invariant test are added. CI wiring and exact-head verification are pending.
