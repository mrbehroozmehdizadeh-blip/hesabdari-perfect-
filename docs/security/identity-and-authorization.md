# Identity and authorization baseline

## Implemented in the current API

- JWT authentication is enabled only when `Authentication:SigningKey` is configured.
- When enabled, `Authentication:Issuer` and `Authentication:Audience` are mandatory.
- Two mutually exclusive JWT validation profiles are supported: a local HS256 profile using a private shared key, and an OIDC profile using HTTPS discovery/JWKS with RS256 or ES256 signatures. Both require expiration, validate issuer, audience, signature and lifetime, and allow 30 seconds of clock skew.
- The signing key must contain at least 32 UTF-8 bytes.
- The API preserves JWT claim names and requires both `tenant_id` and `sub` to be non-empty GUIDs. Invalid or missing identity claims fail authentication before a financial route runs.
- Tenant identity comes from the validated token, never from a request body or query parameter.
- Every protected financial endpoint evaluates an active company membership and an explicit permission from the database role catalog. Role claims supplied by a client token are not used to grant finance permissions.
- Permission evaluation joins the active membership, active company role and `role_permissions` grant. Missing roles or grants deny access. Migration 0014 adds a validated database foreign key so every stored company membership must reference an existing catalog role; role renames/deletions are restricted while referenced.
- Approval and posting are separate permissions. The accountant role can prepare and submit a journal but cannot approve or post it. The approver cannot post; the poster cannot approve.
- The seeded `FINANCE_ADMIN` role has every permission in the current catalog, but no end-user role assignment or user-administration endpoint is exposed yet.

## Membership governance baseline\n\nMigrations 0015–0019 add a tenant-scoped request queue and guarded API routes under `/api/companies/{companyId}/membership-changes`: `GET /` lists requests, `POST /` requests a role change, and `POST /{requestId}/approve` or `/reject` records an independent decision. The requester cannot target their own identity; neither the requester nor the target user can review the request; `FINANCE_ADMIN` is excluded from ordinary role requests; and only one pending request per target user/company is allowed. Rejected requests require a non-empty reviewer rationale, stored separately from the original request reason. Approval updates the target company membership in the same transaction as the decision and audit event. The `FINANCE_MEMBERSHIP_MANAGER` role can read and request changes; `FINANCE_MEMBERSHIP_REVIEWER` can read and review them. `FINANCE_ADMIN` receives all three membership permissions. Row-level security is enabled on the request table. Role-change requests are now limited to an already-existing, active membership in the same company; both the API and a database trigger enforce this, and approval updates the existing membership rather than creating or reactivating one. The request path locks the target membership row while validating it and rejects a request that repeats the user’s current role, avoiding stale membership checks and no-op approval records. New-user invitations, identity existence checks against an external directory and account lifecycle are deliberately unavailable until a trusted user directory is integrated. The membership queue and API are a controlled development baseline, not production-ready provisioning.

### Membership change API contract

| Method and route | Permission | Behavior |
|---|---|---|
| `GET /api/companies/{companyId}/membership-changes/` | `MEMBERSHIPS_READ` | Returns up to 500 newest requests, including requester and reviewer rationale |
| `POST /api/companies/{companyId}/membership-changes/` | `MEMBERSHIPS_REQUEST` | Body: `targetUserId`, `requestedRoleCode`, `reason`; creates a PENDING role-change request for an existing active company member |
| `POST /api/companies/{companyId}/membership-changes/{requestId}/approve` | `MEMBERSHIPS_REVIEW` | Approves and applies the role change atomically |
| `POST /api/companies/{companyId}/membership-changes/{requestId}/reject` | `MEMBERSHIPS_REVIEW` | Body: `reason`; rejects with mandatory reviewer rationale |

All routes require a validated bearer identity and an active company membership with the named permission. The API derives tenant and actor from validated claims, scopes queries by tenant and company, and writes request/decision audit events in the same database transaction. A role request cannot grant `FINANCE_ADMIN`; that high-privilege role requires a separately designed break-glass provisioning process.\n\n## Current role catalog

