#!/bin/sh
set -eu

: "${PGPASSWORD:?PGPASSWORD for the migration role is required}"
: "${SAMANEH_RUNTIME_PASSWORD:?SAMANEH_RUNTIME_PASSWORD is required}"
if [ "${#SAMANEH_RUNTIME_PASSWORD}" -lt 32 ]; then
  echo "SAMANEH_RUNTIME_PASSWORD must contain at least 32 characters" >&2
  exit 1
fi

psql -h postgres -U samaneh_app -d samaneh -v ON_ERROR_STOP=1 \
  -c "CREATE TABLE IF NOT EXISTS public.schema_migrations (version text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())"

for migration in /migrations/*.sql; do
  version=$(basename "$migration")
  applied=$(psql -h postgres -U samaneh_app -d samaneh -tAc \
    "SELECT 1 FROM public.schema_migrations WHERE version='$version'")
  if [ "$applied" = "1" ]; then
    echo "Skipping already applied $version"
    continue
  fi
  echo "Applying $version"
  psql -h postgres -U samaneh_app -d samaneh -v ON_ERROR_STOP=1 \
    -v runtime_password="$SAMANEH_RUNTIME_PASSWORD" -f "$migration"
  psql -h postgres -U samaneh_app -d samaneh -v ON_ERROR_STOP=1 \
    -c "INSERT INTO public.schema_migrations(version) VALUES ('$version')"
done

# Allow controlled secret rotation even when the schema migration is already applied.
psql -h postgres -U samaneh_app -d samaneh -v ON_ERROR_STOP=1 \
  -v runtime_password="$SAMANEH_RUNTIME_PASSWORD" \
  -f /scripts/rotate-runtime-password.sql

psql -h postgres -U samaneh_app -d samaneh -v ON_ERROR_STOP=1 \
  -f /tests/runtime_role_security_invariants.sql
psql -h postgres -U samaneh_app -d samaneh -v ON_ERROR_STOP=1 \
  -f /tests/treasury_invoice_allocation_invariants.sql
