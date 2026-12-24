# AGENTS.md — Meloberry Monorepo Guide

## Mandatory Agent Directives

1. **Unreleased Repository — Breaking Changes Allowed, Zero Backward Compatibility:** This repository is currently unreleased with no production user base. Breaking changes can happen and should be allowed to happen freely. There must be **no provision for maintaining backward compatibility** at all—do not add legacy migration engines, deprecated aliases, fallback parsers, old-schema shims, or retirement glue. Delete obsolete code outright and update callers/tests cleanly.
2. **Keep `AGENTS.md` Synchronized:** Update this file whenever projects, top-level folders, solutions, or architectural boundaries change.
3. **Submodule Sanctity (`modules/melomg`):**
   - `modules/melomg` is an independent git submodule (`doc-shashank/meloberry-melomg`, v0.1.0).
   - **Hard ban:** No project under `modules/melomg/` may ever reference any `Meloberry.*` project or inherit `Meloberry` version/build properties.
   - `modules/melomg/Directory.Build.props` intentionally does **not** import the parent `Directory.Build.props` so MSBuild upward search stops at the submodule boundary and keeps `Melomg` version `0.1.0` isolated.
   - Any change inside `modules/melomg/` must be minimal, committed independently inside the submodule, and pass `dotnet test modules/melomg/Melomg.sln`.