| Role | Intended boundary |
|---|---|
| `FINANCE_VIEWER` | Read-only finance information |
| `FINANCE_ACCOUNTANT` | Accounts, dimensions and journal preparation |
| `FINANCE_APPROVER` | Independent journal approval |
| `FINANCE_POSTER` | Posting approved journals to the ledger |
| `FINANCE_PERIOD_CLOSER` | Close an open fiscal period |
| `FINANCE_PERIOD_LOCKER` | Lock a closed fiscal period |
| `FINANCE_OPENING_MANAGER` | Opening balances and carry-forward |
| `FINANCE_YEAR_END_MANAGER` | Year-end closing draft |
| `FINANCE_ADMIN` | All currently catalogued permissions |\n| `FINANCE_MEMBERSHIP_MANAGER` | Read memberships and request role changes |\n| `FINANCE_MEMBERSHIP_REVIEWER` | Read and independently review role-change requests |

Role catalog and grants are seeded by migration 0013. Do not assign a role based on a browser-provided value. Membership provisioning must be an authenticated administrative workflow with audit history and maker-checker controls.

## Not implemented; production blockers

- No password login, account recovery, invitation, user lifecycle or identity-provider integration is implemented.
- No token issuance, refresh-token rotation, logout/revocation list, MFA, SSO, SCIM or device/session administration is implemented.
- The local HS256 signing key is a shared secret and is for development/test only. Production must configure `Authentication:Authority` to a trusted HTTPS OIDC authority and `Authentication:Audience` to the exact API audience; the API then validates asymmetric RS256/ES256 signatures using discovery/JWKS. Issuer must be supplied by trusted discovery metadata, and provider, audience allowlists and key rotation must be reviewed.
- No role/membership administration UI, user directory, invitation or identity-provider provisioning is implemented. The request/review API and decision audit trail exist, but operational identity verification and a complete administrative lifecycle remain outstanding.
- The seeded administrator role is not assigned automatically. A fresh database has no users or company memberships provisioned by this migration.
- The current database role and RLS setup still require production hardening, least-privilege grants, FORCE RLS verification and backup/restore rehearsal.

## Authentication configuration profiles

Local Docker uses the HS256 development profile:

- `Authentication__SigningKey`: at least 32 random bytes.
- `Authentication__Issuer`: exact local issuer.
- `Authentication__Audience`: exact API audience.

For a trusted OIDC provider, configure `Authentication__Authority` as an absolute HTTPS discovery authority and `Authentication__Audience` as the API audience. Do not configure `Authentication__SigningKey` at the same time. The API reads signing keys from the provider JWKS endpoint and accepts RS256 or ES256. The provider must issue the required `tenant_id` and `sub` GUID claims, or an upstream claims transformation must add them from trusted identity data.

## Required token claims

For local HS256 development, set these secrets privately (never commit them):

- `Authentication__SigningKey`: at least 32 random UTF-8 bytes.
- `Authentication__Issuer`: exact expected token issuer.
- `Authentication__Audience`: exact expected API audience.

Local-profile tokens must be signed with HS256. OIDC-profile tokens must use RS256 or ES256. Both must contain `iss`, `aud`, `exp`, `tenant_id` and `sub`. Tenant and subject claims must parse as non-empty GUIDs.

## Security verification

The integration suite checks anonymous access denial; missing tenant or subject claims; expired tokens; incorrect issuer or audience; disallowed signing algorithms; and malformed membership requests that must be rejected before any database operation. PostgreSQL CI executes migration 0013 and the rollback-only `database/tests/rbac_invariants.sql` checks for viewer read-only behavior and separation of journal approval from posting.

Passing these checks is a development baseline, not a production security certification.

## Local chart-of-accounts development access

The Docker development stack serves the React application and proxies `/api/*` to the private ASP.NET Core API on the Docker network. The chart-of-accounts workspace calls the protected account endpoints for list, create, rename, activation/deactivation and guarded deletion. The browser keeps the supplied bearer token in component memory only; it does not persist the token in local storage.

For local development only, `scripts/dev/Initialize-LocalCompany.ps1` creates a new tenant, company and `FINANCE_ADMIN` membership, writes a bootstrap audit event, and issues an eight-hour HS256 token using the local Compose signing key. It must be run only against the local development Compose database. The generated role and token are deliberately not a production identity workflow. Production must use a trusted HTTPS OIDC provider with asymmetric signing keys and a controlled user/company provisioning process.

The static GitHub Pages preview does not have a backend and cannot use the live chart-of-accounts operations. The operational UI path is the local Docker web origin (or a separately deployed web origin configured with an approved API gateway and identity provider).


## Production startup guard (batch 13)

