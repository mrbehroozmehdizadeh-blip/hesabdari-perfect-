# Stage 8 — Batch 43: production cost report provenance

## Scope delivered

- Production cost analysis now identifies the company's functional currency explicitly.
- Each material line reports its stock/base unit and retains the actual consumption trace rows:
  - entered quantity and entered unit;
  - effective conversion factor;
  - normalized base quantity;
  - conversion record ID;
  - functional currency and extended cost.
- Actual labor and overhead cost sources now expose transaction number/date, source currency and amount, exact FX quote ID, applied exchange rate, functional currency amount, and linked journal status.
- Labor and overhead report totals are calculated from the same functional-currency amounts used by the ledger.
- The complete report payload is included in the existing immutable/idempotent cost-variance snapshot JSON.

## Verification boundary

- This batch changes the report API payload; it does not add a separate reporting UI or spreadsheet export.
- CI must pass on the exact final commit before the batch is considered verified.
- No merge to `main` or production deployment is authorized by this change.
