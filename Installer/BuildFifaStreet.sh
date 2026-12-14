#!/usr/bin/env bash
set -euo pipefail

# Native macOS source build script for ReStreet (FIFA Street 2012 via ReXGlue + MoltenVK).
# Usage:
#   ./Installer/BuildFifaStreet.sh --iso /path/to/FIFA_Street.iso --output ~/Games/ReStreet
#   ./Installer/BuildFifaStreet.sh --game-data /path/to/GameData --output ~/Games/ReStreet

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
TEMPLATE_DIR="$SCRIPT_DIR/recomp-template"
REXGLUE_COMMIT="c94f5ebdcb3c9d1a460ca48e04f9758448f8d518"

# GUI .app bundles launched from Finder inherit a minimal PATH without Homebrew.
export PATH="/opt/homebrew/bin:/usr/local/bin:$PATH"

# Keep mutable SDK/build artifacts outside read-only .app bundles.
if [[ "$REPO_ROOT" == *".app/Contents/"* ]] || [[ ! -w "$REPO_ROOT" ]]; then
    WORK_HOME="${RESTREET_WORK_DIR:-$HOME/Library/Application Support/ReStreet/work}"
else
    WORK_HOME="${RESTREET_WORK_DIR:-$REPO_ROOT}"
fi
mkdir -p "$WORK_HOME"

ISO_PATH=""
GAME_DATA=""
OUTPUT_DIR=""
WORKSPACE=""
ARCH=""
JOBS=""
ONLINE_NAME=""
ONLINE_SERVER="restreet-pt.duckdns.org"
SKIP_SDK_BUILD=0
REBUILD_SDK=0

usage() {
    cat <<EOF
Usage: $0 (--iso <path> | --game-data <path>) --output <dir> [options]

Options:
  --iso <path>         Path to your FIFA Street (2012) Xbox 360 ISO
  --game-data <path>   Path to already-extracted GameData (contains default.xex)
  --output <dir>       Install output directory (creates Binaries/ and Game/)
  --workspace <dir>    Reuse/resume an existing CMake build workspace
  --arch <arm64|amd64> Target architecture (default: auto-detect)
  --jobs <n>           Parallel build jobs (default: 4)
  --skip-sdk-build     Reuse existing ReXGlue SDK install if present (default when installed)
  --rebuild-sdk        Force rebuilding the ReXGlue SDK
  --online-name <name> Configure online.json with this player name (3-15 chars)
  --online-server <ip> Online server host (default: restreet-pt.duckdns.org)
  -h, --help           Show this help
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --iso) ISO_PATH="$2"; shift 2 ;;
        --game-data) GAME_DATA="$2"; shift 2 ;;
        --output) OUTPUT_DIR="$2"; shift 2 ;;
        --workspace) WORKSPACE="$2"; shift 2 ;;
        --arch) ARCH="$2"; shift 2 ;;
        --jobs) JOBS="$2"; shift 2 ;;
        --skip-sdk-build) SKIP_SDK_BUILD=1; shift ;;
        --rebuild-sdk) REBUILD_SDK=1; shift ;;
        --online-name) ONLINE_NAME="$2"; shift 2 ;;
        --online-server) ONLINE_SERVER="$2"; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "ERROR: Unknown option: $1" >&2; usage; exit 1 ;;
    esac
done

if [[ -z "$OUTPUT_DIR" ]] || [[ -z "$ISO_PATH" && -z "$GAME_DATA" ]]; then
    usage
    exit 1
fi

if [[ -z "$ARCH" ]]; then
    case "$(uname -m)" in
        arm64|aarch64) ARCH="arm64" ;;
        x86_64|amd64) ARCH="amd64" ;;
        *) echo "ERROR: Unsupported architecture: $(uname -m)" >&2; exit 1 ;;
    esac
fi

if [[ -z "$JOBS" ]]; then
    NCPU="$(sysctl -n hw.ncpu 2>/dev/null || echo 4)"
    MEM_BYTES="$(sysctl -n hw.memsize 2>/dev/null || echo 17179869184)"
    if [[ "$MEM_BYTES" -le 8589934592 ]]; then
        JOBS=2
    else
        JOBS=$(( NCPU > 4 ? 4 : NCPU ))
    fi
fi

for tool in git cmake ninja clang clang++; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "ERROR: Required tool '$tool' not found. Install Xcode Command Line Tools and 'brew install cmake ninja'." >&2
        exit 1
    fi
done

