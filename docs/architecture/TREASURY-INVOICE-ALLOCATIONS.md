# Treasury instrument allocation to invoices

A cheque/instrument allocation creates an append-only invoice settlement and a linked allocation record in the same database transaction. The database enforces tenant/company scope, exact equality between allocation and settlement amount, matching partner and currency, direction (received cheque for sales; payable cheque for purchases), permitted instrument status, and aggregate allocations not exceeding instrument face value.

This makes allocated cheque value traceable to invoice settlement and allows cash-flow reporting to avoid counting the same value as both invoice receivable/payable and instrument exposure. Allocations are immutable; corrections require an authorized correcting workflow. No journal is posted and no bank payment is initiated.


## Cash-flow forecast treatment

The forecast uses invoice balances after settlements dated on or before the report date plus any settlement explicitly linked to an instrument allocation and includes the full face value of active received/payable instruments. An instrument allocation creates a matching invoice settlement in the same transaction: the allocated amount therefore leaves the open invoice balance and remains represented once in the instrument cash-flow line. For a partially allocated instrument, the unallocated face value is still treated as a separate instrument exposure; the system does not infer that it should settle the remaining invoice balance.

The projected cash position is shown only when every active bank account has an imported statement dated exactly on the report date. Missing or differently dated statements make the projected position incomplete. Instrument status reflects the latest recorded status at query time; historical status reconstruction and FX conversion are not performed. Non-instrument invoice settlements are treated as already reflected in bank balances; if the related bank statement has not been imported, the forecast may be incomplete.


## Reversal of bounced or cancelled instruments

An allocated instrument cannot be marked `BOUNCED` or `CANCELLED` while any allocation remains active. The status endpoint requires a reason and, in one database transaction, inserts one full, immutable reversal record per allocation before changing the instrument status. The database trigger independently blocks direct status changes that bypass this reversal process.

A reversal restores the linked settlement to open invoice exposure and the bounced/cancelled instrument is removed from active treasury cash-flow exposure. Reversal records are tenant-scoped, append-only and auditable. Partial reversals are intentionally not supported in this workflow; a full allocation is reversed as one unit.


## Invoice exposure after cheque allocation reversal

A bounced/cancelled cheque reverses its linked invoice settlement for operational balance purposes without deleting the original settlement or allocation evidence. Invoice list balances, aging reports and the database settlement-capacity guard exclude settlements whose allocation has an immutable reversal record. This releases the amount for a replacement receipt/payment while preserving the original audit trail.

The settlement list exposes reversal time and reason. A reversed settlement cannot generate a new accounting draft. The database also blocks posting any pre-existing draft against a reversed settlement, and blocks reversing an allocation if its settlement journal is already posted; the posted journal must first be corrected through the journal reversal workflow. These controls keep operational receivables/payables and the posted ledger from diverging.
