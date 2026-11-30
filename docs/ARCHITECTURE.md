# BerthPaisa — Architecture (as built, v0.1)

Created by Berth and VP · © VP 2026. All Rights Reserved.

The stack decision and the alternatives considered are in [ARCHITECTURE_EVALUATION.md](ARCHITECTURE_EVALUATION.md) and [adr/](adr/). This page describes the code as it exists.

## Stack

.NET 10 · Avalonia 12 (MVVM with CommunityToolkit.Mvvm) · SQLite with SQLite3 Multiple Ciphers page encryption (Microsoft.Data.Sqlite + Dapper) · Argon2id (Konscious) · ClosedXML / CsvHelper (import and export) · PDFsharp-MigraDoc 6.2 (PDF) · Velopack (installer and updates) · xUnit v3 + Avalonia.Headless (tests).

## Projects and layering

```
src/
  BerthPaisa.Branding        name, attribution, version, package id, data paths (generated from Branding.props)
  BerthPaisa.Domain          pure, deterministic rules: money, ledger accounting, splits/reimbursements, budgets,
                             recurrence, forecast, safe-to-spend, goals + formula engine, cards, loans, investments
                             (lots, XIRR/TWR), projections, import planning (parsing, duplicates). No I/O, no clock.
  BerthPaisa.Application     use cases and ports: LedgerService, PlanningService, DebtService, InvestmentService,
                             ScenarioService, ImportService, DocumentService, ReportService, NotificationService,
                             PublicDataService; store interfaces (ILedgerStore, IImportStore, IAttachmentStore, …)
  BerthPaisa.Infrastructure  encrypted SQLite, migrations, checkpoints, key envelopes and crypto, backups,
                             repositories, spreadsheet reader, report exporters, diagnostics, update verification,
                             public-data providers (FRED, Stooq)
  BerthPaisa.Platform.Windows  Windows Hello + DPAPI device key protector
  BerthPaisa.App             Avalonia views and view models, composition root (AppHost, WorkspaceContext),
                             auto-lock, demo seeder, installer self-test, Velopack integration
tools/BerthPaisa.ReleaseTool   publisher-only: release-key generation and update-manifest signing
tests/                       Domain.Tests (pure logic), Infrastructure.Tests (real encrypted workspaces), App.Tests (headless UI)
build/                       package.ps1 (installer), verify-install.ps1 (installed-app verification)
```

- Dependencies point inward: App → Application → Domain, with Infrastructure and Platform implementing Application's ports.
- View models call application services only. File paths come only from OS pickers.

## Runtime composition

- **`AppHost`** (one per process): data root, preferences, logger, `WorkspaceStore`, recovery, backups, the device protector and the public-data providers. It holds nothing financial.
- **`WorkspaceSession`** (one per unlocked workspace): the keys and the single database connection. Every query runs serialized on a background thread through `RunAsync`/`TransactAsync`. Disposing the session is "lock".
- **`WorkspaceContext`** (created on unlock, discarded on lock): every service wired to the session, plus the active profile scope (one profile, or all profiles) and settings and data-change events.
- **`MainWindowViewModel`**: the state machine Welcome/Create/Restore → Lock → Shell. Locking replaces the visual tree.

## Data model and migrations

All money is stored as integer minor units, and every profile-scoped table carries `profile_id`. Queries take a `ProfileScope`, so one profile's data can't be returned as another's (covered by isolation tests). Schema changes are versioned, checksummed SQL files, applied with a verified checkpoint first:

| Version | Contents |
|---|---|
| 0001 | Profiles, settings, audit log |
| 0002 | Accounts, categories, counterparties, transactions, splits (ownership, reimbursement status), reimbursement allocations, tags, FTS5 search |
| 0003 | Budgets, schedules and occurrence resolutions, goals, formula versions, contributions, calculation snapshots, dashboard layouts |
| 0004 | Card terms, statements, benefits, loans, public-data cache and overrides |
| 0005 | Securities, investment transactions, prices, scenarios, scenario runs |
| 0006 | Import batches, document attachments, category tax tags, notification state |
| 0007 | Covering indexes for large ledgers (measured on 50,000 transactions) |

## Key flows

- **Accounting rules** (`Domain/Ledger/Accounting.cs`):
  - Transfers, card payments and loan principal are never income or spending.
  - Reimbursements settle other people's shares and aren't income (by default).
  - Refunds reduce their category.
  - Other people's shares are excluded from personal spending.
- **Import:** `SpreadsheetReader` (limits, no formula evaluation) → `ImportPlanner` (parse, validate, multiset duplicate matching, fuzzy possible duplicates) → user review → `ImportService.CommitAsync`. The commit makes a checkpoint, then writes in one transaction with a batch id and fingerprints. Undo soft-deletes the batch.
- **Reports:** `ReportService` builds scope-labelled tables. `ReportExporter` writes CSV (with formula neutralisation), XLSX (typed cells) or PDF (MigraDoc).
- **Backup/restore:** `BackupService`, described in [SECURITY_AND_ENCRYPTION.md §5](SECURITY_AND_ENCRYPTION.md).
- **Updates:** `UpdateVerifier` checks the signed manifest and package hash. `UpdateInstaller` hands the verified package to Velopack from a local folder.
- **Installer self-test:** `BerthPaisa.exe --self-test <dir> write|read`. It exercises the installed binary's encryption, persistence across processes and integrity checks, and touches only the folder given.

## Performance design

- A 64 MiB page cache per connection, because every page read from disk must be decrypted and authenticated.
- Covering indexes for the transaction list, balances and totals.
- Duplicate matching indexed by amount.

Measured results are in [TESTING.md](TESTING.md#performance).
