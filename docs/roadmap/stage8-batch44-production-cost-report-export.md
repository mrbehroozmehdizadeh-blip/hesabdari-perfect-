# Stage 8 — Batch 44: production cost report export

## Delivered
- Added an authenticated CSV export endpoint at `GET /api/companies/{companyId}/production/orders/{orderId}/cost-analysis/export.csv`.
- Reuses the same production cost report builder as the JSON endpoint, so exported totals and detail traces share one source calculation.
- Requires `PRODUCTION_WIP_READ` and applies tenant context before querying the report.
- Emits a UTF-8 BOM CSV with a stable 46-column schema and record types `SUMMARY`, `MATERIAL`, `CONSUMPTION`, and `ACTUAL_COST`.
- Includes functional currency, planned/actual material cost, labor and overhead, material quantity and price variances, entered and normalized units, conversion provenance, source-currency amounts, FX quote/rate, functional amounts, journal status, output/yield, and WIP state.
- Quotes every field, doubles embedded quotes, and neutralizes formula-leading characters in untrusted text fields to reduce spreadsheet formula injection risk.
- Writes an audit event for each successful export; missing orders and unauthorized requests do not return report data.

## Verification boundary
- CI validates compilation, tests, PostgreSQL migrations/invariants, and the Docker Compose smoke path.
- The CSV route is an API addition; a dedicated authenticated HTTP integration fixture and downstream spreadsheet compatibility test remain part of the final acceptance matrix.
- XLSX and PDF exports are not included in this batch.
- This batch does not merge any pull request or deploy to production.