4. **Strict Clean Architecture & Layer Isolation** (enforced by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`):
   - **`Meloberry.Domain`** (`net10.0`): Zero project or third-party NuGet dependencies; zero `System.Console` usage; domain entities (`Sessions`, `Quizzes`, `Questions`, `WorkspaceDraft`) keep non-public constructors and non-public property setters.
   - **`Meloberry.Application`** (`net10.0`): Depends **only** on `Meloberry.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions`. Never references Infrastructure, CLI, GUI, Melomg, SQLite, Markdig, `System.Console`, `Environment.GetEnvironmentVariable`, or `Directory.GetCurrentDirectory`. Defines core workflow handlers and ports (`IMutableWorkingDirectoryProvider`, `IWorkspaceSignalWatcher`, `IWorkspacePdfDiscoveryService`, `IDraftContentValidator`, `ActivateWorkspaceHandler`, `BatchDraftMutationsHandler`, `SyncDraftFromSourceHandler`, `OpenPackageForEditingHandler`, `OpenViewerTargetHandler`, `DiscoverWorkspacePdfsHandler`, `GetToolchainStatusHandler`, `ReadWorkspaceAgentsContractHandler`).
   - **`Meloberry.Infrastructure`** (`net10.0`): Implements Application ports (`SQLite`, `Markdig`, `.mbypkg` packaging, sliding WebApp generator, CDP verifier, `HttpLocalWebHost`, `MediaFileProbe`, `NativeImageProcessor`, `SqliteUploadVaultStore`, decomposed `ProcessMelomgAdapter`/`MelomgExecutableLocator`/`MelomgJsonParser`, `DraftContentValidator`, `MutableWorkingDirectoryProvider`, `LiveSync` signal writer/watcher, `CliExecutableResolver`, `FileSystemAgentBridgeFileStore`, `WorkspacePdfDiscoveryService`). Uses targeted SQLite pool clearing (`SqliteConnection.ClearPool`) rather than global `ClearAllPools`.
   - **`Meloberry.Cli`** (`net10.0-windows`, `win-x64`): Thin Windows 12-verb CLI composition root (`mby`: `prime`, `spec`, `preset`, `pdf`, `draft`, `check`, `build`, `pkg`, `layout`, `analyze`, `review`, `version`). Only `Meloberry.Cli.Hosting` may reference `Meloberry.Infrastructure`. Never link `Meloberry.Integrations.Melomg`, `Melomg.*`, WinRT, or ONNX Runtime into `Meloberry.Cli` (`mby pdf` uses the WinRT-free subprocess `ProcessMelomgAdapter` over `melomg.exe --json` with `--emit-boxes-yaml`, `mby prime` exports `<workspace>/docs/` + `mby_builder.py` + lean `AGENTS.md`, `mby draft sync ./session.json --dry-run` validates canonical JSON Session IR (`schemaVersion: "0.0"`) with multi-error JSON path reporting, and `mby review` manages cross-workspace spaced-repetition decks).
   - **`Meloberry.Gui`** (`net10.0-windows`): Single-instance pure Win32 HWND + WebView2 human editing & visual studio (no WinForms/WPF, decoupled from WinRT projections and in-process `Melomg.*`, using named `Mutex` + `WM_COPYDATA` workspace handoff on duplicate launch). Only `Meloberry.Gui.Hosting` may reference `Meloberry.Infrastructure` and bridges PDF extraction via `ProcessMelomgAdapter` over standalone `melomg.exe --json`. `Meloberry.Gui.Bridge.Controllers` and `Meloberry.Gui.Windowing` consume only `Meloberry.Application` handlers/ports and `IPdfFigureExtractionPort`. The embedded 19-spec Layout Editor renders directly from core via `GetLayoutEditorHtmlHandler` (`HostBridge` `<iframe srcdoc>` + `postMessage` -> `layout.get`/`layout.save`/`layout.reset` RPCs, without `HttpLocalWebHost`). Skips `AGENTS.md` in Manual Studio mode, exports `AGENTS.md` + `<workspace>/docs/` + `mby_builder.py` on workspace activation, includes a Setup-page Starter Preset picker (`workflow.activate` `presetId`), gates Agentic Pipeline workflows on installed `mby` / `melomg` capabilities, tails `.meloberry/events.jsonl` from EOF + watches `assets/` live, and owns staggered card cascade animations. Features a 4-Workflow Landing Page (*Create New*, *Edit Existing*, *Viewer*, *Image Extractor*) with a dedicated right-aligned *Layout Editor* page card, Android Navigation-style sliding transitions inside workflows, 50px extended titlebar chrome enabled by default (`--native-frame` opt-out), 4 themes (`Berry`, `Light`, `Dark`, `Paper`), and modular `WebAssets/` (`styles/`, `icons/ui/`, `js/`).
5. **No SharedKernel Across Bounded Contexts:** Keep `Result`/`Error`, `IndexedListReorderer`, and `MonotonicTimestampIdGenerator` duplicated between `Meloberry` and `Melomg` to preserve independent trimming and build graphs.
6. **Permanent Architecture & Contract Invariants**:
   - **Zero-exception vertical domain isolation**: `CleanCliDependencyRuleTests.VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies` enforces 0 temporary allowlist exceptions. Only `Application/Orchestration/` may coordinate 2+ sibling domains (`Analytics` stays strictly isolated to `Kernel` + `Analytics`).
   - **Wire contracts & `.mbypkg` v0**: Keep canonical `mby` CLI verbs/flags, `--json` envelopes, exit codes, WebView2 RPC signatures, SQLite schemas, `.meloberry/draft.json`, and `.meloberry/events.jsonl` clean and synchronized across callers/tests when intentionally changed—do not add backward-compatibility shims or aliases. `.mbypkg` uses pre-1.0 **v0 (`packageVersion: "0.0"`)** with no v1/v2 backward compatibility.
   - **Frozen tests & warnings**: Keep `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` on all `src/` projects, never add `#pragma warning disable` / `<NoWarn>`, and never weaken existing test or `Meloberry.ArchitectureTests` assertions.
   - **Security invariants**: Preserve `PathConfinement`, UTF-8 BOM stripping, magic-byte image verification, SVG sanitization, ZIP byte limits, CSRF checks, and `AtomicFileWriter`.
   - **Zero Node in Debug & `<LogicalName>` stability**: `tools/frontend/` (`Biome` / `esbuild`) remains strictly opt-in / Release-only (`-p:MinifyWebAssets=true`) so Debug and default Release builds never require Node; embedded `<LogicalName>` values in `Meloberry.Infrastructure.csproj` remain stable.
   - **Scoped changes & verification**: Separate structural moves from behavioral rewrites, keep `docs/ARCHITECTURE.md` synchronized when architecture changes, and run `scripts/verify-all.ps1` (or `dotnet test Meloberry.sln`) with 0 warnings before finishing.

---

## Repository Topology

```text
Meloberry/
├── .agents/
│   └── environment.json                     # Repo-scoped cloud environment setup (submodules, NuGet restore, frontend tooling)
├── .gitmodules                              # Submodule registration for modules/melomg
├── .gitignore
├── AGENTS.md                                # Monorepo architecture, permanent invariants & agent directives (this file)
├── ANALYSIS_EXTENSION.md                    # Post-Phase 11 spaced-repetition & AI-agent telemetry extension roadmap
├── LICENSE.txt                              # GNU AGPL v3 license
├── README.md                                # Project overview, quick start, installers & documentation index
├── Directory.Build.props                    # Root MSBuild defaults (UseArtifactsOutput=true, NuGetAudit=false)
├── Meloberry.sln                            # Master solution (Core + CLI + GUI + Melomg src + Meloberry tests)
├── artifacts/                               # (gitignored) Centralized MSBuild bin/obj output
├── app/                                     # (gitignored) Published payloads (app/meloberry/{Meloberry,mby}.exe, app/melomg/melomg.exe) + installers/
├── release-notes/                           # (gitignored) Templates (templates/) & finalized notes (<target>/v<ver>/)
├── icons/                                   # Installer & app icon/wizard assets (gui, cli, melomg, wizard-*-meloberry.bmp)
├── scripts/
│   ├── run.bat                              # Interactive cmd REPL (and one-shot runner) for scripts in this folder using simple names (e.g. verify, build debug, change-version)
│   ├── build.ps1                            # Builds Meloberry.sln + modules/melomg/Melomg.sln sequentially (-m:1) in Debug or Release (-Target all|meloberry|melomg)
│   ├── test-builds.ps1                      # Builds via build.ps1 and runs dotnet test --no-build across Meloberry.sln + modules/melomg/Melomg.sln (aliases: test, tb)
│   ├── verify-all.ps1                       # Full gate: test-version.ps1 + submodule cleanliness check + test-builds.ps1
│   ├── publish-all.ps1                      # Publishes via artifacts/publish/, verifies shared DLL SHA-256 identity, stages app/meloberry/ and app/melomg/
│   ├── change-version.ps1                   # SemVer version-bump script: change-version <meloberry|melomg> <X.Y.Z> [--force] (alias: chgver)
│   ├── test-version.ps1                     # Prints both ecosystem versions (meloberry, melomg) & validates cross-file sync ([--json], alias: chkver)
│   ├── release-notes.ps1                    # Generates GitHub Release .md notes from release-notes/templates/ -> release-notes/<target>/v<ver>/ (alias: relnotes)
│   ├── probe-codebase-var.ps1               # Lists C# types, methods, properties, constants & fields across src/ (or target layer/path) with --json (alias: pvar)
│   ├── probe-codebase-relationship.ps1      # Outputs C# class/interface dependency graph as Mermaid flowchart or classDiagram (alias: prel)
│   ├── sync-submodule.ps1                   # Checks modules/melomg cleanliness, gitlink status, version sync & tests (alias: subsync)
│   ├── common/installer-common.inc.iss      # Shared Inno Setup 6 helpers mirrored in modules/melomg/scripts/common/
│   ├── meloberry.iss                        # Inno Setup 6 unified installer script bundling GUI Studio + mby CLI into {autopf}\Meloberry
│   ├── build-installers.ps1                 # Publishes payloads and compiles Meloberry-<ver>-Setup.exe and Meloberry-MELOMG-<ver>-Setup.exe into app/installers/
│   └── closing.ps1                          # End-of-day cleanup: removes build/test artifacts while preserving published exes and installers in app/
├── docs/
│   ├── README.md                            # Documentation hub linking all guides
│   ├── ARCHITECTURE.md                      # 2D Matrix Modular Monolith, DI, SQLite WAL + review_schedule.db & WebApp tree-shaking
│   ├── BUILD_AND_RELEASE.md                 # Scripts, Inno Setup 6 installers & release version-bump checklist
│   ├── GUI.md                               # Desktop Studio guide, CLI flags, themes, JSON-RPC bridge & live sync
│   └── cli/                                 # mby CLI documentation (README, COMMANDS, AI_AGENT_PLAYBOOK, JSON_AND_PACKAGES, LAYOUTS_LINT_AND_WEBAPP)
├── src/
│   ├── Directory.Build.props                # Unified Meloberry version/product metadata & TreatWarningsAsErrors (isolated from modules/melomg)
│   ├── Directory.Packages.props             # Central Package Management pinning shared NuGet versions across Core, CLI, and GUI
│   ├── core/
│   │   ├── Meloberry.Domain/                # net10.0 | Pure domain models, specs, lint & renderers
│   │   ├── Meloberry.Application/           # net10.0 | Use-case handlers + ports (ILocalWebHost, IWorkspaceEventBus, IPdfFigureExtractionPort)
│   │   └── Meloberry.Infrastructure/        # net10.0 | SQLite, Markdig, Packaging, WebAppGen, CDP, HttpLocalWebHost
│   └── apps/
│       ├── Meloberry.Cli/                   # net10.0-windows (win-x64) | Windows CLI host -> mby.exe (bundled alongside Meloberry.exe)
│       └── Meloberry.Gui/                   # net10.0-windows | Win32 HWND + WebView2 JSON-RPC desktop studio (ProcessMelomgAdapter)
├── modules/
│   └── melomg/                              # Git submodule (doc-shashank/meloberry-melomg)
│       ├── AGENTS.md                        # Standalone melomg repository guide
│       ├── Directory.Build.props            # Stops upward MSBuild import; pins Melomg VersionPrefix 0.1.0
│       ├── Melomg.sln                       # Standalone Melomg solution (4 src + 3 test projects)
│       ├── src/                             # core/{Domain,Application,Infrastructure} + apps/Melomg.Cli (2D 6-domain matrix)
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
    ├── Meloberry.CliTests/                  # net10.0-windows | End-to-end CLI contract, help, wrapper & layout editor tests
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
| `Meloberry.Cli` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (**Hosting only**), DI |
| `Meloberry.Gui` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (**Hosting only**), `Microsoft.Web.WebView2`, DI (uses subprocess `ProcessMelomgAdapter`, zero WinRT/ONNX refs) |
| `modules/melomg/src/{core,apps}/Melomg.*` | `net10.0` (`win-x64` CLI host) | Strictly internal to `modules/melomg` — **never** `Meloberry.*` |

---

## Two-Solution Workflow & Verification Commands

`Meloberry.sln` builds all Meloberry projects, `Melomg` source projects, and all 4 Meloberry test suites (Windows x64). `modules/melomg/Melomg.sln` builds and tests the `melomg` submodule standalone (including its 3 test suites and `AllMelomgAssemblies_ShareUnifiedProjectVersion`).

### Full Verification Gate

```powershell
pwsh -NoProfile -File scripts/verify-all.ps1
# or on Windows PowerShell 5.1:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1
```

### Individual Commands

```powershell
# Build & test Meloberry monorepo (Unit, CLI, GUI, Architecture — Windows x64)
dotnet test Meloberry.sln --nologo

# Build & test MELOMG submodule standalone (Unit, CLI, Architecture)
dotnet test modules/melomg/Melomg.sln --nologo

# Verify submodule pin & cleanliness
git submodule status
git -C modules/melomg status

# Publish unified Meloberry (app/meloberry/{Meloberry,mby}.exe) and MELOMG (app/melomg/melomg.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-all.ps1

# Publish payloads and build both Inno Setup installers into app/installers/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-installers.ps1

# End-of-day cleanup: delete build caches (artifacts/, modules/melomg/bin/, obj/) while preserving app/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/closing.ps1
```

### GUI Headless Smoke Check

`Meloberry.Gui` supports `--smoke-report <path>` (alongside `--app-data <dir>`, `--workspace <dir>`, `--borderless`, and `--native-frame`) to boot the Win32 window + WebView2, verify `workspace.list` and `melomg.runtime.status` RPC round-trips over `https://app.meloberry.local/index.html`, write a JSON report, and exit automatically.

---

## Versioning Policy (SemVer: `MAJOR.MINOR.PATCH`)

Meloberry (**Core + GUI Studio + CLI** in lockstep) and **MELOMG** are versioned on two independent tracks using `scripts/change-version.ps1 <meloberry|melomg> <X.Y.Z> [--force]` (or `change-version` / `chgver` in `scripts/run.bat`). The script rejects downgrades unless `--force` is supplied.

| Track | Source of Truth | **MAJOR (`X.0.0`)** — Breaking | **MINOR (`0.Y.0`)** — Feature | **PATCH (`0.0.Z`)** — Fix / Polish |
| :--- | :--- | :--- | :--- | :--- |
| **Meloberry** (Core + GUI + CLI) | `src/Directory.Build.props` | Breaking `.mbypkg` format change, incompatible SQLite schema migration, breaking CLI/JSON-RPC contract change, or major studio redesign | New content spec, layout profile/token, WebApp generator capability, CLI verb/flag, or GUI workflow/mode | Bug fix in parser/linter/renderer, CLI help/fix, or GUI UI/CSS/accessibility polish |
| **MELOMG** (`melomg`) | `modules/melomg/Directory.Build.props` | Breaking `melomg` CLI verb/flag or `--json` stdout contract change, or incompatible ONNX model format | New detection/masking capability, new CLI flag (e.g., `--progress`), or major extraction pipeline speedup | Caption/masking accuracy fix, encoder bug fix, or minor performance tweak |

**GitHub Release Strategy:**
- **Meloberry Releases (`vX.Y.Z`):** Ship `Meloberry-<ver>-Setup.exe` (bundling GUI Studio + `mby` CLI) with release notes generated by `scripts/release-notes.ps1 -Target meloberry` (categorizing GUI, CLI, and Core changes).
- **MELOMG Releases (`vX.Y.Z`):** Published independently in `doc-shashank/meloberry-melomg` with `Meloberry-MELOMG-<ver>-Setup.exe` and release notes generated by `scripts/release-notes.ps1 -Target melomg`.
