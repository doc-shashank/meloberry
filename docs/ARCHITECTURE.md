# Meloberry Architecture (`v0.5.0+`)

Meloberry is a **2D Matrix Modular Monolith** combining **Horizontal Clean Architecture layers** (`.csproj` compile-time boundaries across 5 source projects) with **11 Vertical Domains + `Application/Orchestration/`** (IL-level isolation). All rules are enforced automatically with **0 temporary exceptions** by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`.

---

## 1. Horizontal Layer & Dependency Matrix

| Layer / Project | TFM | Allowed Dependencies | Forbidden Dependencies |
| :--- | :--- | :--- | :--- |
| `Meloberry.Domain` | `net10.0` | None (pure .NET BCL) | Any project/NuGet package (`PDFiumCore`, `Microsoft.ML.OnnxRuntime`, `Markdig`, `Microsoft.Data.Sqlite`, `SkiaSharp`), `System.Console`, public entity ctors/setters |
| `Meloberry.Application` | `net10.0` | `Meloberry.Domain`, `Microsoft.Extensions.DependencyInjection.Abstractions` | Infrastructure, CLI, GUI, SQLite, Markdig, `PDFiumCore`, `Microsoft.ML.OnnxRuntime`, `SkiaSharp`, `System.Console`, `Environment.GetEnvironmentVariable`, `Directory.GetCurrentDirectory` |
| `Meloberry.Infrastructure` | `net10.0` | `Meloberry.Application`, `Markdig`, `Microsoft.Data.Sqlite`, `PDFiumCore`, `Microsoft.ML.OnnxRuntime.Managed`, `SkiaSharp`, DI Abstractions | CLI, GUI, raw `gdiplus.dll` P/Invoke |
| `Meloberry.Cli` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (`Hosting/` only), DI | Infrastructure / `PDFiumCore` / `Microsoft.ML.OnnxRuntime` / `SkiaSharp` outside `Hosting/`, WinRT |
| `Meloberry.Gui` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (`Hosting/` only), `Microsoft.Web.WebView2`, DI | WinForms, WPF, WinRT, Infrastructure / SQLite / `PDFiumCore` / `Microsoft.ML.OnnxRuntime` / `SkiaSharp` outside `Hosting/` |

---

## 2. Vertical Domain Isolation Matrix (0 Exceptions)

Every type in `Meloberry.{Domain,Application,Infrastructure}.<Domain>.*` may reference only its allowed target domains (`VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies`):

| Source Domain | Allowed Target Domains | Role |
| :--- | :--- | :--- |
| `Kernel` | `Kernel` | Shared primitives (`Result`, `Error`, `IndexedListReorderer`, `MonotonicTimestampIdGenerator` via named cross-process `Mutex`, `PathConfinement`, `EntityLayoutValidationRegistry`, `QuestionKindRegistry`, `IKernelDiagnostics`/`KernelDiagnosticsSink`, `IEngineCapabilityContributor`, `FileIoRetry`, `SqlitePoolCleaner`, `TransactionSnapshotStore`, `TransactionJanitor`, `ChainTransactionManager`, `SqliteAppSettingsStore` via `IAppSettingsSchemaContributor`, `LocalHttpServerLoop`, `WebHostUtilities`) |
| `ContentSpecs` | `Kernel`, `ContentSpecs` | 19-spec IR, payloads, registries, schema (`ISchemaTopicContributor` extension point + full Draft 2020-12 JSON Schema), linting, `SessionRenderSanitizer` (opt-in partial item/container/link-card filtering), spec/Markdown projection, parsers, `ISidecarFileReader` |
| `Workspaces` | `Kernel`, `ContentSpecs`, `Workspaces`, `Media` | Unified `<SessionId>.db` session store (`StudySession` + `PendingSpecs`), auto-save authoring (`GetSessionEditorHandler`, `MutateSessionAuthoringHandler`, `CheckSessionReadinessHandler`), workflow `Presets/` (`WorkflowPreset`, `.mbypreset`, `BuiltInPresetsCatalog`, `PresetValidator`, `PresetSchemaTopicContributor`, destructive overwrite guard `Force = false`), declarative apply, taxonomy registry, entity addressing |
| `Layouts` | `Kernel`, `ContentSpecs`, `Layouts` | 20 layout profiles (Tier-1 + Tier-2), bounds catalog, `LayoutEditorPageBuilder`, SQLite layout store |
| `WebApp` | `Kernel`, `ContentSpecs`, `Layouts`, `WebApp` | `SlidingWebAppGenerator`, `DraftCanvasPageBuilder`, `HttpLocalWebHost`, `ViewerSessionManager` |
| `Packaging` | `Kernel`, `ContentSpecs`, `Layouts`, `Media`, `Packaging` | `.mbypkg` v0 (`packageVersion: "0.0"`) reader, writer, export/import handlers (with opt-in `--skip-invalid`) |
| `Pdf` | `Kernel`, `Pdf` | Native PDF intelligence engine: `PdfDocument`, `DocumentFigure`, `DocumentTable`, `FigureLabelMask` (rect + polygon), `SpecExtractionPreset`, `OnnxModelProfile` (with explicit `CatalogModelId`), `LayoutModelCatalogDescriptor`, `PdfExtractionDefaultsProfile`, `PdfiumPageRenderer`, `HybridOnnxPdfIngestionEngine`, `NativeOnnxRuntimeSessionHost` (with 2-minute idle DirectML GPU VRAM eviction in GUI, multiple-of-32 dynamic input resolution, and sibling `.names.json` class maps), `OnnxRuntimeManager`, `LayoutModelCatalogService` (curated single-file & multi-file sidecar bundles with pinned SHA-256 verification and atomic staging/rollback), `SqliteDocumentWorkspaceRepository` (in-place Vault PDF indexing with model-aware cache filtering), `DocumentCacheStore`, and document/figure/mask/render/text/table/model/config handlers |
| `Media` | `Kernel`, `Media`, `Pdf` | Unified `MediaFileProbe`, `FileContentInspector`, `SqliteUploadVaultStore` (content-addressed deduplication & model-aware cached PDF index reuse), `NativeImageProcessor` (cached thumbnails & optimization), Vault + workspace PDF discovery, `IngestPdfWithCacheHandler`, `ExtractPdfFiguresHandler`, single-pass `bundle`-backed `UnpackPdfHandler`, and zero-overhead in-process `InProcessPdfExtractionAdapter` (exposing `GetActiveModelNameAsync`) |
| `Analytics` | `Kernel`, `Analytics` | Clean-break `v1.0` study analysis reports (`AnalysisReportStore`), registry-driven `SlideOutcomeMapper`, `DynamicMultiplierReviewScheduler`, `SqliteReviewScheduleStore` (`PRAGMA user_version = 2` with SQL-backed due queries, streaks, 14-day forecast, topic mastery, leech alerts, `ExamTargets`, cascade prune, `RefKey` reconciliation), `RecordAnalysisToScheduleHandler`, `GetDueReviewQueueHandler`, `GetAnalyticsDashboardHandler`, `ManageExamTargetsHandler` |
| `Verification` | `Kernel`, `Verification` | Isolated automated WebApp QA domain (`VerifyWebAppHandler`, `IHeadlessWebAppVerifier`, decomposed `StaticBundleValidator`, `BrowserExecutableLocator`/`HeadlessBrowserProcessHost`, `CdpInspectionSession`, and `CdpHeadlessWebAppVerifier` reusing `LocalHttpServerLoop` + `WebHostUtilities`) |
| `AgentBridge` | `Kernel`, `ContentSpecs`, `Workspaces`, `Media`, `AgentBridge` | `ExportWorkspaceDocsHandler`, `BuildAgentPromptHandler`, `ContentSpecs`-driven `AgentsMdRenderer` / `WorkspaceDocsRenderer` (incl. post-study remediation workflow), embedded `mby_builder.py` (including preset blueprint helpers), `AgentBridgeOptions`, `ICliExecutableResolver`, `IAgentBridgeFileStore` |
| `Orchestration` *(App only)* | Any domain | Multi-domain workflows (`ApplySpecHandler`, `BuildWebAppHandler`, `ActivateWorkspaceHandler`, `OpenPackageForEditingHandler`, `OpenViewerTargetHandler`, `GetSessionCanvasHtmlHandler`, `BuildReviewDeckWorkflow`, `BuildCramDeckWorkflow`, `HydrateReviewInsightsWorkflow`, `ReconcileRefKeyWorkflow`, `ReviewSchemaTopicContributor`, `WorkspaceStudySidecarObserver`, `WebAppAnalysisIngestor`, `ScanUnusedSessionAssetsHandler`, `PruneUnusedSessionAssetsHandler`, `PdfSpecBridgeWorkflows`, `PdfUnpackAndCitationWorkflows`) |

---

## 3. 19-Spec Plugin Registry

Content specs (7 article/auxiliary: `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`; 12 question: `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `classify`, `match`, `numeric`, `case`) are modularized across four registries:

* **Domain (`DomainContentSpecRegistry` / `IContentSpecDescriptor`)**: Canonical spec identity, payload rules, asset collection (`WorkspaceAssetCollector`), block & question Markdown text enumeration, draft data readiness across all 19 specs, starter template generation (`ContentSpecStarterFactory` dispatcher), canonical JSON IR data projection, subtype inference, `.mbypkg` payload validation, and `StudySessionCensusCalculator`.
* **Application (`ContentSpecRegistry` / `IContentSpecRegistry` / `IContentSpecModule` / `SpecMaterializer`)**: Schema, module-owned `NestedTypes` & UI metadata (`GetSchemaHandler`, extended by sibling-domain `ISchemaTopicContributor` implementations for `preset`, `build`, `pkg`, and `review`), variant-aware starter templates (`Subtype`), full Draft 2020-12 per-topic JSON Schema, linting (`LintHandler` with unused link-card, quiz-link, and authoring-slip warnings), canonical JSON Session IR round-trip projection (`WorkspaceIrProjector` dispatcher), and disk-decoupled spec/sidecar materialization (`SpecMaterializer` via `ISidecarFileReader`).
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

* **Application (`AddApplication()`):** Composes `AddKernel()` → `AddContentSpecsDomain()` → `AddWorkspacesDomain()` → `AddLayoutsDomain()` → `AddWebAppDomain()` → `AddPackagingDomain()` → `AddPdfDomain()` → `AddMediaDomain()` → `AddAnalyticsDomain()` → `AddVerificationDomain()` → `AddAgentBridgeDomain()` → `AddOrchestration()`.
* **Infrastructure (`AddInfrastructure()`):** Composes `AddInfrastructureKernel()` → `AddInfrastructureContentSpecsDomain()` → `AddInfrastructureWorkspacesDomain()` → `AddInfrastructureLayoutsDomain()` → `AddInfrastructureWebAppDomain()` → `AddInfrastructurePackagingDomain()` → `AddInfrastructurePdfDomain()` → `AddInfrastructureMediaDomain()` → `AddInfrastructureAnalyticsDomain()` → `AddInfrastructureVerificationDomain()` → `AddInfrastructureAgentBridgeDomain()`.
* **Host Configuration:** `AddInfrastructure(configure, configurePdf, configureAgentBridge)` separates shared `MeloberryStorageOptions` from domain-specific `PdfInfrastructureOptions` and `AgentBridgeOptions`. `Meloberry.Gui` configures `PdfInfrastructureOptions.OnnxSessionIdleTimeout = TimeSpan.FromMinutes(2)` for automatic DirectML GPU VRAM release and registers `AddMutableWorkingDirectory()` for GUI workspace switching; `Meloberry.Cli` leaves `OnnxSessionIdleTimeout = null` for short-lived command invocations. Each domain registers its own `IEngineCapabilityContributor` (aggregated by `AssemblyHostMetadataProvider`) and `IAppSettingsSchemaContributor` (invoked by `SqliteAppSettingsStore`).

