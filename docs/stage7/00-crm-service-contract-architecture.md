# Stage 7 — CRM, service, contracts and stakeholder collaboration

## Architectural decision

Stage 7 extends the existing business-partner and source-document capabilities. It MUST NOT create a second customer, supplier, counterparty, invoice, or accounting-document master.

Existing integration points verified on the stage-5 baseline:
- `business_partners` is the tenant/company-scoped master for CUSTOMER, SUPPLIER, and BOTH counterparties.
- `BusinessPartnerTreasuryEndpoints` owns partner maintenance and permission checks.
- Invoice, inventory, and treasury source-document accounting drafts are exposed through `SourceDocumentJournalEndpoints`.
- Existing invoices, settlements, purchase/inventory records, treasury instruments, and audit events remain authoritative in their own modules.

## Delivery batches

### Batch 29 — CRM relationship foundation
- Extend the existing partner identity with contact persons, communication preferences, relationship classifications, and consent/retention metadata where legally applicable.
- Add leads, opportunities, pipeline stages, activities, and interaction history.
- A lead may be converted to or linked with exactly one existing business partner; conversion must be transactional and idempotent.
- Opportunity links use existing partner IDs and existing source IDs; never copy invoice, order, or accounting balances into CRM.
- Tenant isolation, company scope, explicit permissions, audit events, optimistic concurrency, and duplicate-detection rules are mandatory.

### Batch 30 — Customer service and after-sales
- Service cases/tickets, category, priority, owner, status, SLA clock, escalation, resolution and customer feedback.
- Warranty, installation, repair, parts usage, and service visits link to existing products/inventory, partners, contracts, and projects by source identifiers.
- SLA pause/resume and status transitions are server-validated and audited.

### Batch 31 — Contract lifecycle
- Contract header, counterparties, versioned terms, amendments, obligations, milestones, renewal, termination, and approval.
- Immutable approved versions; amendments create a new version.
- Contract milestones may reference project, invoice, purchase order, delivery, and payment source records; no duplicate financial ledger.
- Tenant/company-scoped contract register linked to the existing business-partner master.
- Contract classification, lifecycle status, start/end dates, currency and owner.
- Draft version creation and explicit approval; approved/superseded terms are immutable.
- Contract obligations with due dates, responsible existing partners, and controlled status.
- Permission checks, audit events, company-scoped foreign keys, forced RLS, and database invariants.
- APIs expose contract register, create, version, approve, and obligation workflows.

### Batch 32 — Document and correspondence
- Tenant/company-scoped document register with classification, confidentiality, metadata and links to existing partners, contracts and service cases.
- Immutable version metadata with storage key, original filename, MIME type, size and SHA-256 checksum; binary content remains outside business tables and requires a configured object-storage adapter before production use.
- Incoming/outgoing correspondence register with sender, recipient, linked records, assignee, response deadline and controlled lifecycle.
- Append-only version/history records, forced RLS, least-privilege runtime grants, permission checks and audit events.
- API endpoints expose document registration, version registration, correspondence registration, filtering and status transitions; actual binary upload/download, retention automation and classification-based download authorization remain follow-on acceptance items.


### Batch 33 — Warranty and after-sales repair workflows
- Register installed customer assets against existing inventory items, optional inventory serials, existing business partners, and contracts.
- Enforce warranty coverage dates and active asset status before accepting a warranty claim.
- Track warranty claim review and decision history without overwriting the original claim.
- Create repair work orders linked to registered assets, customer service cases, approved warranty claims, and contracts.
- Track technician assignments, repair tasks, parts references, field visits, completion and immutable lifecycle history.
- Parts used in service are recorded as service consumption references only; this slice does not decrement inventory or create a stock movement. Inventory issue posting must be an explicit, authorized integration to the existing inventory document workflow.
- Tenant/company-scoped foreign keys, forced RLS, permissions, audit events and append-only history are mandatory.

### Batch 34 — Supplier collaboration and stakeholder portal
- Supplier onboarding, qualification, RFQ/quotation, scorecards, PO acknowledgement, delivery scheduling, and quality claims.
- Restricted external identities can access only explicitly shared records and actions.
- Portal actions must invoke the authoritative purchasing, sales, inventory, contract, and service workflows rather than duplicate their data.

## Cross-cutting acceptance criteria

1. Every new table is tenant-isolated with forced row-level security and company-scoped foreign keys.
2. Runtime roles receive least-privilege grants; all writes are permission-checked and audited.
3. Every workflow uses stable source IDs and idempotency keys where retries are possible.
4. No duplicate partner, invoice, purchase order, inventory movement, payment, or journal master is introduced.
5. API validation, database invariants, integration tests, and at least one cross-module end-to-end scenario are required per batch.
6. Statuses are reported separately as designed, implemented, tested, accepted, and production-ready. A UI or migration alone does not satisfy completion.

## First implementation boundary

Batch 29 should begin with a schema/API slice for CRM contacts, leads, opportunities, pipeline stages, and activities, reusing `business_partners`. The first vertical slice must include tenant/company isolation, permissions, audit, duplicate protection, and tests before frontend expansion.

### Batch 34 — Supplier collaboration and federated portal
- Supplier portal memberships map an external identity issuer + subject to an existing supplier business partner. No local passwords, reusable invitation tokens, or duplicated supplier master records are stored.
- Company administrators can invite, activate, and revoke supplier identities using the dedicated portal permission.
- Company-side supplier collaboration requests support RFQ, document, quality, delivery, and general request categories, linked to existing contracts and registered documents.
- Supplier portal identities see only requests addressed to their linked supplier partner and can append responses; internal users can create requests and reply.
- Messages and lifecycle history are append-only; memberships and requests are tenant/company scoped with forced RLS and least-privilege grants.
- External identity issuer/subject must be validated by the configured authentication provider. This module does not implement identity proofing, MFA, or an identity provider itself.
- Binary attachment transfer remains dependent on the document storage adapter; messages can link only to registered documents.
- Acceptance still requires end-to-end testing against the production identity provider and review of supplier-user access policies.
