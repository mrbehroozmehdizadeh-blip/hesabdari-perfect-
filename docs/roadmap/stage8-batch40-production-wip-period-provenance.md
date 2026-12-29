# Stage 8 — Batch 40: WIP fiscal-period and event provenance

Status: implementation committed; CI verification pending.

## Objective
Close the period/provenance gap between actual production costs, their source journals and WIP capitalization journals.

## Delivered
- Added migration `0094_production_wip_period_provenance.sql`.
- On DRAFT-to-APPLIED transition, every production actual-cost journal must reference its exact source cost transaction and use the same fiscal period as that transaction.
- Both WIP events must map back to their exact journal source-origin field.
- Exactly two posted WIP events are required: one ACCUMULATION and one COMPLETION, each equal to the WIP batch total.
- Added a rollback-only PostgreSQL invariant test.

## Scope boundary
This validates fiscal-period identity for cost-source journals and provenance/value of WIP accumulation/completion events. It does not force an entire production order spanning periods into one period. Reversal workflows, currency/UOM conversions and reporting UI/export work remain separate follow-up work.
