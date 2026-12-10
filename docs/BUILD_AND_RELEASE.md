# Build, Packaging & Release Guide

---

## Scripts Reference (`scripts/`)

| Script | Purpose |
| :--- | :--- |
| `scripts/run.bat` | Interactive cmd REPL (and one-shot runner) for scripts in `scripts/` using short names (e.g. `verify`, `test`, `build debug`, `publish`, `installers`). |
| `scripts/build.ps1` | Builds `Meloberry.sln` and `modules/melomg/Melomg.sln` sequentially (`-m:1`) in `Debug` (default) or `Release` (`-Target all\|meloberry\|melomg`, `-NoRestore`, `-MinifyWebAssets`). |
| `scripts/test-builds.ps1` | Builds via `build.ps1` (unless `-NoBuild`) and runs `dotnet test --no-build` across all test suites in `Meloberry.sln` and `modules/melomg/Melomg.sln` (`-Target all\|meloberry\|melomg`, `-Filter`, `-MinifyWebAssets`; aliases `test`, `tb`). |
| `scripts/verify-all.ps1` | Full verification gate: runs `test-version.ps1`, verifies `modules/melomg` gitlink & working-tree cleanliness, and delegates all test suites to `test-builds.ps1`. |
| `scripts/publish-all.ps1` | Publishes framework-dependent `.NET 10` (`win-x64`) payloads into `artifacts/publish/{cli,gui}`, verifies SHA-256 byte identity across every shared DLL, stages the unified GUI + CLI bundle into `app/meloberry/` (`Meloberry.exe` + `mby.exe`), and publishes `app/melomg/melomg.exe`. Automatically enables `-p:MinifyWebAssets=true` in `Release`. Supports `-SkipMeloberry` and `-SkipMelomg`. |
| `scripts/change-version.ps1` | Bumps SemVer in `Directory.Build.props` for `meloberry` or `melomg` (`change-version <meloberry|melomg> <X.Y.Z> [--force]`; alias `chgver`). Halts on SemVer downgrade unless `--force` is passed. |
| `scripts/test-version.ps1` | Prints both component versions (`meloberry` and `melomg`), validates `Directory.Build.props` SemVer, and verifies `installer-common.inc.iss` SHA-256 parity across both repositories. Supports `--json` (alias `chkver`). |
| `scripts/release-notes.ps1` | Generates GitHub Release `.md` notes in `release-notes/<component>/v<ver>/` from `release-notes/templates/UNRELEASED.md`, component versions, system requirements, and SHA-256 checksums (`-Target meloberry|melomg`; alias `relnotes`). |
| `scripts/generate-wizard-images.ps1` | Generates 24-bit BMP wizard sidebar/header graphics for both Inno Setup 6 installers (`icons/wizard-*-meloberry.bmp` and `modules/melomg/scripts/icons/wizard-*-melomg.bmp`). |
| `scripts/probe-codebase-var.ps1` | Scans C# files in `src/` (or targeted layer/path) and lists types, methods, properties, constants, and fields with line numbers (`--json` supported; aliases `probe-var`, `pvar`). |
| `scripts/probe-codebase-relationship.ps1` | Extracts C# class/interface dependencies and outputs a Mermaid `flowchart LR` or `classDiagram` (`-Focus <Type>` supported; aliases `probe-rel`, `prel`). |
| `scripts/sync-submodule.ps1` | Audits `modules/melomg` git cleanliness, parent gitlink, version sync, and submodule tests (`--skip-tests`, `--json`; alias `subsync`). |
| `scripts/build-installers.ps1` | Verifies version sync (`test-version.ps1`), runs `publish-all.ps1`, and compiles both Windows Inno Setup 6 installers into `app/installers/` with SHA-256 output. Supports `-SkipPublish`, `-SkipVersionCheck`, `-SkipMeloberry`, `-SkipMelomg`. |
| `scripts/closing.ps1` | End-of-day cleanup: deletes `artifacts/` and `modules/melomg/bin/` / `obj/` caches while preserving `app/`. |

### Common Commands

