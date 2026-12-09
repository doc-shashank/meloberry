# AGENTS.md — Meloberry Monorepo Guide

## Mandatory Agent Directives

1. **Keep `AGENTS.md` Synchronized:** Update this file whenever projects, top-level folders, solutions, or architectural boundaries change.
2. **Submodule Sanctity (`modules/melomg`):**
   - `modules/melomg` is an independent git submodule (`doc-shashank/meloberry-melomg`, v2.6.0).
   - **Hard ban:** No project under `modules/melomg/` may ever reference any `Meloberry.*` project or inherit `Meloberry` version/build properties.
   - `modules/melomg/Directory.Build.props` intentionally does **not** import the parent `Directory.Build.props` so MSBuild upward search stops at the submodule boundary and keeps `Melomg` version `2.6.0` isolated.
   - Any change inside `modules/melomg/` must be minimal, committed independently inside the submodule, and pass `dotnet test modules/melomg/Melomg.sln`.
3. **Strict Clean Architecture & Layer Isolation** (enforced by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`):
   - **`Meloberry.Domain`** (`net10.0`): Zero project or third-party NuGet dependencies; zero `System.Console` usage; domain entities (`Sessions`, `Quizzes`, `Questions`, `WorkspaceDraft`) keep non-public constructors and non-public property setters.
   - **`Meloberry.Application`** (`net10.0`): Depends **only** on `Meloberry.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions`. Never references Infrastructure, CLI, GUI, Melomg, SQLite, Markdig, `System.Console`, `Environment.GetEnvironmentVariable`, or `Directory.GetCurrentDirectory`. Defines core workflow handlers and ports (`IMutableWorkingDirectoryProvider`, `IWorkspaceSignalWatcher`, `IWorkspacePdfDiscoveryService`, `IDraftContentValidator`, `ActivateWorkspaceHandler`, `BatchDraftMutationsHandler`, `SyncDraftFromSourceHandler`, `OpenPackageForEditingHandler`, `OpenViewerTargetHandler`, `DiscoverWorkspacePdfsHandler`, `GetToolchainStatusHandler`, `ReadWorkspaceAgentsContractHandler`).
   - **`Meloberry.Infrastructure`** (`net10.0`): Implements Application ports (`SQLite`, `Markdig`, `.mbypkg` packaging, sliding WebApp generator, CDP verifier, `HttpLocalWebHost`, `ProcessMelomgAdapter`, `DraftContentValidator`, `MutableWorkingDirectoryProvider`, `FileSystemWorkspaceSignalWatcher`, `WorkspaceAgentBridgeWriter`, `WorkspacePdfDiscoveryService`). Uses targeted SQLite pool clearing (`SqliteConnection.ClearPool`) rather than global `ClearAllPools`.
   - **`Meloberry.Cli`** (`net10.0`): Thin cross-platform 12-verb CLI composition root (`mby`: `prime`, `spec`, `preset`, `pdf`, `draft`, `check`, `build`, `pkg`, `layout`, `analyze`, `review`, `version`). Only `Meloberry.Cli.Hosting` may reference `Meloberry.Infrastructure`. Never link `Meloberry.Integrations.Melomg`, `Melomg.*`, WinRT, or ONNX Runtime into `Meloberry.Cli` (`mby pdf` uses the WinRT-free subprocess `ProcessMelomgAdapter` over `melomg.exe --json` with `--emit-relabel-yaml`, `mby prime` exports `<workspace>/docs/` + `mby_builder.py` + lean `AGENTS.md`, `mby draft sync ./session.yaml --dry-run` validates declarative YAML manifests with multi-error reporting, and `mby review` manages cross-workspace spaced-repetition decks).
   - **`Meloberry.Gui`** (`net10.0-windows`): Single-instance pure Win32 HWND + WebView2 human editing & visual studio (no WinForms/WPF, decoupled from WinRT projections and in-process `Melomg.*`, using named `Mutex` + `WM_COPYDATA` workspace handoff on duplicate launch). Only `Meloberry.Gui.Hosting` may reference `Meloberry.Infrastructure` and bridges PDF extraction via `ProcessMelomgAdapter` over standalone `melomg.exe --json`. `Meloberry.Gui.Bridge.Controllers` and `Meloberry.Gui.Windowing` consume only `Meloberry.Application` handlers/ports and `IPdfFigureExtractionPort`. The embedded 19-spec Layout Editor renders directly from core via `GetLayoutEditorHtmlHandler` (`HostBridge` `<iframe srcdoc>` + `postMessage` -> `layout.get`/`layout.save`/`layout.reset` RPCs, without `HttpLocalWebHost`). Skips `AGENTS.md` in Manual Studio mode, exports `AGENTS.md` + `<workspace>/docs/` + `mby_builder.py` on workspace activation, includes a Setup-page Starter Preset picker (`workflow.activate` `presetId`), gates Agentic Pipeline workflows on installed `mby` / `melomg` capabilities, tails `.meloberry/events.jsonl` from EOF + watches `assets/` live, and owns staggered card cascade animations. Features a 4-Workflow Landing Page (*Create New*, *Edit Existing*, *Viewer*, *Image Extractor*) with a dedicated right-aligned *Layout Editor* page card, Android Navigation-style sliding transitions inside workflows, 50px extended titlebar chrome enabled by default (`--native-frame` opt-out), 4 themes (`Berry`, `Light`, `Dark`, `Paper`), and modular `WebAssets/` (`styles/`, `icons/ui/`, `js/`).
4. **No SharedKernel Across Bounded Contexts:** Keep `Result`/`Error`, `IndexedListReorderer`, and `MonotonicTimestampIdGenerator` duplicated between `Meloberry` and `Melomg` to preserve independent trimming and build graphs.
5. **Permanent Architecture & Contract Invariants** *(consolidated from retired `REFACTOR_RULES.md`)*:
   - **Zero-exception vertical domain isolation**: `CleanCliDependencyRuleTests.VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies` enforces 0 temporary allowlist exceptions. Only `Application/Orchestration/` may coordinate 2+ sibling domains (`Analytics` stays strictly isolated to `Kernel` + `Analytics`).
   - **Wire contracts & `.mbypkg` v0**: Preserve existing `mby` CLI verbs/flags, `--json` envelopes, exit codes, WebView2 RPC signatures, SQLite table/column names, `.meloberry/draft.json`, and `.meloberry/events.jsonl` unless explicitly changed. `.mbypkg` uses pre-1.0 **v0 (`packageVersion: "0.0"`)** with no v1/v2 backward compatibility.
   - **Frozen tests & warnings**: Keep `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` on all `src/` projects, never add `#pragma warning disable` / `<NoWarn>`, and never weaken existing test or `Meloberry.ArchitectureTests` assertions.
   - **Security invariants**: Preserve `PathConfinement`, UTF-8 BOM stripping, magic-byte image verification, SVG sanitization, ZIP byte limits, CSRF checks, and `AtomicFileWriter`.
   - **Zero Node in Debug & `<LogicalName>` stability**: `tools/frontend/` (`Biome` / `esbuild`) remains strictly opt-in / Release-only (`-p:MinifyWebAssets=true`) so Debug and default Release builds never require Node; embedded `<LogicalName>` values in `Meloberry.Infrastructure.csproj` remain stable.
   - **Scoped changes & verification**: Separate structural moves from behavioral rewrites, keep `docs/ARCHITECTURE.md` synchronized when architecture changes, and run `scripts/verify-all.ps1` (or `dotnet test Meloberry.sln`) with 0 warnings before finishing.

---

## Repository Topology

```text
Meloberry/
├── .gitmodules                              # Submodule registration for modules/melomg
├── .gitignore
├── AGENTS.md                                # Monorepo architecture, permanent invariants & agent directives (this file)
├── ANALYSIS_EXTENSION.md                    # Post-Phase 11 spaced-repetition & AI-agent telemetry extension roadmap
├── LICENSE.txt                              # GNU AGPL v3 license
├── README.md                                # Project overview, quick start, installers & documentation index
├── Directory.Build.props                    # Root MSBuild defaults (UseArtifactsOutput=true, NuGetAudit=false)
├── Meloberry.sln                            # Master solution (Core + CLI + GUI + Melomg src + Meloberry tests)
├── Meloberry.Cli.slnf                       # Cross-platform CLI solution filter (Core + CLI + UnitTests + CliTests)
├── artifacts/                               # (gitignored) Centralized MSBuild bin/obj output
├── app/                                     # (gitignored) Published executables (mby-cli-*.exe, gui/Meloberry.exe, meloberry-melomg-*.exe) + installers/
├── release-notes/                           # (gitignored) Templates (templates/) & finalized notes (<component>/v<ver>/)
├── icons/                                   # Component & installer .ico assets (complete, gui, cli, melomg)
├── scripts/
│   ├── run.bat                              # Interactive cmd REPL (and one-shot runner) for scripts in this folder using simple names (e.g. verify, build debug, change-version)
│   ├── build.ps1                            # Builds Meloberry.sln + modules/melomg/Melomg.sln in Debug (default) or Release profile (-CrossPlatform adds linux-x64/osx-arm64 CLI builds)
│   ├── verify-all.ps1                       # Runs Meloberry.sln + modules/melomg/Melomg.sln tests + submodule cleanliness check (-CrossPlatform adds linux-x64/osx-arm64 CLI compile check)
│   ├── publish-all.ps1                      # Publishes mby-cli-*.exe, app/gui/Meloberry.exe, and app/meloberry-melomg-*.exe (-CrossPlatform adds app/mby-cli-<ver>-linux-x64 / -osx-arm64)
│   ├── change-version.ps1                   # SemVer version-bump script: change-version <core|gui|cli|melomg> <X.Y.Z> [--force] (alias: chgver)
│   ├── test-version.ps1                     # Prints all 4 component versions & validates cross-file sync ([--json], alias: chkver)
│   ├── release-notes.ps1                    # Generates GitHub Release .md notes from release-notes/templates/ -> release-notes/<component>/v<ver>/ (alias: relnotes)
│   ├── probe-codebase-var.ps1               # Lists C# types, methods, properties, constants & fields across src/ (or target layer/path) with --json (alias: pvar)
│   ├── probe-codebase-relationship.ps1      # Outputs C# class/interface dependency graph as Mermaid flowchart or classDiagram (alias: prel)
│   ├── sync-submodule.ps1                   # Checks modules/melomg cleanliness, gitlink status, version sync & tests (alias: subsync)
│   ├── meloberry.iss                        # Inno Setup 6 script building Complete Suite (/DVariant=suite), Standalone GUI (/DVariant=gui), and Standalone CLI (/DVariant=cli) installers
│   ├── build-installers.ps1                 # Publishes all 3 apps and compiles Complete Suite, Standalone GUI, Standalone CLI, and Standalone MELOMG installers into app/installers/
│   └── closing.ps1                          # End-of-day cleanup: removes build/test artifacts while preserving published exes and installers in app/
├── docs/
│   ├── README.md                            # Documentation hub linking all guides
│   ├── ARCHITECTURE.md                      # 2D Matrix Modular Monolith, DI, SQLite WAL + review_schedule.db & WebApp tree-shaking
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
│       ├── Directory.Build.props            # Stops upward MSBuild import; pins Melomg VersionPrefix 2.6.0
│       ├── Melomg.sln                       # Standalone Melomg solution (4 src + 3 test projects)
│       ├── src/                             # Melomg.Domain, Melomg.Application, Melomg.Infrastructure, Melomg.Cli
│       └── tests/                           # Melomg.UnitTests, Melomg.CliTests, Melomg.ArchitectureTests
├── tools/
│   ├── README.md                            # Index of developer tools & opt-in frontend harness
│   ├── frontend/                            # Node.js | Opt-in Biome linter & Release-only esbuild minifier for embedded WebApp/LayoutEditor assets
│   └── Meloberry.CodeProbe/                 # net10.0 | Standalone Roslyn syntax-probe CLI backing probe-codebase-var & probe-codebase-relationship (excluded from Meloberry.sln & installers)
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

`Meloberry.sln` builds all Meloberry projects, `Melomg` source projects, and all 4 Meloberry test suites (Windows). `Meloberry.Cli.slnf` builds and tests the cross-platform CLI subset (`Domain`, `Application`, `Infrastructure`, `Cli`, `UnitTests`, `CliTests`) on Windows, Linux, and macOS. `modules/melomg/Melomg.sln` builds and tests the `melomg` submodule standalone (including its 3 test suites and `AllMelomgAssemblies_ShareUnifiedProjectVersion`).

### Full Verification Gate

```powershell
pwsh -NoProfile -File scripts/verify-all.ps1
# or on Windows PowerShell 5.1:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1
```

### Individual Commands

```powershell
# Build & test Meloberry monorepo (Unit, CLI, GUI, Architecture — Windows)
dotnet test Meloberry.sln --nologo

# Build & test cross-platform CLI subset (Unit, CLI — Windows / Linux / macOS)
dotnet test Meloberry.Cli.slnf --nologo

# Full gate + compile-only linux-x64 / osx-arm64 CLI publish (no hosted CI; binaries are not executed)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -CrossPlatform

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

---

## Versioning Policy (SemVer: `MAJOR.MINOR.PATCH`)

Core, GUI, CLI, and MELOMG are versioned **independently** using `scripts/change-version.ps1 <core|gui|cli|melomg> <X.Y.Z> [--force]` (or `change-version` / `chgver` in `scripts/run.bat`). The script rejects downgrades unless `--force` is supplied.

| Component | Source of Truth | **MAJOR (`X.0.0`)** — Breaking | **MINOR (`0.Y.0`)** — Feature | **PATCH (`0.0.Z`)** — Fix / Polish |
| :--- | :--- | :--- | :--- | :--- |
| **Core** (`Domain`, `Application`, `Infrastructure`) | `src/Directory.Build.props` | Breaking `.mbypkg` format change, incompatible SQLite schema migration, or removed/renamed content spec or layout token | New content spec, new layout profile/token, new WebApp generator capability, or backward-compatible schema addition | Bug fix in parser/linter/renderer, layout default tweak, or performance/security fix |
| **CLI** (`mby`) | `src/apps/Meloberry.Cli/Meloberry.Cli.csproj` | Breaking CLI verb/flag removal or incompatible `--json` envelope / exit-code contract change | New CLI verb/flag, new `version --json` capability, or shipping a Core **MINOR** update | CLI bug fix, help text polish, or shipping a Core **PATCH** update |
| **GUI** (`Meloberry.exe`) | `src/apps/Meloberry.Gui/Meloberry.Gui.csproj` | Breaking JSON-RPC bridge protocol change, incompatible WebView2/OS requirement, or major workflow/studio redesign | New GUI workflow/mode (e.g., Canvas mode), new theme/editor feature, or shipping a Core **MINOR** update | UI/CSS polish, Settings/animation/accessibility fix, or shipping a Core **PATCH** update |
| **MELOMG** (`melomg`) | `modules/melomg/Directory.Build.props` | Breaking `melomg` CLI verb/flag or `--json` stdout contract change, or incompatible ONNX model format | New detection/masking capability, new CLI flag (e.g., `--progress`), or major extraction pipeline speedup | Caption/masking accuracy fix, encoder bug fix, or minor performance tweak |

**Cross-Component Rule:** When **Core** bumps, bump any app (**GUI** and/or **CLI**) that ships with that Core change in the next release by at least the same SemVer level (e.g., Core `MINOR` → shipping GUI/CLI `MINOR`). App-only changes (e.g., GUI CSS or CLI help) bump **only** that app.

**GitHub Release Strategy:**
- **Unified Suite Releases (`vX.Y.Z`):** Ship all installers (Complete Suite, Standalone GUI, Standalone CLI, Standalone MELOMG) under one tag with a full Component Versions table generated by `scripts/release-notes.ps1 -Target suite`.
- **Standalone Hotfix Releases (`gui-vX.Y.Z`, `cli-vX.Y.Z`):** Used only for out-of-band standalone GUI or CLI fixes (`scripts/release-notes.ps1 -Target gui|cli`).
- **MELOMG Releases:** Published independently in `doc-shashank/meloberry-melomg` (`vX.Y.Z`) while also bundled inside Complete Suite.
