# BerthPaisa

**Created by Berth and VP** · © VP 2026. All Rights Reserved.

BerthPaisa is a private personal-finance workspace for Windows. Your accounts, budgets, debts, investments, plans and documents stay encrypted on your computer. There's no account, no cloud and no tracking, and it never connects to your bank.

## What it does

- **Accounts and transactions:**
  - Checking, savings, cash, cards, loans, investment and other accounts.
  - Splits, shared expenses with reimbursements, transfers, tags, fast search and undo.
- **Planning:**
  - A customizable dashboard, budgets, and a safe-to-spend figure that shows its working.
  - Bills and recurring income with a cash-flow forecast.
  - Goals driven by inspectable formulas.
- **Debt:**
  - Credit cards: statement vs. current balance, utilization, payoff plans, offer comparison, rewards.
  - Loans: amortization, extra payments, refinance and affordability calculators, and avalanche/snowball payoff plans.
  - Optional public rate benchmarks.
- **Investments:** lots (FIFO), realized and unrealized gains, dividends, money- and time-weighted returns, allocation, and optional delayed quotes.
- **Scenarios:** what-if plans with life events over many years, with conservative, expected and optimistic outcomes. Proposed goal changes are applied only after you approve them.
- **Spreadsheet Center:**
  - Import CSV and Excel bank exports with column mapping, validation, duplicate detection, a full preview, history, and undo per import.
  - Export transactions.
- **Documents:** encrypted storage for statements, receipts and tax forms.
- **Reports:**
  - Spending by category, income and spending by month, net worth over time, the transaction register, and a tax summary worksheet.
  - CSV, Excel and PDF export of exactly the profiles you choose.
- **Safety:**
  - Encrypted backups with verified restore, recovery checkpoints, integrity checks, auto-lock, optional Windows Hello, in-app notifications, and a diagnostics preview.
  - Signed-update verification, and a command palette (Ctrl+K).
- **Profiles:** your own, a partner's or a dependent's records, viewed separately or combined.
- **Demo workspace:** fictional data to try everything safely.

## Install

Download `BerthPaisaApp-win-Setup.exe` and run it; no admin rights are needed. See [docs/SETUP.md](docs/SETUP.md). **Then make a backup**: [docs/BACKUP_AND_RECOVERY.md](docs/BACKUP_AND_RECOVERY.md).

## Build

```powershell
dotnet build BerthPaisa.slnx
dotnet test BerthPaisa.slnx
./build/package.ps1          # installer in artifacts\releases\
```

## Documentation

| | |
|---|---|
| [docs/SETUP.md](docs/SETUP.md) | Installing, building, packaging |
| [docs/BACKUP_AND_RECOVERY.md](docs/BACKUP_AND_RECOVERY.md) | Passwords, recovery key, checkpoints, backups, restore |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | How the code is organized |
| [docs/SECURITY_AND_ENCRYPTION.md](docs/SECURITY_AND_ENCRYPTION.md) | Encryption, keys, backups, untrusted input, network |
| [docs/SECURITY_THREAT_MODEL.md](docs/SECURITY_THREAT_MODEL.md) | Threats, mitigations, residual risks |
| [docs/FEATURE_STATUS.md](docs/FEATURE_STATUS.md) | What is implemented and tested, and what isn't |
| [docs/TESTING.md](docs/TESTING.md) | Test suites, latest results, performance, installer verification |
| [docs/RELEASE.md](docs/RELEASE.md) / [docs/RELEASE_REPORT.md](docs/RELEASE_REPORT.md) | Release process, key custody, release readiness |

## Important

BerthPaisa isn't financial, tax or legal advice. Projections are not predictions, and the tax summary is a worksheet of what you recorded, not a tax calculation. It hasn't had an independent security audit. If you lose both your password and your recovery key, your data can't be recovered by anyone.

Third-party components and their licenses: [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
