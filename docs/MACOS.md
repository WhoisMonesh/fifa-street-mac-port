# ReStreet on macOS (Apple Silicon & Intel)

ReStreet supports macOS in two ways:

1. **Standalone single-click app (`ReStreet.app`):** Download `ReStreet-macOS-osx-arm64.dmg` (Apple Silicon) or `ReStreet-macOS-osx-arm64.zip` / `ReStreet-macOS-osx-x64.zip` from [GitHub Releases](https://github.com/WhoisMonesh/fifa-street-mac-port/releases/latest), drag `ReStreet.app` to Applications (or double-click it directly), and pick your **Xbox 360 *FIFA Street* (2012)** ISO.
2. **Source build (`BuildFifaStreet.sh`):** Compiles ReXGlue (`rexglue` codegen + `librexruntime.dylib` + `librexgpu-xenos.dylib` + MoltenVK) and recompiles your Xbox 360 ISO into native `arm64` / `x86_64` Mach-O binaries (`Binaries/fifastreet` + `.dylib` modules). CrossOver / Whisky / Wine fallback is also supported.

## Prerequisites (Native macOS build)

- macOS 14+ (Apple Silicon `arm64` or Intel `x86_64`)
- Xcode Command Line Tools (`xcode-select --install`)
- Homebrew tools:
  ```bash
  brew install cmake ninja
  ```
- Optional (to build/run the native macOS launcher from source):
  ```bash
  brew install dotnet@8
  ```
- Your own legal **FIFA Street (2012) Xbox 360 ISO** (or already-extracted `GameData` containing `default.xex`, `fifadllzf.xex.dll`, and `dlc/dlc_FootballCompEng/dlc/FootballCompEng/FootballCompEngzf.xex.dll`).

## Quick build from source

From the repository root:

```bash
./Installer/BuildFifaStreet.sh \
  --iso ~/Downloads/FIFA_Street_2012.iso \
  --output ~/Games/ReStreet
```

Or if you already extracted your ISO to `GameData`:

```bash
./Installer/BuildFifaStreet.sh \
  --game-data /path/to/GameData \
  --output ~/Games/ReStreet
```

The script automatically:
1. Clones and patches `ReXGlue` (`c94f5ebdcb3c9d1a460ca48e04f9758448f8d518` + `patches/rexglue-local-changes.patch`) if not already present.
2. Builds the ReXGlue SDK, `rexglue` codegen tool, Vulkan loader, and MoltenVK (`mac-arm64` or `mac-amd64`).
3. Builds `XboxDev/extract-xiso` for macOS if `--iso` is supplied and `extract-xiso` is not yet in `Installer/tools/`.
4. Generates C++ sources for `default.xex`, `fifadllzf.xex.dll`, and `FootballCompEngzf.xex.dll`, compiles them natively, and stages `Binaries/` + `Game/` in your output folder.

## Building and running the native macOS Launcher

```bash
dotnet publish Launcher/FifaStreetLauncher.macOS/FifaStreetLauncher.macOS.csproj \
  -c Release -r osx-arm64 --self-contained true -o dist/macOS
```

(Use `-r osx-x64` on Intel Macs.)

Run `./dist/macOS/restreet-launcher --root ~/Games/ReStreet` (or copy `dist/macOS` into `~/Games/ReStreet/macOS` and launch `./restreet-launcher`).

- Uses **WKWebView** (`Photino.NET`) natively, or `RESTREET_BROWSER_UI=1` to open in your default browser.
- Detects macOS display resolutions, refresh rates, and GPU via `system_profiler SPDisplaysDataType`.
- Creates `~/Applications/ReStreet.app` via the launcher shortcut button or during first-run setup.
- Passes `--play` for direct headless launch with saved settings.
