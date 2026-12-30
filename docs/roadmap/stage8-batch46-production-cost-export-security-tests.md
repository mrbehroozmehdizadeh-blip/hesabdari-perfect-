# Stage 8 — Batch 46: production cost export security tests

## Scope
- Add HTTP integration coverage for the production cost CSV and XLSX export routes.
- Verify both formats reject anonymous requests.
- Verify signed tokens without tenant or subject identity are rejected.
- Verify the endpoints fail closed when the test host has no configured database and cannot produce report data.

## Security boundary
The export endpoints remain authenticated and tenant-scoped and require the existing `PRODUCTION_WIP_READ` permission before report generation. This batch tests the HTTP authentication boundary; it does not claim a live PostgreSQL permission-denial or cross-tenant export integration test because the test host does not provision the runtime database role and tenant fixtures.

## Verification
- Run the full .NET integration/unit test suite and existing PostgreSQL/Docker CI workflow against the exact batch head.
- Desktop Excel/LibreOffice compatibility and successful authenticated downloads against a seeded PostgreSQL fixture remain separate acceptance checks.
- No merge or production deployment is included.
