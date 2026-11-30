# ADR 0001 — Desktop stack: .NET 10 + Avalonia + SQLCipher

- Status: Accepted
- Date: 2026-10-25

## Context
BerthPaisa is a local-first, encrypted personal-finance desktop app. It ships on Windows first, with a future macOS path. Monetary correctness, encryption and key management, and a strict boundary between UI and privileged operations are the dominant risks. The full comparison is in [ARCHITECTURE_EVALUATION.md](../ARCHITECTURE_EVALUATION.md).

## Decision
- Runtime: .NET 10 (LTS), self-contained publish.
- UI: Avalonia UI 12 (12.1.4 was current when the slice was built) with a custom BerthPaisa theme layered on Fluent, MVVM with CommunityToolkit.Mvvm.
- Storage: SQLite encrypted with SQLite3 Multiple Ciphers (`SQLitePCLRaw.bundle_e_sqlite3mc`) through Microsoft.Data.Sqlite and Dapper; versioned SQL migrations. See [ADR 0002](0002-encryption-and-key-management.md).
- Crypto: BCL `AesGcm`, `HKDF`, `ECDsa`, `ProtectedData`; Argon2id via `Konscious.Security.Cryptography.Argon2`.
- Windows auth: Windows Hello `KeyCredentialManager` through the CsWinRT projection (`net10.0-windows10.0.19041.0` TFM), isolated in `BerthPaisa.Platform.Windows`.
- Money: `decimal` in the domain, INTEGER minor units in the database.

## Consequences
- One language and one test stack; headless UI tests (with real Skia rendering for screenshots) are possible.
- Measured self-contained win-x64 publish: 238 files, 132.9 MB uncompressed (native symbol files excluded). The installer compresses this.
- Charts are custom controls.
- Update authenticity is verified by our own ECDSA-signed manifest check.
- Alternatives (Tauri 2, WPF/WinUI 3, Electron) were rejected for the reasons recorded in the evaluation.
