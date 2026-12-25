# Build, Packaging & Release Guide

---

## Scripts Reference (`scripts/`)

| Script | Purpose |
| :--- | :--- |
| `scripts/run.bat` | Interactive cmd REPL (and one-shot runner) for scripts in `scripts/` using short names (e.g. `verify`, `test`, `build debug`, `publish`, `installers`). |
| `scripts/build.ps1` | Builds `Meloberry.sln` sequentially (`-m:1`) in `Debug` (default) or `Release` (`-NoRestore`, `-MinifyWebAssets`). |
| `scripts/test-builds.ps1` | Builds via `build.ps1` (unless `-NoBuild`) and runs `dotnet test --no-build` across `Meloberry.sln` test suites (`-Target all\|unit\|cli\|gui\|arch`, `-Filter`, `-MinifyWebAssets`, `-SmokeTest`; aliases `test`, `tb`). |
| `scripts/verify-all.ps1` | Full verification gate: runs `test-version.ps1` and delegates all test suites (plus optional `-SmokeTest`) to `test-builds.ps1`. |
| `scripts/publish-all.ps1` | Publishes framework-dependent `.NET 10` (`win-x64`) payloads into `artifacts/publish/{cli,gui}`, verifies SHA-256 byte identity across every shared DLL (including `pdfium.dll`, `PDFiumCore.dll`, and `Microsoft.ML.OnnxRuntime.dll`), and stages the unified GUI + CLI bundle into `app/meloberry/` (`Meloberry.exe` + `mby.exe`). Automatically enables `-p:MinifyWebAssets=true` in `Release`. |
| `scripts/change-version.ps1` | Bumps unified Meloberry SemVer in `src/Directory.Build.props` (`change-version <X.Y.Z> [--force]`; alias `chgver`). Halts on SemVer downgrade unless `--force` is passed. |
| `scripts/test-version.ps1` | Prints Meloberry version and validates `src/Directory.Build.props` SemVer sync. Supports `--json` (alias `chkver`). |
| `scripts/release-notes.ps1` | Generates GitHub Release `.md` notes in `release-notes/meloberry/v<ver>/` from `release-notes/templates/UNRELEASED.md`, version metadata, system requirements, and installer SHA-256 checksum (`-ReleaseVersion <X.Y.Z>`; alias `relnotes`). |
| `scripts/generate-wizard-images.ps1` | Generates 24-bit BMP wizard sidebar/header graphics for the Meloberry Inno Setup 6 installer (`icons/wizard-*-meloberry.bmp`). |
| `scripts/probe-codebase-var.ps1` | Scans C# files in `src/` (or targeted layer/path) and lists types, methods, properties, constants, and fields with line numbers (`--json` supported; aliases `probe-var`, `pvar`). |
| `scripts/probe-codebase-relationship.ps1` | Extracts C# class/interface dependencies and outputs a Mermaid `flowchart LR` or `classDiagram` (`-Focus <Type>` supported; aliases `probe-rel`, `prel`). |
| `scripts/build-installers.ps1` | Verifies version sync (`test-version.ps1`), runs `publish-all.ps1`, and compiles `Meloberry-<ver>-Setup.exe` into `app/installers/` with SHA-256 output. Supports `-SkipPublish`, `-SkipVersionCheck`. |
| `scripts/closing.ps1` | End-of-day cleanup: deletes `artifacts/` and `bin/` / `obj/` caches while preserving `app/`. |

### Common Commands

```powershell
# Build & run all test suites
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-builds.ps1

# Full verification gate (version sync + all 4 test suites + optional GUI smoke test)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -SmokeTest

# Publish unified Meloberry (GUI + CLI + Native PDF Engine) -> app/meloberry/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1

# Build the unified Inno Setup 6 installer into app/installers/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-installers.ps1

# GUI headless smoke test (against unified staged output or source)
dotnet run --project src/apps/Meloberry.Gui/Meloberry.Gui.csproj -- --smoke-report artifacts/smoke-report.json --app-data artifacts/smoke-appdata

# Full gate + Release esbuild web asset minification (requires `npm ci` in tools/frontend/)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -Configuration Release -MinifyWebAssets

# Lint embedded WebApp/LayoutEditor JS & CSS assets with Biome
npm --prefix tools/frontend run lint
```

