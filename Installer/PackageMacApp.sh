#!/usr/bin/env bash
set -euo pipefail

# Packages a standalone, single-click ReStreet.app bundle (with embedded native build support)
# as a .zip (and .dmg) ready for GitHub Releases.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

RID="osx-arm64"
OUTPUT_DIR="$REPO_ROOT/dist/release-mac"
VERSION="2.1.4"
CREATE_DMG=1

while [[ $# -gt 0 ]]; do
    case "$1" in
        --rid) RID="$2"; shift 2 ;;
        --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
        --version) VERSION="$2"; shift 2 ;;
        --no-dmg) CREATE_DMG=0; shift ;;
        *) echo "Unknown option: $1" >&2; exit 1 ;;
    esac
done

DOTNET_BIN="${DOTNET_BIN:-$(command -v dotnet || true)}"
if [[ -z "$DOTNET_BIN" && -x "/opt/homebrew/opt/dotnet@8/bin/dotnet" ]]; then
    DOTNET_BIN="/opt/homebrew/opt/dotnet@8/bin/dotnet"
fi
if [[ -z "$DOTNET_BIN" ]]; then
    echo "ERROR: dotnet not found." >&2
    exit 1
fi

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

APP_DIR="$STAGE/ReStreet.app"
CONTENTS="$APP_DIR/Contents"
MACOS="$CONTENTS/MacOS"
RESOURCES="$CONTENTS/Resources"
PORT_RES="$RESOURCES/port"

mkdir -p "$MACOS" "$RESOURCES" "$PORT_RES/Installer" "$PORT_RES/patches" "$OUTPUT_DIR"

echo "Publishing FifaStreetLauncher.macOS ($RID)..."
"$DOTNET_BIN" publish "$REPO_ROOT/Launcher/FifaStreetLauncher.macOS/FifaStreetLauncher.macOS.csproj" \
    -c Release -r "$RID" --self-contained true -o "$MACOS"
rm -f "$MACOS/"*.pdb
chmod +x "$MACOS/restreet-launcher"

echo "Embedding native macOS port assets..."
cp "$REPO_ROOT/Installer/BuildFifaStreet.sh" "$PORT_RES/Installer/BuildFifaStreet.sh"
chmod +x "$PORT_RES/Installer/BuildFifaStreet.sh"
cp -R "$REPO_ROOT/Installer/recomp-template" "$PORT_RES/Installer/recomp-template"
cp -R "$REPO_ROOT/Installer/payload" "$PORT_RES/Installer/payload"
cp "$REPO_ROOT/patches/rexglue-local-changes.patch" "$PORT_RES/patches/rexglue-local-changes.patch"

echo "Generating AppIcon.icns..."
ICONSET="$STAGE/AppIcon.iconset"
mkdir -p "$ICONSET"
BASE_PNG="$STAGE/icon_256.png"
python3 - "$REPO_ROOT/Launcher/FifaStreetLauncher/fifastreet.ico" "$BASE_PNG" <<'PY'
import struct, sys
data = open(sys.argv[1], "rb").read()
count = struct.unpack_from("<H", data, 4)[0]
best_w, best_off, best_size = 0, 0, 0
for i in range(count):
    w, h, _, _, _, _, size, off = struct.unpack_from("<BBBBHHII", data, 6 + i * 16)
    dim = w or 256
    if dim >= best_w:
        best_w, best_off, best_size = dim, off, size
open(sys.argv[2], "wb").write(data[best_off:best_off + best_size])
PY

for size in 16 32 128 256; do
    sips -z "$size" "$size" "$BASE_PNG" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    if [[ "$double" -le 512 ]]; then
        sips -z "$double" "$double" "$BASE_PNG" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
    fi
done
iconutil -c icns "$ICONSET" -o "$RESOURCES/AppIcon.icns"

cat > "$CONTENTS/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key>
  <string>restreet-launcher</string>
  <key>CFBundleIdentifier</key>
  <string>com.restreet.launcher</string>
  <key>CFBundleName</key>
  <string>ReStreet</string>
  <key>CFBundleDisplayName</key>
  <string>ReStreet</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleVersion</key>
  <string>${VERSION}</string>
  <key>CFBundleShortVersionString</key>
  <string>${VERSION}</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

echo "Ad-hoc signing ReStreet.app..."
codesign --force --deep --sign - "$APP_DIR"

ZIP_PATH="$OUTPUT_DIR/ReStreet-macOS-${RID}.zip"
rm -f "$ZIP_PATH"
ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" "$ZIP_PATH"
(cd "$OUTPUT_DIR" && shasum -a 256 "ReStreet-macOS-${RID}.zip" > "ReStreet-macOS-${RID}.zip.sha256")
echo "Created: $ZIP_PATH"

if [[ "$CREATE_DMG" -eq 1 ]]; then
    DMG_STAGE="$STAGE/dmg"
    mkdir -p "$DMG_STAGE"
    cp -R "$APP_DIR" "$DMG_STAGE/ReStreet.app"
    ln -s /Applications "$DMG_STAGE/Applications"
    DMG_PATH="$OUTPUT_DIR/ReStreet-macOS-${RID}.dmg"
    rm -f "$DMG_PATH"
    hdiutil create -volname "ReStreet macOS" -srcfolder "$DMG_STAGE" -ov -format UDZO "$DMG_PATH" >/dev/null
    (cd "$OUTPUT_DIR" && shasum -a 256 "ReStreet-macOS-${RID}.dmg" > "ReStreet-macOS-${RID}.dmg.sha256")
    echo "Created: $DMG_PATH"
fi
