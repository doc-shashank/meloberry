# Implementation Plan: Meloberry PDF Workbench Direct Access, Multi-File ONNX Model Catalog & Decluttered Studio UI

This plan reconciles the original design proposal with the actual Meloberry codebase, incorporates all confirmed product decisions, enforces **TDD (failing tests first)**, and strictly upholds Meloberry's **2D Clean Architecture & 11-Domain Vertical Isolation** guardrails (`AGENTS.md`, `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`).

---

## 1. Confirmed Decisions & Codebase Alignments

### Confirmed Product Decisions
1. **Landing Page Standalone Flow**: Add a direct **PDF Workbench** entry card on `#view-landing` (`homeActPdfWorkbench`, icon `ui/pdf-file`) opening `openPdfWorkbench({ returnView: "landing" })`. Standalone Workbench supports:
   - **Export Asset**: Opens native folder picker via `shell.dialog.openFolder` so the user explicitly picks the export folder, then invokes `pdf.figure.extract` with `outputDirectory` set to that chosen path.
   - **Send to Session...** (single figure, batch queue, and outline chapter unpack): Opens a compact target-session picker popover listing existing sessions (`session.list`) plus an inline **+ Create New Session** quick-action (`session.create`, including required Subject and optional Topic fields per taxonomy rules), then routes items into the chosen session with a one-click jump into Authoring Studio.
   - When opened in context from a specific spec (`Organize` or `Spec Editor`), the primary CTA remains **Apply to `<Spec>`**.
2. **Curated ONNX Model Catalog with Multi-File Sidecar Bundle Support (Decision B)**:
   - Dropdown **Layout Model Selector** in **both** PDF Workbench header and Settings modal.
   - Curated catalog entries:
     - `doclayout-yolo-docstructbench` — *DocLayout-YOLO · DocStructBench (1024px — Academic & Papers)* (single self-contained `.onnx` file).
     - `doclayout-yolo-doclaynet` — *DocLayout-YOLO · DocLayNet (Multi-Column Textbooks & General)* (multi-file sidecar bundle: `.onnx` + `.onnx.data` + `.names.json`).
     - `doclayout-yolo-dynamic` — *DocLayout-YOLO · Dynamic Aspect (Slides & Wide Pages)* (multi-file sidecar bundle: `.onnx` + `.onnx.data` + `.names.json`).
     - `builtin-geometric` — *Built-in Geometric (Offline / Zero-GPU Fallback)*.
     - *Custom `.onnx` File...* — native file picker invoking `pdf.model.set`.
   - Every downloadable artifact in a single-file or multi-file bundle enforces pinned SHA-256 verification (`RequirePinnedSha256 = true`), stages downloads atomically into temp `.part` files, validates ONNX protobuf & optional sidecar `.names.json`, moves all bundle files together, and rolls back cleanly with zero leftover files on any failure or SHA-256 mismatch.
3. **"Reset to Default" Semantics**:
   - Always resets the active layout model to **Built-in Geometric** (`heuristic-fallback`, `catalogModelId = "builtin-geometric"`), even when curated ONNX models are installed on disk.
4. **Decluttered Workbench UI with Zero Option Loss**:
   - Single-row compact Workbench header (removing `.pdf-wb-sourcebar` and eliminating duplicate window title text so `#titlebarCenter` is the sole title pill).
   - Collapsible left rail (`256px` / `0px`) with compact Page Stepper + filterable **Jump to page...** popover (*All* / *With Figures* / *Suspect*) and Outline tab.
   - Collapsible right inspector (`296px` / `0px`, auto-revealing on box selection) focused on selected Figure Properties, KaTeX Equation card, or Stage 2 Mask Styling & Proofreading.
   - Grouped popovers with mutually exclusive `activePopover` state (`pdfMenu`, `modelMenu`, `qualityMenu`, `optionsMenu`, `pageJump`, `sessionPicker`), Escape and outside-click dismissal.
   - Floating bottom-center zoom bar (`-`, `100%`, `+`, `Fit`) and clustered Stage 2 toolbar (*Detect* | *Draw* | *Clear Masks* | contextual *Crop & Masks / GFM Table*).
   - Non-blocking inline prompt (*"Model changed — Re-index this PDF now?"*) when switching models while a PDF is open.