The API now fails closed at startup in the Production environment unless a trusted HTTPS OIDC authority and an explicit API audience are configured. The local shared-secret HS256 profile is restricted to Development and Testing; Staging and Production reject it. This prevents a production deployment from silently starting with authentication disabled or with the development signing profile. The existing JWT validation still checks signature, issuer, audience, lifetime, algorithm and the required GUID tenant/subject claims.

This guard does not provision users, create an identity-provider tenant, or configure a real OIDC client. Before deployment, an operator must configure the selected identity provider, exact API audience, trusted issuer/claims mapping, HTTPS callback origins and secret management.

## Browser OIDC authorization-code flow (batch 14)

The SPA now supports OpenID Connect Authorization Code with PKCE through `oidc-client-ts`. Configure these build-time variables for the web image:

- `VITE_OIDC_AUTHORITY`: trusted HTTPS issuer/discovery authority.
- `VITE_OIDC_CLIENT_ID`: public SPA client identifier; no client secret belongs in browser code.
- `VITE_OIDC_REDIRECT_URI`: exact registered redirect URI; defaults to the Vite base URL.
- `VITE_OIDC_SCOPE`: defaults to `openid profile email samaneh-api`; the identity provider must issue an API access token with the exact configured API audience.

Register the exact redirect and post-logout redirect URIs with the identity provider. Enable Authorization Code + PKCE (S256), public-client mode, and CORS for the browser discovery and token endpoints. The access token must carry a non-empty GUID `tenant_id` claim and a GUID `sub` claim because the API enforces both. Configure the provider's claim mapping and audience; do not weaken API claim validation to accommodate a provider default.

The SPA stores the OIDC user/access token in an in-memory store only. The temporary OIDC transaction state/verifier uses sessionStorage solely to survive the authorization redirect. No refresh token or offline_access scope is requested; an expired access token requires interactive sign-in again. Sign-out attempts the provider's end-session endpoint and clears the local user session.

For the local Development Compose stack only, `VITE_ALLOW_MANUAL_TOKEN=true` enables a single app-wide manual development-token field. Set it to `false` for any shared or production build. Production API startup already rejects local HS256 and requires HTTPS OIDC. A frontend build must be rebuilt whenever these VITE settings change because they are embedded at build time.


### Compose environment profiles

The Compose API defaults to `ASPNETCORE_ENVIRONMENT=Production` and fails closed unless OIDC is configured. The checked-in `.env.example` explicitly selects Development for local use. The Compose web build defaults `VITE_ALLOW_MANUAL_TOKEN` to `false`; only the local `.env.example` opts into the development-only manual token field. The Compose API can use one authentication profile at a time:

- Local development: set a private `AUTHENTICATION_SIGNING_KEY` of at least 32 bytes, leave `OIDC_AUTHORITY` empty, and keep `ASPNETCORE_ENVIRONMENT=Development`. The app-wide manual-token field is enabled only for this development build.
- OIDC deployment: set `ASPNETCORE_ENVIRONMENT=Production`, `OIDC_AUTHORITY` to the trusted HTTPS issuer (the same value is passed to the SPA), `OIDC_API_AUDIENCE` to the exact access-token audience, `VITE_OIDC_CLIENT_ID`, optional `VITE_OIDC_REDIRECT_URI`, and `WEB_ORIGIN`; leave `AUTHENTICATION_SIGNING_KEY` empty. Rebuild the web image with `VITE_ALLOW_MANUAL_TOKEN=false`. The redirect URI must exactly match the registered SPA redirect URI.

Never set both `OIDC_AUTHORITY` and `AUTHENTICATION_SIGNING_KEY`; the API rejects simultaneous profiles. Do not commit the development signing key or any production secrets to source control. Compose does not provision an identity-provider tenant or client.


## Front-end workspace access gate (batch 16)

The React shell keeps the public, sample-only overview available but does not mount any operational workspace unless the shared authentication context reports an authenticated session. The gate covers every module route selected from the navigation, including modules whose APIs independently enforce authorization. It is a user-interface safeguard only; server-side JWT validation, tenant membership and permission checks remain authoritative.

The development-only manual-token setter now independently checks the build-time `VITE_ALLOW_MANUAL_TOKEN` flag. Hiding the input is not the sole control: a direct call to the context setter is ignored when the flag is false. Production builds must keep this flag false and use OIDC.

## Browser inactivity timeout (batch 17)

