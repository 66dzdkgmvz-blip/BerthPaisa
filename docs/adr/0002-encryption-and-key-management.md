# ADR 0002 — Encryption granularity and key management

- Status: Accepted (validated by the Phase 1 vertical slice)
- Date: 2026-10-25

## Context
Financial records must be encrypted at rest, searchable and indexable, recoverable with a user-held secret, and optionally unlockable with Windows Hello. Authentication and key management must remain distinct.

## Options considered
1. **Field-level encryption** of sensitive columns. Breaks indexing, sorting, range queries and full-text search. It leaks row counts and structure, and it's error-prone because every new column needs a decision.
2. **Whole-database page encryption** (SQLCipher / SQLite3 Multiple Ciphers). Every page, including schema, indexes, the FTS index and the WAL, is encrypted and authenticated. Queries and indexes work normally inside the process.
3. **Encrypted file container** (decrypt the whole DB to a temp file while unlocked). Leaves plaintext on disk; rejected.

## Decision
- **Option 2** using **SQLite3 Multiple Ciphers** via `SQLitePCLRaw.bundle_e_sqlite3mc` (MIT). Its default cipher is ChaCha20-Poly1305 with a per-page MAC. The `SQLitePCLRaw.bundle_e_sqlcipher` build was the original candidate but is being retired upstream.
- The key is applied with `sqlite3_key()` on the native handle. It never appears in a connection string or SQL text.
- **Key hierarchy:**
  - Random 256-bit DEK per workspace.
  - Subkeys via HKDF-SHA256 (salt = workspace id), one per purpose: `database` and `attachments`.
  - The DEK is wrapped (AES-256-GCM, AAD bound to workspace id and envelope kind) by independent envelopes in `keys.json`:
    - Password: Argon2id (64 MiB, t = 3, p = 2).
    - Recovery key: 160 bits, Crockford Base32; Argon2id.
    - Windows Hello: KEK = HKDF(deterministic RSA signature over a random challenge by a per-workspace Hello key). The wrapped DEK is additionally protected with DPAPI CurrentUser. Signature determinism is verified at enrollment.
- **Authentication vs. key management:** passing Windows Hello only *produces the signature* needed to derive one KEK. The portable factors (password, recovery key) are separate. Backups use their own backup password.

## Consequences and limitations
- Plaintext exists only in process memory while unlocked. .NET's GC may copy buffers, so zeroing is best effort.
- Changing the password re-wraps the DEK in milliseconds; no data re-encryption is needed.
- Rotating the DEK itself (full re-encryption) is **not implemented in v1**. It would require `PRAGMA rekey` plus re-encrypting attachments. The procedure is documented in SECURITY_AND_ENCRYPTION.md.
- A Windows Hello envelope stops working after a Hello PIN reset or on another Windows account. The user then unlocks with the password and re-enrolls.
- File sizes and modification times are visible to anyone with disk access.