```powershell
# Build & run all test suites across Meloberry and MELOMG
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test-builds.ps1

# Full verification gate (version sync + submodule status + all test suites)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1

# Publish unified Meloberry (GUI + CLI) -> app/meloberry/ and MELOMG -> app/melomg/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1

# Build both Inno Setup 6 installers into app/installers/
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

Meloberry and MELOMG currently target **Windows 10/11 (`win-x64`)** exclusively. Linux and macOS targets are not built or packaged.

---

## Inno Setup 6 Installers (`scripts/meloberry.iss` & `modules/melomg/scripts/melomg.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Installer | Command | Output | Default Install Dir | Bundled Docs |
| :--- | :--- | :--- | :--- | :--- |
| **Meloberry** (GUI Studio + `mby` CLI) | `iscc /DAppVersion=<ver> scripts\meloberry.iss` | `app/installers/Meloberry-<ver>-Setup.exe` | `{autopf}\Meloberry` | `{app}\docs\GUI.md`, `{app}\docs\cli\*.md` |
| **Meloberry MELOMG** (`melomg` CLI) | Built via `modules/melomg/scripts/melomg.iss` (invoked by `build-installers.ps1`) | `app/installers/Meloberry-MELOMG-<ver>-Setup.exe` | `{MeloberryInstallDir}\MELOMG` (fallback `{autopf}\Meloberry\MELOMG`) | `{app}\docs\*.md`, `{app}\README.md` |

Key installer guarantees:
- **Unified GUI + CLI sharing one directory:** `Meloberry.exe` (`WinExe`) and `mby.exe` (`Exe`) share identical core/NuGet DLLs (pinned via `src/Directory.Packages.props` and SHA-256 verified during `publish-all.ps1`) inside `{autopf}\Meloberry`. Both executables can run simultaneously without file lock conflicts.
- **Non-conflicting nested MELOMG:** `Meloberry-<ver>-Setup.exe` writes `Software\Quartz Technologies\Meloberry` (`InstallDir`) and never deletes `{app}\MELOMG` on upgrade, repair, or uninstall. `Meloberry-MELOMG-<ver>-Setup.exe` queries that registry key (for the matching scope) so it defaults into `{MeloberryInstallDir}\MELOMG` under its own `AppId` and uninstaller, and writes `Software\Quartz Technologies\Melomg` (`InstallDir`) so `ProcessMelomgAdapter` discovers `melomg.exe` even when installed to a custom directory without `PATH`.
- **Isolated AppData folders:** Meloberry Studio/CLI stores user data under `%LOCALAPPDATA%\Meloberry\studio` and MELOMG stores user data under `%LOCALAPPDATA%\Meloberry\melomg`. Each uninstaller optionally deletes only its own subfolder and removes the parent directory only if empty.
- **Prerequisites, scope & Finished-page links:** Shared helpers live in `scripts/common/installer-common.inc.iss` (mirrored in `modules/melomg/scripts/common/installer-common.inc.iss`). Both installers enforce scope consistency (Current User vs All Users), block accidental downgrades unless `/ALLOWDOWNGRADE` is passed, skip license and directory pages on update/repair, detect required runtimes (`.NET 10` x64, plus `WebView2` in Meloberry) with manual download links and a Re-check button, and display clickable GitHub repository links for both Meloberry and MELOMG on the Finished page. Silent installs fail fast on missing runtimes unless `/SKIPPREREQS` is passed.

---

## Dynamic Git Build Metadata

`src/Directory.Build.props` and `modules/melomg/Directory.Build.props` compute git-derived build metadata at compile time (non-design-time builds):

- `AssemblyVersion` = `<VersionPrefix>.0`
- `FileVersion` = `<VersionPrefix>.<gitCommitCount>` (clamped to `<= 65535`)
- `InformationalVersion` = `<VersionPrefix>+build.<gitCommitCount>.<shortSha>`

---

## Release Version-Bump & GitHub Release Checklist

- **Meloberry Releases (`vX.Y.Z`):** Unified release shipping `Meloberry-<ver>-Setup.exe` (Core + GUI Studio + CLI) with `release-notes -Target meloberry`.
- **MELOMG Releases (`vX.Y.Z` in `doc-shashank/meloberry-melomg`):** Independent release shipping `Meloberry-MELOMG-<ver>-Setup.exe` with `release-notes -Target melomg`.

1. Run `change-version <meloberry|melomg> <X.Y.Z>` (via `scripts/run.bat` or `scripts/change-version.ps1`).
2. Run `test-version` (`chkver`) to confirm both version tracks and installer/UI references are synchronized.
3. If `melomg` was changed, commit and push changes inside `modules/melomg` independently before updating the parent gitlink.
4. Run `scripts/verify-all.ps1` and confirm 0 warnings, 0 failures, and clean submodule status.
5. Run `scripts/build-installers.ps1` and smoke-test the generated installers plus `app/meloberry/Meloberry.exe --smoke-report` and `app/meloberry/mby.exe --version`.
6. Update `release-notes/templates/UNRELEASED.md` and run `release-notes -Target <meloberry|melomg>` (`relnotes`) to generate `release-notes/<component>/v<ver>/RELEASE_NOTES_<slug>.md`.
