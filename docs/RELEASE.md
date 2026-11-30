# BerthPaisa — Release Process and Key Custody

Created by Berth and VP · © VP 2026. All Rights Reserved.

## Build a release

```powershell
# from the repository root
./build/package.ps1                      # runs all tests (Release), publishes, packs
./build/verify-install.ps1 -Setup artifacts\releases\BerthPaisaApp-win-Setup.exe
```

Identity (name, package id `BerthPaisaApp`, version, attribution) comes **only** from `Branding.props`. Bump `BrandVersion` there for a new release, and update `docs/RELEASE_NOTES.md`.

Outputs in `artifacts\releases\`:
- `BerthPaisaApp-win-Setup.exe`: the installer to distribute. It installs per user to `%LOCALAPPDATA%\BerthPaisaApp` with no admin rights and creates Desktop and Start Menu shortcuts.
- `BerthPaisaApp-<version>-full.nupkg`: the update package.
- `BerthPaisaApp-win-Portable.zip`: a portable copy; it still uses `%LOCALAPPDATA%\BerthPaisa\Data`.
- `releases.win.json`, `RELEASES`, `assets.win.json`: the Velopack release index.

To test an upgrade, build a second version into another folder:
```powershell
./build/package.ps1 -SkipTests -Version 0.1.1 -OutputDir artifacts\upgrade-test
./build/verify-install.ps1 -Setup artifacts\releases\BerthPaisaApp-win-Setup.exe -UpgradePackage artifacts\upgrade-test\BerthPaisaApp-0.1.1-full.nupkg -UpgradeVersion 0.1.1
```

## Publishing an update (optional; no update server exists yet)

1. Host the `-full.nupkg` file over HTTPS.
2. Run `./build/package.ps1 -UpdateBaseUrl https://<your host>/<path>/`. This writes `update.json`, a manifest signed with the release key that gives the version, the package URL, its size and its SHA-256.
3. Host `update.json` over HTTPS and give users its address. They enter it in **Settings → Maintenance → Updates**.

The app accepts an update only when all of these hold:
- The signature verifies against a key compiled into the app.
- The product name matches.
- The version is newer.
- The URL is HTTPS.
- The downloaded size and SHA-256 match the signed values.

## Release-signing key custody

- **Key:** `bp-release-2026-1` (ECDSA P-256), created with `tools/BerthPaisa.ReleaseTool keygen`.
- **Private key location:** `%USERPROFILE%\.berthpaisa-release\update-signing-key.p8` on the publisher's machine. It is **not** in the repository and must never be committed.
- **Back it up offline,** for example on an encrypted USB drive kept in a safe place. If it's lost, existing installs can't accept new signed updates; users would have to reinstall a build that trusts a new key.
- **If it's exposed:**
  1. Generate a new key.
  2. Ship a release that trusts **only** the new key (`UpdateVerifier.TrustedKeys`, `src/BerthPaisa.Infrastructure/Updates/ReleaseKeys.cs`), distributed through a channel users can verify.
  3. Stop publishing manifests signed with the old key.
- The public key is in `ReleaseKeys.cs`; changing it changes which updates the app trusts.

## Code signing (blocker for public distribution)

The binaries and installer are **not Authenticode-signed**, because no code-signing certificate is available in this environment. Windows SmartScreen will show "Windows protected your PC" on first run, and users must choose *More info → Run anyway*. Personal use on your own computer is unaffected. Before distributing to others:
1. Obtain an OV/EV code-signing certificate, or use Azure Trusted Signing.
2. Pack with `--signParams "/fd sha256 /tr http://timestamp.digicert.com /td sha256 /f cert.pfx /p ..."` (or `--azureTrustedSignFile`).
3. Verify with `signtool verify /pa /v artifacts\releases\BerthPaisaApp-win-Setup.exe`.

## Upgrade and data compatibility

- Upgrades replace only the program folder. Data is untouched.
- The first unlock after an upgrade makes a verified checkpoint before any schema migration, and checks integrity afterwards.
- Installing an **older** version over a newer one is possible (Velopack allows it). The older app then **refuses** to open a workspace whose schema is newer, rather than modifying it. Reinstall the newer version to continue.
