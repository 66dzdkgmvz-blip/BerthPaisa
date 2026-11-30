# BerthPaisa — Architecture Evaluation

Created by Berth and VP · © VP 2026. All Rights Reserved.

Status: **Decided** (see [ADR 0001](adr/0001-desktop-stack.md)). Date: 2026-10-25.

## 1. Starting point (inspection results)

| Item | Finding |
|---|---|
| Project directory | None existed. The work directory was the user profile root (`C:\Users\Parth`). A new project root was created at `C:\Users\Parth\BerthPaisa`. The unrelated `BerthPoint` folder (only a `.gitattributes`) was left untouched. |
| Existing code/assets | None. |
| Toolchains present | .NET runtimes 8/9/10 (no SDK), Python 3.13, WebView2 runtime 155. **Absent:** Node.js, Rust, MSVC build tools, git. |
| OS | Windows 11 Pro (build 26300). |

Every candidate stack needs some toolchain installed. Toolchain availability counts as a cost factor, but it doesn't decide the choice by itself.

## 2. Candidates

1. **Tauri 2 (Rust core) + TypeScript/React frontend + SQLite (SQLCipher)**
2. **.NET 10 + Avalonia UI 11 + SQLite (SQLCipher via SQLitePCLRaw)**
3. **.NET 10 + WPF / WinUI 3** (considered and rejected early: no macOS path)
4. **Electron + TypeScript** (considered and rejected early: large footprint, Node in the privileged process, weakest fit for the security constraints)

The detailed comparison is between candidates 1 and 2.

## 3. Criteria comparison

Scale: ●●● strong, ●● adequate, ● weak.

| Criterion | Tauri 2 + TS + SQLite | .NET 10 + Avalonia + SQLite |
|---|---|---|
| Windows integration & installer | ●●● MSI/NSIS bundlers built in | ●●● Velopack/MSIX/Inno; per-user install without admin |
| Future macOS | ●●● WKWebView; rendering differs between WebView engines | ●●● Skia-rendered and pixel-consistent; same UI code on macOS |
| Local DB performance | ●●● rusqlite | ●●● Microsoft.Data.Sqlite + Dapper |
| Encryption & key management | ●● SQLCipher needs a vendored OpenSSL/crypto build under MSVC; Hello via `windows` crate with manual WinRT async plumbing | ●●● SQLCipher bundle on NuGet (prebuilt); `AesGcm`, `HKDF`, `ProtectedData` (DPAPI) in the BCL; Windows Hello `KeyCredentialManager` via CsWinRT projection |
| Money arithmetic | ● No native decimal; needs `rust_decimal` in Rust, and the JS side must never touch money as `number`, which is a constant hazard at the IPC boundary | ●●● `System.Decimal` (128-bit base-10) native in the whole stack, with no IPC serialization of money |
| UI responsiveness & native feel | ●● Web UI in WebView2; good, but it looks like a web app unless heavily styled | ●●● Retained-mode GPU UI with virtualization built in (`ItemsRepeater`, `DataGrid`) |
| Spreadsheet import/export | ●● `calamine` (read) + `rust_xlsxwriter` (write) | ●●● ClosedXML (MIT) read/write; CsvHelper (MS-PL/Apache) |
| Charts | ●●● Huge JS ecosystem | ●● Custom Avalonia drawing controls, or LiveCharts2/ScottPlot (MIT) |
| Accessibility & keyboard | ●●● Browser accessibility tree is mature | ●● UIA automation peers on Windows; macOS AX is less mature in Avalonia 11 |
| Secure filesystem access / privilege boundary | ●●● Capability-scoped IPC; but renderer XSS → IPC is a real attack class to defend | ●●● No HTML renderer, so no renderer→native escalation class. UI and services share one process; the boundary is enforced in code via application-service interfaces |
| Testing & maintainability | ●● Two languages, two test stacks, IPC contract tests | ●●● One language; xUnit for domain/infrastructure, Avalonia.Headless for UI workflows |
| Dependency size & licensing | ●●● ~10 MB binary; MIT/Apache | ●● ~70–90 MB self-contained; MIT/Apache/BSD (SQLCipher community is BSD-style) |
| Offline operation | ●●● | ●●● |
| Signed updates | ●●● Built-in updater with minisign signatures | ●● Velopack packaging + our own ECDSA-signed manifest verification (BCL `ECDsa`) |
| Toolchain cost in this environment | ● Rust + MSVC Build Tools (multi-GB, admin) + Node | ●●● One SDK |