---

## 5. Persistence, Unified AppData, Transactions & Compilation Pipeline

### Unified AppData Layout (`%LOCALAPPDATA%\Meloberry\studio\`)
* **Managed Sessions (`sessions/<sessionId>/`):** Each study session owns a stable `Session_*` directory containing its `assets/` and a single WAL-mode SQLite DB (`<id>.db`, `PRAGMA journal_mode = WAL;`, `PRAGMA busy_timeout = 5000;`, `Pooling=False`; tables `WorkspaceMeta`, `Components`, `ArticleBlocks`, `Questions`, and `PendingSpecs`). Valid items live as strict typed rows in `ArticleBlocks`/`Questions`, while incomplete or lint-invalid GUI authoring items auto-save atomically into `PendingSpecs` preserving `SortIndex` and `RefKey` (so `ReconcileRefKeyWorkflow` never orphans SRS cards during edits).
* **Shared Uploads Vault (`uploads/`):** Content-addressed deduplicated storage keyed by full 64-char SHA-256 hashes (`<sha256><ext>`) with magic-byte/UTF-8 validation and reference-counted session links. Vault PDFs are indexed and rendered **in-place** by `Pdf` without duplicating `.pdf` blobs into `pdf_cache/docs/`.
* **App Settings DB (`app_settings.db`):** Runs with `PRAGMA busy_timeout = 5000;` and `Pooling=False`, initialized via domain-owned `IAppSettingsSchemaContributor` implementations (`LayoutsAppSettingsSchemaContributor`: `LayoutProfiles`; `WorkspacesAppSettingsSchemaContributor`: `WorkspaceRegistry` [with `Status = Active|Damaged` and `PendingSpecCount`], `GuiPresenceHint`, `TaxonomySubjects`, `TaxonomyTopics`; `MediaAppSettingsSchemaContributor`: `VaultAssets`, `SessionAssetLinks`; `PdfAppSettingsSchemaContributor`: `PdfModelConfig`, `PdfExtractionDefaults`).
* **Kernel Diagnostics (`logs/kernel.jsonl`):** Lazily created on first recorded `IKernelDiagnostics` event by `KernelDiagnosticsSink` (256-entry thread-safe ring buffer + 1 MB rotating JSONL log with single `.1` backup).
* **PDF Cache Index & Engine (`pdf_cache/index.db`, `onnx/`):** Disposable cache index (`DocumentRegistry`, `FigureEntityIndex`) backed by unified PDFium parsing/rendering (`PdfiumDocumentReader`, `PdfiumPageRenderer`), native local Windows OCR (`WindowsOcrAdapter`), KaTeX equation reconstruction (`FormulaToLatexConverter`), and on-demand curated ONNX layout models (`onnx/runtime/`, `onnx/models/` supporting single-file DocStructBench and multi-file `.onnx` + `.onnx.data` + `.names.json` DocLayNet/Dynamic bundles with pinned SHA-256 verification and atomic rollback). Document cache and Vault `PdfCacheKey` lookups validate active `ModelName` parity so switching layout models never serves stale detections. Cross-domain PDF workflows live in `Orchestration` (`InProcessPdfExtractionAdapter`, `PdfSpecBridgeWorkflows`, `PdfUnpackAndCitationWorkflows`) so `Media` and `AgentBridge` stay strictly decoupled from `Pdf`.
* **Review Schedule DB (`review_schedule.db`, `PRAGMA user_version = 2`):** Dedicated WAL-mode SQLite database isolated from `app_settings.db` so study telemetry never bloats `ChainTransactionManager` snapshots. Tables: `IngestedReports` (with `SessionMode` and accuracy/duration summaries), `ReviewCards` (indexed on `NextDueAtUtc`, `(WorkspaceId, RefKey)`, `(WorkspaceId, ComponentId)`, and `IsLeech`), `ReviewLog` (persisting `PreviousMultiplier`, `SessionMode`, `SelectedDistractorsJson`, `MissedSubItemsJson`, cascade-pruned with cards), and `ExamTargets`. Workspace-local summaries mirror to `.meloberry/study-summary.json`.

