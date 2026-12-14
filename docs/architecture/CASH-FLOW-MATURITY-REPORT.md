# Cash-flow maturity and exposure report

Read-only endpoint: `GET /api/companies/{companyId}/cash-flow-forecast?asOf=YYYY-MM-DD&horizonDays=90`.

The endpoint returns three separate views: (1) latest imported bank statement balances per active bank account on or before the as-of date; (2) outstanding sales/purchase invoice balances net of recorded settlements, grouped by due-date bucket and currency; (3) received/deposited cheques and issued payable cheques, grouped by due-date bucket, status and currency.

The horizon is constrained to 1–365 days. Overdue items are included. Cleared, paid, cancelled and bounced instruments are excluded from expected instrument movement. Decimal amounts remain strings and no cross-currency totals are computed.

No combined net forecast is produced: an instrument may settle an invoice, and the present schema does not prove a specific allocation between instrument and invoice settlement. Combining both exposure lists could double-count the same economic event. The API requires BANK_READ, INVOICES_READ and TREASURY_READ, applies tenant/company scope to each query, and performs no writes, approvals, postings or payments.
