# Meloberry Architecture (`v0.4.0+`)

Meloberry is a **2D Matrix Modular Monolith** combining **Horizontal Clean Architecture layers** (`.csproj` compile-time boundaries) with **11 Vertical Domains + `Application/Orchestration/`** (IL-level isolation). All rules are enforced automatically with **0 temporary exceptions** by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`.

---

## 1. Horizontal Layer & Dependency Matrix

| Layer / Project | TFM | Allowed Dependencies | Forbidden Dependencies |
| :--- | :--- | :--- | :--- |
| `Meloberry.Domain` | `net10.0` | None (pure .NET BCL) | Any project/NuGet package, `System.Console`, public entity ctors/setters |
| `Meloberry.Application` | `net10.0` | `Meloberry.Domain`, `Microsoft.Extensions.DependencyInjection.Abstractions` | Infrastructure, CLI, GUI, Melomg, SQLite, Markdig, `System.Console`, `Environment.GetEnvironmentVariable`, `Directory.GetCurrentDirectory` |
| `Meloberry.Infrastructure` | `net10.0` | `Meloberry.Application`, `Markdig`, `Microsoft.Data.Sqlite`, DI Abstractions | CLI, GUI, `Melomg.*` |
| `Meloberry.Cli` | `net10.0` | `Meloberry.Application`, `Meloberry.Infrastructure` (`Hosting/` only), DI | `Melomg.*`, WinRT, ONNX Runtime |
| `Meloberry.Gui` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (`Hosting/` only), `Microsoft.Web.WebView2`, DI | WinForms, WPF, `Melomg.*`, WinRT, ONNX Runtime |
| `modules/melomg/src/*` | `net10.0` / `net10.0-windows10.0.19041.0` | Internal to `modules/melomg` | Any `Meloberry.*` project (strict submodule boundary) |

---

## 2. Vertical Domain Isolation Matrix (0 Exceptions)

Every type in `Meloberry.{Domain,Application,Infrastructure}.<Domain>.*` may reference only its allowed target domains (`VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies`):

| Source Domain | Allowed Target Domains | Role |
| :--- | :--- | :--- |
| `Kernel` | `Kernel` | Shared primitives (`Result`, `PathConfinement`, `ChainTransactionManager`, `SqliteAppSettingsStore`, `ExecutableResolver`) |
| `ContentSpecs` | `Kernel`, `ContentSpecs` | 19-spec IR, payloads, registries, schema (`ISchemaTopicContributor` extension point + full Draft 2020-12 JSON Schema), linting, content census (`StudySessionCensusCalculator` / `GetSessionCensusHandler`), spec/Markdown projection, parsers, `ISidecarFileReader` |
| `Workspaces` | `Kernel`, `ContentSpecs`, `Workspaces`, `Media` | Workspace listing, declarative apply, entity addressing, SQLite workspace persistence |
| `Drafting` | `Kernel`, `ContentSpecs`, `Drafting`, `Media`, `LiveSync` | Workspace drafts, presets, scaffolding, readiness validation |
| `Layouts` | `Kernel`, `ContentSpecs`, `Layouts` | 20 layout profiles (Tier-1 + Tier-2), bounds catalog, `LayoutEditorPageBuilder`, SQLite layout store |
| `WebApp` | `Kernel`, `ContentSpecs`, `Layouts`, `WebApp`, `LiveSync` | `SlidingWebAppGenerator`, `DraftCanvasPageBuilder`, `HttpLocalWebHost`, `ViewerSessionManager` |
| `Packaging` | `Kernel`, `ContentSpecs`, `Layouts`, `Media`, `Packaging` | `.mbypkg` v0 (`packageVersion: "0.0"`) reader, writer, export/import handlers |
| `Media` | `Kernel`, `Media`, `LiveSync` | Unified `MediaFileProbe`, `FileContentInspector`, `SqliteUploadVaultStore` (with `MelomgCacheKey` cache reuse & library analytics), `NativeImageProcessor` (cached thumbnails & optimization), Vault + workspace PDF discovery, `IngestPdfWithCacheHandler`, single-pass `bundle`-backed `UnpackPdfHandler`, and decomposed subprocess `ProcessMelomgAdapter` (`MelomgExecutableLocator` + `MelomgJsonParser`) |
| `Analytics` | `Kernel`, `Analytics` | Session analysis reports (`AnalysisReportStore`), headless `CdpHeadlessWebAppVerifier`, Spaced-Repetition scheduler (`DynamicMultiplierReviewScheduler`, `SlideOutcomeMapper`, `SqliteReviewScheduleStore`, `RecordAnalysisToScheduleHandler`, `GetDueReviewQueueHandler`) |
| `LiveSync` | `Kernel`, `LiveSync` | Cross-process workspace signals (`IBuildSignalWriter`, `ISignalPolicy`, `IWorkspaceEventBus`, `IWorkspaceSignalWatcher`), `FileBuildSignalWriter`, and decomposed `FileSystemWorkspaceSignalWatcher` (`WorkspaceEventLogTailer`, `DraftFileChangeDetector`, `AssetDirectoryChangeTracker`) |
| `AgentBridge` | `Kernel`, `ContentSpecs`, `Drafting`, `Media`, `AgentBridge` | `ExportWorkspaceDocsHandler`, `BuildAgentPromptHandler`, `ContentSpecs`-driven `AgentsMdRenderer` / `WorkspaceDocsRenderer`, embedded `mby_builder.py`, `ICliExecutableResolver`, `IAgentBridgeFileStore` |
| `Orchestration` *(App only)* | Any domain | Multi-domain workflows (`ApplySpecHandler`, `BuildWebAppHandler`, `FinalizeDraftHandler`, `SyncDraftFromSourceHandler`, `ActivateWorkspaceHandler`, `OpenPackageForEditingHandler`, `OpenViewerTargetHandler`, `GetDraftCanvasHtmlHandler`, `BuildReviewDeckWorkflow`, `WebAppAnalysisIngestor`, `ScanUnusedSessionAssetsHandler`, `PruneUnusedSessionAssetsHandler`) |

---

## 3. 19-Spec Plugin Registry

Content specs (7 article/auxiliary: `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`; 12 question: `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `classify`, `match`, `numeric`, `case`) are modularized across four registries:

* **Domain (`DomainContentSpecRegistry` / `IContentSpecDescriptor`)**: Canonical spec identity, payload rules, asset collection (`WorkspaceAssetCollector`), block & question Markdown text enumeration, draft data readiness across all 19 specs, starter template generation (`ContentSpecStarterFactory` dispatcher), canonical JSON IR data projection, subtype inference, `.mbypkg` payload validation, and `StudySessionCensusCalculator`.
* **Application (`ContentSpecRegistry` / `IContentSpecRegistry` / `IContentSpecModule` / `SpecMaterializer`)**: Schema, module-owned `NestedTypes` & UI metadata (`GetSchemaHandler`, extended by sibling-domain `ISchemaTopicContributor` implementations for `layouts`, `build`, `pkg`, and `analyze`), variant-aware starter templates (`Subtype`), full Draft 2020-12 per-topic JSON Schema, linting (`LintHandler` with unused link-card, quiz-link, and authoring-slip warnings), `GetSessionCensusHandler`, canonical JSON Session IR round-trip projection (`WorkspaceIrProjector` dispatcher), and disk-decoupled spec/sidecar materialization (`SpecMaterializer` via `ISidecarFileReader`).
* **Infrastructure WebApp (`WebSpecRendererRegistry` / `IWebSpecRenderer`)**: Slide/block HTML model rendering (`SlidingWebAppGenerator`, `DraftCanvasPageBuilder`) and `WebAppFeatureSet` tree-shaking contributions.
* **Infrastructure Session IR (`SessionIrLoader` / `SessionIrSpecParserRegistry` / `ISessionIrLoader` / `FileSystemSidecarFileReader`)**: Strict canonical JSON Session IR (`session.json`, `schemaVersion: "0.0"`) envelope validator dispatching to modular per-spec IR parsers under `Infrastructure/ContentSpecs/Parsers/` with plain Markdown `bodyFile` prose support, disallowed unmapped properties (with Levenshtein "Did you mean?" typo hints), and multi-error JSON path reporting.

### Adding a 20th Spec Checklist
1. **Domain**: Add `Domain/ContentSpecs/Specs/<Name>/` payload record + `IContentSpecDescriptor` (identity, assets, Markdown enumeration, draft readiness, starter template, JSON IR projection, package validation) and register in `DomainContentSpecRegistry.Default` (plus `ArticleBlockKind` or `QuestionType` enum).
2. **Application**: Add `Application/ContentSpecs/Specs/<Name>/<Name>SpecModule.cs` (schema, `NestedTypes`, and lint rules) and register in `ContentSpecRegistry.Default`.
3. **Infrastructure**: Add an `IArticleSpecIrParser` or `IQuizSpecIrParser` in `Infrastructure/ContentSpecs/Parsers/` (register in `SessionIrSpecParserRegistry.Default`), `IWebSpecRenderer` in `Infrastructure/WebApp/Specs/` (register in `WebSpecRendererRegistry.Default`), SVG icon(s) in `ContentSpecs/Assets/SpecIcons/`, and runtime CSS/JS module under `WebApp/RuntimeAssets/{blocks,questions}/` + `WebComponentCatalog`.
4. **AgentBridge**: Add the matching builder method in `Application/AgentBridge/Resources/mby_builder.py` (on `Article` or `Quiz`, plus `CaseBuilder.add_<topic>()` for non-case quiz specs); `WorkspaceDocsRenderer` and `AgentsMdRenderer` derive topic docs automatically from `IContentSpecRegistry`.
5. **Layouts & Tests**: Add bounds profile in `LayoutBoundsCatalog` and cover round-trip + CDP in `KitchenSinkGoldenIntegrationTests` (plus parity verification in `SessionManifestAndDocsTests`).

---

## 4. Per-Domain DI Composition

* **Application (`AddApplication()`):** Composes `AddKernel()` → `AddContentSpecsDomain()` → `AddWorkspacesDomain()` → `AddDraftingDomain()` → `AddLayoutsDomain()` → `AddWebAppDomain()` → `AddPackagingDomain()` → `AddMediaDomain()` → `AddAnalyticsDomain()` → `AddLiveSyncDomain()` → `AddAgentBridgeDomain()` → `AddOrchestration()`.
* **Infrastructure (`AddInfrastructure()`):** Composes `AddInfrastructureKernel()` → `AddInfrastructureContentSpecsDomain()` → `AddInfrastructureWorkspacesDomain()` → `AddInfrastructureDraftingDomain()` → `AddInfrastructureLayoutsDomain()` → `AddInfrastructureWebAppDomain()` → `AddInfrastructurePackagingDomain()` → `AddInfrastructureMediaDomain()` → `AddInfrastructureAnalyticsDomain()` → `AddInfrastructureLiveSyncDomain()` → `AddInfrastructureAgentBridgeDomain()`.
* **Host Opt-Ins:** `AddProcessMelomgExtraction()` binds `IPdfFigureExtractionPort` and `IMelomgControlPanelManager` to standalone `melomg --json`; `AddMutableWorkingDirectory()` enables GUI workspace switching.

---

## 5. Persistence, Transactions & Compilation Pipeline

### SQLite Schemas & WAL Mode
* **Managed Sessions (`<app-data>/sessions/<sessionId>/`):** Each study session owns a stable `Session_*` directory containing its draft (`.meloberry/draft.json`), assets, and WAL-mode SQLite DB (`<id>.db`, `PRAGMA journal_mode = WAL;`, `PRAGMA busy_timeout = 5000;`, `Pooling=False`; tables `WorkspaceMeta`, `Components`, `ArticleBlocks`, `Questions`). Rebuilding a session updates the same session ID in place.
* **Shared Uploads Vault (`<app-data>/uploads/`):** Content-addressed deduplicated storage keyed by full 64-char SHA-256 hashes (`<sha256><ext>`) with magic-byte/UTF-8 validation and reference-counted session links so identical uploads are stored once and pruned only when the last referencing session is deleted.
* **App Settings DB (`<app-data>/app_settings.db`):** Runs with `PRAGMA busy_timeout = 5000;` and `Pooling=False`. Tables: `LayoutProfiles` (20 targets), `WorkspaceRegistry` (authoritative session catalog with `Status` / `LastError` diagnostics — no disk scanning), `VaultAssets`, `SessionAssetLinks` (indexed on `Sha256`), and `GuiPresenceHint` (advisory Studio open-session indicator).
* **Review Schedule DB (`<app-data>/review_schedule.db`, `PRAGMA user_version = 0`):** Dedicated WAL-mode SQLite database (`PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;`, `Pooling=False`) isolated from `app_settings.db` so study telemetry never bloats `ChainTransactionManager` snapshots. Tables: `IngestedReports` (idempotent `(WorkspaceId, CompletedAtUtc)` deduplication), `ReviewCards`, and `ReviewLog`. Fed automatically by `AnalyzeWebAppHandler` (`--ingest`) and `WebAppAnalysisIngestor` (`/api/analysis`), with `sourceWorkspaceId`/`sourceQuestionId` origin writeback for cross-workspace review decks built via `BuildReviewDeckWorkflow`.

### Atomic Transactions & Rollback (`ChainTransactionManager`)
* Multi-step operations (`batch`, `finalize`, `apply`, `sync`) run inside `IChainTransactionManager.Begin()`.
* Before mutating a workspace or `app_settings.db`, `ChainTransactionManager` runs `PRAGMA wal_checkpoint(TRUNCATE);`, clears targeted pools (`SqliteConnection.ClearPool`, never global `ClearAllPools`), backs up `.db` files, and records initial `assets/` file/directory manifests.
* On rollback, WAL/SHM sidecars are purged, `.db` backups are restored, moved workspace deletions are moved back, and **journaled asset rollback** deletes only newly introduced files/empty directories under `assets/`.

### In-Memory `FinalizeDraftHandler` Compilation
* `FinalizeDraftHandler` compiles canonical Session IR JSON **in memory** via `GenerateScaffoldHandler` and parses it directly via `ISessionIrLoader.LoadJsonAsync` (staging a lightweight temp overlay only if `assets/placeholder.png` is needed and absent).
* On success, no `.meloberry/build-src/stage_*` directory is written. On failure after scaffold generation, staging files are preserved in `.meloberry/build-src/stage_*` for diagnosis (pruned to retain the 3 most recent failed stages).

---

## 6. WebApp Assets, Tree-Shaking & Local Preview Host

* **Embedded Assets (`Meloberry.Infrastructure.csproj`):** 56 modular runtime JS/CSS files under `WebApp/RuntimeAssets/{core,auxiliary,blocks,questions}/` (loaded via `WebAppRuntimeAssetLoader`), `Layouts/Assets/LayoutEditor/editor.{html,css,js}`, `ContentSpecs/Assets/SpecIcons/*.svg`, `Analytics/Assets/cdp-verify.js`, and KaTeX (`WebApp/Assets/katex/`). Embedded `<LogicalName>` values are contract-stable.
* **Opt-In Frontend Tooling (`tools/frontend/`):** Static JS/CSS linting via `Biome` (`npm --prefix tools/frontend run lint`) and Release-only build-time `esbuild` minification (`-c Release -p:MinifyWebAssets=true`, auto-enabled by `scripts/publish-all.ps1` in Release; preserves `/*!__TOKEN__*/` markers and exact `<LogicalName>` values). Debug builds and default Release builds require zero Node/npm dependencies.
* **Tree-Shaking:** `SlidingWebAppGenerator` inspects `WebAppFeatureSet` (via `WebSpecRendererRegistry`) to emit only CSS/JS modules used by active specs, and omits KaTeX when math delimiters (`$...$` / `$$...$$`) are absent. `DraftCanvasPageBuilder` and `LayoutEditorPageBuilder` reuse these assets for 1:1 WYSIWYG parity.
* **Bounded Concurrent Static Serving (`HttpLocalWebHost`):** Serves read-only `GET`/`HEAD` preview assets concurrently behind a `SemaphoreSlim` concurrency gate (`maxConcurrentStaticRequests = 16`) with tracked in-flight drain on shutdown, while serializing mutating `POST` endpoints (`/api/analysis` and CSRF-protected 64 KB-bounded layout editor APIs).

---

## 7. Solutions & Test Suites

* **`Meloberry.sln` (Windows full monorepo):** Builds Core, CLI, GUI, `Melomg` src, and 4 test suites: `Meloberry.UnitTests`, `Meloberry.CliTests`, `Meloberry.GuiTests` (`net10.0-windows`), and `Meloberry.ArchitectureTests` (`net10.0-windows10.0.19041.0`).
* **`modules/melomg/Melomg.sln`:** Independent submodule build + 3 standalone test suites.