### Atomic Transactions, Rollback & Partial Sanitization
* Multi-step operations (`session save`, `build`, `apply`) run inside `IChainTransactionManager.Begin()`.
* Before mutating a workspace or `app_settings.db`, `ChainTransactionManager` delegates to `SqlitePoolCleaner` (`PRAGMA wal_checkpoint(TRUNCATE);` + targeted `SqliteConnection.ClearPool`, never global `ClearAllPools`), `TransactionSnapshotStore` (backing up `.db` files, initial `assets/` manifests, and holding an exclusive `.tx.lock` handle), and `FileIoRetry` (bounded transient Windows I/O backoff).
* Committing a nested transaction merges newly tracked snapshots into the parent scope while preserving the parent's earlier baseline. On rollback, `TransactionSnapshotStore.RestoreAll` continues through every restore step (logging failures to `IKernelDiagnostics`), purges WAL/SHM sidecars, restores `.db` backups and deleted workspaces, and performs **journaled asset rollback**.
* `TransactionJanitor` runs a one-shot sweep on first `Begin()` to remove unlocked orphaned `mby_tx_*` temp directories left behind by prior crashes while skipping live scopes that hold `.tx.lock`.
* **Partial Rendering (`SessionRenderSanitizer`):** GUI `session.study` and opt-in CLI `--skip-invalid` (`mby build`, `mby pkg export`) filter out `PendingSpecs` and lint-failing items in memory, drop empty `Article`/`Quiz` or incomplete `CaseStudy` containers, strip dangling link cards, guard against 0-component empty output (`Session.NoRenderableContent`), and report `skippedItems[]` without touching `<SessionId>.db` or SRS history.