For an authenticated OIDC browser session, the SPA enforces a 15-minute inactivity timeout. Pointer, keyboard and touch activity reset the inactivity clock. When a background tab becomes visible again, the elapsed time is checked so browser timer throttling cannot silently extend the local session. On timeout, the SPA removes the in-memory OIDC user and access token and returns the UI to the anonymous state, requiring interactive sign-in before operational workspaces can be mounted again.

This is a local browser-session control, not server-side token revocation: an already-issued bearer token may remain cryptographically valid until its exp time. API authorization, short access-token lifetimes and provider-side session controls remain necessary. The timeout does not apply to the explicitly development-only manual-token path. Automatic silent renewal remains disabled; no refresh token is stored by this change.


## OIDC inactivity timeout verification (batch 18)

The 15-minute inactivity calculation is isolated in a deterministic helper and covered by Node's built-in test runner. Tests cover the default timeout, elapsed-time arithmetic, the exact expiry boundary, backwards clock movement and invalid inputs. Web CI runs these tests before the TypeScript/Vite production build. These tests verify timeout arithmetic; browser event wiring and identity-provider/server-side revocation remain separate integration concerns.


### API identity and membership integration tests (batch 18)

The PostgreSQL-backed account API integration suite now explicitly verifies that requests carrying a correctly signed token are still rejected when either required identity claim (`tenant_id` or `sub`) is absent, that an expired access token receives HTTP 401, and that an inactive company membership receives HTTP 403 even when its stored role is `FINANCE_ADMIN`. These complement the existing cross-tenant isolation and read-only role tests. The tests execute only when `SAMANEH_ACCOUNT_TEST_CONNECTION` points to the dedicated migrated integration database; otherwise the database-backed cases are skipped by the fixture.


## Secure company invitations (batch 19)

Migration 0055 and `MembershipInvitationEndpoints` add company-scoped invitation creation, listing, revocation and acceptance. Creation requires `MEMBERSHIPS_REQUEST`, a normalized email and an active non-administrator role. Invitations expire after seven days; only one unused invitation per email/company is permitted. The creator may revoke an outstanding invitation; membership readers can inspect status without seeing any secret.

A cryptographically random 256-bit token is returned once to the authorized creator; only its SHA-256 digest is stored. Acceptance requires a validated tenant/subject identity, an `email` claim and `email_verified=true`; the normalized email must match. Acceptance locks and consumes the invitation and creates membership in one transaction. Existing memberships are never overwritten or reactivated. The `FINANCE_ADMIN` role is prohibited in API validation and a database constraint. Creation, revocation and acceptance write audit events in the same transaction. The invitation table has tenant row-level security.

Routes: `POST /api/companies/{companyId}/memberships/invitations` (create), `GET` on the same path (list), `POST /{id}/revoke` (creator revokes), and authenticated `POST /api/membership-invitations/accept` with `{ "token": "..." }` (accept).

Email delivery is not configured in this repository. The token must be delivered through an approved mail channel and must not be logged or persisted in browser storage. Production still requires a trusted mail provider, verified-email claim mapping, least-privilege database grants/FORCE RLS, and end-to-end identity-provider tests. This is the API/database lifecycle foundation, not a claim that mail delivery or complete production identity provisioning is finished.


## Runtime database role and forced tenant isolation (batch 21)

Migration 0056 creates a separate `samaneh_runtime` login with `NOSUPERUSER`, `NOCREATEDB`, `NOCREATEROLE`, `NOINHERIT` and `NOBYPASSRLS`. The API connects only with this role. The PostgreSQL bootstrap/migration account is `samaneh_migrator`; it owns schema changes and is never used by the API container.

Every public table containing `tenant_id` is required to have an existing tenant policy; migration 0056 fails closed if one is missing, then enables and forces row-level security and grants the runtime role only CRUD on those tenant tables. The runtime role receives read-only access to the global authorization catalog. It does not receive access to the migration ledger. The migration test verifies role attributes, schema restrictions, tenant-table policy coverage and an actual cross-tenant read/write denial while operating as `samaneh_runtime`.

For CI, fixture setup uses the disposable database administrator connection, while the API hosted by integration tests uses `SAMANEH_ACCOUNT_TEST_RUNTIME_CONNECTION`. This ensures account, invitation and journal/ledger HTTP requests execute under the same restricted role used by the Compose API.

Use distinct strong secrets for `POSTGRES_PASSWORD` and `SAMANEH_RUNTIME_PASSWORD`. Never grant membership in the migrator role to the runtime role. Future migrations that add a tenant table must create its tenant policy; migration 0056 checks that requirement on each fresh deployment.
