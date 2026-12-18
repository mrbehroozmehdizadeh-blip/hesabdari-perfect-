# Payroll bank-data encryption and payment instructions

Employee payment-account identifiers are encrypted by the API with AES-256-GCM before they are stored. The database stores ciphertext, a 96-bit nonce, a 128-bit authentication tag, a key version, and a masked identifier only. API read operations return masked values; plaintext identifiers are revealed only in an explicitly authorized payment-instruction CSV export.

## Required server configuration

Configure these environment variables in the secret manager for every API instance:

- `PAYROLL_BANK_ENCRYPTION_KEYS`: JSON object mapping key versions to Base64-encoded 32-byte (256-bit) keys.
- `PAYROLL_BANK_ENCRYPTION_ACTIVE_KEY_VERSION`: the key version used for new records.

Example shape only (replace the placeholder with a real randomly generated secret; never commit real key material):

```json
{"v1":"<base64-encoded-32-byte-secret>"}
```

If the active key or key ring is missing or invalid, account creation and payment-instruction export fail closed with HTTP 503. They do not store plaintext as a fallback.

## Key rotation

1. Generate a new independent 32-byte key in the organization's secret manager.
2. Add the new key under a new version in `PAYROLL_BANK_ENCRYPTION_KEYS`, retaining every prior key version still needed to decrypt existing records.
3. Set `PAYROLL_BANK_ENCRYPTION_ACTIVE_KEY_VERSION` to the new version and deploy the same key ring to every API instance.
4. Verify that new account records carry the new key version and that a controlled payment-instruction export can still decrypt older records.
5. Retain old keys until every record encrypted under them has been re-encrypted by a separately reviewed rotation job and backups subject to retention have expired.

Never log, commit, email, or place key material in application settings tracked by source control. Restrict key access to the API workload identity. Back up the key ring securely and separately from the database.

## Payment instruction export boundary

The CSV is a generic payment-instruction report for controlled manual review. It is not a bank upload format, does not initiate a transfer, and must not be represented as a successful payment. Bank-specific file formats, IBAN/BIC validation, signing, and direct bank connectivity require a separately validated country/bank adapter.
