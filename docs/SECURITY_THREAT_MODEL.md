# BerthPaisa — Security Threat Model

Created by Berth and VP · © VP 2026. All Rights Reserved.

This document records threats and mitigations as designed and, for v0.1, as implemented (implementation details: [SECURITY_AND_ENCRYPTION.md](SECURITY_AND_ENCRYPTION.md)). Each mitigation's implementation and test status is tracked in [FEATURE_STATUS.md](FEATURE_STATUS.md). **BerthPaisa has not been independently audited.** Nothing here claims invulnerability.

## 1. Assets
- A1. Financial records: transactions, balances, holdings, budgets, goals, scenarios, formulas.
- A2. Document attachments.
- A3. Key material: Data Encryption Key (DEK), key-encryption keys, password, recovery key.
- A4. Backups and transfer packages.
- A5. Integrity of calculations and history (audit log, snapshots).

## 2. Trust boundaries
- B1. The OS user session ↔ other local users and offline attackers with disk access.
- B2. App process ↔ untrusted input files (CSV/XLSX, backup/transfer packages, attachments).
- B3. App process ↔ network (public-data providers, update manifest).
- B4. Profile ↔ profile, and real workspace ↔ demo workspace (logical separation).
- B5. Build/dependency supply chain ↔ shipped binary.

## 3. Attacker profiles
- **Thief of a powered-off laptop, a copied disk, or a copied backup file.** In scope; this is the primary threat.
- **Another non-admin local user account.** In scope.
- **Malicious file supplied to an import.** In scope.
- **Network attacker (MITM).** In scope for provider and update traffic.
- **Malware running as the same user while the workspace is unlocked.** Partially out of scope. It can read process memory or screen contents, and no user-mode app can fully defend against that. Mitigations below only reduce exposure (auto-lock, key zeroization best effort).
- **Admin/kernel-level attacker.** Out of scope.

## 4. Threats and mitigations

| # | Threat | Mitigation | Residual risk |
|---|---|---|---|
| T1 | Unauthorized access to the local workspace | Database fully encrypted with SQLite3 Multiple Ciphers (ChaCha20-Poly1305, per-page authentication tag). The DEK exists only wrapped: (a) Argon2id(password), (b) Argon2id(recovery key), (c) Windows Hello signature-derived KEK + DPAPI. Lock screen required at startup and after auto-lock. | Weak user password: mitigated by a minimum length (12) and Argon2id cost (64 MiB, 3 iterations). |
| T2 | Theft/copy of database and backup files | DB pages encrypted. Backups use AES-256-GCM in authenticated chunks (index and final flag bound into each chunk), with keys derived via Argon2id from a backup password that is separate from the device. Attachments encrypted per file with AES-GCM, bound to their id. | Metadata leakage: file sizes, workspace count, timestamps. |
| T3 | Weak recovery procedure | Recovery key: 160 bits of randomness, shown once, user-confirmed by re-entry. No vendor reset, no backdoor. Losing both password and recovery key is unrecoverable by design, and the UI says so. | Users who lose both lose their data; this is documented. |
| T4 | Malicious/malformed spreadsheet import | File size cap (50 MB), row cap (200k), cell length cap. Macros are never executed (ClosedXML reads cached values only; `.xlsm` content is not evaluated). Zip-bomb guard on uncompressed size. Every row is validated, and preview plus confirmation is required. Commit happens in one DB transaction. | Parser library bugs (dependency risk, T11). |
| T5 | CSV/formula injection on export | Exported text cells starting with `= + - @ \t \r` are prefixed with `'`. | — |
| T6 | Formula-expression abuse (goal builder) | Custom recursive-descent parser over a whitelisted grammar: numbers, variables, + − × ÷ ^, parentheses, and a fixed function set. No reflection or eval. Limits on length, AST depth, node count and exponent range. Circular-dependency detection. Evaluation in `decimal` with overflow trapping. | — |
| T7 | Path traversal / unsafe document handling | Attachments stored under internal GUID names. The original filename is metadata only and sanitized on export. Extension allow-list and size cap (25 MB). Files are never opened or executed by the app; "Open" decrypts to a per-session temp directory, deleted on lock or exit. | A decrypted temp copy is exposed while open in an external viewer; documented. |
| T8 | Dependency compromise | Minimal, widely used dependencies; versions pinned in Directory.Packages.props; NuGet lock files; vulnerability warnings fail the build; licenses audited (THIRD_PARTY_NOTICES.txt); no runtime downloading of code. | Supply-chain risk can't be eliminated. Binaries are not code-signed in v0.1. |
| T9 | Renderer → native escalation | No HTML/JS renderer. UI is Avalonia. ViewModels call application services only. No dynamic code loading or plugins. | — |
| T10 | Corrupted DB / interrupted writes | SQLite WAL + transactions for every multi-row change. `PRAGMA quick_check` at startup and `integrity_check` plus ledger consistency checks (transfer pairs, split sums, reimbursements, document files) on demand; every page is authenticated when read. Verified checkpoint before migrations. Atomic file replacement (write temp → flush → move). | Hardware failure: mitigated by user backups. |
| T11 | Cross-profile data leakage | Every profile-scoped table has a non-null `profile_id`. Repository methods require a `ProfileScope`. Integration tests assert isolation. Exports require an explicit scope selection and show a preview. | Programming error: covered by tests. |
| T12 | Accidental export of another person's records | Export and transfer dialogs list the included profiles and accounts and require confirmation. Expense-owner data is labeled. | — |
| T13 | Sensitive logging | Structured logger with a redaction layer. Only event names, counts, durations and error types are allowed. Amounts, descriptions, names and paths under the workspace are never logged. Diagnostic export is previewed and never sent automatically. Tests scan log output for seeded secrets. | — |
| T14 | Malicious/invalid update package | Update manifest is signed with ECDSA P-256. The public key is compiled into the app. The package SHA-256 is verified before install. Installation is user-initiated only. A checkpoint is taken before migration. | Signing key compromise: documented key-handling procedure. |
| T15 | Public-data privacy leak | Provider interface accepts only `PublicSeriesId`/`TickerSymbol` value types. No user data is in the request type. Requests carry no cookies and no identifying headers beyond a generic User-Agent. Tests assert request contents. | Request timing and the IP address reveal that *some* BerthPaisa user is fetching a series. |
| T16 | Demo data contaminating real data | Demo is a separate workspace file with its own key, never opened at the same time as the real workspace, and excluded from real backups. | — |
| T17 | Exposure while locked | On lock, ViewModels are disposed and the UI is replaced with the lock view. Cached query results are dropped. The DB connection is closed and key buffers are zeroed (best effort; .NET GC may leave copies). No OS notifications in v1. | Memory remanence (out of scope, see attacker profiles). |
| T18 | Brute force of the unlock screen | Argon2id cost makes offline guessing expensive. The online UI adds an increasing delay after failures. | Offline attacks on a copied key file are bounded only by Argon2id cost and password strength. |
| T19 | Clipboard / screen capture | Optional setting: exclude window from screen capture (`SetWindowDisplayAffinity`). Copying sensitive values requires an explicit user action. | — |

## 5. Explicit non-goals
- Protection against an attacker with code execution as the same user while the workspace is unlocked.
- Hiding the existence of BerthPaisa or the size of the workspace.
