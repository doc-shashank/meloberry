# Build, Packaging & Release Guide

---

## Scripts Reference (`scripts/`)

| Script | Purpose |
| :--- | :--- |
| `scripts/run.bat` | Interactive cmd REPL (and one-shot runner) for scripts in `scripts/` using short names (e.g. `verify`, `build debug`, `publish`). |
| `scripts/build.ps1` | Builds `Meloberry.sln` and `modules/melomg/Melomg.sln` in `Debug` (default) or `Release` configuration. `-CrossPlatform` also builds the `mby` CLI for `linux-x64` and `osx-arm64`. |
| `scripts/verify-all.ps1` | Runs all tests in `Meloberry.sln` and `modules/melomg/Melomg.sln` and verifies `git -C modules/melomg status` is clean. Supports `-CrossPlatform` (compile-only `linux-x64` / `osx-arm64` CLI publish) and `-MinifyWebAssets` (opt-in Release `esbuild` minification of embedded WebApp/LayoutEditor assets and GUI `WebAssets` JS/CSS). |
| `scripts/publish-all.ps1` | Publishes framework-dependent `.NET 10` multi-file Windows payloads into `app/cli/mby.exe`, `app/gui/Meloberry.exe`, and `app/melomg/melomg.exe` (with dynamic git-derived `FileVersion` and `InformationalVersion`). Automatically enables `-p:MinifyWebAssets=true` in `Release` configuration. Supports `-CleanGuiOutput`, `-PruneOldCli`, and `-CrossPlatform` (adds single-file `app/mby-cli-<ver>-{linux-x64,osx-arm64}` and `app/meloberry-melomg-<ver>-{linux-x64,osx-arm64}`). |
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

# Cross-platform CLI test suite (run natively on Windows / Linux / macOS)
dotnet test Meloberry.Cli.slnf -c Release --nologo

# Full gate + linux-x64 / osx-arm64 CLI compile check
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -CrossPlatform

# Publish all 3 apps + linux-x64 / osx-arm64 CLI binaries
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1 -CleanGuiOutput -PruneOldCli -CrossPlatform

# Full gate + Release esbuild web asset minification (requires `npm ci` in tools/frontend/)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -Configuration Release -MinifyWebAssets

# Lint embedded WebApp/LayoutEditor JS & CSS assets with Biome
npm --prefix tools/frontend run lint
```

---

## Cross-Platform CLI Coverage

There is currently no hosted CI; all verification runs locally on Windows. `-CrossPlatform` on `build.ps1`, `verify-all.ps1`, and `publish-all.ps1` compiles/publishes the `mby` CLI for `linux-x64` and `osx-arm64` from Windows, which catches build and packaging breaks but does **not** execute those binaries or run tests on Linux/macOS. To exercise runtime behaviour (path casing, file permissions, Chrome/Chromium discovery for CDP), run `dotnet test Meloberry.Cli.slnf` on a real Linux/macOS machine (or WSL for Linux).

---

## Inno Setup 6 Installer Variants (`scripts/meloberry.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Variant | Command | Output | Bundled Docs |
| :--- | :--- | :--- | :--- |
| **Meloberry Complete** | `iscc /DVariant=suite /DGuiVersion=<ver> /DCliVersion=<ver> /DMelomgVersion=<ver> scripts\meloberry.iss` | `app/installers/Meloberry-Complete-Setup.exe` | `GUI\docs\GUI.md` (with `gui`), `CLI\docs\*.md` (with `cli`), `MELOMG\README.md` + `MELOMG\docs\*.md` (with `melomg`) |
| **Standalone GUI** | `iscc /DVariant=gui /DGuiVersion=<ver> scripts\meloberry.iss` | `app/installers/Meloberry-GUI-<ver>-Setup.exe` | `{app}\docs\GUI.md` |
| **Standalone CLI** | `iscc /DVariant=cli /DCliVersion=<ver> scripts\meloberry.iss` | `app/installers/Meloberry-CLI-<ver>-Setup.exe` | `{app}\docs\*.md` (`docs/cli/*.md`) |
| **Standalone MELOMG** | Built via `modules/melomg` installer script invoked by `build-installers.ps1` | `app/installers/Meloberry-MELOMG-<ver>-Setup.exe` | `{app}\docs\*.md` |

All 4 installers enforce scope consistency (Current User vs All Users), skip license and directory selection pages on update/repair/downgrade, include a **Program Maintenance** page when re-running the same version (Modify/Repair/Uninstall/Exit for Meloberry Complete; Repair/Uninstall/Exit for standalone installers), track per-component versions in `Software\Meloberry\Complete` for component-level diff detection in Meloberry Complete, detect cross-installer conflicts (Meloberry Complete <-> standalone), offer consent-gated automated download + SHA-256 verification + silent installation for `.NET 10` (and `WebView2` when GUI is selected) via `scripts/prereq-manifest.iss`, and use component-specific `.ico` icons and 24-bit wizard `.bmp` banners (`icons/` and `modules/melomg/scripts/icons/`).

---

## Dynamic Git Build Metadata

`src/Directory.Build.props` and `modules/melomg/Directory.Build.props` compute git-derived build metadata at compile time (non-design-time builds):

- `AssemblyVersion` = `<VersionPrefix>.0`
- `FileVersion` = `<VersionPrefix>.<gitCommitCount>` (clamped to `<= 65535`)
- `InformationalVersion` = `<VersionPrefix>+build.<gitCommitCount>.<shortSha>`

---

## Release Version-Bump & GitHub Release Checklist

- **Unified Releases (`vX.Y.Z`):** Attach all installers (Meloberry Complete, GUI, CLI, MELOMG) with `release-notes -Target suite`.
- **Standalone Hotfix Releases (`gui-vX.Y.Z` / `cli-vX.Y.Z`):** Attach only that standalone installer with `release-notes -Target gui` or `-Target cli`.

1. Run `change-version <core|gui|cli|melomg> <X.Y.Z>` (via `scripts/run.bat` or `scripts/change-version.ps1`).
2. Run `test-version` (`chkver`) to confirm all 4 component versions and installer/UI references are synchronized.
3. If `melomg` was bumped, commit the changes inside `modules/melomg` independently before updating the parent gitlink.
4. Run `scripts/verify-all.ps1` and confirm 0 warnings, 0 failures, and clean submodule status.
5. Run `scripts/build-installers.ps1` and smoke-test the generated installers and `Meloberry.exe --smoke-report`.
6. Update `release-notes/templates/UNRELEASED.md` and run `release-notes` (`relnotes`) to generate `release-notes/<component>/v<ver>/RELEASE_NOTES_<tag>.md`.
