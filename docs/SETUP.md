# BerthPaisa — Setup

Created by Berth and VP · © VP 2026. All Rights Reserved.

## Installing (users)

1. Run `BerthPaisaApp-win-Setup.exe`. It installs for your Windows account only, without admin rights, into `%LOCALAPPDATA%\BerthPaisaApp`, and adds Desktop and Start Menu shortcuts.
   - The installer isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info → Run anyway** only if you got the installer from a source you trust.
2. Start **BerthPaisa** and choose **Create your workspace**, **Explore the demo workspace**, or **Restore from a backup**.
3. Record the recovery key when it's shown. Then read [BACKUP_AND_RECOVERY.md](BACKUP_AND_RECOVERY.md) and make your first backup.

Requirements: Windows 10 version 2004 (build 19041) or later, x64. Windows Hello unlock is optional and needs Hello set up in Windows Settings. The app needs no internet connection; optional downloads (rate benchmarks, delayed quotes) are off until you turn them on.

To uninstall, use **Settings → Apps → Installed apps → BerthPaisa → Uninstall**. Your data in `%LOCALAPPDATA%\BerthPaisa\Data` is kept.

## Building from source (developers)

Prerequisites: the .NET 10 SDK, and Windows for the app and its tests (Avalonia.Headless runs the UI tests without a display).

```powershell
dotnet build BerthPaisa.slnx                 # 0 warnings expected; warnings are errors
dotnet test  BerthPaisa.slnx                 # domain, infrastructure (real encrypted DBs), headless UI workflows
dotnet run --project src\BerthPaisa.App      # run the app
```

- Set `BERTHPAISA_DATA_ROOT` to use a different data folder, for example a scratch folder while developing.
- UI test screenshots are written to `tests\BerthPaisa.App.Tests\bin\<config>\net10.0-windows10.0.19041.0\screenshots\`.
- The performance benchmark writes `perf-results.json` next to the infrastructure test binary.

### Packaging

```powershell
./build/package.ps1            # tests, self-contained publish, Velopack pack → artifacts\releases\
./build/verify-install.ps1 -Setup artifacts\releases\BerthPaisaApp-win-Setup.exe
```

`vpk` (Velopack CLI 1.2.161) is pinned in `dotnet-tools.json`; `dotnet tool restore` installs it. See [RELEASE.md](RELEASE.md) for updates, signing and key custody.

### Conventions

- Package versions are central in `Directory.Packages.props`, with lock files committed.
- `Branding.props` is the single source of the product name, attribution, package id and version.
- Every source file carries the attribution header "Created by Berth and VP. © VP 2026. All Rights Reserved."
