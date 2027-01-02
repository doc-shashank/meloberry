# AGENTS.md — Meloberry Monorepo Guide

## Mandatory Agent Directives

1. **Unreleased Repository — Breaking Changes Allowed, Zero Backward Compatibility:** This repository is currently unreleased with no production user base. Breaking changes can happen and should be allowed to happen freely. There must be **no provision for maintaining backward compatibility** at all—do not add legacy migration engines, deprecated aliases, fallback parsers, old-schema shims, or retirement glue. Delete obsolete code outright and update callers/tests cleanly.
2. **Keep `AGENTS.md` Synchronized:** Update this file whenever projects, top-level folders, solutions, or architectural boundaries change.
3. **Strict Clean Architecture & Layer Isolation** (enforced by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`):
   - **`Meloberry.Domain`** (`net10.0`): Zero project or third-party NuGet dependencies (no `PDFiumCore`, `Microsoft.ML.OnnxRuntime`, `Markdig`, `Microsoft.Data.Sqlite`, `SkiaSharp`); zero `System.Console` usage; domain entities (`PendingSpecItem`, IR entities, `PdfDocument`, `DocumentFigure`, `OnnxModelProfile`, `PdfExtractionDefaultsProfile`, `PairedCompanionDevice`, `LanSyncConfiguration`, `PairingTicket`) keep non-public constructors and non-public property setters.
   - **`Meloberry.Application`** (`net10.0`): Depends **only** on `Meloberry.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions`. Never references Infrastructure, CLI, GUI, SQLite, Markdig, PDFiumCore, ONNX Runtime, SkiaSharp, `System.Console`, `Environment.GetEnvironmentVariable`, or `Directory.GetCurrentDirectory`. Defines core workflow handlers and ports across all 12 vertical domains + `Orchestration/` (`Pdf` domain handlers for document ingestion, figure/mask CRUD, page rendering, text/table extraction, ONNX model/runtime/defaults/cache management, plus `Media`, `Workspaces` [incl. `Presets` & `SessionAuthoringUseCases`], `Layouts`, `WebApp`, `Packaging`, `Analytics`, `Verification`, `AgentBridge`, `LanSync`, and `Kernel` including `IOpenSourceNoticeProvider`).
   - **`Meloberry.Infrastructure`** (`net10.0`): Implements Application ports (`SQLite`, `Markdig`, `PDFiumCore`, `Microsoft.ML.OnnxRuntime.Managed`, `SkiaSharp`, vendored `MiniSearch`/`KaTeX`, `.mbypkg` packaging, modular dual-plugin WebApp compiler under `WebApp/{Contracts,Pipeline,Capabilities,Specs,Features,RuntimeAssets}` with `IWebSpecPlugin` + `IWebAppFeature`, `WebHtmlShellRenderer`, `WebLayoutCssVarCatalog`, `PayloadVersion = 2` `SpecData`/`Extensions`, and `mby-registry.js`, modular `Verification` static & headless CDP verifier, `HttpLocalWebHost`, `MediaFileProbe`, `NativeImageProcessor`, `SqliteUploadVaultStore`, `SqliteReviewScheduleStore` v4 (FSRS-ready card/log state + non-destructive `ReviewFeedback`), native `Pdf` adapters including `HybridOnnxPdfIngestionEngine`, `PdfiumPageRenderer`, `NativeOnnxRuntimeSessionHost` with automatic 2-minute idle GPU VRAM eviction in GUI, `InProcessPdfExtractionAdapter`, `SqliteDocumentWorkspaceRepository` with in-place Vault PDF referencing, `WorkspaceSessionDbStore` with unified `<SessionId>.db` + `PendingSpecs` table, `LanSync` zero-admin pure-BCL `LanSyncTlsServer` + DPAPI-protected `SelfSignedTlsCertificateStore` + `SqliteLanSyncDeviceStore` + `MdnsServiceAdvertiser`, `MutableWorkingDirectoryProvider`, `CliExecutableResolver`, `FileSystemAgentBridgeFileStore`, `WorkspacePdfDiscoveryService`). Uses targeted SQLite pool clearing (`SqliteConnection.ClearPool`) rather than global `ClearAllPools`.
   - **`Meloberry.Cli`** (`net10.0-windows`, `win-x64`): Thin Windows 9-verb / 32-leaf Author + Attempt-Reviewer CLI composition root (`mby`: `prime`, `spec`, `session`, `preset`, `pdf`, `check`, `build`, `pkg`, `review`, with `-v`/`--version` for version metadata) organized by domain folders under `Commands/` (`AgentBridge/`, `Specs/`, `Sessions/`, `Pdf/`, `Packaging/`, `Analytics/`). Only `Meloberry.Cli.Hosting` may reference `Meloberry.Infrastructure`, `PDFiumCore`, `Microsoft.ML.OnnxRuntime`, or `SkiaSharp`. Enforces two-stage per-subcommand option validation (`CommandDispatcher`), supports 3-tier progressive `--help` (`mby --help`, `mby <cmd> --help`, `mby <cmd> <subcmd> --help` in text and `--json`; no `mby help` or `mby version` verbs), `--app-data-temp` / `MBY_APP_DATA_TEMP` (shifting mutable AppData while reusing permanent ONNX assets), and token-efficient compact JSON by default (`--verbose` expands full DTOs, `--quiet` emits minimal counts). `mby prime` exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md`; `mby spec` prints Session IR v0.0, 19 content spec schemas (incl. `free-recall`), and workflow topics (`preset`, `pkg`, `build`, `review`, `--nested`, `--templates`, `--subtype`, `--schema`); `mby session` manages LocalAppData `<SessionId>.db` sessions (`list`, `create`, `info`, `update`, `save`, `export-ir`, `checkout`, flat read-only `taxonomy`); `mby preset` exposes full validated blueprint CRUD (`list`, `show`, `apply [--file] [--comp] [--force]`, `import [<file|-> | --from-session]`, `export`, `rm`) backed by `PresetValidator` and `IContentSpecRegistry` (**WARNING:** `preset apply` permanently replaces items in scope with empty `PendingSpecs` placeholders; overwriting authored content requires `--force` / exit `4` `Preset.OverwriteRequiresForce` and may lead to unintended outcomes); `mby pdf` exposes the streamlined 7-leaf agent PDF engine (`runtime <status|install>`, `unpack`, `outline [--source auto|bookmarks|headings]`, `text`, `extract [--emit-boxes-json]`, `render`); `mby check` unifies `Session_*[#addr]` and `session.json`/`-` validation (`--readiness` for exit-0 report); `mby build` compiles WebApps and owns static/headless CDP QA (`--verify`, `--static-only`, `--theme`, `--session`, `--attach-source`, opt-in `--skip-invalid`); `mby pkg` owns `.mbypkg` `export [--skip-invalid]` and `open-for-edit`; and `mby review` unifies attempted-WebApp telemetry (`ingest <file|dir|->`), hydrated remediation dossiers (`insights [--kind] --limit`), non-destructive AI critiques (`feedback <add|list>`), analytics `dashboard`, and review/cram decks (`build [--cram]` / `export --platform <p> [--cram]`).
   - **`Meloberry.Gui`** (`net10.0-windows`): Single-instance pure Win32 HWND + WebView2 human editing & visual studio (no WinForms/WPF, decoupled from WinRT projections, using named `Mutex` + `WM_COPYDATA` workspace handoff on duplicate launch). Only `Meloberry.Gui.Hosting` may reference `Meloberry.Infrastructure`, SQLite, `PDFiumCore`, `Microsoft.ML.OnnxRuntime`, or `SkiaSharp`. Internally organized into 8 clean domains across `Bridge/Controllers/{Shared,Shell,Sessions,Authoring,Pdf,Media,Analytics,Layouts}/` and `WebAssets/js/{core,domains/{shell,home-library,authoring,pdf-workbench,media,viewer,analytics,layout-editor}}/`, consuming only `Meloberry.Application` handlers/ports and `IPdfFigureExtractionPort`. Features a centered time-aware Home screen (`Create new sessions`, `All sessions`, `Analytics & Review`, `Media vault`, `Layout Editor`, `Reader`), a dedicated **Sessions** view (`#view-sessions` with `All`/`Complete`/`Incomplete` filters, Study/Edit/AI Workbench/Rename/Delete, Refresh, SHA-256 `.mbypkg` import modal, and multi-session Course Pack bundler), Library-first auto-save authoring backed directly by `<SessionId>.db` + `PendingSpecs` (`AuthoringRpcController`: `session.editor.get`, `session.mutate`, `session.canvas.html`, `session.spec.validate`, `session.export`, `preset.*` with destructive overwrite confirmation modal on `preset.apply` before sending `force: true`), partial Study Reader (`session.study` with `skippedItems[]` notice), Media Vault uploads, a first-class **Analytics** dashboard tab (`#view-analytics`) with mobile `.mbypkg` Review Pack export and refKey link repair, native PDF/ONNX controls + Default Export Folder (`Downloads\Meloberry`) + Open Source Notice (`shell.notices.get`) inside `#settingsModal`, and a contextual full-bleed sliding **PDF Figure & Mask Workbench (`#view-pdf-workbench`)**. Uses 50px extended titlebar chrome by default (`--native-frame` opt-out), 4 themes (`Berry`, `Light`, `Dark`, `Paper`), and modular `WebAssets/`.
4. **Permanent Architecture & Contract Invariants**:
   - **Zero-exception 12-domain vertical isolation**: `CleanCliDependencyRuleTests.VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies` enforces 0 temporary allowlist exceptions. `Pdf`, `Analytics`, `Verification`, and `LanSync` are strictly isolated to `["Kernel", "<Domain>"]`; `Kernel` exposes explicit startup registries (`EntityLayoutValidationRegistry`, `QuestionKindRegistry`); only `Application/Orchestration/` may coordinate 2+ arbitrary sibling domains.
   - **Wire contracts & `.mbypkg` v0**: Keep canonical 9-verb `mby` CLI verbs/flags, `--json` envelopes, exit codes, WebView2 RPC signatures, and unified `<SessionId>.db` SQLite schemas (`WorkspaceMeta`, `Components`, `ArticleBlocks`, `Questions`, `PendingSpecs`) clean and synchronized across callers/tests when intentionally changed—do not add backward-compatibility shims or aliases. `.mbypkg` uses pre-1.0 **v0 (`packageVersion: "0.0"`)** with no v1/v2 backward compatibility.
   - **Unified AppData Root**: All Studio, CLI, Vault, Review Schedule, PDF Cache, diagnostics, and on-demand ONNX runtime/models reside under `%LOCALAPPDATA%\Meloberry\studio\` (`app_settings.db`, `review_schedule.db`, `uploads/`, `sessions/`, `pdf_cache/index.db`, `logs/kernel.jsonl`, `onnx/runtime/`, `onnx/models/`). `MBY_APP_DATA` / `--app-data` overrides the full root for clean-room isolation, while `MBY_APP_DATA_TEMP` / `--app-data-temp` shifts only mutable program-generated AppData while reusing permanent `%LOCALAPPDATA%\Meloberry\studio\onnx\`.
   - **Frozen tests & warnings**: Keep `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` on all `src/` projects, never add `#pragma warning disable` / `<NoWarn>`, and never weaken existing test or `Meloberry.ArchitectureTests` assertions.
   - **Security invariants**: Preserve `PathConfinement`, UTF-8 BOM stripping, magic-byte image verification, SVG sanitization, ZIP byte limits, CSRF checks, pinned SHA-256 verification for ONNX runtime/model downloads, and `AtomicFileWriter`.
   - **Zero Node in Debug & `<LogicalName>` stability**: `tools/frontend/` (`Biome` / `esbuild`) remains strictly opt-in / Release-only (`-p:MinifyWebAssets=true`) so Debug and default Release builds never require Node; embedded `<LogicalName>` values in `Meloberry.Infrastructure.csproj` remain stable.
   - **Scoped changes & verification**: Separate structural moves from behavioral rewrites, keep `docs/ARCHITECTURE.md` synchronized when architecture changes, and run `../scripts/master_script.ps1 d verify` (or `dotnet test Meloberry.sln`) with 0 warnings before finishing.

---

## Repository Topology

```text
Meloberry/
├── .agents/
│   └── environment.json                     # Repo-scoped cloud environment setup (NuGet restore, frontend tooling)
├── .github/
│   └── workflows/                           # GitHub Actions CI (hygiene, Biome lint, .NET 10 build/test) & CI-gated vX.Y.Z auto-tagger
├── .gitignore
├── AGENTS.md                                # Monorepo architecture, permanent invariants & agent directives (this file)
├── ANALYSIS_EXTENSION.md                    # Post-Phase 11 spaced-repetition & AI-agent telemetry extension roadmap
├── LICENSE.txt                              # GNU AGPL v3 license
├── NOTICE.txt                               # Third-party open-source software license attributions (embedded in Meloberry.Application & bundled by installer)
├── README.md                                # Project overview, quick start, installer & documentation index
├── Directory.Build.props                    # Root MSBuild defaults (UseArtifactsOutput=true, NuGetAudit=false, embedded Debug symbols, zero package PDB/XML copies)
├── Directory.Build.targets                  # Strips native NuGet .pdb symbols (e.g. libSkiaSharp.pdb) from build/publish outputs
├── Meloberry.sln                            # Master solution (5 Core/App src + 4 Meloberry test projects)
├── artifacts/                               # (gitignored) Centralized MSBuild bin/obj output
├── app/                                     # (gitignored) Published unified payload (app/meloberry/{Meloberry,mby}.exe) + installers/
├── icons/                                   # Installer & app icon/wizard assets (gui, cli, wizard-*-meloberry.bmp)
├── installer/
│   ├── common/installer-common.inc.iss      # Shared Inno Setup 6 helpers
│   └── meloberry.iss                        # Inno Setup 6 unified installer script bundling GUI Studio + mby CLI + Native PDF Engine into {autopf}\Meloberry
├── docs/
│   ├── README.md                            # Documentation hub linking all guides
│   ├── ARCHITECTURE.md                      # 2D Matrix Modular Monolith (12 vertical domains), DI, unified <SessionId>.db + review_schedule.db v2 & WebApp tree-shaking
│   ├── BUILD_AND_RELEASE.md                 # Scripts, Inno Setup 6 installer & release version-bump checklist
│   ├── GUI.md                               # Desktop Studio guide, CLI flags, themes, PDF Workbench & JSON-RPC bridge
│   └── cli/                                 # mby CLI documentation (README, COMMANDS, AI_AGENT_PLAYBOOK, JSON_AND_PACKAGES, LAYOUTS_LINT_AND_WEBAPP)
├── src/
│   ├── Directory.Build.props                # Unified Meloberry version/product metadata & TreatWarningsAsErrors
│   ├── Directory.Packages.props             # Central Package Management pinning shared NuGet versions across Core, CLI, and GUI
│   ├── core/
│   │   ├── Meloberry.Domain/                # net10.0 | Pure domain models across 12 vertical domains (incl. Workspaces/Presets, Pdf, Analytics, LanSync)
│   │   ├── Meloberry.Application/           # net10.0 | Use-case handlers + ports across 12 vertical domains (incl. Verification, LanSync) + Orchestration
│   │   └── Meloberry.Infrastructure/        # net10.0 | SQLite, Markdig, PDFiumCore, OnnxRuntime.Managed, SkiaSharp, MiniSearch/KaTeX WebAppGen, Packaging, Verification/CDP, HttpLocalWebHost
│   └── apps/
│       ├── Meloberry.Cli/                   # net10.0-windows (win-x64) | Windows CLI host -> mby.exe (bundled alongside Meloberry.exe)
│       └── Meloberry.Gui/                   # net10.0-windows | Win32 HWND + WebView2 JSON-RPC desktop studio + Contextual PDF Workbench
├── tools/
│   ├── README.md                            # Index of developer tools & opt-in frontend harness
│   └── frontend/                            # Node.js | Opt-in Biome linter & Release-only esbuild minifier for embedded WebApp/LayoutEditor assets
└── tests/
    ├── Directory.Build.props                # Imports root Directory.Build.props
    ├── Directory.Build.targets              # Strips unused WebView2 WPF/WinForms wrappers
    ├── TestSupport/                         # Shared test fixtures and sample assets
    ├── raw-regression-tests/                # Standalone regression verification scripts
    ├── Meloberry.UnitTests/                 # net10.0 | Domain, Application & Infrastructure unit tests (incl. Pdf/, LanSync/)
    ├── Meloberry.CliTests/                  # net10.0-windows | End-to-end CLI contract, help, Pdf/, wrapper & layout editor tests
    ├── Meloberry.GuiTests/                  # net10.0-windows | Headless RpcRouter & controller tests (incl. PdfRpcController, LanSyncGuiContractTests)
    └── Meloberry.ArchitectureTests/         # net10.0-windows | Clean Architecture, IL & 12-domain vertical isolation rules
```

---

## Project TFM & Dependency Matrix

| Project | Target Framework | Permitted Dependencies |
| :--- | :--- | :--- |
| `Meloberry.Domain` | `net10.0` | None |
| `Meloberry.Application` | `net10.0` | `Meloberry.Domain`, `Microsoft.Extensions.DependencyInjection.Abstractions` |
| `Meloberry.Infrastructure` | `net10.0` | `Meloberry.Application`, `Markdig`, `Microsoft.Data.Sqlite`, `PDFiumCore`, `Microsoft.ML.OnnxRuntime.Managed`, `SkiaSharp`, DI Abstractions |
| `Meloberry.Cli` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (**Hosting only**), DI |
| `Meloberry.Gui` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (**Hosting only**), `Microsoft.Web.WebView2`, DI (zero WinRT refs) |

---

## Verification Commands

`Meloberry.sln` builds all 5 Meloberry source projects and all 4 test suites (Windows x64).

### Full Verification Gate

Developer build, test, publish, installer, version, and cleanup scripts live in the sibling `../scripts/` folder and are driven via `../scripts/master_script.ps1` (or `../scripts/master_script.bat` for REPL / one-shot mode):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d verify
```

### Individual Commands

```powershell
# Build & test Meloberry monorepo (Unit, CLI, GUI, Architecture — Windows x64)
dotnet test Meloberry.sln --nologo

# Publish unified Meloberry (app/meloberry/{Meloberry,mby}.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d publish

# Publish payload and build the unified Inno Setup installer into app/installers/
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d installer

# End-of-day cleanup: delete build caches (artifacts/, bin/, obj/) while preserving app/
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 closing desktop
```

### GUI Headless Smoke Check

`Meloberry.Gui` supports `--smoke-report <path>` (alongside `--app-data <dir>`, `--workspace <dir>`, `--borderless`, and `--native-frame`) to boot the Win32 window + WebView2, verify `workspace.list` and `pdf.runtime.status` RPC round-trips over `https://app.meloberry.local/index.html`, write a JSON report, and exit automatically.

---

## Versioning Policy (Single SemVer Track: `MAJOR.MINOR.PATCH`)

Meloberry (**Core + Native PDF Engine + GUI Studio + CLI**) ships on a single unified SemVer track managed via `../scripts/master_script.ps1 version set desktop <X.Y.Z> [--force]`. The script rejects downgrades unless `--force` is supplied.

| Source of Truth | **MAJOR (`X.0.0`)** — Breaking | **MINOR (`0.Y.0`)** — Feature | **PATCH (`0.0.Z`)** — Fix / Polish |
| :--- | :--- | :--- | :--- |
| `src/Directory.Build.props` | Breaking `.mbypkg` format change, incompatible SQLite schema change, breaking CLI/JSON-RPC contract change, or major studio redesign | New content spec, layout profile/token, WebApp generator capability, native PDF/ONNX feature, CLI verb/flag, or GUI workflow/mode | Bug fix in parser/linter/renderer/PDF extractor, CLI help/fix, or GUI UI/CSS/accessibility polish |

**GitHub Release Strategy:**
- **Meloberry Releases (`vX.Y.Z`):** Ship the unified `Meloberry-<ver>-Setup.exe` (bundling GUI Studio, `mby` CLI, and the integrated PDF intelligence engine).
