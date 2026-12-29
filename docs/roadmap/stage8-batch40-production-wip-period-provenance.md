# Stage 8 — Batch 40: WIP fiscal-period and event provenance

Status: **CI-verified on the exact latest head**.

## Objective
Close the period/provenance gap between actual production costs, their source journals and WIP capitalization journals.

## Delivered
- Added migration `0094_production_wip_period_provenance.sql`.
- On DRAFT-to-APPLIED transition, every production actual-cost journal must reference its exact source cost transaction and use the same fiscal period as that transaction.
- Both WIP events must map back to their exact journal source-origin field.
- Exactly two posted WIP events are required: one ACCUMULATION and one COMPLETION, each equal to the WIP batch total.
- Added a rollback-only PostgreSQL invariant test and wired it into the .NET CI database migration/invariant sequence.

## Verification
Latest branch head: `358d457b6cadfecf19da17527672fbae7ebfca34`.
- .NET CI — push: **success** (run 52497666231).
- Web CI — push: **success** (run 52497666270).
- .NET CI — pull request: **success** (run 52497669987).
- Web CI — pull request: **success** (run 52497670031).

The .NET workflow applies the complete migration set to PostgreSQL 18 and executes the new WIP period/provenance invariant test. This is CI verification; it is not a production deployment or business-user acceptance.

## Scope boundary
This validates fiscal-period identity for cost-source journals and provenance/value of WIP accumulation/completion events. It does not force an entire production order spanning periods into one period. Reversal workflows, currency/UOM conversions and reporting UI/export work remain separate follow-up work.

## Change control
PR #67 remains open and in draft, targeting Batch 39. No merge to `main` was performed.