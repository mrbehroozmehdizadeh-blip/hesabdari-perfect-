# Stage 8 — Batch 45: production cost XLSX export

## Delivered
- Added `GET /api/companies/{companyId}/production/orders/{orderId}/cost-analysis/export.xlsx`.
- Generates a native Office Open XML workbook without introducing a third-party spreadsheet dependency.
- Workbook sheets: Summary, Materials, Consumption, and Actual Costs.
- Numeric values are stored as numeric spreadsheet cells; text values are stored as inline strings.
- Includes planned/actual costs, variances, labor and overhead, output/yield, WIP status, material quantity and price details, unit conversion provenance, source-currency and FX details, functional amounts and journal status.
- Uses the existing report builder, tenant context, and `PRODUCTION_WIP_READ` permission.
- Successful exports are recorded in the audit log.

## Verification boundary
- CI must pass on the final commit, including .NET build/tests, web checks, PostgreSQL migration validation, and Docker Compose smoke tests.
- A dedicated authenticated HTTP download test and opening the generated workbook in desktop spreadsheet applications remain explicit acceptance checks.
- No pull request is merged and no production deployment is performed.
