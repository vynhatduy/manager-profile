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

if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]]; then
    echo "ERROR: Invalid SemVer version '$VERSION' (expected e.g. 1.0.0 or 1.0.0-beta.1)" >&2
    exit 1
fi

RELEASE_DIR="$REPO_ROOT/dist/release"
STAGING_DIR="$REPO_ROOT/dist/staging"
WIN_RUNTIME="win-x64"
WIN_STAGING="$STAGING_DIR/$WIN_RUNTIME"
WIN_DESKTOP_DIR="$WIN_STAGING/desktop"
WIN_NODE_DIR="$WIN_STAGING/node"
WIN_BUNDLE_DIR="$STAGING_DIR/$WIN_RUNTIME-bundle"
WIN_ZIP_PATH="$RELEASE_DIR/ManagerProfile-v${VERSION}-${WIN_RUNTIME}-portable.zip"
CHECKSUMS_PATH="$RELEASE_DIR/SHA256SUMS.txt"

cleanup_staging() {
    rm -rf "$WIN_STAGING" "$WIN_BUNDLE_DIR"
    rmdir "$STAGING_DIR" 2>/dev/null || true
}
trap cleanup_staging EXIT

echo "============================================================"
echo " ManagerProfile Release Packaging (v${VERSION})"
echo " Targets: linux-x64, ${WIN_RUNTIME}"
echo " Output : $RELEASE_DIR"
echo "============================================================"

rm -rf "$RELEASE_DIR" "$STAGING_DIR"
mkdir -p "$RELEASE_DIR" "$WIN_DESKTOP_DIR" "$WIN_NODE_DIR" "$WIN_BUNDLE_DIR"

echo ""
echo "==> [1/3] Packaging Linux (linux-x64)..."
bash "$REPO_ROOT/scripts/package-linux.sh" "$VERSION" "linux-x64"

echo ""
echo "==> [2/3] Packaging Windows (${WIN_RUNTIME})..."
HOST_OS="$(uname -s 2>/dev/null || echo unknown)"
case "$HOST_OS" in
    MINGW*|CYGWIN*|MSYS*|Windows_NT)
        WIN_R2R="true"
        ;;
    *)
        WIN_R2R="false"
        echo "WARN: Cross-compiling ${WIN_RUNTIME} on host '$HOST_OS'; passing -p:PublishReadyToRun=false"
        echo "      (.NET 8 crossgen2 does not support Linux->Windows ReadyToRun)."
        echo "      GitHub Actions windows-latest builds ${WIN_RUNTIME} natively with PublishReadyToRun=true."
        ;;
esac

echo "==> Publishing ManagerProfile.Desktop (${WIN_RUNTIME}, self-contained, Release, R2R=${WIN_R2R})..."
dotnet publish "$REPO_ROOT/src/ManagerProfile.Desktop/ManagerProfile.Desktop.csproj" \
    -c Release -r "$WIN_RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:PublishReadyToRun="$WIN_R2R" \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o "$WIN_DESKTOP_DIR"

echo "==> Publishing ManagerProfile.Node (${WIN_RUNTIME}, self-contained, Release, R2R=${WIN_R2R})..."
dotnet publish "$REPO_ROOT/src/ManagerProfile.Node/ManagerProfile.Node.csproj" \
    -c Release -r "$WIN_RUNTIME" --self-contained true \
    -p:Version="$VERSION" \
    -p:PublishSingleFile=false \
    -p:PublishReadyToRun="$WIN_R2R" \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o "$WIN_NODE_DIR"

echo "==> Staging Windows portable bundle..."
mkdir -p "$WIN_BUNDLE_DIR/desktop" "$WIN_BUNDLE_DIR/node"
cp -a "$WIN_DESKTOP_DIR/." "$WIN_BUNDLE_DIR/desktop/"
cp -a "$WIN_NODE_DIR/." "$WIN_BUNDLE_DIR/node/"
cp "$REPO_ROOT/README.vi.md" "$WIN_BUNDLE_DIR/README.vi.md"

echo "==> Creating Windows portable ZIP: $WIN_ZIP_PATH"
rm -f "$WIN_ZIP_PATH"
if command -v zip >/dev/null 2>&1; then
    (cd "$WIN_BUNDLE_DIR" && zip -r -9 -q "$WIN_ZIP_PATH" .)
elif command -v python3 >/dev/null 2>&1; then
    python3 - "$WIN_BUNDLE_DIR" "$WIN_ZIP_PATH" <<'PYEOF'
import os
import sys
import zipfile

src_dir, out_zip = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for root, dirs, files in os.walk(src_dir):
        dirs.sort()
        for name in sorted(files):
            full_path = os.path.join(root, name)
            rel_path = os.path.relpath(full_path, src_dir).replace(os.sep, "/")
            zf.write(full_path, rel_path)
PYEOF
else
    echo "ERROR: Neither 'zip' nor 'python3' is available to create $WIN_ZIP_PATH." >&2
    echo "       Install 'zip' or rebuild the Docker image: docker compose build dotnet" >&2
    exit 1
fi

echo ""
echo "==> [3/3] Generating SHA256SUMS.txt..."
rm -f "$CHECKSUMS_PATH"
(
    cd "$RELEASE_DIR"
    find . -maxdepth 1 -type f ! -name 'SHA256SUMS.txt' -printf '%f\n' | sort | while IFS= read -r file; do
        sha256sum -- "$file"
    done > "$CHECKSUMS_PATH"
)

echo ""
echo "==> Release packaging complete! Artifacts in $RELEASE_DIR:"
ls -lh "$RELEASE_DIR"
echo ""
echo "==> SHA256SUMS.txt:"
cat "$CHECKSUMS_PATH"
