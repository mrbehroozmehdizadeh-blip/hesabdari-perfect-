# Treasury instrument allocation to invoices

A cheque/instrument allocation creates an append-only invoice settlement and a linked allocation record in the same database transaction. The database enforces tenant/company scope, exact equality between allocation and settlement amount, matching partner and currency, direction (received cheque for sales; payable cheque for purchases), permitted instrument status, and aggregate allocations not exceeding instrument face value.

This makes allocated cheque value traceable to invoice settlement and allows cash-flow reporting to avoid counting the same value as both invoice receivable/payable and instrument exposure. Allocations are immutable; corrections require an authorized correcting workflow. No journal is posted and no bank payment is initiated.
