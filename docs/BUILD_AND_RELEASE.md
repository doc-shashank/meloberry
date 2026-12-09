# Build, Packaging & Release Guide

---

## Scripts Reference (`scripts/`)

| Script | Purpose |
| :--- | :--- |
| `scripts/run.bat` | Interactive cmd REPL (and one-shot runner) for scripts in `scripts/` using short names (e.g. `verify`, `build debug`, `publish`). |
| `scripts/build.ps1` | Builds `Meloberry.sln` and `modules/melomg/Melomg.sln` in `Debug` (default) or `Release` configuration. |
| `scripts/verify-all.ps1` | Runs all tests in `Meloberry.sln` and `modules/melomg/Melomg.sln` and verifies `git -C modules/melomg status` is clean. |
| `scripts/publish-all.ps1` | Publishes framework-dependent/self-contained binaries into `app/`: `mby-cli-<ver>.exe`, `app/gui/Meloberry.exe`, and `app/meloberry-melomg-<ver>.exe`. Supports `-CleanGuiOutput` and `-PruneOldCli`. |
| `scripts/change-version.ps1` | Bumps SemVer for `core`, `gui`, `cli`, or `melomg` (`change-version <subproject> <X.Y.Z> [--force]`; alias `chgver`). Halts on SemVer downgrade unless `--force` is passed. |
| `scripts/test-version.ps1` | Prints all 4 component versions (`core`, `gui`, `cli`, `melomg`) and verifies cross-file sync (`meloberry.iss`, `melomg.iss`, `index.html`, `main.js`). Supports `--json` (alias `chkver`). |
| `scripts/release-notes.ps1` | Generates GitHub Release `.md` notes in `release-notes/<component>/v<ver>/` from `release-notes/templates/UNRELEASED.md`, component versions, system requirements, and SHA-256 checksums (alias `relnotes`). |
| `scripts/probe-codebase-var.ps1` | Scans C# files in `src/` (or targeted layer/path) and lists types, methods, properties, constants, and fields with line numbers (`--json` supported; aliases `probe-var`, `pvar`). |
| `scripts/probe-codebase-relationship.ps1` | Extracts C# class/interface dependencies and outputs a Mermaid `flowchart LR` or `classDiagram` (`-Focus <Type>` supported; aliases `probe-rel`, `prel`). |
| `scripts/sync-submodule.ps1` | Audits `modules/melomg` git cleanliness, parent gitlink, version sync, and submodule tests (`--skip-tests`, `--json`; alias `subsync`). |
| `scripts/build-installers.ps1` | Runs `publish-all.ps1` and compiles all 4 Inno Setup 6 installers into `app/installers/`. |
| `scripts/closing.ps1` | End-of-day cleanup: deletes `artifacts/` and `modules/melomg/bin/` / `obj/` caches while preserving `app/`. |

### Common Commands

```powershell
# Full verification gate
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1

# Publish all 3 apps
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1 -CleanGuiOutput -PruneOldCli

# Build all 4 Inno Setup installers
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-installers.ps1

# GUI headless smoke test
dotnet run --project src/apps/Meloberry.Gui/Meloberry.Gui.csproj -- --smoke-report artifacts/smoke-report.json --app-data artifacts/smoke-appdata

# Cross-platform CLI test suite (Windows / Linux / macOS)
dotnet test Meloberry.Cli.slnf -c Release --nologo

# Cross-platform CLI publishes (framework-dependent single-file)
dotnet publish src/apps/Meloberry.Cli/Meloberry.Cli.csproj -c Release -r win-x64 --self-contained false
dotnet publish src/apps/Meloberry.Cli/Meloberry.Cli.csproj -c Release -r linux-x64 --self-contained false
dotnet publish src/apps/Meloberry.Cli/Meloberry.Cli.csproj -c Release -r osx-arm64 --self-contained false
```

---

## GitHub Actions CI & Cross-Platform CLI Releases

