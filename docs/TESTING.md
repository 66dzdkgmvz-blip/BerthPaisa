# BerthPaisa — Testing

Created by Berth and VP · © VP 2026. All Rights Reserved.

## 1. Latest results

**Final release-candidate run** — 2026-10-25, Release configuration, `dotnet test BerthPaisa.slnx -c Release --blame-hang-timeout 10m`, Windows 11 Pro 26300, 20 logical CPUs:

| Suite | Passed | Failed | Skipped | Timed out | Duration |
|---|---|---|---|---|---|
| BerthPaisa.Domain.Tests | 171 | 0 | 0 | 0 | 0.5 s |
| BerthPaisa.Infrastructure.Tests | 115 | 0 | 0 | 0 | 1 m 16 s |
| BerthPaisa.App.Tests (headless UI) | 14 | 0 | 0 | 0 | 3 m 13 s |
| **Total** | **300** | **0** | **0** | **0** | |

The build has 0 warnings with warnings treated as errors. TRX result files are in `artifacts\test-results\`.

## 2. What the suites cover

**Domain** (pure, deterministic): `AccountingTests` (cash-flow classification, transfers, reimbursements, net worth), `MoneyTests`, `PlanningTests` (budgets, recurrence, forecast, safe-to-spend), `FormulaAndGoalTests` (formula engine limits, goals, allocation), `DebtTests` (card interest, minimums, payoff, amortization, refinance, affordability), `InvestmentTests` (FIFO/specific lots, splits, transfers, gains, XIRR, TWR), `ProjectionTests`, `ImportTests` (amount and date parsing, ambiguous dates, multiset duplicate matching, possible duplicates, row errors).

**Infrastructure** (real encrypted workspaces in temporary folders):
- **Slice:** encryption on disk with a negative control, unlock and wrong password, envelope tamper and transplant, recovery key, migrations (order, checksum drift, newer schema refused, rollback), checkpoint restore and failed-restore rollback.
- **Ledger, planning, debt and investments integration**, with profile isolation on every read path.
- **Data:** the spreadsheet reader (BOM, delimiter detection, Latin-1, over-long cells, cached XLSX values only, macro workbooks, a 320 MB zip bomb refused); import commit (checkpoint, categories, balances, cash flow); re-import duplicates; undo with an edited row; a failing commit writes nothing; debit/credit files; mapping validation.
- **Documents:** no plaintext on disk, tamper and blob-swap detection, disguised executables refused, cross-profile links refused, safe names.
- **Reports and exports:** accounting rules, profile scope, net worth by month, the tax summary with FIFO short- and long-term gains, CSV formula neutralisation, typed XLSX, PDF.
- **Recovery:** backup restored on a second data root with a new password; no plaintext in the backup file; wrong password; bit flip, truncation, appended data, wrong magic and header tampering all rejected; replacing a workspace with quarantine, a pre-restore checkpoint and a key-mismatch refusal.
- **Hardening:** ledger integrity findings on deliberately corrupted data; diagnostics containing no financial data, user name or exception messages; update verification (valid, tampered, wrong signer, untrusted key id, HTTP, unsafe file name, wrong product, checksum and size mismatches); notifications (bills, card due date, backup reminder, per-kind settings, dismissal).
- **Performance:** the 50,000-transaction benchmark (§3).

**App** (Avalonia.Headless, real view models and views, with screenshots):
- Workspace lifecycle: create, lock and unlock; settings; recovery-key reset.
- Ledger, planning, debt, and investments with scenarios.
- Data: import with preview, confirm, history, re-import and undo; documents round trip and lock wipe; reports and all three export formats.
- Recovery: backup reminder, backup, diagnostics preview, no update source configured, auto-lock with a simulated clock, restore on a fresh "computer".
- Polish:
  - Every page loads, and every button, toggle and checkbox has an accessible name (over 100 controls checked).
  - The demo workspace is seeded and consistent.
  - The command palette works by keyboard.

## 3. Performance

Measured by `PerformanceBenchmarkTests` on 50,000 transactions in an encrypted workspace (median of 5 warm runs; unlock is the median of 3). Results are written to `perf-results.json`.

| Measure | Target | Before tuning | After tuning |
|---|---|---|---|
| Transaction list, first page (200 rows) | < 150 ms | 2,510 ms | **22 ms** |
| Text search (FTS + account/category match) | — | 9,451 ms | **207 ms** |
| Dashboard aggregates (balances, month flows, categories, 12-month flows, top payees) | < 300 ms | 4,467 ms | **148 ms** |
| Import plan, 10,000 rows against 50,000 existing | < 5 s | 2,506 ms | **929 ms** |
| Unlock (Argon2id + open + startup integrity check), 50,000 rows | < 1.5 s | 1,920 ms | **1,665 ms — above target** |
| Unlock, typical small workspace | < 1.5 s | — | **513 ms** |
| Cold start of the installed app to window | < 2 s | — | **658–718 ms** (verify-install) |

**Regression found and fixed (2026-11-30).** The Oct 26 change that suggests categories for imported rows made the import plan take
**38,135 ms** (target 5 s): for each of 10,000 rows it re-normalised up to 5,000 history payees. The history is now normalised once into an
index (`Suggestions.HistoryIndex`) and each distinct payee is evaluated once per import; results are unchanged (original order is kept for
tie-breaks). Re-measured: import plan **1,578 ms**. The same run measured unlock at 50,000 rows at **2,275 ms** and a small workspace at
**765 ms**. Both are slower than the October figures above; not yet investigated (machine variance vs. regression).

Tuning applied:
- The 64 MiB page cache. Every page read from disk is decrypted and authenticated, and the 2 MB default made out-of-index-order reads re-decrypt pages repeatedly.
- Covering indexes (migration 0007).
- Category text search uses `IN (subquery)` instead of a correlated `EXISTS`.

**Unlock at 50,000 rows misses the target by ~165 ms.** The cost is the startup `quick_check` reading the whole cold database (Argon2id alone is ~0.5 s). The check is kept deliberately: it stops a damaged database from being migrated. Moving it off the unlock path, for example running it in the background when no migration is pending, is a possible follow-up.

## 4. Installed-application verification

`build/verify-install.ps1` run against `artifacts\releases\BerthPaisaApp-win-Setup.exe` (0.1.0), with 0.1.1 as the upgrade, on 2026-10-25. **17 of 17 checks passed** (some rows below combine two related checks):

| Check | Result | Detail |
|---|---|---|
| Silent install | PASS | exit 0, 3.6 s, per user to `%LOCALAPPDATA%\BerthPaisaApp` |
| Installed version and attribution | PASS | 0.1.0, "© VP 2026. All Rights Reserved." |
| Uninstall entry registered | PASS | BerthPaisa 0.1.0, publisher "Berth and VP" |
| Start menu shortcut | PASS | Desktop shortcut also created |
| App window opens (cold start < 2 s) | PASS | 718 ms, 658 ms, 682 ms |
| App closes cleanly | PASS | exit code 0 |
| App used the redirected data folder only | PASS | nothing written to the real data folder |
| Self-test write | PASS | encrypted workspace, schema v7, integrity ok, no plaintext on disk |
| Self-test read in a new process | PASS | wrong password rejected; transaction, balance and document intact |
| Update applied (Velopack `apply`, 0.1.0 → 0.1.1) | PASS | data intact afterwards |
| Installer over existing install | PASS | data intact afterwards |
| Uninstall removes the app, shortcuts and registry entry | PASS | |
| Uninstall leaves the data folder and workspaces | PASS | sentinel in `%LOCALAPPDATA%\BerthPaisa\Data` survived |

Also observed:
- The installed app rendered its Welcome screen (captured with `PrintWindow`, since the desktop was locked).
- Running an *older* installer over a newer install downgrades the app. The older version refuses newer-schema workspaces rather than modifying them, so data stays safe.

## 5. Manual checklist (not automated)

| Item | Status |
|---|---|
| Windows Hello enrollment and unlock on real hardware | Not verified in this session; needs a person at the keyboard |
| Lock on minimize / focus loss | Not verified |
| Screen-capture exclusion | Not verified |
| Screen-reader walkthrough (Narrator) and colour-contrast audit | Not done |
| Live FRED and Stooq downloads | Not exercised; offline fakes are tested |
| In-app update against a real HTTPS update server | Not possible; no server exists. Verification logic and Velopack apply are tested separately |
| SmartScreen behaviour of the unsigned installer | Expected warning; installer is not code-signed |

## 6. Running the tests

```powershell
dotnet test BerthPaisa.slnx                                   # everything
dotnet test tests\BerthPaisa.Infrastructure.Tests --filter "FullyQualifiedName~Performance"   # benchmark only
./build/verify-install.ps1 -Setup artifacts\releases\BerthPaisaApp-win-Setup.exe             # installed app
```
