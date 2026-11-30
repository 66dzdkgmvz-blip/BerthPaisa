# BerthPaisa — Implementation Plan

Created by Berth and VP · © VP 2026. All Rights Reserved.

Phases follow the product specification (§31). Each phase ends with a build, test run and FEATURE_STATUS update. Real test output is recorded in [TESTING.md](TESTING.md).

## Solution layout

```
BerthPaisa/
  BerthPaisa.sln
  Directory.Build.props          shared settings, nullable, warnings-as-errors, copyright
  Directory.Packages.props       central pinned package versions
  src/
    BerthPaisa.Branding/         name, attribution, copyright, ids, data paths (single source)
    BerthPaisa.Domain/           money, entities, calculators, formula engine (pure)
    BerthPaisa.Application/      services, ports (interfaces), DTOs
    BerthPaisa.Infrastructure/   SQLCipher persistence, migrations, crypto, backup, import/export, providers
    BerthPaisa.Platform.Windows/ Windows Hello + DPAPI device key protector
    BerthPaisa.App/              Avalonia desktop app
  tests/
    BerthPaisa.Domain.Tests/
    BerthPaisa.Infrastructure.Tests/
    BerthPaisa.App.Tests/        Avalonia.Headless UI workflow tests
  docs/
  build/                         packaging scripts, signing tools
```

## Defaults chosen (spec left them open)

| Topic | Default |
|---|---|
| Data directory | `%LOCALAPPDATA%\BerthPaisa\Data` (separate from the install dir `%LOCALAPPDATA%\BerthPaisaApp`, so the installer never touches data) |
| Currency | USD; money stored as INTEGER minor units plus an ISO currency code |
| Rounding | Banker's rounding is **not** used for presentation. Money rounds half away from zero to 2 dp at defined points; intermediate interest math keeps 28-digit decimal precision |
| Password policy | ≥ 12 characters; Argon2id m = 64 MiB, t = 3, p = 2 |
| Auto-lock | 10 min inactivity; lock on minimize off; lock on focus loss off |
| Import limits | 50 MB file, 200 000 rows, 4 000 chars per cell |
| Attachment limits | 25 MB; pdf, png, jpg, jpeg, heic, txt, csv, xlsx, docx |
| Public data | FRED (St. Louis Fed) public CSV endpoints for rate benchmarks; disabled until the user enables it |
| Update channel | Signed manifest URL is configurable; none is configured by default (no hosting exists yet) |

## Phases

### Phase 0: Evaluation and planning ✅ (docs in this folder)

### Phase 1: Technical foundation and vertical slice
1. Solution skeleton, central packages, branding project.
2. Crypto primitives: Argon2id KDF, AES-GCM key wrap, HKDF subkeys, chunked AEAD stream.
3. Key envelope file (`keys.json`): password, recovery and device envelopes.
4. SQLCipher workspace open/create; migration runner with versioned SQL files and checksum table.
5. Windows Hello device protector (KeyCredentialManager signature → HKDF → KEK, wrapped by DPAPI).
6. Recovery: unlock via recovery key → set new password.
7. Checkpoint service (verified encrypted copy) and startup integrity check.
8. Redacting logger.
9. Avalonia shell: theme tokens, sidebar, lock screen, onboarding.
10. **Slice validation tests:** DB file contains no plaintext marker; restart round-trip; wrong password rejected; recovery key works; tampered envelope rejected; checkpoint restores.

### Phase 2: Financial data foundation
Profiles, accounts, categories, transactions (splits, transfers, expense ownership, reimbursements), audit log, search (indexed queries plus FTS5 on description inside the encrypted DB), validation, undo for the last destructive action.

### Phase 3: Dashboard, budgets, bills, goals
Dashboard widgets with layouts; budgets and periods; safe-to-spend with formula breakdown; recurring schedules and reconciliation; cash-flow forecast; goal builder with formula engine, dependencies, allocation and snapshots.

### Phase 4: Credit cards and loans
Card wallet, statement vs current balance, utilization, interest and payoff strategies, offer comparison; loans with amortization, extra payments, refinance, affordability; FRED benchmark adapter, cache, staleness, manual overrides.

### Phase 5: Investments and planning
Holdings, lots (FIFO/specific ID), realized/unrealized gains, dividends, TWR/MWR (XIRR), allocation; optional price provider; scenarios (isolated tables) with life events, multi-year projection, comparison, explicit apply with preview.

### Phase 6: Spreadsheet Center, documents, reports
CSV/XLSX import wizard (mapping, validation, duplicates, preview, commit, history, rollback); encrypted attachments; reports in-app plus PDF/XLSX/CSV export; tax summary (estimates).

### Phase 7: Hardening and recovery
Auto-lock wiring, full backup/restore, selective transfer, checkpoint retention, diagnostics export with preview, notification center, data integrity checks, signed update verification.

### Phase 8: Integration, polish, packaging
Command palette, global search, empty states, accessibility pass, performance benchmark (50k transactions), Velopack installer, install/upgrade/uninstall verification, release-readiness report.

## Performance targets (to be measured, not assumed)
- Cold start to lock screen: < 2 s. Unlock (Argon2id + open): < 1.5 s.
- Transaction list first page with 50 000 rows: < 150 ms query.
- Dashboard aggregate queries with 50 000 rows: < 300 ms total.
- Import of 10 000 rows (parse + validate + preview): < 5 s.
