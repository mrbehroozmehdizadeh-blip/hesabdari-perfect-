# Stage 8 — Batch 48: KPI source permission enforcement

## Scope
- Enforce domain read permissions when evaluating KPI snapshots derived from inventory, payroll, invoice aging, treasury instrument, or bank statement position reports.
- Enforce the same source permission when reading previously recorded KPI snapshots.
- Preserve report sensitivity/access checks and the existing company/tenant transaction scope.
- Keep general-ledger KPI access under the existing report permissions without adding an unrelated domain permission.

## Security behavior
A user who can access the KPI catalog or the source report definition is not automatically authorized to read the underlying domain data. Evaluation and snapshot retrieval now independently require the permission associated with the report version's source:
- inventory_movements → INVENTORY_READ
- payroll_summary → PAYROLL_READ
- invoice_aging → INVOICES_READ
- treasury_instruments → TREASURY_READ
- bank_statement_positions → BANK_READ

Unknown and general-ledger sources do not receive an additional domain permission from this mapping; report access and KPI permissions remain required.

## Verification
- Added unit-style mapping tests to the .NET integration test project.
- CI on the exact branch head is required before this batch can be called verified.
- This change does not add background report execution or change report scheduling.
