# Build, Packaging & Release Guide

---

## Scripts Reference (`scripts/`)

| Script | Purpose |
| :--- | :--- |
| `scripts/run.bat` | Interactive cmd REPL (and one-shot runner) for scripts in `scripts/` using short names (e.g. `verify`, `build debug`, `publish`). |
| `scripts/build.ps1` | Builds `Meloberry.sln` and `modules/melomg/Melomg.sln` in `Debug` (default) or `Release` configuration. |
| `scripts/verify-all.ps1` | Runs all tests in `Meloberry.sln` and `modules/melomg/Melomg.sln` and verifies `git -C modules/melomg status` is clean. |
| `scripts/publish-all.ps1` | Publishes framework-dependent/self-contained binaries into `app/`: `mby-cli-<ver>.exe`, `app/gui/Meloberry.exe`, and `app/meloberry-melomg-<ver>.exe`. Supports `-CleanGuiOutput` and `-PruneOldCli`. |
| `scripts/build-installers.ps1` | Runs `publish-all.ps1` and compiles all 3 Inno Setup 6 installers into `app/installers/`. |
| `scripts/closing.ps1` | End-of-day cleanup: deletes `artifacts/` and `modules/melomg/bin/` / `obj/` caches while preserving `app/`. |

### Common Commands

```powershell
# Full verification gate
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1

# Publish all 3 apps
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1 -CleanGuiOutput -PruneOldCli

# Build all 3 Inno Setup installers
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-installers.ps1

# GUI headless smoke test
dotnet run --project src/apps/Meloberry.Gui/Meloberry.Gui.csproj -- --smoke-report artifacts/smoke-report.json --app-data artifacts/smoke-appdata
```

---

## Inno Setup 6 Installer Variants (`scripts/meloberry.iss`)

Requires Inno Setup 6 (`iscc.exe`).

| Variant | Command | Output | Bundled Docs |
| :--- | :--- | :--- | :--- |
| **Master Suite** | `iscc /DVariant=suite /DAppVersion=0.2.0 /DMelomgVersion=2.4.1 scripts\meloberry.iss` | `app/installers/Meloberry-<ver>-Setup.exe` | `GUI\docs\GUI.md` (with `gui`), `CLI\docs\*.md` (with `cli`) |
| **Standalone CLI** | `iscc /DVariant=cli /DAppVersion=0.2.0 scripts\meloberry.iss` | `app/installers/Meloberry-CLI-<ver>-Setup.exe` | `{app}\docs\*.md` (`docs/cli/*.md`) |
| **Standalone MELOMG** | Built via `modules/melomg` installer script invoked by `build-installers.ps1` | `app/installers/Meloberry-MELOMG-<ver>-Setup.exe` | — |

Both Meloberry installers enforce scope consistency (Current User vs All Users), check `.NET 10` (and `WebView2` for Master Suite), and support optional `PATH` registration and Windows Explorer context menu integration.

---

## Release Version-Bump Checklist

1. Update `<Version>`, `<VersionPrefix>`, `<AssemblyVersion>`, `<FileVersion>`, and `<InformationalVersion>` in `src/Directory.Build.props`.
2. If `modules/melomg` changed, bump `modules/melomg/Directory.Build.props` independently inside the submodule and commit it there first.
3. Update default `#define AppVersion` / `#define MelomgVersion` in `scripts/meloberry.iss` if needed (or pass `/DAppVersion=...`).
4. Run `scripts/verify-all.ps1` and confirm 0 warnings, 0 failures, and clean submodule status.
5. Run `scripts/build-installers.ps1` and smoke-test the generated installers and `Meloberry.exe --smoke-report`.
