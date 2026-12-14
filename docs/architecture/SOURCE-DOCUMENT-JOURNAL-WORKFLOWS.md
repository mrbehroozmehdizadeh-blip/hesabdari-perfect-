# Source-document accounting draft workflows

The source-document integration exposes three draft-only accounting workflows:

- `POST /api/companies/{companyId}/invoices/{invoiceId}/accounting-draft`
  - Sales: debit receivables for the invoice total; credit net revenue and, when non-zero, output-tax liability.
  - Purchases: debit net purchases/expense and, when non-zero, input-tax receivable; credit payables for the invoice total.
- `GET /api/companies/{companyId}/invoices/{invoiceId}/settlements`
  - Returns the invoice's settlement history and any linked journal draft/status.
- `POST /api/companies/{companyId}/invoices/{invoiceId}/settlements/{settlementId}/accounting-draft`
  - Sales receipts: debit cash/bank and credit receivables.
  - Purchase payments: debit payables and credit cash/bank.
- `POST /api/companies/{companyId}/treasury/instruments/{instrumentId}/accounting-draft`
  - Received cheques: debit notes receivable and credit receivables.
  - Issued cheques: debit payables and credit notes payable.

## Workspace and account mapping

The dedicated **Source-document accounting** workspace loads invoices, settlement history, treasury instruments, active posting accounts, floating dimensions, and open fiscal periods from the API. It lets an authorized operator map the required account roles and provide fixed or floating detail selections. The API independently validates account class, active/postable status, fixed-detail ownership and activation, and floating-dimension tenant/company ownership and activation.

Each request supplies the fiscal-period UUID, journal entry number, and account UUIDs. Entry date defaults to the source document date but may be supplied explicitly. The server verifies tenant/company scope, source-document existence, source currency against the company's functional currency, an open fiscal period, account activity/postability/class, and balanced journal lines.

The generated journal is always `DRAFT`. It must follow the existing submit -> independent approval -> posting lifecycle; these endpoints never submit, approve, post, settle, clear a cheque, or initiate a bank payment. Source links and deterministic idempotency keys prevent duplicate drafts. The database enforces one journal per source invoice, settlement, or treasury instrument. Repeated requests with identical mapping return the linked journal and its current status; a different mapping for an already-linked source is rejected.

**MVP accounting policy:** invoice journal creation is at invoice-header level; purchase net is mapped to the selected purchase/expense account. Tax account selection is explicit when the source invoice has tax; the system does not infer tax mappings from product or tax codes. Currency conversion, foreign-currency valuation, automatic cheque clearing entries, and automatic bank payments are not included. Corrections should use the existing reversal/correction workflow rather than editing immutable source documents.
