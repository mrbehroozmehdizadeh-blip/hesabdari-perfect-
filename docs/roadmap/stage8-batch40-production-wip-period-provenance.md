# Stage 8 — Batch 40: WIP fiscal-period and event provenance

Status: implementation committed; CI verification pending.

## Objective
Close the period/provenance gap between actual production costs, their source journals and the WIP capitalization journals.

## Delivered
- Added migration `0094_production_wip_period_provenance.sql`.
- On DRAFT-to-APPLIED transition, every production actual-cost journal must reference the exact source cost transaction and use the same fiscal period as that transaction.
- Both WIP events must map back to their exact journal source-origin field.
- Both WIP journals must be POSTED, one event must be ACCUMULATION and one COMPLETION, and each event amount must equal the WIP batch total.
- Added a rollback-only PostgreSQL invariant test and wired it into the .NET database integration preparation workflow.

## Scope boundary
This validates fiscal-period identity for cost-source journals and provenance/value of WIP accumulation/completion events. It does not impose a single fiscal period on an entire production order that may span periods, and it does not yet complete reversals, currency/UOM conversions or reporting UI/export work.
