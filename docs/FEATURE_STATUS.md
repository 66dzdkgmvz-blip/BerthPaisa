# BerthPaisa — Feature Status

Created by Berth and VP · © VP 2026. All Rights Reserved.

Statuses: **Planned · In progress · Implemented · Tested · Deferred · Blocked · Incomplete**.
"Tested" means meaningful automated tests for the feature ran and passed; "Tested (manual)" means it was verified by hand on the packaged app. Results are in [TESTING.md](TESTING.md).

Last updated: 2026-10-25 (all planned phases 0–8 done; release candidate 0.1.0). Latest full run: see TESTING.md §1.

| Area | Feature | Status | Evidence / notes |
|---|---|---|---|
| Planning | Architecture evaluation, ADRs, threat model, plan | Implemented | docs/, docs/adr/ |
| Foundation | Solution skeleton, central branding (`Branding.props`) | Tested | Assembly metadata, About, installer metadata (verify-install "Installed version and attribution") |
| Foundation | Encrypted workspace (SQLite3MC, ChaCha20-Poly1305) | Tested | `EncryptedWorkspaceTests`, `SliceControlTests` (negative control), installed self-test "no plaintext on disk" |
| Foundation | Key envelopes: password / recovery key | Tested | Unlock, wrong password, tamper, transplant, recovery reset, key regeneration; restored-workspace envelopes in `BackupTests` |
| Foundation | Windows Hello device envelope | Implemented, **manually unverified** | Logic tested with a fake device protector; availability probe passes on this machine. Enrollment/unlock needs a person at the keyboard (TESTING.md manual checklist) |
| Foundation | Versioned migrations with verified checkpoint | Tested | Order, idempotence, rollback, newer-schema refusal, checksum drift (`MigrationAndRecoveryTests`); 0006–0007 applied in every test workspace |
| Foundation | Checkpoint restore (non-destructive, quarantine) | Tested | Restore + failed-restore-leaves-workspace-unchanged |
| Foundation | Redacted logging | Tested | `LogRedactionTests`, `DiagnosticsTests` |
| Foundation | Avalonia shell, theme, accent, density, navigation | Tested (UI workflow) | Headless UI tests + screenshots; every page loads (`PolishWorkflowTests`) |
| Foundation | Lock screen, manual lock (Ctrl+L), auto-lock | Tested | Inactivity auto-lock with simulated clock (`RecoveryWorkflowTests`); lock wipes session temp (`DataWorkflowTests`). Lock on minimize/focus loss: implemented, not automatically tested |
| Foundation | Single-instance guard, screen-capture exclusion option | Implemented | Not automatically tested |
| Finance | Profiles, accounts, balances, net worth | Tested | Integration + UI; profile isolation across every ledger read path; investment accounts at cash + holdings |
| Finance | Transactions: add/edit/delete/undo, search (FTS5), filters, paging, sort | Tested | Integration + UI workflow; 50k-row benchmark |
| Finance | Transfers, splits, expense ownership, reimbursements (FIFO) | Tested | Domain + integration + UI; ledger integrity checks |
| Finance | Bulk recategorize, audit history, category suggestions | Tested | Integration / domain. No dedicated audit-browser UI |
| Finance | Multi-currency | Incomplete | Schema stores original amount/currency/rate; v1 UI is USD-only; cross-currency transfers refused |
| Planning | Dashboard, budgets, safe-to-spend, bills, forecast, goals | Tested | Domain + integration + UI workflow |
| Planning | Scenarios (projection, variants, life events, saved runs, apply with approval) | Tested | `ProjectionTests`, `ScenarioIntegrationTests`, `InvestScenarioWorkflowTests` |
| Debt | Credit cards, loans, calculators, payoff plans | Tested | `DebtTests`, `DebtIntegrationTests`, `DebtWorkflowTests` |
| Data | Public rate benchmarks (FRED), optional | Tested (offline) | Request carries only the series id; off by default; live FRED not exercised |
| Invest | Lots, gains, dividends, XIRR/TWR, storage, UI, historical valuation | Tested | `InvestmentTests`, `InvestmentIntegrationTests`, net worth by month (`ReportTests`), UI workflow |
| Invest | Optional quotes (Stooq), off by default | Tested (offline) | Request carries only the ticker; live Stooq not exercised. Specific-lot selection: engine/storage support, no picker UI |
| Data | Spreadsheet Center: CSV/XLSX import (mapping, validation, duplicates, preview, commit, history, undo) | Tested | `ImportPlannerTests`, `SpreadsheetReaderTests` (encodings, cell/zip-bomb/macro limits, no formula evaluation), `ImportIntegrationTests` (checkpoint, atomic commit, failed commit writes nothing, re-import duplicates, undo), `DataWorkflowTests` |
| Data | PDF credit-card statement import (Chase current and legacy business layouts, American Express, U.S. Bank, Wells Fargo, Cardless) with totals reconciliation, last-4 account matching and category suggestions | Tested (generated layouts) | `StatementImportTests`: real text PDFs in each layout, read by PdfPig; refuses statements that don't reconcile, flattened/scanned PDFs, non-PDFs. Layouts for Amex, U.S. Bank, Wells Fargo and Cardless are modelled on their published formats, not yet confirmed against a real statement; a mismatch is refused, never imported |
| Data | Transaction export (CSV/XLSX/PDF) respecting profiles and filters | Tested | `ReportTests` (scope, formula neutralisation, typed XLSX, PDF), UI workflow |
| Data | Documents/attachments (encrypted, signature-checked) | Tested | `DocumentTests` (no plaintext on disk, tamper and swap detection, disguised files refused, cross-profile links refused), UI open/save/lock-wipe |
| Reports | Spending by category, income & spending by month, net worth by month, register, tax summary | Tested | `ReportTests`, UI workflow (all three export formats) |
| Reports | Tax summary (estimates) with editable category tax lines | Tested | Income, dividends, FIFO short/long-term gains, tagged spending (personal share). A worksheet, not a tax calculation |
| Recovery | Encrypted backup / restore (new device, replace existing) | Tested | `BackupTests` (round trip, no plaintext, wrong password, bit-flip/truncation/append/header tamper, replace with quarantine + checkpoint, key mismatch refused), `RecoveryWorkflowTests` (UI backup + restore on a second "computer") |
| Recovery | Selective transfer (move one profile's records to another workspace) | **Deferred** | Not implemented in v1. Whole-workspace backup/restore and per-profile exports are available. |
| Recovery | Checkpoint retention, integrity checks (page + ledger consistency) | Tested | `LedgerIntegrityTests` (transfer pairs, split sums, missing/orphan documents) |
| Ops | Diagnostics export with full preview | Tested | `DiagnosticsTests`, UI workflow |
| Ops | Notifications (in-app only) | Tested | `NotificationTests` (bills, cards, low balance, backup reminder, per-kind settings, dismissal), UI workflow |
| Ops | Signed update verification | Tested | `UpdateVerifierTests` (signature, tamper, untrusted key, HTTPS only, unsafe name, checksum and size). No update server exists, so the online check is unused by default |
| Ops | Update install | Tested (manual) | Velopack apply 0.1.0 → 0.1.1 with data intact (`verify-install.ps1`). The in-app path (`UpdateInstaller`) reuses the same apply but has not run against a live HTTPS server |
| Ops | Demo workspace with fictional data | Tested | `PolishWorkflowTests` (5 accounts, >80 transactions, no integrity findings, every page loads) |
| Polish | Command palette / global search (Ctrl+K) | Tested | `PolishWorkflowTests` |
| Polish | Accessibility: accessible names, keyboard navigation | Tested (partial) | Automated check: every button/toggle/checkbox on every page has an accessible name. Screen-reader walkthrough and contrast audit not done |
| Polish | Performance benchmark (50k transactions) | Tested | `PerformanceBenchmarkTests`; results in TESTING.md. Unlock at 50k rows is above the 1.5 s target (see TESTING.md) |
| Delivery | Windows installer (Velopack), install/launch/upgrade/uninstall | Tested (manual, scripted) | `build/verify-install.ps1`: 17/17 checks on this machine |
| Delivery | Code signing | **Blocked** | No code-signing certificate available; SmartScreen warns on first run (RELEASE.md) |
| Delivery | Third-party license audit and notices | Implemented | All 49 shipped packages permissive; `THIRD_PARTY_NOTICES.txt` installed with the app |
