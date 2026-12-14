# Source-document accounting draft workflows

The source-document integration exposes three draft-only accounting workflows:

- `POST /api/companies/{companyId}/invoices/{invoiceId}/accounting-draft`
  - Sales: debit receivables for the invoice total; credit net revenue and, when non-zero, output-tax liability.
  - Purchases: debit net purchases/expense and, when non-zero, input-tax receivable; credit payables for the invoice total.
- `POST /api/companies/{companyId}/invoices/{invoiceId}/settlements/{settlementId}/accounting-draft`
  - Sales receipts: debit cash/bank and credit receivables.
  - Purchase payments: debit payables and credit cash/bank.
- `POST /api/companies/{companyId}/treasury/instruments/{instrumentId}/accounting-draft`
  - Received cheques: debit notes receivable and credit receivables.
  - Issued cheques: debit payables and credit notes payable.

Each request supplies the fiscal-period UUID, journal entry number, and account UUIDs. Entry date defaults to the source document date but may be supplied explicitly. The server verifies tenant/company scope, source-document existence, source currency against the company's functional currency, an open fiscal period, account activity/postability/class, and balanced journal lines.

The generated journal is always `DRAFT`. It must follow the existing submit -> independent approval -> posting lifecycle; these endpoints never submit, approve, post, settle, clear a cheque, or initiate a bank payment. Source links and deterministic idempotency keys prevent duplicate drafts. The database enforces one journal per source invoice, settlement, or treasury instrument.

**Current MVP constraint:** mapped accounts must use `detail_mode=NONE`. Fixed/floating detail assignment and tax/account mappings by product or tax code are not inferred. Invoice journal creation is at invoice-header level; purchase net is mapped to the selected purchase/expense account. Corrections should use the existing reversal/correction workflow rather than editing immutable source documents.
