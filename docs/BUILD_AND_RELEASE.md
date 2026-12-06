# Build, Packaging & Release Guide

---

## Scripts Reference (`scripts/`)

| Script | Purpose |
| :--- | :--- |
| `scripts/run.bat` | Interactive cmd REPL (and one-shot runner) for scripts in `scripts/` using short names (e.g. `verify`, `build debug`, `publish`). |
| `scripts/build.ps1` | Builds `Meloberry.sln` and `modules/melomg/Melomg.sln` in `Debug` (default) or `Release` configuration. |
| `scripts/verify-all.ps1` | Runs all tests in `Meloberry.sln` and `modules/melomg/Melomg.sln` and verifies `git -C modules/melomg status` is clean. |
| `scripts/publish-all.ps1` | Publishes framework-dependent/self-contained binaries into `app/`: `mby-cli-<ver>.exe`, `app/gui/Meloberry.exe`, and `app/meloberry-melomg-<ver>.exe`. Supports `-CleanGuiOutput` and `-PruneOldCli`. |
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
```

---

## Inno Setup 6 Installer Variants (`scripts/meloberry.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Variant | Command | Output | Bundled Docs |
| :--- | :--- | :--- | :--- |
| **Complete Suite** | `iscc /DVariant=suite /DAppVersion=0.3.0 /DMelomgVersion=2.4.1 scripts\meloberry.iss` | `app/installers/meloberry-complete-Setup.exe` | `GUI\docs\GUI.md` (with `gui`), `CLI\docs\*.md` (with `cli`) |
| **Standalone GUI** | `iscc /DVariant=gui /DAppVersion=0.3.0 scripts\meloberry.iss` | `app/installers/meloberry-GUI-<ver>-Setup.exe` | `{app}\docs\GUI.md` |
| **Standalone CLI** | `iscc /DVariant=cli /DAppVersion=0.3.0 scripts\meloberry.iss` | `app/installers/Meloberry-CLI-<ver>-Setup.exe` | `{app}\docs\*.md` (`docs/cli/*.md`) |
| **Standalone MELOMG** | Built via `modules/melomg` installer script invoked by `build-installers.ps1` | `app/installers/Meloberry-MELOMG-<ver>-Setup.exe` | `{app}\docs\*.md` |

All 4 installers enforce scope consistency (Current User vs All Users), include a **Program Maintenance** page when re-running the same version (Modify/Repair/Uninstall/Exit for Complete Suite; Repair/Uninstall/Exit for standalone installers), support independent toggling of GUI Studio, CLI, and MELOMG in Complete Suite with `[Installed]` / `[Not installed]` annotations and component version labels, detect cross-installer conflicts (Complete Suite <-> standalone), check `.NET 10` (and `WebView2` when GUI is selected), and use component-specific `.ico` icons (`scripts/icons/` and `modules/melomg/scripts/icons/`).

---

## Release Version-Bump Checklist

1. Update `<Version>`, `<VersionPrefix>`, `<AssemblyVersion>`, `<FileVersion>`, and `<InformationalVersion>` in `src/Directory.Build.props`.
2. If `modules/melomg` changed, bump `modules/melomg/Directory.Build.props` independently inside the submodule and commit it there first.
3. Update default `#define AppVersion` / `#define MelomgVersion` in `scripts/meloberry.iss` if needed (or pass `/DAppVersion=...`).
4. Run `scripts/verify-all.ps1` and confirm 0 warnings, 0 failures, and clean submodule status.
5. Run `scripts/build-installers.ps1` and smoke-test the generated installers and `Meloberry.exe --smoke-report`.
