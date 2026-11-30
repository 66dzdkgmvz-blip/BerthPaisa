# BerthPaisa — Security and Encryption

Created by Berth and VP · © VP 2026. All Rights Reserved.

This describes how BerthPaisa protects data as implemented in version 0.1. Threats and residual risks are in [SECURITY_THREAT_MODEL.md](SECURITY_THREAT_MODEL.md); test evidence is in [TESTING.md](TESTING.md). **BerthPaisa has not had an independent security audit.**

## 1. What is protected, and where it lives

Everything is stored locally under `%LOCALAPPDATA%\BerthPaisa\Data` (separate from the program folder `%LOCALAPPDATA%\BerthPaisaApp`, so uninstalling never touches data):

```
Data\
  preferences.json            appearance and last-opened workspace only (nothing financial)
  logs\                       redacted diagnostic logs (event names, counts, error types)
  workspaces\<id>\
    workspace.json            display name, demo flag, creation time (not secret)
    keys.json                 wrapped data key envelopes (never the key itself)
    workspace.db (+ -wal)     the encrypted SQLite database: every record, index and search index
    attachments\<id>.bin      encrypted documents
    checkpoints\              encrypted, verified recovery copies of workspace.db
    quarantine\               databases set aside by restores (never deleted automatically)
    recovery.log              non-sensitive recovery history
  staging\                    short-lived folders used while making or restoring backups (contain only encrypted data)
```

## 2. Encryption at rest

| Item | How it is encrypted |
|---|---|
| Database (records, indexes, full-text search, WAL) | SQLite3 Multiple Ciphers page encryption, **ChaCha20-Poly1305** with a per-page authentication tag. The key is applied with `sqlite3_key()` on the native handle; it never appears in a connection string or SQL. |
| Documents | **AES-256-GCM**, one file per document named by a random id. The AAD binds each file to its workspace and document id, so files can't be swapped between records. A SHA-256 of the content is stored and re-checked on every read. |
| Checkpoints | Same database encryption and key as the workspace. |
| Backups (`.bpbackup`) | See §5: Argon2id-derived keys from a separate backup password, AES-256-GCM in authenticated chunks. |
| Session temp files | Documents opened for viewing are decrypted to `%TEMP%\BerthPaisa-session-<pid>`, which is deleted on lock and on exit. |

## 3. Key hierarchy

```
                 ┌── Argon2id(password)       ──► KEK ─┐
                 ├── Argon2id(recovery key)   ──► KEK ─┤  AES-256-GCM wrap, AAD = workspace id + envelope kind
keys.json ───────┤                                     ├──► DEK (random 256-bit, one per workspace)
                 └── Windows Hello signature  ──► KEK ─┘        │
                     (HKDF; blob also DPAPI-protected)          ├─ HKDF("database")    → database key
                                                                └─ HKDF("attachments") → document key
```

- **Password:** at least 12 characters; Argon2id with 64 MiB memory, 3 passes, 2 lanes and a random 16-byte salt. KDF parameters in `keys.json` are range-checked so a tampered file can't weaken them or exhaust memory.
- **Recovery key:** 160 random bits shown once as 8 groups of 4 characters (Crockford Base32). The user must re-type part of it before continuing. It can reset the password; it can be regenerated, which invalidates the old one.
- **Windows Hello (optional):** a per-workspace Hello key signs a random challenge. RSA PKCS#1 v1.5 signatures are deterministic, which is verified at enrollment, so the signature can act as key material. Passing Hello is therefore needed to *derive* the key; it isn't only a yes/no gate. The wrapped blob is also DPAPI-protected to the Windows account. It stops working after a Hello PIN reset; the password still works.
- Changing the password only re-wraps the DEK. Data isn't re-encrypted.
- **Not implemented in v1:** rotating the DEK itself. That would need `PRAGMA rekey` and re-encrypting every document and checkpoint. If a DEK is believed compromised, create a new workspace and restore a backup into it.

## 4. Unlock, lock and memory

- **Unlock:** derive the KEK, open the envelope (AES-GCM authentication fails for a wrong secret), derive the subkeys, open the database, then run a quick integrity check. Repeated failures add an increasing delay (up to 30 s).
- **Lock** (manual Ctrl+L, auto-lock after inactivity, optional on minimize or focus loss, and on exit):
  - Every workspace view model is released and the database connection is closed.
  - Key buffers (pinned arrays) are zeroed and session temp files are deleted.
  - Zeroing is best effort, because .NET may have copied buffers.
- **Screen capture:** an optional setting excludes the window from capture (`SetWindowDisplayAffinity`).
- **Notifications:** shown only inside the app, never as Windows notifications, so nothing appears on the lock screen.

## 5. Backup format (`.bpbackup`)