PLATFORM="mac-$ARCH"
CMAKE_PRESET="${PLATFORM}-release"
REXGLUE_DIR="${REXSDK_DIR:-$WORK_HOME/ReXGlue}"
SDK_INSTALL_DIR="$REXGLUE_DIR/out/install/$PLATFORM"

mkdir -p "$OUTPUT_DIR"
OUTPUT_DIR="$(cd "$OUTPUT_DIR" && pwd)"
BINARIES_DIR="$OUTPUT_DIR/Binaries"
GAME_OUT_DIR="$OUTPUT_DIR/Game"

echo "[5%] Checking input game files..."
if [[ -n "$ISO_PATH" ]]; then
    if [[ ! -f "$ISO_PATH" ]]; then
        echo "ERROR: ISO not found: $ISO_PATH" >&2
        exit 1
    fi
    EXTRACT_XISO="$SCRIPT_DIR/tools/extract-xiso"
    if [[ ! -x "$EXTRACT_XISO" ]]; then
        EXTRACT_XISO="$WORK_HOME/tools/extract-xiso"
    fi
    if [[ ! -x "$EXTRACT_XISO" ]]; then
        EXTRACT_XISO="$(command -v extract-xiso || true)"
    fi
    if [[ -z "$EXTRACT_XISO" ]]; then
        echo "[8%] Building extract-xiso for macOS..."
        XISO_SRC="$WORK_HOME/build/extract-xiso-src"
        XISO_BUILD="$WORK_HOME/build/extract-xiso-build"
        if [[ ! -d "$XISO_SRC/.git" ]]; then
            git clone --depth 1 https://github.com/XboxDev/extract-xiso.git "$XISO_SRC"
        fi
        cmake -S "$XISO_SRC" -B "$XISO_BUILD" -G Ninja -DCMAKE_BUILD_TYPE=Release -Wno-author -Wno-deprecated
        cmake --build "$XISO_BUILD" --parallel "$JOBS"
        TOOLS_DEST="$WORK_HOME/tools"
        if [[ -w "$SCRIPT_DIR" ]]; then
            TOOLS_DEST="$SCRIPT_DIR/tools"
        fi
        mkdir -p "$TOOLS_DEST"
        cp "$XISO_BUILD/extract-xiso" "$TOOLS_DEST/extract-xiso"
        chmod +x "$TOOLS_DEST/extract-xiso"
        EXTRACT_XISO="$TOOLS_DEST/extract-xiso"
    fi
    echo "[12%] Verifying ISO contents..."
    ISO_LIST="$("$EXTRACT_XISO" -l "$ISO_PATH" 2>&1 || true)"
    if printf '%s\n' "$ISO_LIST" | grep -qiE '(^|/)default\.xbe\b' && ! printf '%s\n' "$ISO_LIST" | grep -qiE '(^|/)default\.xex\b'; then
        echo "ERROR: Found default.xbe (Original Xbox game). ReStreet requires the Xbox 360 ISO of FIFA Street (2012) containing default.xex." >&2
        exit 1
    fi
    echo "[15%] Extracting Xbox 360 ISO to $GAME_OUT_DIR..."
    mkdir -p "$GAME_OUT_DIR"
    "$EXTRACT_XISO" -x -d "$GAME_OUT_DIR" "$ISO_PATH"
    GAME_DATA="$GAME_OUT_DIR"
else
    GAME_DATA="$(cd "$GAME_DATA" && pwd)"
    if [[ "$GAME_DATA" != "$GAME_OUT_DIR" ]]; then
        echo "[15%] Copying GameData..."
        mkdir -p "$GAME_OUT_DIR"
        cp -Rn "$GAME_DATA/"* "$GAME_OUT_DIR/" || true
        GAME_DATA="$GAME_OUT_DIR"
    fi
fi

if [[ ! -f "$GAME_DATA/default.xex" && -f "$GAME_DATA/default.xbe" ]]; then
    echo "ERROR: Found default.xbe (Original Xbox game). ReStreet requires the Xbox 360 ISO of FIFA Street (2012) containing default.xex." >&2
    exit 1
fi

for required in \
    "$GAME_DATA/default.xex" \
    "$GAME_DATA/fifadllzf.xex.dll" \
    "$GAME_DATA/dlc/dlc_FootballCompEng/dlc/FootballCompEng/FootballCompEngzf.xex.dll"; do
    if [[ ! -f "$required" ]]; then
        echo "ERROR: Required game file missing: $required" >&2
        exit 1
    fi
done

echo "[25%] Checking ReXGlue SDK ($PLATFORM)..."
if [[ ! -d "$REXGLUE_DIR/.git" ]]; then
    echo "[26%] Cloning ReXGlue SDK..."
    rm -rf "$REXGLUE_DIR"
    git clone https://github.com/rexglue/rexglue-sdk.git "$REXGLUE_DIR"
