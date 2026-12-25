#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PROPS_FILE="$REPO_ROOT/Directory.Build.props"

read_props_version() {
    if [ -f "$PROPS_FILE" ]; then
        sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$PROPS_FILE" | head -n 1 | tr -d '[:space:]'
    fi
}

RAW_VERSION="${1:-${VERSION:-$(read_props_version)}}"
RAW_VERSION="${RAW_VERSION:-1.0.0}"
VERSION="${RAW_VERSION#v}"
RUNTIME="${2:-linux-x64}"

if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]]; then
    echo "ERROR: Invalid SemVer version '$VERSION' (expected e.g. 1.0.0 or 1.0.0-beta.1)" >&2
    exit 1
fi

case "$RUNTIME" in
    linux-x64)   APPIMAGE_ARCH="x86_64" ;;
    linux-arm64) APPIMAGE_ARCH="aarch64" ;;
    *)           APPIMAGE_ARCH="$(uname -m)" ;;
esac

RELEASE_DIR="${DIST_RELEASE_DIR:-$REPO_ROOT/dist/release}"
STAGING_ROOT="${DIST_STAGING_DIR:-$REPO_ROOT/dist/staging}"
STAGING_DIR="$STAGING_ROOT/$RUNTIME"
DESKTOP_PUBLISH="$STAGING_DIR/desktop"
NODE_PUBLISH="$STAGING_DIR/node"
BUNDLE_NAME="ManagerProfile-v${VERSION}-${RUNTIME}"
BUNDLE_PARENT="$STAGING_DIR/bundle"
BUNDLE_DIR="$BUNDLE_PARENT/$BUNDLE_NAME"
APPDIR="$STAGING_DIR/ManagerProfile.AppDir"
TAR_PATH="$RELEASE_DIR/${BUNDLE_NAME}.tar.gz"
APPIMAGE_PATH="$RELEASE_DIR/${BUNDLE_NAME}.AppImage"

cleanup_staging() {
    rm -rf "$STAGING_DIR"
    rmdir "$STAGING_ROOT" 2>/dev/null || true
}
trap cleanup_staging EXIT

echo "==> Publishing ManagerProfile.Desktop ($RUNTIME, self-contained, Release, v$VERSION)..."
rm -rf "$STAGING_DIR"
mkdir -p "$RELEASE_DIR" "$DESKTOP_PUBLISH" "$NODE_PUBLISH" \
    "$BUNDLE_DIR/desktop" "$BUNDLE_DIR/node" "$BUNDLE_DIR/scripts" \
    "$APPDIR/usr/bin" "$APPDIR/usr/share/applications" \
    "$APPDIR/usr/share/icons/hicolor/256x256/apps" \
    "$APPDIR/usr/share/icons/hicolor/scalable/apps"

dotnet publish "$REPO_ROOT/src/ManagerProfile.Desktop/ManagerProfile.Desktop.csproj" \
    -c Release -r "$RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:PublishReadyToRun=true \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o "$DESKTOP_PUBLISH"

echo "==> Publishing ManagerProfile.Node ($RUNTIME, self-contained, Release, v$VERSION)..."
dotnet publish "$REPO_ROOT/src/ManagerProfile.Node/ManagerProfile.Node.csproj" \
    -c Release -r "$RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:PublishReadyToRun=true \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o "$NODE_PUBLISH"

chmod +x "$DESKTOP_PUBLISH/ManagerProfile.Desktop" "$NODE_PUBLISH/ManagerProfile.Node"

echo "==> Staging tar.gz bundle: $BUNDLE_NAME"
cp -a "$DESKTOP_PUBLISH/." "$BUNDLE_DIR/desktop/"
cp -a "$NODE_PUBLISH/." "$BUNDLE_DIR/node/"
cp "$REPO_ROOT/scripts/build-redroid-arm.sh" "$BUNDLE_DIR/scripts/build-redroid-arm.sh"
chmod +x "$BUNDLE_DIR/scripts/build-redroid-arm.sh"
cp "$REPO_ROOT/README.vi.md" "$BUNDLE_DIR/README.vi.md"

cat > "$BUNDLE_DIR/run-manager-profile.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)"
export PATH="$HERE/desktop:$HERE/node:$PATH"
export LD_LIBRARY_PATH="$HERE/desktop:${LD_LIBRARY_PATH:-}"
exec "$HERE/desktop/ManagerProfile.Desktop" "$@"
EOF
chmod +x "$BUNDLE_DIR/run-manager-profile.sh"

echo "==> Creating tar.gz bundle (Desktop + Node + scripts): $TAR_PATH"
rm -f "$TAR_PATH"
tar -C "$BUNDLE_PARENT" -czf "$TAR_PATH" "$BUNDLE_NAME"

echo "==> Staging AppDir for AppImage..."
cp -a "$DESKTOP_PUBLISH/." "$APPDIR/usr/bin/"
chmod +x "$APPDIR/usr/bin/ManagerProfile.Desktop"
cp "$REPO_ROOT/packaging/linux/AppRun" "$APPDIR/AppRun"
chmod +x "$APPDIR/AppRun"
cp "$REPO_ROOT/packaging/linux/manager-profile.desktop" "$APPDIR/manager-profile.desktop"
cp "$REPO_ROOT/packaging/linux/manager-profile.desktop" "$APPDIR/usr/share/applications/manager-profile.desktop"
cp "$REPO_ROOT/src/ManagerProfile.Desktop/Assets/icon-256.png" "$APPDIR/manager-profile.png"
cp "$REPO_ROOT/src/ManagerProfile.Desktop/Assets/icon-256.png" "$APPDIR/usr/share/icons/hicolor/256x256/apps/manager-profile.png"
cp "$REPO_ROOT/packaging/linux/manager-profile.svg" "$APPDIR/usr/share/icons/hicolor/scalable/apps/manager-profile.svg"
ln -sf "manager-profile.png" "$APPDIR/.DirIcon"

if command -v appimagetool >/dev/null 2>&1; then
    echo "==> Building AppImage ($APPIMAGE_ARCH): $APPIMAGE_PATH"
    rm -f "$APPIMAGE_PATH"
    ARCH="$APPIMAGE_ARCH" APPIMAGE_EXTRACT_AND_RUN=1 appimagetool "$APPDIR" "$APPIMAGE_PATH"
    chmod +x "$APPIMAGE_PATH"
else
    echo "WARN: appimagetool not found; skipping AppImage generation (tar.gz created at $TAR_PATH)."
fi

echo "==> Done! Linux artifacts in $RELEASE_DIR"
