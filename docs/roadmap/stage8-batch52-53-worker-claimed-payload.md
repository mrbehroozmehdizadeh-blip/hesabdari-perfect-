# Stage 8 — Batch 52/53: claimed report execution envelope

- Migration 0100 adds a tenant-scoped, SECURITY INVOKER function for reading the immutable report execution envelope only while the caller owns the current, unexpired worker lease.
- The envelope contains the run/report/version identifiers, original requester, validated parameters, published query specification, report sensitivity, and attempt count.
- A mismatched tenant context, worker identity, expired lease, unpublished version, or inactive report yields no execution payload.
- PUBLIC execution is revoked; the function is granted only to the trusted runtime role.
- Batch 53 adds a PostgreSQL invariant covering successful retrieval, wrong-worker denial, and expired-lease denial, and wires it into .NET CI.

## Scope boundary

This completes the database contract needed to hand a claimed run to an execution worker. It does not yet implement the .NET BackgroundService or move HTTP report execution off the request thread. The synchronous execution route remains unchanged until the worker can execute all allowlisted report sources and re-check source permissions safely.
