#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-0.1.0}"
RUNTIME="${2:-linux-x64}"
REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DIST_DIR="$REPO_ROOT/artifacts/linux"
APPDIR="$DIST_DIR/ManagerProfile.AppDir"
NODE_PUBLISH="$DIST_DIR/node-$RUNTIME"
TAR_PATH="$DIST_DIR/ManagerProfile-$VERSION-$RUNTIME.tar.gz"
APPIMAGE_PATH="$DIST_DIR/ManagerProfile-$VERSION-$RUNTIME.AppImage"

echo "==> Publishing ManagerProfile.Desktop ($RUNTIME, self-contained, Release)..."
rm -rf "$APPDIR" "$NODE_PUBLISH"
mkdir -p "$APPDIR/usr/bin" "$APPDIR/usr/share/applications" "$APPDIR/usr/share/icons/hicolor/scalable/apps" "$NODE_PUBLISH"

dotnet publish "$REPO_ROOT/src/ManagerProfile.Desktop/ManagerProfile.Desktop.csproj" \
    -c Release -r "$RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -o "$APPDIR/usr/bin"

echo "==> Publishing ManagerProfile.Node ($RUNTIME, self-contained, Release)..."
dotnet publish "$REPO_ROOT/src/ManagerProfile.Node/ManagerProfile.Node.csproj" \
    -c Release -r "$RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -o "$NODE_PUBLISH"

chmod +x "$APPDIR/usr/bin/ManagerProfile.Desktop" "$NODE_PUBLISH/ManagerProfile.Node"
cp "$REPO_ROOT/packaging/linux/AppRun" "$APPDIR/AppRun"
chmod +x "$APPDIR/AppRun"
cp "$REPO_ROOT/packaging/linux/manager-profile.desktop" "$APPDIR/manager-profile.desktop"
cp "$REPO_ROOT/packaging/linux/manager-profile.desktop" "$APPDIR/usr/share/applications/manager-profile.desktop"
cp "$REPO_ROOT/packaging/linux/manager-profile.svg" "$APPDIR/manager-profile.svg"
cp "$REPO_ROOT/packaging/linux/manager-profile.svg" "$APPDIR/usr/share/icons/hicolor/scalable/apps/manager-profile.svg"

if command -v appimagetool >/dev/null 2>&1; then
    echo "==> Building AppImage: $APPIMAGE_PATH"
    ARCH=x86_64 appimagetool "$APPDIR" "$APPIMAGE_PATH"
else
    echo "WARN: appimagetool not found; creating tar.gz bundle at $TAR_PATH"
fi

echo "==> Creating tar.gz bundle (Desktop + Node): $TAR_PATH"
tar -C "$DIST_DIR" -czf "$TAR_PATH" "ManagerProfile.AppDir" "node-$RUNTIME"
echo "==> Done! Artifacts in $DIST_DIR"
