# Build, Packaging & Release Guide

---

## External Workspace Scripts (`../scripts/`)

Developer build, test, verification, packaging, versioning, and cleanup scripts live in the sibling `../scripts/` folder alongside `Project/` (Desktop) and `Project-Andorid/` (Android).

Launch the interactive REPL or run any command one-shot via `../scripts/master_script.ps1` (or `../scripts/master_script.bat`):

| Script / Command | Purpose |
| :--- | :--- |
| `../scripts/master_script.ps1` (`master_script.bat`) | Unified interactive REPL & one-shot dispatcher across Desktop (`d ...`), Android (`a ...`), and shared commands. |
| `../scripts/desktop/verify.ps1` (`d build\|test\|verify\|smoke`) | Builds `Meloberry.sln` (`-m:1`, `Both`/`Debug`/`Release`, `-NoRestore`, `-MinifyWebAssets`), runs `dotnet test --no-build` (`-Target all\|unit\|cli\|gui\|arch`, `-Filter`), checks version sync, and optionally runs the GUI headless smoke test (`-SmokeTest`). `d build` defaults to `Both` and prunes `artifacts/bin/*/release*` afterward (preserving Debug binaries and `artifacts/obj/` for incremental builds; pass `-KeepRelease` to keep Release outputs). |
| `../scripts/desktop/publish.ps1` (`d publish`) | Publishes framework-dependent `.NET 10` (`win-x64`) payloads into `artifacts/publish/{cli,gui}`, verifies SHA-256 byte identity across every shared DLL (including `pdfium.dll`, `PDFiumCore.dll`, and `Microsoft.ML.OnnxRuntime.dll`), stages the unified GUI + CLI bundle into `app/meloberry/` (`Meloberry.exe` + `mby.exe`), and removes the intermediate `artifacts/publish/` staging folder. Automatically enables `-p:MinifyWebAssets=true` in `Release`. |
| `../scripts/desktop/installer.ps1` (`d installer`) | Verifies version sync, runs `desktop/publish.ps1`, compiles `installer/meloberry.iss` into `app/installers/Meloberry-<ver>-Setup.exe` with SHA-256 output, and cleans the generated Release binaries (`artifacts/bin/*/release*`, `artifacts/publish/`, `app/meloberry/`) while preserving Debug binaries and `artifacts/obj/`. Supports `-SkipPublish`, `-SkipVersionCheck`, `-NoInstall`, `-KeepRelease`, `-IsccPath`. |
| `../scripts/common/version.ps1` (`version`) | Checks (`--json`) or bumps SemVer for Desktop (`src/Directory.Build.props`) and Android (`app/build.gradle.kts` `versionName` + auto-incrementing `versionCode`). Halts on SemVer downgrade unless `--force` is passed. |
| `../scripts/common/closing.ps1` (`closing`) | End-of-day cleanup: deletes `artifacts/` and `bin/` / `obj/` caches (and Android `build/` caches) while preserving `Project/app/` and `Project-Andorid/dist/`. |

### Common Commands

```powershell
# Launch the interactive REPL
..\scripts\master_script.bat

# Build & run all Desktop test suites
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d test

# Full Desktop verification gate (version sync + all 4 test suites + optional GUI smoke test)
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d verify -SmokeTest

# Publish unified Meloberry (GUI + CLI + Native PDF Engine) -> app/meloberry/
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d publish

# Build the unified Inno Setup 6 installer into app/installers/
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d installer

# GUI headless smoke test (against source)
dotnet run --project src/apps/Meloberry.Gui/Meloberry.Gui.csproj -- --smoke-report artifacts/smoke-report.json --app-data artifacts/smoke-appdata

# Full gate + Release esbuild web asset minification (requires `npm ci` in tools/frontend/)
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d verify Release -MinifyWebAssets

# Lint embedded WebApp/LayoutEditor JS & CSS assets with Biome
npm --prefix tools/frontend run lint
```

---

## Platform Support

Meloberry Desktop targets **Windows 10/11 (`win-x64`)** exclusively. Linux and macOS Desktop targets are not built or packaged.

---

## Inno Setup 6 Unified Installer (`installer/meloberry.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Installer | Command | Output | Default Install Dir | Bundled Docs |
| :--- | :--- | :--- | :--- | :--- |
| **Meloberry** (GUI Studio + `mby` CLI + Native PDF Engine) | `iscc /DAppVersion=<ver> installer\meloberry.iss` | `app/installers/Meloberry-<ver>-Setup.exe` | `{autopf}\Meloberry` | `{app}\docs\GUI.md`, `{app}\docs\cli\*.md` |

Key installer guarantees:
- **Unified GUI + CLI + Native PDF Engine sharing one directory:** `Meloberry.exe` (`WinExe`) and `mby.exe` (`Exe`) share identical core/NuGet DLLs (pinned via `src/Directory.Packages.props` and SHA-256 verified during `desktop/publish.ps1`, including `pdfium.dll`, `PDFiumCore.dll`, and `Microsoft.ML.OnnxRuntime.dll`) inside `{autopf}\Meloberry`. Both executables can run simultaneously without file lock conflicts.
- **Unified AppData folder with ONNX preservation prompt:** All Studio/CLI settings, Upload Vault, PDF cache, and downloaded ONNX runtime/models live under `%LOCALAPPDATA%\Meloberry\studio`. On uninstall, if the user chooses to remove user data, the uninstaller separately offers to preserve `%LOCALAPPDATA%\Meloberry\studio\onnx` so downloaded DirectML runtime and DocLayout-YOLO weights don't have to be re-downloaded on reinstall.
- **Prerequisites, scope & Finished-page links:** Shared helpers live in `installer/common/installer-common.inc.iss`. The installer enforces scope consistency (Current User vs All Users), blocks accidental downgrades unless `/ALLOWDOWNGRADE` is passed, skips license and directory pages on update/repair, detects required runtimes (`.NET 10` x64 and `WebView2`) with manual download links and a Re-check button, and displays clickable GitHub repository links on the Finished page. Silent installs fail fast on missing runtimes unless `/SKIPPREREQS` is passed.

---

## Dynamic Git Build Metadata

`src/Directory.Build.props` computes git-derived build metadata at compile time (non-design-time builds):

- `AssemblyVersion` = `<VersionPrefix>.0`
- `FileVersion` = `<VersionPrefix>.<gitCommitCount>` (clamped to `<= 65535`)
- `InformationalVersion` = `<VersionPrefix>+build.<gitCommitCount>.<shortSha>`

---

## Release Version-Bump & Checklist

Meloberry Desktop ships on a single unified SemVer track (`vX.Y.Z` → `Meloberry-<ver>-Setup.exe`):

1. Run `..\scripts\master_script.ps1 version set desktop <X.Y.Z>` (or `version set desktop <X.Y.Z>` in the REPL).
2. Run `..\scripts\master_script.ps1 version` to confirm `src/Directory.Build.props` is synchronized.
3. Run `..\scripts\master_script.ps1 d verify -SmokeTest` and confirm 0 warnings and 0 failures.
4. Run `..\scripts\master_script.ps1 d installer` and smoke-test `Meloberry-<ver>-Setup.exe` plus `app/meloberry/Meloberry.exe --smoke-report` and `app/meloberry/mby.exe --version`.
5. Merge to `master`: GitHub Actions `CI` (`.github/workflows/ci.yml`) validates allowed files, Biome lint, and `.NET 10` Release build/tests, and upon success `Auto-Tag` (`.github/workflows/auto-tag.yml`) automatically creates and pushes the annotated `vX.Y.Z` tag whenever `<Version>` increases above the highest existing `v*.*.*` tag.