fi

if [[ "$(git -C "$REXGLUE_DIR" rev-parse HEAD 2>/dev/null || true)" != "$REXGLUE_COMMIT" ]]; then
    echo "[27%] Checking out pinned ReXGlue commit..."
    git -C "$REXGLUE_DIR" checkout --force "$REXGLUE_COMMIT"
fi

if [[ ! -e "$REXGLUE_DIR/thirdparty/moltenvk/.git" ]] || [[ ! -e "$REXGLUE_DIR/thirdparty/sdl3/.git" ]]; then
    echo "[28%] Initializing ReXGlue submodules..."
    git -C "$REXGLUE_DIR" submodule update --init --recursive
fi

if ! git -C "$REXGLUE_DIR" apply --reverse --check "$REPO_ROOT/patches/rexglue-local-changes.patch" >/dev/null 2>&1; then
    echo "[30%] Applying ReXGlue macOS/project patch..."
    git -C "$REXGLUE_DIR" apply --whitespace=nowarn "$REPO_ROOT/patches/rexglue-local-changes.patch"
fi

if [[ "$REBUILD_SDK" -eq 1 || ! -x "$SDK_INSTALL_DIR/bin/rexglue" || ! -f "$SDK_INSTALL_DIR/lib/librexruntime.dylib" ]]; then
    if [[ "$SKIP_SDK_BUILD" -eq 0 || ! -x "$SDK_INSTALL_DIR/bin/rexglue" ]]; then
        echo "[32%] Building ReXGlue SDK for $PLATFORM..."
        cmake -S "$REXGLUE_DIR" --preset "$PLATFORM" -Wno-author -Wno-deprecated
        cmake --build "$REXGLUE_DIR/out/build/$PLATFORM" --config Release --parallel "$JOBS"
        cmake --install "$REXGLUE_DIR/out/build/$PLATFORM" --config Release
    fi
fi

REXGLUE_BIN="$SDK_INSTALL_DIR/bin/rexglue"
if [[ ! -x "$REXGLUE_BIN" ]]; then
    REXGLUE_BIN="$REXGLUE_DIR/out/$PLATFORM/Release/rexglue"
fi
if [[ ! -x "$REXGLUE_BIN" ]]; then
    echo "ERROR: ReXGlue code generator not found after build." >&2
    exit 1
fi

if [[ -z "$WORKSPACE" ]]; then
    WORKSPACE="$WORK_HOME/build/mac-recomp-$ARCH"
fi
WORK_PROJECT="$WORKSPACE/FifaStreetRex"
mkdir -p "$WORK_PROJECT"

echo "[35%] Preparing recompilation project..."
rsync -a --exclude 'fifastreet_manifest.toml' --exclude 'generated/default/*' \
    --exclude 'generated/fifadllzf_xex/*' --exclude 'generated/FootballCompEngzf_xex/*' \
    "$TEMPLATE_DIR/" "$WORK_PROJECT/"

cat > "$WORK_PROJECT/fifastreet_manifest.toml" <<EOF
[project]
name = "fifastreet"
sdk_version = "0.10.0"
game_root = "$GAME_DATA"

[entrypoint]
file_path = "$GAME_DATA/default.xex"
out_directory_path = "generated/default"
includes = []

[[modules]]
guest_path = "game:\\\\fifadllzf.xex.dll"
file_path = "$GAME_DATA/fifadllzf.xex.dll"
out_directory_path = "generated/fifadllzf_xex"
includes = ["config/fifadllzf_overrides.toml"]

[[modules]]
guest_path = "game:\\\\FootballCompEngzf.xex.dll"
file_path = "$GAME_DATA/dlc/dlc_FootballCompEng/dlc/FootballCompEng/FootballCompEngzf.xex.dll"
out_directory_path = "generated/FootballCompEngzf_xex"
includes = ["config/footballcompeng_overrides.toml"]
EOF

echo "[45%] Running ReXGlue code generation..."
(cd "$WORK_PROJECT" && "$REXGLUE_BIN" --log-file "$WORKSPACE/codegen.log" codegen "$WORK_PROJECT/fifastreet_manifest.toml")
touch "$WORK_PROJECT/generated/default/codegen.build.stamp"

echo "[60%] Configuring CMake ($CMAKE_PRESET)..."
cmake -S "$WORK_PROJECT" --preset "$CMAKE_PRESET" -DCMAKE_PREFIX_PATH="$SDK_INSTALL_DIR" -Wno-author -Wno-deprecated

