# Stage 8 — Batch 54: worker tenant and company isolation

Adds a PostgreSQL regression invariant covering claim, claimed-payload lookup, heartbeat, expired-lease recovery, successful finalization, and failed finalization.

The test verifies that another company cannot observe, claim, renew, recover, or finalize a run, and that every worker function rejects a mismatched tenant session context. Fixtures are rolled back.

This is a database security regression test; it does not claim that the .NET hosted worker or report execution engine is implemented.
