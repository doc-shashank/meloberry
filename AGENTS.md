# AGENTS.md — Meloberry Monorepo Guide

## Mandatory Agent Directives

1. **Keep `AGENTS.md` Synchronized:** Update this file whenever projects, top-level folders, solutions, or architectural boundaries change.
2. **Submodule Sanctity (`modules/melomg`):**
   - `modules/melomg` is an independent git submodule (`doc-shashank/meloberry-melomg`, v2.4.1).
   - **Hard ban:** No project under `modules/melomg/` may ever reference any `Meloberry.*` project or inherit `Meloberry` version/build properties.
   - `modules/melomg/Directory.Build.props` intentionally does **not** import the parent `Directory.Build.props` so MSBuild upward search stops at the submodule boundary and keeps `Melomg` version `2.4.1` isolated.
   - Any change inside `modules/melomg/` must be minimal, committed independently inside the submodule, and pass `dotnet test modules/melomg/Melomg.sln`.
3. **Strict Clean Architecture & Layer Isolation** (enforced by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`):
   - **`Meloberry.Domain`** (`net10.0`): Zero project or third-party NuGet dependencies; zero `System.Console` usage; domain entities (`Sessions`, `Quizzes`, `Questions`, `WorkspaceDraft`) keep non-public constructors and non-public property setters.
   - **`Meloberry.Application`** (`net10.0`): Depends **only** on `Meloberry.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions`. Never references Infrastructure, CLI, GUI, Melomg, SQLite, Markdig, `System.Console`, `Environment.GetEnvironmentVariable`, or `Directory.GetCurrentDirectory`. Defines core workflow handlers and ports (`IMutableWorkingDirectoryProvider`, `IWorkspaceSignalWatcher`, `IWorkspacePdfDiscoveryService`, `IDraftContentValidator`, `ActivateWorkspaceHandler`, `BatchDraftMutationsHandler`, `SyncDraftFromSourceHandler`, `OpenPackageForEditingHandler`, `OpenViewerTargetHandler`, `DiscoverWorkspacePdfsHandler`, `GetToolchainStatusHandler`, `ReadWorkspaceAgentsContractHandler`).
   - **`Meloberry.Infrastructure`** (`net10.0`): Implements Application ports (`SQLite`, `Markdig`, `.mbypkg` packaging, sliding WebApp generator, CDP verifier, `HttpLocalWebHost`, `ProcessMelomgAdapter`, `DraftContentValidator`, `MutableWorkingDirectoryProvider`, `FileSystemWorkspaceSignalWatcher`, `WorkspaceAgentBridgeWriter`, `WorkspacePdfDiscoveryService`). Uses targeted SQLite pool clearing (`SqliteConnection.ClearPool`) rather than global `ClearAllPools`.
   - **`Meloberry.Cli`** (`net10.0`): Thin cross-platform CLI composition root (`mby`). Only `Meloberry.Cli.Hosting` may reference `Meloberry.Infrastructure`. Never link `Meloberry.Integrations.Melomg`, `Melomg.*`, WinRT, or ONNX Runtime into `Meloberry.Cli` (`mby pdf` uses the WinRT-free subprocess `ProcessMelomgAdapter` over `melomg.exe --json`, and `mby draft`, `mby pdf extract`, and `mby build` append structured events to `.meloberry/events.jsonl` by default unless `--no-signal` or `MBY_SIGNAL=0` is set).
   - **`Meloberry.Gui`** (`net10.0-windows`): Single-instance pure Win32 HWND + WebView2 human editing & visual studio (no WinForms/WPF, decoupled from WinRT projections and in-process `Melomg.*`, using named `Mutex` + `WM_COPYDATA` workspace handoff on duplicate launch). Only `Meloberry.Gui.Hosting` may reference `Meloberry.Infrastructure` and bridges PDF extraction via `ProcessMelomgAdapter` over standalone `melomg.exe --json`. `Meloberry.Gui.Bridge.Controllers` and `Meloberry.Gui.Windowing` consume only `Meloberry.Application` handlers/ports and `IPdfFigureExtractionPort`. The embedded 19-spec Layout Editor renders directly from core via `GetLayoutEditorHtmlHandler` (`HostBridge` `<iframe srcdoc>` + `postMessage` -> `layout.get`/`layout.save`/`layout.reset` RPCs, without `HttpLocalWebHost`). Skips `AGENTS.md` in Manual Studio mode, gates Agentic Pipeline workflows on installed `mby` / `melomg` capabilities, tails `.meloberry/events.jsonl` from EOF + watches `assets/` live, and owns staggered card cascade animations. Features a 4-Workflow Landing Page (*Create New*, *Edit Existing*, *Viewer*, *Image Extractor*) with a dedicated right-aligned *Layout Editor* page card, Android Navigation-style sliding transitions inside workflows, 50px extended titlebar chrome enabled by default (`--native-frame` opt-out), 4 themes (`Berry`, `Light`, `Dark`, `Paper`), and modular `WebAssets/` (`styles/`, `icons/ui/`, `js/`).
4. **No SharedKernel Across Bounded Contexts:** Keep `Result`/`Error`, `IndexedListReorderer`, and `MonotonicTimestampIdGenerator` duplicated between `Meloberry` and `Melomg` to preserve independent trimming and build graphs.
5. **CLI Wire Compatibility & Build Hygiene:**
   - Preserve existing `mby` CLI verbs, `--json` envelopes, exit codes, and `Meloberry.CliTests` assertions.
   - Keep `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` on all `src/` projects.
   - Always run `scripts/verify-all.ps1` before finishing a task.

---

## Repository Topology

```text
Meloberry/
├── .gitmodules                              # Submodule registration for modules/melomg
├── .gitignore
├── AGENTS.md                                # Monorepo architecture & agent directives (this file)
├── README.md                                # Project overview, quick start, installers & documentation index
├── Directory.Build.props                    # Root MSBuild defaults (UseArtifactsOutput=true, NuGetAudit=false)
├── Meloberry.sln                            # Master solution (Core + CLI + GUI + Melomg src + Meloberry tests)
├── artifacts/                               # (gitignored) Centralized MSBuild bin/obj output
├── app/                                     # (gitignored) Published executables (mby-cli-*.exe, gui/Meloberry.exe, meloberry-melomg-*.exe) + installers/
├── scripts/
│   ├── run.bat                              # Interactive cmd REPL (and one-shot runner) for scripts in this folder using simple names (e.g. verify, build debug)
│   ├── build.ps1                            # Builds Meloberry.sln + modules/melomg/Melomg.sln in Debug (default) or Release profile
│   ├── verify-all.ps1                       # Runs Meloberry.sln + modules/melomg/Melomg.sln tests + submodule cleanliness check
│   ├── publish-all.ps1                      # Publishes mby-cli-*.exe, app/gui/Meloberry.exe, and app/meloberry-melomg-*.exe
│   ├── icons/                               # Component & installer .ico assets (complete, gui, cli, melomg)
│   ├── meloberry.iss                        # Inno Setup 6 script building Complete Suite (/DVariant=suite), Standalone GUI (/DVariant=gui), and Standalone CLI (/DVariant=cli) installers
│   ├── build-installers.ps1                 # Publishes all 3 apps and compiles Complete Suite, Standalone GUI, Standalone CLI, and Standalone MELOMG installers into app/installers/
│   └── closing.ps1                          # End-of-day cleanup: removes build/test artifacts while preserving published exes and installers in app/
├── docs/
│   ├── ARCHITECTURE.md                      # Clean Architecture layers, DI, SQLite schemas, rollback & WebApp tree-shaking
│   ├── BUILD_AND_RELEASE.md                 # Scripts, Inno Setup 6 variants & release version-bump checklist
│   ├── GUI.md                               # Desktop Studio guide, CLI flags, themes, JSON-RPC bridge & live sync
│   └── cli/                                 # mby CLI documentation (README, COMMANDS, AI_AGENT_PLAYBOOK, JSON_AND_PACKAGES, LAYOUTS_LINT_AND_WEBAPP)
├── src/
│   ├── Directory.Build.props                # Meloberry version/product metadata & TreatWarningsAsErrors (isolated from modules/melomg)
│   ├── core/
│   │   ├── Meloberry.Domain/                # net10.0 | Pure domain models, specs, lint & renderers
│   │   ├── Meloberry.Application/           # net10.0 | Use-case handlers + ports (ILocalWebHost, IWorkspaceEventBus, IPdfFigureExtractionPort)
│   │   └── Meloberry.Infrastructure/        # net10.0 | SQLite, Markdig, Packaging, WebAppGen, CDP, HttpLocalWebHost
│   └── apps/
│       ├── Meloberry.Cli/                   # net10.0 | Cross-platform CLI host -> mby / mby-cli-<ver>.exe
│       └── Meloberry.Gui/                   # net10.0-windows | Win32 HWND + WebView2 JSON-RPC desktop studio (ProcessMelomgAdapter)
├── modules/
│   └── melomg/                              # Git submodule (doc-shashank/meloberry-melomg)
│       ├── AGENTS.md                        # Standalone melomg repository guide
│       ├── Directory.Build.props            # Stops upward MSBuild import; pins Melomg VersionPrefix 2.4.1
│       ├── Melomg.sln                       # Standalone Melomg solution (4 src + 3 test projects)
│       ├── src/                             # Melomg.Domain, Melomg.Application, Melomg.Infrastructure, Melomg.Cli
│       └── tests/                           # Melomg.UnitTests, Melomg.CliTests, Melomg.ArchitectureTests
└── tests/
    ├── Directory.Build.props                # Imports root Directory.Build.props
    ├── Directory.Build.targets              # Strips unused WebView2 WPF/WinForms wrappers
    ├── TestSupport/                         # Shared test fixtures and sample assets
    ├── Meloberry.UnitTests/                 # net10.0 | Domain, Application & Infrastructure unit tests
    ├── Meloberry.CliTests/                  # net10.0 | End-to-end CLI contract, help, wrapper & layout editor tests
    ├── Meloberry.GuiTests/                  # net10.0-windows | Headless RpcRouter & controller tests
    └── Meloberry.ArchitectureTests/         # net10.0-windows10.0.19041.0 | Clean Architecture, IL & submodule boundary rules
```

---

## Project TFM & Dependency Matrix

| Project | Target Framework | Permitted Dependencies |
| :--- | :--- | :--- |
| `Meloberry.Domain` | `net10.0` | None |
| `Meloberry.Application` | `net10.0` | `Meloberry.Domain`, `Microsoft.Extensions.DependencyInjection.Abstractions` |
| `Meloberry.Infrastructure` | `net10.0` | `Meloberry.Application`, `Markdig`, `Microsoft.Data.Sqlite`, DI Abstractions |
| `Meloberry.Cli` | `net10.0` | `Meloberry.Application`, `Meloberry.Infrastructure` (**Hosting only**), DI |
| `Meloberry.Gui` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (**Hosting only**), `Microsoft.Web.WebView2`, DI (uses subprocess `ProcessMelomgAdapter`, zero WinRT/ONNX refs) |
| `modules/melomg/src/Melomg.*` | `net10.0` (Domain/App) / `net10.0-windows10.0.19041.0` (Infra/Cli) | Strictly internal to `modules/melomg` — **never** `Meloberry.*` |

---

## Two-Solution Workflow & Verification Commands

`Meloberry.sln` builds all Meloberry projects, `Melomg` source projects, and all 4 Meloberry test suites. `modules/melomg/Melomg.sln` builds and tests the `melomg` submodule standalone (including its 3 test suites and `AllMelomgAssemblies_ShareUnifiedProjectVersion`).

### Full Verification Gate

```powershell
pwsh -NoProfile -File scripts/verify-all.ps1
# or on Windows PowerShell 5.1:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1
```

### Individual Commands

```powershell
# Build & test Meloberry monorepo (Unit, CLI, GUI, Architecture)
dotnet test Meloberry.sln --nologo

# Build & test MELOMG submodule standalone (Unit, CLI, Architecture)
dotnet test modules/melomg/Melomg.sln --nologo

# Verify submodule pin & cleanliness
git submodule status
git -C modules/melomg status

# Publish CLI (app/mby-cli-<ver>.exe), GUI (app/gui/Meloberry.exe), and MELOMG (app/meloberry-melomg-<ver>.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1 -CleanGuiOutput -PruneOldCli

# Publish all 3 apps and build all 4 Inno Setup installers into app/installers/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-installers.ps1

# End-of-day cleanup: delete build caches (artifacts/, modules/melomg/bin/, obj/) while preserving app/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/closing.ps1
```

### GUI Headless Smoke Check

`Meloberry.Gui` supports `--smoke-report <path>` (alongside `--app-data <dir>`, `--workspace <dir>`, `--borderless`, and `--native-frame`) to boot the Win32 window + WebView2, verify `workspace.list` and `melomg.runtime.status` RPC round-trips over `https://app.meloberry.local/index.html`, write a JSON report, and exit automatically.
