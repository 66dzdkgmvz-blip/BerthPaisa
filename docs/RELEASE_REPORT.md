# BerthPaisa 0.1.0 — Release Readiness Report

Created by Berth and VP · © VP 2026. All Rights Reserved. Date: 2026-10-25.

## Verdict

**Ready for personal use on your own Windows computer. Not yet ready for public distribution.** The one blocker for distribution is that the installer isn't code-signed (no certificate is available). No known security, data-integrity, build or installation defects remain open. One performance target is missed at the largest benchmark size (unlock at 50,000 transactions: 1.67 s vs 1.5 s). BerthPaisa has not had an independent security audit.

## Completed (all plan phases 0–8)

| Phase | Delivered |
|---|---|
| 1 Foundation | Encrypted workspace, password/recovery-key/Windows Hello envelopes, migrations with verified checkpoints, redacted logs, shell, lock and auto-lock |
| 2 Ledger | Profiles, accounts, transactions, splits, shared expenses and reimbursements, transfers, search, audit, undo |
| 3 Planning | Dashboard, budgets, safe-to-spend, bills and forecast, goals and formulas |
| 4 Debt | Cards, loans, calculators, payoff planner, optional FRED benchmarks |
| 5 Investments & scenarios | Lots, gains, returns, optional quotes, scenarios with approved goal changes |
| 6 Data | Spreadsheet Center import (preview, duplicates, history, undo) and export; encrypted documents; reports and tax summary (CSV/XLSX/PDF) |
| 7 Hardening | Encrypted backup and restore (new device and replace), ledger integrity checks, diagnostics with preview, in-app notifications, signed-update verification, auto-lock test |
| 8 Polish & delivery | Command palette and global search, accessibility check, demo data, 50k-transaction benchmark and tuning, Velopack installer, scripted install/upgrade/uninstall verification, license audit |

## Test results

- **Final full run (Release):** **300 passed, 0 failed, 0 skipped, 0 timed out** (Domain 171, Infrastructure 115, App/UI 14), 0 build warnings. See [TESTING.md](TESTING.md#1-latest-results).
- **Installed-app verification:** 17/17 checks passed: install, launch (cold start 0.66–0.72 s), encrypted round trip across processes, update 0.1.0 → 0.1.1 with data intact, reinstall, and uninstall leaving data.
- **Performance at 50,000 transactions:**
  - First page 22 ms, dashboard aggregates 148 ms, import plan for 10k rows 929 ms, search 207 ms.
  - Unlock 1,665 ms (target 1.5 s); 513 ms on a typical workspace.

## Requirements check

| Requirement | Status |
|---|---|
| 1 Core workflows end to end | Headless UI workflows cover every page, plus the installed binary's self-test |
| 2 Financial accuracy | Splits, reimbursements (FIFO), transfers, cards, loans, investment lots and returns, historical valuation, scenarios and reports are covered by deterministic tests with hand-computed expectations |
| 3 Data protection | Encryption on disk (negative control), wrong passwords, envelope tamper and transplant, recovery, checkpoint and backup integrity with tamper cases, restore with rollback. Diagnostics and logs leak no data |
| 4 Imports and exports | Validation, multiset duplicates, preview, an atomic commit after a checkpoint, a failed commit writes nothing, undo. Exports carry only the selected profiles and filters, with formula neutralisation |
| 5 Installer | Velopack per-user installer built and verified: launch, persistence, upgrade, uninstall safe for data |
| 6 Public data | FRED, quotes and updates are all off by default; requests carry only public identifiers (tested) |
| 7 Branding | "Created by Berth and VP" and "© VP 2026. All Rights Reserved." in the app, the installer metadata, exports, PDFs and docs |
| 8 Documentation | README, SETUP, ARCHITECTURE, SECURITY_AND_ENCRYPTION, threat model, BACKUP_AND_RECOVERY, RELEASE, TESTING, FEATURE_STATUS updated |

## Deferred or incomplete (documented, not faked)

- **Selective transfer** of one profile's records into another workspace: deferred. Whole-workspace backup/restore and per-profile exports cover moving data in v1.
- **Multi-currency:** the schema is ready, but the UI is USD-only.
- **Specific-lot sale picker** in the Investments UI: the engine supports it; the UI uses FIFO.
- **DEK rotation** (re-encrypting everything under a new data key): not implemented; the procedure is documented.
- **Audit-history browser UI:** audit entries are recorded but there is no viewer.

## Known limitations

- The installer and binaries are unsigned, so SmartScreen warns on first run.
- No update server exists. Update verification and Velopack apply are tested, but the in-app check has never run against a live server.
- Windows Hello enrollment and unlock are implemented but not verified by hand in this session.
- Lock on minimize or focus loss, screen-capture exclusion, a screen-reader walkthrough and a contrast audit have not been verified.
- Live FRED and Stooq downloads were not exercised (offline fakes are tested).
- Installing an older version over a newer one is possible; the older app refuses newer-schema data rather than modifying it.
- Tax summary figures are a worksheet of recorded data, not a tax calculation. Projections are not predictions.

## Installer

- **Location:** `artifacts\releases\BerthPaisaApp-win-Setup.exe` (99,079,401 bytes, self-contained x64; SHA-256 `794A4C1BD2CE7D12D999299B088D5B652F30E641A525C62F12602B64D601CEAC`). Update package: `artifacts\releases\BerthPaisaApp-0.1.0-full.nupkg`.
- **Install:** run the Setup file; it installs per user, without admin rights, to `%LOCALAPPDATA%\BerthPaisaApp`, with Desktop and Start Menu shortcuts. Data lives in `%LOCALAPPDATA%\BerthPaisa\Data`. Silent install: `BerthPaisaApp-win-Setup.exe --silent`.
- **First steps:** create a workspace, record the recovery key, make a backup (Settings → Backup).
- **Uninstall:** Windows Settings → Apps → BerthPaisa → Uninstall. Data is kept.

## Remaining release blockers (for public distribution)

1. **Code signing.** Obtain a certificate (or Azure Trusted Signing), sign with `vpk pack --signParams …`, and verify with `signtool verify`.
2. **Update hosting** (only if updates are offered): host the `.nupkg` and a signed `update.json` over HTTPS, and run one live update test.
3. **Recommended before handing it to others:** a manual Windows Hello check, a Narrator walkthrough, and an independent security review.