```
"BPBACKUP" | u16 format version | u32 header length | header JSON | chunk stream
header:  { format, version, kdf: argon2id, memoryKiB, iterations, parallelism, salt, chunkSize }   (no names, no counts)
chunk:   u32 length | nonce(12) | ciphertext | tag(16)
AAD:     SHA-256(header) | u64 chunk index | u8 final flag
```

- **Keys:** master = Argon2id(backup password, salt). The stream key and the DEK-wrap key are separate HKDF-SHA256 subkeys of the master.
- **Integrity:** the AAD design means changing any byte, reordering or dropping chunks, truncating the file, or appending data is detected. Changing the header also fails, because the header hash is bound into every chunk.
- **Payload** (inside the encryption): a zip containing:
  - `manifest.json`: workspace id and name, schema version, row counts per table, the SHA-256 of every file, and the DEK sealed with the DEK-wrap key.
  - `workspace.db`: the database snapshot, still page-encrypted.
  - `attachments/*.bin`: still encrypted.

  The decrypted payload therefore holds no plaintext records and no raw key.
- **Verification:** every backup is reopened and verified before it's moved to its final name. Every restore verifies the chunks, the file hashes, the data key, a full SQLite integrity check, and row counts against the manifest *before* anything is replaced.
- **Restore modes:**
  - *Add as a new workspace:* used on another computer. It sets a new password and issues a new recovery key.
  - *Replace this workspace:* requires the backup password, the current workspace password, and matching data keys. The current database and documents are moved to `quarantine\` and a `pre-restore` checkpoint is made. If anything fails, everything is put back.
- The demo workspace can't be backed up, and real backups never include it.

## 6. Untrusted input

- **Spreadsheet import:**
  - Size and shape limits: 50 MB file, 200,000 rows, 200 columns, 4,000 characters per cell.
  - XLSX: a zip-bomb guard (300 MB expanded, ratio check). Macro workbooks are refused. Cells are read from cached values only, so formulas never run.
  - CSV encoding is detected (UTF-8/16 with BOM, otherwise Latin-1).
  - Every row is validated and duplicates are classified.
  - The user reviews a preview, then the import is committed in one database transaction after a verified checkpoint. Each import can be undone as a whole.
- **Documents:**
  - An allow-list of extensions (`pdf png jpg jpeg heic txt csv xlsx docx`) and a 25 MB cap.
  - A content-signature check, so a renamed executable or script is refused.
  - Display names are sanitized (no paths, reserved names or control characters), and stored files use internal ids.
  - The app never executes or renders documents; "Open" hands a temporary copy to the Windows default app.
- **Backups:** the header length and KDF parameters are bounded. Zip entries are extracted only by expected name, directly into the staging folder, so path traversal is impossible.
- **Formulas** (goal builder): a whitelisted recursive-descent parser with limits on length, depth and node count. There is no eval or reflection.

## 7. Output safety

- **Exports:**
  - CSV, XLSX and PDF contain only the selected profiles and filters. The export dialog shows which profiles, the period and the row count before saving.
  - In CSV, text that a spreadsheet would treat as a formula (`= + - @ tab CR`) is prefixed with `'`. XLSX stores text as text.
  - Files are written atomically.
- **Diagnostics:**
  - The logger keeps values only for allow-listed fields and never for money or free text. Exception messages are dropped; only the type and stack method names are kept.
  - The diagnostics export adds only versions, row counts and integrity findings. The user's name, computer name and profile path are removed again, and the user previews the whole bundle before saving it. Nothing is sent.

## 8. Network

- **No network traffic happens unless the user turns it on, and none carries personal or financial data.**
- **Rate benchmarks (FRED)** and **delayed quotes (Stooq)** are off by default.
  - When turned on, the request types accept only a validated public series id or ticker symbol, with no cookies or credentials.
  - Tests assert the exact request URL and headers.
- **Updates:**
  - No update server is configured, and the app never checks by itself.
  - If the user enters an HTTPS update address, the app accepts a release only if it matches all of:
    - The manifest signature verifies (ECDSA P-256 / SHA-256) against the key compiled into the app (`bp-release-2026-1`).
    - The product name matches and the version is newer.
    - The package URL is HTTPS and the file name is safe.
    - The downloaded size and SHA-256 match the signed values.
  - Velopack then installs the package from a local folder after re-checking its hash.

## 9. Supply chain

- Package versions are pinned centrally (`Directory.Packages.props`) with NuGet lock files. NuGet vulnerability warnings are treated as build errors.
- A vulnerable transitive dependency (`System.Security.Cryptography.Pkcs` 8.0.1) is overridden with 10.0.13.
- PDFsharp stays on 6.2.4 (MIT); 6.5 changed to AGPL.
- All shipped components are permissively licensed; see `THIRD_PARTY_NOTICES.txt`.
- **The installer and binaries are not code-signed** (no certificate is available), so Windows SmartScreen will warn on first run. See [RELEASE.md](RELEASE.md).