---

## Platform Support

Meloberry currently targets **Windows 10/11 (`win-x64`)** exclusively. Linux and macOS targets are not built or packaged.

---

## Inno Setup 6 Unified Installer (`scripts/meloberry.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Installer | Command | Output | Default Install Dir | Bundled Docs |
| :--- | :--- | :--- | :--- | :--- |
| **Meloberry** (GUI Studio + `mby` CLI + Native PDF Engine) | `iscc /DAppVersion=<ver> scripts\meloberry.iss` | `app/installers/Meloberry-<ver>-Setup.exe` | `{autopf}\Meloberry` | `{app}\docs\GUI.md`, `{app}\docs\cli\*.md` |

Key installer guarantees:
- **Unified GUI + CLI + Native PDF Engine sharing one directory:** `Meloberry.exe` (`WinExe`) and `mby.exe` (`Exe`) share identical core/NuGet DLLs (pinned via `src/Directory.Packages.props` and SHA-256 verified during `publish-all.ps1`, including `pdfium.dll`, `PDFiumCore.dll`, and `Microsoft.ML.OnnxRuntime.dll`) inside `{autopf}\Meloberry`. Both executables can run simultaneously without file lock conflicts.
- **Unified AppData folder with ONNX preservation prompt:** All Studio/CLI settings, Upload Vault, PDF cache, and downloaded ONNX runtime/models live under `%LOCALAPPDATA%\Meloberry\studio`. On uninstall, if the user chooses to remove user data, the uninstaller separately offers to preserve `%LOCALAPPDATA%\Meloberry\studio\onnx` so downloaded DirectML runtime and DocLayout-YOLO weights don't have to be re-downloaded on reinstall.
- **Prerequisites, scope & Finished-page links:** Shared helpers live in `scripts/common/installer-common.inc.iss`. The installer enforces scope consistency (Current User vs All Users), blocks accidental downgrades unless `/ALLOWDOWNGRADE` is passed, skips license and directory pages on update/repair, detects required runtimes (`.NET 10` x64 and `WebView2`) with manual download links and a Re-check button, and displays clickable GitHub repository links on the Finished page. Silent installs fail fast on missing runtimes unless `/SKIPPREREQS` is passed.

---

## Dynamic Git Build Metadata

`src/Directory.Build.props` computes git-derived build metadata at compile time (non-design-time builds):

- `AssemblyVersion` = `<VersionPrefix>.0`
- `FileVersion` = `<VersionPrefix>.<gitCommitCount>` (clamped to `<= 65535`)
- `InformationalVersion` = `<VersionPrefix>+build.<gitCommitCount>.<shortSha>`

---

## Release Version-Bump & GitHub Release Checklist

Meloberry ships on a single unified SemVer track (`vX.Y.Z` → `Meloberry-<ver>-Setup.exe`):

1. Run `change-version <X.Y.Z>` (via `scripts/run.bat` or `scripts/change-version.ps1`).
2. Run `test-version` (`chkver`) to confirm `src/Directory.Build.props` is synchronized.
3. Run `scripts/verify-all.ps1 -SmokeTest` and confirm 0 warnings and 0 failures.
4. Run `scripts/build-installers.ps1` and smoke-test `Meloberry-<ver>-Setup.exe` plus `app/meloberry/Meloberry.exe --smoke-report` and `app/meloberry/mby.exe --version`.
5. Update `release-notes/templates/UNRELEASED.md` and run `release-notes` (`relnotes`) to generate `release-notes/meloberry/v<ver>/RELEASE_NOTES_v<ver>.md`.
