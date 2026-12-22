#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-0.1.0}"
RUNTIME="${2:-osx-arm64}" # osx-arm64 or osx-x64
REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DIST_DIR="$REPO_ROOT/artifacts/macos"
PUBLISH_DIR="$DIST_DIR/publish-$RUNTIME"
APP_BUNDLE="$DIST_DIR/ManagerProfile.app"
DMG_PATH="$DIST_DIR/ManagerProfile-$VERSION-$RUNTIME.dmg"

echo "==> Publishing ManagerProfile.Desktop ($RUNTIME, self-contained, Release)..."
rm -rf "$PUBLISH_DIR" "$APP_BUNDLE"
mkdir -p "$PUBLISH_DIR" "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

dotnet publish "$REPO_ROOT/src/ManagerProfile.Desktop/ManagerProfile.Desktop.csproj" \
    -c Release -r "$RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -o "$PUBLISH_DIR"

cp -R "$PUBLISH_DIR/"* "$APP_BUNDLE/Contents/MacOS/"
chmod +x "$APP_BUNDLE/Contents/MacOS/ManagerProfile.Desktop"

sed "s/__VERSION__/$VERSION/g" "$REPO_ROOT/packaging/macos/Info.plist" > "$APP_BUNDLE/Contents/Info.plist"

if command -v hdiutil >/dev/null 2>&1; then
    echo "==> Creating DMG image: $DMG_PATH"
    rm -f "$DMG_PATH"
    hdiutil create -volname "ManagerProfile" -srcfolder "$APP_BUNDLE" -ov -format UDZO "$DMG_PATH"
else
    echo "WARN: hdiutil not found (not running on macOS). App bundle staged at $APP_BUNDLE"
fi

echo "==> Done! Artifacts in $DIST_DIR"
