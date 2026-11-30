#!/usr/bin/env bash
# BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
#
# Builds BerthPaisa.app and a drag-to-Applications .dmg for one macOS architecture.
# Runs on macOS (GitHub Actions macos runner or a Mac with the .NET 10 SDK).
#
#   build/macos/package-macos.sh osx-arm64     # Apple Silicon
#   build/macos/package-macos.sh osx-x64       # Intel
#
# Output: artifacts/macos/BerthPaisa-<version>-<arch>.dmg
# The app is ad-hoc signed only (no Apple Developer ID), so macOS asks the user to confirm the first launch.
set -euo pipefail

RID="${1:?usage: package-macos.sh osx-arm64|osx-x64}"
case "$RID" in osx-arm64) ARCH=arm64 ;; osx-x64) ARCH=x64 ;; *) echo "Unsupported RID: $RID" >&2; exit 1 ;; esac

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$ROOT"

# Identity comes from Branding.props, the single source of truth.
brand() { sed -n "s:.*<$1>\(.*\)</$1>.*:\1:p" Branding.props | head -n1; }
NAME="$(brand BrandAppName)"
VERSION="$(brand BrandVersion)"
COPYRIGHT="$(brand BrandCopyrightNotice)"
BUNDLE_ID="com.vp.berthpaisa"

OUT="artifacts/macos"
PUBLISH="$OUT/publish-$ARCH"
APP="$OUT/$ARCH/$NAME.app"
rm -rf "$PUBLISH" "$OUT/$ARCH"
mkdir -p "$OUT"

echo "==> Publishing $NAME $VERSION for $RID"
dotnet publish src/BerthPaisa.App/BerthPaisa.App.csproj -c Release -r "$RID" --self-contained true \
  -p:BpPlatform=portable -p:UseAppHost=true -o "$PUBLISH"

echo "==> Assembling $APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISH/." "$APP/Contents/MacOS/"
chmod +x "$APP/Contents/MacOS/BerthPaisa"

sed -e "s|@NAME@|$NAME|g" -e "s|@VERSION@|$VERSION|g" -e "s|@BUNDLE_ID@|$BUNDLE_ID|g" -e "s|@COPYRIGHT@|$COPYRIGHT|g" \
  build/macos/Info.plist.template > "$APP/Contents/Info.plist"
plutil -lint "$APP/Contents/Info.plist"

iconutil -c icns build/macos/BerthPaisa.iconset -o "$APP/Contents/Resources/BerthPaisa.icns"

echo "==> Ad-hoc signing (no Developer ID)"
codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict "$APP"

echo "==> Building disk image"
STAGE="$OUT/dmg-$ARCH"
rm -rf "$STAGE"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
DMG="$OUT/$NAME-$VERSION-$ARCH.dmg"
rm -f "$DMG"
hdiutil create -volname "$NAME" -srcfolder "$STAGE" -ov -format UDZO "$DMG"
rm -rf "$STAGE"

echo "==> Built $DMG"