## 4. Key risk analysis

### 4.1 Monetary correctness (highest domain risk)
In Tauri, money crosses a JSON/IPC boundary into JavaScript, which has only IEEE-754 doubles. That would need a strict rule: all money as strings in TS, all math in Rust. One accidental `+` in the UI produces a silent rounding bug. In .NET, `decimal` is the default numeric type for the whole app, and persistence stores integer minor units. That removes the hazard by construction.

### 4.2 Privilege boundary
Tauri gives a formal renderer/native boundary, but a web renderer brings XSS-style risk (imported merchant names, document names, CSV contents rendered as HTML). Avalonia renders no HTML or scripts, so that class of threat doesn't exist. The requirement to "restrict frontend access to privileged operations" is met architecturally. ViewModels only reach application services (`IWorkspaceSession`, `IBackupService` and so on). Filesystem paths come only from OS file pickers, and attachment storage paths are generated internally and never taken from user input.

### 4.3 Windows Hello as a cryptographic factor (not only a UI gate)
Both stacks can call `KeyCredentialManager`. .NET reaches it through the official CsWinRT projection with no hand-written COM. The design (see SECURITY_AND_ENCRYPTION.md) derives a key-encryption key from a deterministic RSA signature produced by the TPM-backed Hello key. Unwrapping the data key therefore needs a successful Hello verification. It isn't just a boolean check that malware could skip.

### 4.4 Encrypted SQLite
Both use SQLCipher. In .NET, `SQLitePCLRaw.bundle_e_sqlcipher` ships prebuilt native binaries for win-x64/arm64 and macOS, so no native build toolchain is needed. Risk: it is a community build. Mitigation: the persistence layer is behind an interface. `SQLite3 Multiple Ciphers` (`bundle_e_sqlite3mc`, MIT) is a drop-in alternative, and the vertical slice verifies encryption on disk.

### 4.5 macOS path
Avalonia renders the same UI on macOS through Skia. Platform-specific pieces are isolated behind `IDeviceKeyProtector` (Windows: Hello + DPAPI; macOS later: Keychain + LocalAuthentication/Secure Enclave). The backup format is platform-independent (Argon2id + AES-256-GCM).

## 5. Decision

**.NET 10 (LTS) + Avalonia UI 12 + SQLite with page encryption (SQLite3 Multiple Ciphers), MVVM via CommunityToolkit.Mvvm.**

> Validation note: during the vertical slice the NuGet feed showed Avalonia 12.1.4 as current, so v12 was adopted. `bundle_e_sqlcipher` is being retired upstream in favour of `bundle_e_sqlite3mc`, so the latter was adopted (ADR 0002). The measured publish size is about 133 MB uncompressed, larger than the ~80 MB estimated above.

Main reasons, in priority order:
1. Native base-10 decimal end to end, so monetary bugs can't creep in at a language boundary.
2. No HTML renderer, so the renderer-escalation threat class doesn't exist.
3. Mature BCL cryptography (AES-GCM, HKDF, ECDSA, DPAPI) plus first-party WinRT access for Windows Hello.
4. Single-language codebase with a headless UI test harness.
5. A real cross-platform UI framework for the macOS path.

Accepted trade-offs:
- Larger install size (~80 MB) than Tauri.
- Smaller charting ecosystem. Charts will be custom controls built to the BerthPaisa design language, which also avoids generic-dashboard visuals.
- Avalonia accessibility on macOS is less mature. That's acceptable because Windows ships first.
- Update signing is our own small ECDSA manifest verifier rather than a framework feature.

## 6. Layering

```
BerthPaisa.App (Avalonia UI, ViewModels)            ── presentation only
        │ uses
BerthPaisa.Application (services, use cases, ports) ── orchestration, no UI, no SQL
        │ uses                     ▲ implemented by
BerthPaisa.Domain (money, rules, calculators,       BerthPaisa.Infrastructure (SQLCipher,
  formula engine) ── pure, deterministic              migrations, crypto, backups, import,
                                                      reports, public-data adapters)
                                                    BerthPaisa.Platform.Windows (Hello, DPAPI)
```

- Domain has no dependencies (no I/O, no clock; time is passed in).
- Public-data providers implement `IPublicDataProvider` in Infrastructure. The request type contains only a public series/ticker identifier, so personal data can't be passed in by construction.
