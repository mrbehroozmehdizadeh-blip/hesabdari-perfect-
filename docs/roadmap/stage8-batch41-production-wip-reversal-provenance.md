# Stage 8 — Batch 41: production WIP reversal provenance

Status: implementation committed; CI verification pending.

## Objective
Extend the existing generic journal reversal workflow so that reversals of production WIP accumulation/completion journals also create immutable, traceable WIP reversal events.

## Delivered
- Added migration `0095_production_wip_reversal_provenance.sql`.
- Extended WIP event types with `REVERSAL`, linked to exactly one original event and carrying a mandatory reason.
- Preserved one original ACCUMULATION and one original COMPLETION event per WIP batch while allowing one reversal event for each original.
- The existing journal reversal endpoint remains the entry point. A database BEFORE INSERT trigger detects a reversal of a WIP journal, creates its paired WIP reversal event in the same transaction, and binds the journal's `source_production_wip_event_id`.
- A WIP reversal is allowed only for a posted original event belonging to an APPLIED batch, requires an explicit reason, and must preserve the original currency and amount.
- The reversal journal cannot be posted unless its WIP reversal event points to the exact original event, amount and batch, and the original journal remains posted.
- Existing append-only WIP event protections and tenant row-level security remain in force.
- Added PostgreSQL invariant coverage and wired it into .NET CI.

## Accounting and control boundary
- The original posted WIP event and journal are never edited or deleted.
- Reversal is represented by a separate journal with debit/credit lines mirrored from the source under the existing journal reversal approval guard.
- The reversal event is an audit/provenance record; it does not rewrite the original WIP batch's cost snapshot or status.
- The journal reversal must still pass the ordinary maker-checker approval, posting and fiscal-period controls.
- This batch does not yet provide a dedicated WIP reversal UI or operational report.

## Verification
CI must pass on the exact latest branch head. Until then, this batch is implementation-committed but not CI-verified.

## Change control
This branch is based on the verified Batch 40 branch. Its pull request will remain a draft and unmerged; no change to `main` is authorized or performed.