### Verified Codebase Discrepancies & Architectural Resolutions
1. **Built-in Geometric Auto-Promotion Override**:
   - *Issue*: `PdfAnalysisOrchestratorHelper.cs:35` calls `RuntimeModelActivationHelper.TryPromotePretrainedModelAsync`, which automatically replaces any `IsBuiltIn == true` profile with DocStructBench whenever the pretrained `.onnx` exists on disk.
   - *Fix*: Persist nullable `CatalogModelId` on `OnnxModelProfile` (private setter) and in `PdfModelConfig` (recreated cleanly by `PdfAppSettingsSchemaContributor` under Meloberry's zero-backward-compatibility rule). `ResetModelHandler` and explicit selection of `"builtin-geometric"` stamp `CatalogModelId = OnnxModelProfile.BuiltInCatalogId`. `TryPromotePretrainedModelAsync` skips promotion whenever `CatalogModelId == OnnxModelProfile.BuiltInCatalogId`.
2. **Model-Aware Document & Vault Caching**:
   - *Issue*: `SqliteDocumentWorkspaceRepository.FindDocumentBySourcePdfAsync`, `IngestPdfHandler`, `BundleDocumentUseCase`, `Media/IngestPdfUseCase`, and `Media/ExtractPdfFiguresUseCase` reuse cached documents without verifying that `Document.ModelName` matches the currently active model.
   - *Fix*: Add optional `expectedModelName` filtering on `IDocumentWorkspaceRepository.FindDocumentBySourcePdfAsync` and check active model in `IngestPdfHandler` & `BundleDocumentUseCase`. Expose `GetActiveModelNameAsync` on `IPdfFigureExtractionPort` (implemented in `Infrastructure/Orchestration/InProcessPdfExtractionAdapter.cs`) so `Media` handlers (`IngestPdfWithCacheHandler`, `ExtractPdfFiguresHandler`) validate Vault `PdfCacheKey` model parity without violating `Media` vertical isolation.
3. **Standalone "Send to Session" Routing & Extraction Parity**:
   - *Issue*: `ApplyPdfToSpecHandler` does not create/append a spec when `ComponentId`/`SpecId` are omitted, while `BatchApplyPdfItemsHandler` lacks single-figure extraction flags and passes `SpecTopic: rawTopic` instead of `canonicalTopic` at `PdfSpecBridgeWorkflows.cs:744` (causing `"equation"`/`"formula"` items to fail with `Pdf.InvalidTopic`).
   - *Fix*: Fix `BatchApplyPdfItemsHandler` to pass `canonicalTopic` and forward full extraction flags (`obfuscateLabels`, `emitCoords`, `includeCaption`, `tightLabelMasks`, `maskStyle`, `maskColorHex`, `splitPanels`, `preserveVectors`, `tableFormat`, `labelOverrides`) for both standalone single-figure sends and multi-figure batch queues.
4. **DocLayNet Class Mapping & Dynamic Tensor Shapes**:
   - *Issue*: `YoloLayoutDecoder.ClassifyAndCollect` omits DocLayNet's hyphenated/chrome labels (`Section-header`, `List-item`, `Page-header`, `Page-footer`, `Footnote`), causing them to fall through into `FigureCategory.Region`. `OnnxProtobufCodec` defaults dynamic input dimensions to `640` instead of `1024` (rounded to multiples of `32`) and ignores sibling `<stem>.names.json` class maps.
   - *Fix*: Extend `YoloLayoutDecoder` class mapping for DocLayNet labels; update `OnnxProtobufCodec` and `NativeOnnxRuntimeSessionHost` to default dynamic dims (`<= 0`) to `1024×1024` rounded to multiples of `32` and load sibling `<stem>.names.json` (JSON object `{ "0": "Caption", ... }` or JSON string array).
5. **Cross-View Download Progress & Single Titlebar**:
   - *Issue*: `live-events.js` routes `pdf.progress` only to `workbench-controller`, dropping progress events while Settings is open; Workbench renders a duplicate title inside `.pdf-wb-topbar`.
   - *Fix*: Broadcast `pdf.progress` and `pdf-model-changed` through `appState` so both Workbench and Settings stay synchronized; remove the duplicate title from `.pdf-wb-topbar`.

---

## 2. Strict Architecture & Engineering Guardrails (Mandatory)

Every commit and edit MUST preserve all invariants verified by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs` and `AGENTS.md`:

- **Horizontal Layer Isolation**:
  - `Meloberry.Domain` (`net10.0`): Zero project/NuGet dependencies, zero `System.Console`, **non-public constructors and non-public property setters** on domain entities (`OnnxModelProfile`, `PdfDocument`, `DocumentFigure`, `PdfExtractionDefaultsProfile`, IR entities, `PendingSpecItem`).
  - `Meloberry.Application` (`net10.0`): Depends **only** on `Meloberry.Domain` and `Microsoft.Extensions.DependencyInjection.Abstractions`. Never references Infrastructure, CLI, GUI, SQLite, PDFiumCore, ONNX Runtime, SkiaSharp, `System.Console`, `Environment.GetEnvironmentVariable`, or `Directory.GetCurrentDirectory`.
  - `Meloberry.Infrastructure` (`net10.0`): Implements Application ports; no CLI/GUI references; no raw `gdiplus.dll` P/Invoke.
  - `Meloberry.Gui` (`net10.0-windows`): Pure Win32 HWND + WebView2 (zero WinForms/WPF/WinRT); only `Meloberry.Gui.Hosting` may reference `Meloberry.Infrastructure`, SQLite, `PDFiumCore`, `Microsoft.ML.OnnxRuntime`, or `SkiaSharp`.
- **Zero-Exception 11-Domain Vertical Isolation**:
  - `Pdf` references only `["Kernel", "Pdf"]`.
  - `Media` references only `["Kernel", "Media"]`. Cross-domain `Media` ↔ `Pdf` wiring stays strictly behind `IPdfFigureExtractionPort` implemented in `Infrastructure/Orchestration/InProcessPdfExtractionAdapter.cs`.
  - Multi-domain orchestration workflows (`PdfSpecBridgeWorkflows`, `PdfUnpackAndCitationWorkflows`) remain in `Application/Orchestration/`.
- **Zero Backward Compatibility Shims**:
  - No legacy migration tables, deprecated aliases, or fallback parsers. Update `PdfModelConfig` schema cleanly and update all callers/tests directly.
- **Compiler, Security & Test Integrity**:
  - `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` on all `src/` projects; zero `#pragma warning disable` / `<NoWarn>`.
  - Preserve `PathConfinement`, pinned SHA-256 download enforcement, atomic staging/rollback, and `AllGuiWebAssetUiIcons_ResolveToSvgFilesOnDisk`.
  - Never weaken any existing test or architecture rule.

---

## 3. Phased Execution Plan (Strict TDD — Failing Tests First)

### Phase 0 — Failing Tests First (Zero `src/` Changes)
Create two new test suites that compile cleanly with 0 warnings against current `src/` and fail at runtime on every missing capability or bug:

1. **`tests/Meloberry.UnitTests/Pdf/PdfWorkbenchModelCatalogAndCacheTests.cs`**
   - `YoloLayoutDecoder_ClassifiesDocLayNetClasses_WithoutFalseRegionFigures`
   - `OnnxProtobufEngine_ResolvesDynamicInputDimsTo1024MultipleOf32_AndLoadsSiblingNamesJson`
   - `ResetModelHandler_AlwaysResetsToBuiltInGeometric_AndPreventsAutoPromotionOnSubsequentIngest`
   - `IngestPdfHandler_DoesNotServeStaleCachedDocument_WhenActiveModelChanges`
   - `IngestPdfWithCacheHandler_DoesNotReuseVaultCacheKey_WhenCachedDocumentModelDiffersFromActiveModel`
   - `BatchApplyPdfItemsHandler_AppliesFormulaAndEquationItems_WithoutInvalidTopicError`
2. **`tests/Meloberry.GuiTests/PdfWorkbenchRedesignTests.cs`**
   - `PdfModelCatalogRpc_ListsCuratedModelsAndBuiltInGeometricWithActiveSelection`
   - `PdfModelSelectCatalogRpc_DownloadsMultiFileSidecarBundle_VerifiesSha256_StreamsProgress_AndRollsBackOnMismatch`
   - `PdfModelResetRpc_AlwaysResetsToBuiltInGeometric_AndReturnsCatalogModelId`
   - `PdfBatchApplyRpc_ForwardsFullExtractionOptions_AndEquationTopic_ForStandaloneSendToSession`
   - `GuiWebAssets_VerifyDirectLandingEntry_ModelSelector_OpenFolderExport_AndDeclutteredWorkbench`

**Exit Gate for Phase 0**: `dotnet test` compiles with 0 errors and 0 warnings, `Meloberry.ArchitectureTests` passes 100%, and all new Phase 0 tests fail (verified RED baseline).

---

### Phase 1 — Core Backend: Model Catalog, Multi-File Sidecar Bundles, Decoder & Model-Aware Cache
- **`Meloberry.Domain/Pdf/Models/`**:
  - Update `OnnxModelProfile`: add `BuiltInCatalogId = "builtin-geometric"`, `DocStructBenchCatalogId = "doclayout-yolo-docstructbench"`, `DocLayNetCatalogId = "doclayout-yolo-doclaynet"`, `DynamicAspectCatalogId = "doclayout-yolo-dynamic"`, nullable `CatalogModelId` (private setter), `CreateDefault(..., string? catalogModelId = null)`, `CreateBuiltInExplicit()`, `CreateCustom(..., string? catalogModelId = null)`, `Rehydrate(..., string? catalogModelId = null)`.
  - Add `LayoutModelArtifactSpec` & `LayoutModelCatalogDescriptor` domain records (zero external dependencies).
- **`Meloberry.Application/Pdf/Models/`**:
  - Add `LayoutModelCatalogEntryDto`, `LayoutModelCatalogArtifactDto`, `ModelCatalogResponse`, `ILayoutModelCatalogService` port.
  - Add `GetModelCatalogQuery` / `GetModelCatalogHandler` and `SelectCatalogModelCommand` / `SelectCatalogModelHandler` (with `Action<string>? onProgress`).
  - Extend `ModelInfoResponse` with `CatalogModelId`.
  - Update `ResetModelHandler` to save `OnnxModelProfile.CreateBuiltInExplicit()` (`CatalogModelId = BuiltInCatalogId`) so Reset always selects Built-in Geometric and prevents silent auto-promotion.
  - Update `RuntimeModelActivationHelper.TryPromotePretrainedModelAsync` to skip auto-promotion when `current.CatalogModelId == OnnxModelProfile.BuiltInCatalogId` and stamp `DocStructBenchCatalogId` when promoting DocStructBench.
- **`Meloberry.Application/Pdf/` & `Meloberry.Application/Media/` & `Meloberry.Application/Orchestration/`**:
  - Add optional `string? expectedModelName = null` to `IDocumentWorkspaceRepository.FindDocumentBySourcePdfAsync`; pass active model name from `IngestPdfHandler`, `ExtractFiguresHandler`, and `BundleDocumentHandler`.
  - Add `GetActiveModelNameAsync` (default method returning `null`) to `IPdfFigureExtractionPort`; implement in `InProcessPdfExtractionAdapter`; verify cached document model match in `Media/IngestPdfWithCacheHandler` and `Media/ExtractPdfFiguresHandler`.
  - Fix `BatchApplyPdfItemsHandler` (`SpecTopic: canonicalTopic`) and extend `BatchPdfQueueItem` / `BatchApplyPdfItemsCommand` with full single-figure extraction options (`ObfuscateLabels`, `EmitCoords`, `IncludeCaption`, `TightLabelMasks`, `MaskStyle`, `MaskColorHex`, `SplitPanels`, `PreserveVectors`, `TableFormat`).
  - Register new handlers in `Application/DependencyInjection.cs`.
- **`Meloberry.Infrastructure/Pdf/`**:
  - Extend `PdfInfrastructureOptions` with curated bundle URLs and per-file pinned SHA-256 settings (defaulting `RequirePinnedSha256 = true`).
  - Implement `LayoutModelCatalogService` (multi-file sidecar staging into `.part` files, per-file pinned SHA-256 verification, protobuf + `.names.json` validation, atomic commit, full rollback on any mismatch or error, and cleanup on runtime uninstall).
  - Update `OnnxProtobufCodec` to load sibling `<stem>.names.json` (dict or array) and resolve dynamic spatial dims (`<= 0`) to `1024×1024` (rounded to multiples of `32`).
  - Update `NativeOnnxRuntimeSessionHost` to enforce multiple-of-32 dynamic dims (`1024` default) and load sibling `.names.json` if embedded metadata is absent.
  - Update `YoloLayoutDecoder.ClassifyAndCollect` to classify DocLayNet classes (`section-header`, `list-item`, `page-header`, `page-footer`, `footnote`).
  - Update `PdfAppSettingsSchemaContributor` and `SqliteModelSettingsRepository` with `CatalogModelId`.
  - Update `SqliteDocumentWorkspaceRepository.FindDocumentBySourcePdfAsync` to filter candidates by `expectedModelName` when provided.
  - Register `ILayoutModelCatalogService` in `Infrastructure/DependencyInjection.cs`.

---

### Phase 2 — GUI Bridge & Decluttered Frontend Studio
- **`src/apps/Meloberry.Gui/Bridge/Controllers/Pdf/PdfRpcController.cs`**:
  - Add `pdf.model.catalog` and `pdf.model.selectCatalog` (streaming `pdf.progress` events with `stage: "model.download"`).
  - Forward full single-figure extraction options in `HandleBatchApplyToSpecAsync`.
- **Shared State & Live Events (`WebAssets/js/core/state.js`, `domains/shell/live-events.js`)**:
  - Add `pdfModelCatalog`, `pdfModelInfo`, and `pdfProgress` to `appState`; broadcast `pdf.progress` and `pdf-model-changed` across Workbench and Settings.
- **Landing Page (`domains/home-library/home-view.js`, `main.js`)**:
  - Add `#homeActPdfWorkbench` action card (`ui/pdf-file`, *"PDF Workbench"* / *"Extract figures, tables, equations, or chapters from any PDF."*).
  - Wire `onSelectWorkflow("pdf-workbench")` to `openPdfWorkbench({ returnView: "landing" })`.
- **Settings Modal (`domains/shell/settings-modal.js`)**:
  - Replace read-only `#spdfModelPath` input with the curated Layout Model Selector dropdown (displaying status/size/tabular-nums, inline download progress, Custom `.onnx` picker, and Reset to Built-in Geometric).
  - Keep Confidence & IoU thresholds, DirectML/CPU runtime controls, and cache clear intact; emit `pdf-model-changed` on model updates.
- **Decluttered PDF Workbench (`domains/pdf-workbench/*`, `styles/pdf-workbench.css`)**:
  - Compact single-row header (no duplicate window title): `[←]`, `[PDF: Filename ▾]` document popover (Vault list, Browse, Direct Path input, Re-index, Check Quality, engine status), `[Model: Active ▾]` dropdown (curated + Built-in Geometric + Custom `.onnx`), `[N notices]` quality popover, `[1. Page & Boxes | 2. Figure & Masks]`, `[⚙ Options]` popover (all extraction flags/DPI/format/preset), and contextual/standalone primary CTA (**Export Asset** via `shell.dialog.openFolder` + **Send to Session...** picker with existing sessions & inline **+ Create New Session**).
  - Non-blocking inline re-index prompt bar when switching models with an open PDF (*"Model changed — Re-index this PDF now?"*).
  - Collapsible left rail (`256px`/`0px`) with compact Page Stepper + filterable **Jump to page...** popover (*All* / *With Figures* / *Suspect*) and Outline tab (wired to target-session picker in standalone mode).
  - Collapsible right inspector (`296px`/`0px`, auto-reveals on box selection) focused on selected Figure Properties, KaTeX Equation card, or Stage 2 Mask Styling & Proofreading.
  - Floating bottom-center zoom bar (`-`, `100%`, `+`, `Fit`) and grouped Stage 2 toolbar clusters.

---

### Phase 3 — Documentation Sync & Final Verification Gate
- Update `docs/GUI.md` and `docs/ARCHITECTURE.md` to document the Landing Page PDF Workbench entry, `pdf.model.catalog` / `pdf.model.selectCatalog` RPCs, multi-file ONNX bundle support, and model-aware caching.
- Run full verification gate:
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1
  ```
- Confirm 0 warnings and 100% passing across `Meloberry.UnitTests`, `Meloberry.CliTests`, `Meloberry.GuiTests`, and `Meloberry.ArchitectureTests`.