echo "[70%] Compiling FIFA Street native macOS binaries..."
cmake --build "$WORK_PROJECT/out/build/$CMAKE_PRESET" --parallel "$JOBS"

BUILD_OUT="$WORK_PROJECT/out/build/$CMAKE_PRESET"
if [[ ! -f "$BUILD_OUT/fifastreet" ]]; then
    echo "ERROR: Expected build artifact missing: $BUILD_OUT/fifastreet" >&2
    exit 1
fi
for mod in fifastreet_fifadllzf_xex fifastreet_FootballCompEngzf_xex; do
    if [[ ! -f "$BUILD_OUT/lib${mod}.dylib" && ! -f "$BUILD_OUT/${mod}.dylib" ]]; then
        echo "ERROR: Expected guest module missing: $BUILD_OUT/lib${mod}.dylib" >&2
        exit 1
    fi
done

echo "[92%] Installing macOS binaries into $BINARIES_DIR..."
mkdir -p "$BINARIES_DIR/Backends/Vulkan"
rm -f "$BINARIES_DIR/fifastreet" "$BINARIES_DIR/"*.dylib "$BINARIES_DIR/Backends/Vulkan/"*.dylib
cp -f "$BUILD_OUT/fifastreet" "$BINARIES_DIR/fifastreet"
chmod +x "$BINARIES_DIR/fifastreet"
cp -f "$BUILD_OUT/"*.dylib "$BINARIES_DIR/"

for lib in librexruntime.dylib librexgpu-xenos.dylib libTracyClient.dylib libvulkan.1.dylib libMoltenVK.dylib; do
    if [[ -f "$SDK_INSTALL_DIR/lib/$lib" ]]; then
        cp -f "$SDK_INSTALL_DIR/lib/$lib" "$BINARIES_DIR/$lib"
        cp -f "$SDK_INSTALL_DIR/lib/$lib" "$BINARIES_DIR/Backends/Vulkan/$lib"
    fi
done
codesign --force --sign - "$BINARIES_DIR/fifastreet" "$BINARIES_DIR/"*.dylib "$BINARIES_DIR/Backends/Vulkan/"*.dylib 2>/dev/null || true

if [[ -d "$BUILD_OUT/vulkan" ]]; then
    mkdir -p "$BINARIES_DIR/vulkan"
    cp -R "$BUILD_OUT/vulkan/"* "$BINARIES_DIR/vulkan/"
elif [[ -f "$SDK_INSTALL_DIR/share/vulkan/icd.d/MoltenVK_icd.json" ]]; then
    mkdir -p "$BINARIES_DIR/vulkan/lib" "$BINARIES_DIR/vulkan/share/vulkan/icd.d"
    cp -f "$SDK_INSTALL_DIR/lib/libvulkan.1.dylib" "$BINARIES_DIR/vulkan/lib/libvulkan.1.dylib"
    cp -f "$SDK_INSTALL_DIR/lib/libMoltenVK.dylib" "$BINARIES_DIR/vulkan/lib/libMoltenVK.dylib"
    cp -f "$SDK_INSTALL_DIR/share/vulkan/icd.d/MoltenVK_icd.json" "$BINARIES_DIR/vulkan/share/vulkan/icd.d/MoltenVK_icd.json"
fi

if [[ ! -f "$BINARIES_DIR/fifastreet.toml" ]]; then
    cp "$SCRIPT_DIR/payload/Game/fifastreet.toml" "$BINARIES_DIR/fifastreet.toml"
fi

if [[ -n "$ONLINE_NAME" ]]; then
    python3 - "$OUTPUT_DIR/online.json" "$BINARIES_DIR/online.json" "$ONLINE_SERVER" "$ONLINE_NAME" <<'PY'
import json, os, re, secrets, sys
root_json, bin_json, server, name = sys.argv[1:5]
name = name.strip()
if not re.match(r"^[A-Za-z0-9][A-Za-z0-9 _-]{1,13}[A-Za-z0-9_-]\Z", name):
    raise SystemExit("ERROR: --online-name must be 3 to 15 letters, numbers, spaces, _ or -.")
key = secrets.token_hex(16)
for path in (root_json, bin_json):
    data = {}
    if os.path.isfile(path):
        try:
            data = json.load(open(path, "r", encoding="utf-8"))
        except Exception:
            data = {}
        key = data.get("key") or key
    data["server"] = server
    data["name"] = name
    data["key"] = key
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
PY
fi

echo "[96%] Build complete: $OUTPUT_DIR"