---

## 6. WebApp Assets, Tree-Shaking & Local Preview Host

* **Embedded Assets (`Meloberry.Infrastructure.csproj`):** 56 modular runtime JS/CSS files under `WebApp/RuntimeAssets/{core,auxiliary,blocks,questions}/` (loaded via `WebAppRuntimeAssetLoader`), `Layouts/Assets/LayoutEditor/editor.{html,css,js}`, `ContentSpecs/Assets/SpecIcons/*.svg`, `Verification/Assets/cdp-verify.js`, and KaTeX (`WebApp/Assets/katex/`). Embedded `<LogicalName>` values are contract-stable.
* **Opt-In Frontend Tooling (`tools/frontend/`):** Static JS/CSS linting via `Biome` (`npm --prefix tools/frontend run lint`) and Release-only build-time `esbuild` minification (`-c Release -p:MinifyWebAssets=true`, auto-enabled by `scripts/publish-all.ps1` in Release; preserves `/*!__TOKEN__*/` markers and exact `<LogicalName>` values). Debug builds and default Release builds require zero Node/npm dependencies.
* **Tree-Shaking:** `SlidingWebAppGenerator` inspects `WebAppFeatureSet` (via `WebSpecRendererRegistry`) to emit only CSS/JS modules used by active specs, and omits KaTeX when math delimiters (`$...$` / `$$...$$`) are absent. `DraftCanvasPageBuilder` and `LayoutEditorPageBuilder` reuse these assets for 1:1 WYSIWYG parity.
* **Bounded Concurrent Static Serving (`HttpLocalWebHost`):** Serves read-only `GET`/`HEAD` preview assets concurrently behind a `SemaphoreSlim` concurrency gate (`maxConcurrentStaticRequests = 16`) with tracked in-flight drain on shutdown, while serializing mutating `POST` endpoints (`/api/analysis` and CSRF-protected 64 KB-bounded layout editor APIs).

---

## 7. Solution & Test Suites

* **`Meloberry.sln` (Windows unified monorepo):** Builds all 5 source projects (`Meloberry.Domain`, `Meloberry.Application`, `Meloberry.Infrastructure`, `Meloberry.Cli`, `Meloberry.Gui`) and all 4 test suites: `Meloberry.UnitTests` (including `Pdf/`), `Meloberry.CliTests` (including `Pdf/`), `Meloberry.GuiTests` (`net10.0-windows`), and `Meloberry.ArchitectureTests` (`net10.0-windows10.0.19041.0`).