- **`.github/workflows/ci.yml`:** Runs on `push` (`master`/`main`) and `pull_request` across:
  - `windows-latest`: full `dotnet test Meloberry.sln -c Release` (`UnitTests`, `CliTests`, `GuiTests`, `ArchitectureTests`, plus headless Edge CDP in `KitchenSinkGoldenIntegrationTests`) and `win-x64` CLI smoke check.
  - `ubuntu-latest`: `dotnet test Meloberry.Cli.slnf -c Release` (ensuring Chromium/Chrome is installed for Linux CDP verification) + `linux-x64` `mby` publish & smoke check.
  - `macos-latest`: `dotnet test Meloberry.Cli.slnf -c Release` + `osx-arm64` `mby` publish & smoke check.
- **`.github/workflows/release-cli.yml`:** Runs on `v*` and `cli-v*` tags (or manual dispatch), building and smoke-testing `win-x64` (`mby-cli-<ver>-win-x64.zip` containing `mby.exe`), `linux-x64` (`mby-cli-<ver>-linux-x64.tar.gz` containing `mby`), and `osx-arm64` (`mby-cli-<ver>-osx-arm64.tar.gz` containing `mby`), and attaching the archives plus `SHA256SUMS.txt` to the GitHub Release.

---

## Inno Setup 6 Installer Variants (`scripts/meloberry.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Variant | Command | Output | Bundled Docs |
| :--- | :--- | :--- | :--- |
| **Complete Suite** | `iscc /DVariant=suite /DGuiVersion=0.3.0 /DCliVersion=0.3.0 /DMelomgVersion=2.4.2 scripts\meloberry.iss` | `app/installers/meloberry-complete-Setup.exe` | `GUI\docs\GUI.md` (with `gui`), `CLI\docs\*.md` (with `cli`) |
| **Standalone GUI** | `iscc /DVariant=gui /DGuiVersion=0.3.0 scripts\meloberry.iss` | `app/installers/meloberry-GUI-<ver>-Setup.exe` | `{app}\docs\GUI.md` |
| **Standalone CLI** | `iscc /DVariant=cli /DCliVersion=0.3.0 scripts\meloberry.iss` | `app/installers/Meloberry-CLI-<ver>-Setup.exe` | `{app}\docs\*.md` (`docs/cli/*.md`) |
| **Standalone MELOMG** | Built via `modules/melomg` installer script invoked by `build-installers.ps1` | `app/installers/Meloberry-MELOMG-<ver>-Setup.exe` | `{app}\docs\*.md` |

All 4 installers enforce scope consistency (Current User vs All Users), include a **Program Maintenance** page when re-running the same version (Modify/Repair/Uninstall/Exit for Complete Suite; Repair/Uninstall/Exit for standalone installers), support independent toggling of GUI Studio, CLI, and MELOMG in Complete Suite with `[Installed]` / `[Not installed]` annotations and component version labels, detect cross-installer conflicts (Complete Suite <-> standalone), check `.NET 10` (and `WebView2` when GUI is selected), and use component-specific `.ico` icons (`icons/` and `modules/melomg/scripts/icons/`).

---

## Release Version-Bump & GitHub Release Checklist

- **Unified Suite Releases (`vX.Y.Z`):** Attach all installers (Complete Suite, GUI, CLI, MELOMG) with `release-notes -Target suite`.
- **Standalone Hotfix Releases (`gui-vX.Y.Z` / `cli-vX.Y.Z`):** Attach only that standalone installer with `release-notes -Target gui` or `-Target cli`.

1. Run `change-version <core|gui|cli|melomg> <X.Y.Z>` (via `scripts/run.bat` or `scripts/change-version.ps1`).
2. Run `test-version` (`chkver`) to confirm all 4 component versions and installer/UI references are synchronized.
3. If `melomg` was bumped, commit the changes inside `modules/melomg` independently before updating the parent gitlink.
4. Run `scripts/verify-all.ps1` and confirm 0 warnings, 0 failures, and clean submodule status.
5. Run `scripts/build-installers.ps1` and smoke-test the generated installers and `Meloberry.exe --smoke-report`.
6. Update `release-notes/templates/UNRELEASED.md` and run `release-notes` (`relnotes`) to generate `release-notes/<component>/v<ver>/RELEASE_NOTES_<tag>.md`.
