# BerthPaisa on macOS

Created by Berth and VP · © VP 2026. All Rights Reserved.

## How the Mac version is built

The Mac app is built by GitHub Actions on GitHub-hosted Macs (`.github/workflows/macos.yml`). No Mac is needed to produce it.

1. Every push to `main` (or a manual run from the **Actions** tab → **macOS build** → **Run workflow**):
   - runs the domain and infrastructure tests on macOS;
   - builds `BerthPaisa-<version>-arm64.dmg` (Apple Silicon) and `BerthPaisa-<version>-x64.dmg` (Intel).
   Download them from the workflow run page under **Artifacts** (GitHub delivers each as a .zip containing the .dmg).
2. Pushing a tag such as `v0.1.0` also attaches both .dmg files to a **draft** GitHub Release, which you review and publish.

The version comes from `BrandVersion` in `Branding.props`.

Locally on a Mac with the .NET 10 SDK: `bash build/macos/package-macos.sh osx-arm64` (or `osx-x64`).

## Installing (unsigned build)

The app is ad-hoc signed only. It has no Apple Developer ID signature or notarization, so macOS blocks the first launch:

1. Open the .dmg and drag **BerthPaisa** to **Applications**.
2. Open it once. macOS says it can't verify the developer. Click **Done**.
3. Open **System Settings → Privacy & Security**, scroll to the message about BerthPaisa, and click **Open Anyway**. Confirm with your password.

After that it opens normally. To remove the warning entirely, sign and notarize with an Apple Developer ID ($99/year). That's a future step: the workflow would add `codesign` with the Developer ID certificate and `xcrun notarytool`, using GitHub secrets.

## Differences from Windows

| Feature | Windows | macOS (this build) |
|---|---|---|
| Unlock with password / recovery key | Yes | Yes |
| Biometric unlock | Windows Hello | Not yet. Planned: Touch ID through the Keychain, using the same `IDeviceKeyProtector` interface |
| Keyboard shortcuts | Ctrl+… | ⌘+… |
| Data location | `%LOCALAPPDATA%\BerthPaisa\Data` | `~/Library/Application Support/BerthPaisa/Data` |
| Workspaces and backups | Same encrypted formats | Same encrypted formats: a backup made on one restores on the other |
| In-app updates | Velopack + signed manifest | Not enabled. Install new .dmg builds manually |
| Hide from screenshots | Yes | Not available |

Not yet verified on a physical Mac: the UI tests in `tests/BerthPaisa.App.Tests` target Windows, so the CI workflow runs only the domain and infrastructure tests on macOS. Launch-test the first .dmg by hand.
