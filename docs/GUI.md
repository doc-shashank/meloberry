# Meloberry GUI Studio (`Meloberry.Gui`)

`Meloberry.Gui` (`Meloberry.exe`) is a Windows desktop authoring studio built on a **pure Win32 HWND + Microsoft Edge WebView2** shell (`net10.0-windows`, zero WinForms/WPF, zero WinRT projections).

---

## Launch Flags & Single-Instance Handoff

| Flag | Description |
| :--- | :--- |
| `--workspace <dir>` | Activate `<dir>` on launch (or hand off to the already-running instance via `WM_COPYDATA`). |
| `--app-data <dir>` | Override the `%LOCALAPPDATA%\Meloberry\studio` user-data directory (`app_settings.db`, `review_schedule.db`, `uploads/`, `pdf_cache/`, `onnx/`, `webview2/`). |
| `--borderless` | Use the default 50px extended titlebar chrome (enabled by default). |
| `--native-frame` | Opt out of custom borderless chrome and render the standard OS window frame. |
| `--smoke-report <path>` | Boot Win32 + WebView2, verify `workspace.list` and `pdf.runtime.status` RPC round-trips, write a JSON report to `<path>`, and exit. |

### Single-Instance Mutex & `WM_COPYDATA`
Each `--app-data` scope acquires a named mutex (`Local\Meloberry.Gui.SingleInstance.<hash>` or `Default`). Launching a second instance with the same `--app-data` focuses the existing window and forwards `--workspace <dir>` over `WM_COPYDATA`, triggering the `shell.workspace.switched` push event.

---

## Virtual Hosts & Asset Security

WebView2 maps two local virtual origins (never exposing arbitrary host filesystem paths):
- **`https://app.meloberry.local/`** — Serves `WebAssets/` (`index.html`, `styles/`, `js/`, `icons/ui/`).
- **`https://assets.meloberry.local/__mby_file__/<token>/<filename>`** — Serves registered workspace image & rendered PDF page previews (`IAssetPreviewHost`) with file-version cache busting (`?v=<ticks>-<bytes>`).

---

## Workflows & UI Features

1. **Streamlined 5-Card Landing Page:** Left grid features *Create New* across the top row with *Edit Existing* and *Viewer* side-by-side below; right rail stacks *Layout Editor* and *Media Library* 50/50. Includes a **Due Today (N)** spaced-repetition pill opening a cross-workspace review deck directly in *Viewer*, recent workspaces switcher, and live sync status pill.
2. **Create New (`create-flow.js`):**
   - **Agentic Pipeline** (requires `mby` CLI; exports `AGENTS.md`, `mby_builder.py`, and `./docs/`, and generates AI handoff prompts).
   - **Manual Studio** (skips `AGENTS.md`; full visual component/spec organizer with Board & 1:1 19-spec WYSIWYG Canvas modes, drag-and-drop FLIP reordering, subtype/mode picker with 31 subtype `SpecIcons`, authoring notes, inline form/JSON/Markdown editor, and a prominent **`Extract from PDF (Recommended)`** CTA in both Spec Content Modals and 1:1 Canvas Popovers).
3. **Edit Existing (`edit-flow.js`):** Opens an existing `.mbypkg` archive or workspace folder into a mutable draft, preserving assets and layout overrides.
4. **Viewer (`viewer.js`):** Opens compiled WebApp directories or `.mbypkg` archives in an embedded local HTTP preview (`IViewerSessionManager`) with live theme switching (`postMessage`).
5. **Media Library (`media-library.js`):** Browse deduplicated Vault PDFs & images, launch **`Open in PDF Workbench`** directly on any Vault PDF (indexed in-place with zero duplicate PDF copies), optimize images, and prune unused assets.
6. **Contextual Sliding PDF Figure & Mask Workbench (`pdf-workbench.js`):**
   - Full-bleed sliding view (`#view-pdf-workbench`) pre-configured for the exact target spec (`relabel`, `diagram-explore`, `table`, `image`, or question specs) — never cluttering the Landing Page.
   - **Page & Bounding-Box Stage:** Full PDF page viewer with thumbnail/page jumper, anomaly lint badges, draggable/resizable figure boxes (`pdf.figure.patch`), `+ Draw Box` (`pdf.figure.add`), category selector, and sub-panel split controls.
   - **Figure & Mask Stage:** Zoom/pan cropped figure canvas with `Auto-Detect Labels` (`pdf.mask.auto`), `+ Draw Rect Mask` & `+ Draw Polygon Mask` (`pdf.mask.add`), inline label-text proofreading list, live mask style/color/tight-ink controls, and GFM table preview.
   - Clicking **`Apply to Spec`** (`Ctrl+Enter`) runs `pdf.workbench.applyToSpec`, writes the asset to `assets/`, populates spec data (`imagePath` + `boxes` / `hotspots` / `headers+rows` / `caption`), and slides straight back to the draft.
7. **Direct-Core 19-Spec Layout Editor (`layout-editor.js`):**
   - Requests HTML directly from `GetLayoutEditorHtmlHandler` (`LayoutEditorTransportMode.HostBridge`) via the `layout.editor.html` RPC and renders it in `<iframe srcdoc>` without starting `HttpLocalWebHost`.
   - Communicates via `window.parent.postMessage` (`mby-layout-rpc` / `mby-layout-rpc-res`) bridged to `layout.get` (`includeAllSpecs: true`), `layout.save`, and `layout.reset`.
8. **Native Settings Modal (`#settingsModal`):** Houses the 4 themes (`Berry`, `Light`, `Dark`, `Paper`), host/CLI paths, export folder selector, and the full **PDF Extraction & ONNX Engine** panel (DirectML/CPU provider download/switch/remove, document cache status & clear, plus collapsible Extraction Defaults & multi-role ONNX Model Slot controls for `layout`, `segmentation`, and `text-det`). Idle ONNX DirectML GPU sessions automatically evict after 2 minutes of inactivity.

---

## JSON-RPC Bridge Reference

All WebView -> Host requests use `RpcMessageEnvelope` (`{ id, method, params }`) and receive `{ id, ok, data, error }`.

### `WorkflowRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `workflow.activate` | `workspacePath?`, `container?`, `title?`, `description?`, `agenticMode?`, `presetId?` | Activate workspace, initialize draft (optionally applying starter preset), optionally export `AGENTS.md` + `docs/` + `mby_builder.py`, and start file watcher. |
| `workflow.openPackageForEdit` | `packagePath`, `workingDirectory?`, `activateAgentBridge?` | Unpack `.mbypkg` into an editable workspace draft and start watching. |
| `viewer.open` | `targetPath` | Serve a WebApp directory or `.mbypkg` via `IViewerSessionManager`. |
| `viewer.close` | — | Close the active viewer session. |

### `WorkspaceRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `workspace.list` | `directory?`, `includeAll?` | List discovered workspaces in `directory` or `.meloberry/workspaces/`. |
| `workspace.discoverWebApps` | `directory?` | Discover compiled WebApp folders (`index.html`). |
| `workspace.discoverPdfs` | `directory?` | Discover Vault-linked & local `.pdf` files for the workspace. |
| `workspace.assets.add` | `sourceFilePath`, `address?`, `targetDirectory?`, `kind?` | Copy/hash an image or Markdown file into workspace `assets/` or `notes/`. |
| `spec.get` | `topics?` / `topic?`, `includeIcons?`, `includeNested?`, `includeTemplates?` | Load spec schemas, mode groups, templates, and embedded `SpecIcons` SVGs. |
| `prime.generate` | `topics?`, `container?`, `format?`, `mode?`, `plainText?`, `blueprint?` | Generate `docs`, `AGENTS.md`, or workflow prompt. |
| `workspace.agents.read` | `workspacePath?`, `container?`, `cliPrefix?` | Read `AGENTS.md` from workspace. |
| `workspace.directory.set` | `directory`, `watch?` | Retarget active workspace directory and `IWorkspaceSignalWatcher`. |

### `DraftRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `draft.get` | `workspacePath?` | Load `.meloberry/draft.json`. |
| `draft.canvas.html` | `workspacePath?`, `componentId?`, `questionSpecId?`, `appTheme?` | Render 1:1 19-spec Organization Canvas HTML with resolved workspace image previews. |
| `draft.mutate` | `op`, `workspacePath?`, `componentId?`, `specId?`, ... | Apply a single draft mutation (component/spec add, update, move, clone, set-content, etc.). |
| `draft.readiness` | `workspacePath?` | Evaluate draft readiness and content validation issues. |
| `draft.finalize` | `workspacePath?`, `outputDirectory?`, `outputParentDirectory?`, `includeAllThemes?`, `verifyWeb?`, `staticVerifyOnly?`, `allowPlaceholders?`, `exportTarget?`, `packageOutputPath?`, `targetPlatform?`, `includeLayout?` | Compile `.meloberry/draft.json` into a workspace DB + WebApp or `.mbypkg`. |
| `preset.list` / `save` / `delete` / `apply` | `presetId`, `workspacePath?`, ... | Manage and apply built-in and custom `.mbypreset` blueprints. |

### `LayoutRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `layout.get` | `targetType?`, `includeAllSpecs?` | Read layout bounds and current/default values (`app_settings.db`). |
| `layout.set` | `targetType`, `property`, `value` | Update one bounded layout property. |
| `layout.save` | `profiles` | Batch-save Tier-1/Tier-2 layout profiles. |
| `layout.reset` | `targetType`, `keys?` | Reset one profile (or specific keys) to defaults. |
| `layout.editor.html` | `targetComponent?` | Return self-contained Layout Editor HTML configured for `HostBridge` `postMessage`. |

### `PdfRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `pdf.runtime.status` / `install` / `uninstall` | `provider?`, `includeModel?`, `keepModel?` | Manage in-process ONNX Runtime (`directml`/`cpu`) and DocLayout-YOLO weights. |
| `pdf.model.info` / `set` / `threshold` / `reset` | `modelPath?`, `confidenceThreshold?`, `iouThreshold?` | Inspect and configure the DocLayout-YOLO ONNX model and detection thresholds (`app_settings.db`). |
| `pdf.config.get` / `update` / `reset` | `dpi?`, `format?`, `maskStyle?`, `maskColorHex?`, `tightBounds?`, `preserveVectors?`, ... | Read, update, and reset native PDF extraction defaults (`app_settings.db`). |
| `pdf.cache.status` / `clear` | — | Report and clear cached PDF document indexes (`pdf_cache/index.db`). |
| `pdf.doc.ingest` / `get` / `check` / `outline` | `pdfPath`, `documentId`, `workspaceDirectory?`, `confidenceOverride?`, `refresh?`, `password?` | Ingest/re-index PDFs (including password-protected PDFs), fetch metadata, run missing-figure quality checks, and extract bookmark/heading outlines. |
| `pdf.page.render` | `documentId`, `pageNumber?`, `dpi?`, `overlay?` | Render a PDF page via PDFium and register its preview URL under `https://assets.meloberry.local/`. |
| `pdf.figure.add` / `patch` / `delete` / `extract` / `ocr` | `documentId`, `figureId`, `pageNumber`, `x`, `y`, `width`, `height`, `saveAsMasks?`, `dpi?`, ... | Surgically add, resize/move, delete, extract figures, or run local Windows OCR on raster diagrams. |
| `pdf.equation.extract` | `figureId`, `pageNumber?` | Reconstruct KaTeX-ready LaTeX from PDF vector/glyph geometry with Windows OCR and image fallback advisories. |
| `pdf.mask.list` / `auto` / `add` / `remove` / `clear` | `figureId`, `x`/`y`/`width`/`height` or `polygon`, `labelText?`, `style?`, `colorHex?`, `maskIndex?` | Manage rectangle and polygon label obfuscation masks on figures. |
| `pdf.workbench.applyToSpec` / `batchApplyToSpec` | `figureId` or `items[]`, `specTopic`, `workspacePath?`, `equationLatex?`, `preferEquationImage?`, ... | Extract and apply single or multi-item PDF queues (`relabel`, `diagram-explore`, `table`, `equation`, `image`) atomically with page `sourceCitation` metadata. |
| `pdf.workbench.unpackToDraft` | `documentId`, `workspacePath?`, `sections[]?`, `includeText?`, `includeFigures?`, `includeTables?`, `includeEquations?` | Unpack selected PDF outline chapters/sections into Article draft specs with page citations. |
| `pdf.citation.open` | `pageNumber`, `documentId?`, `sourcePath?`, `figureId?`, `region?` | Resolve a study card's citation back-link to its indexed PDF page and bounding region for Workbench jump-to-source. |

### `ReviewRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `review.status` | `limit?`, `workspaceId?`, `questionKind?` | Query spaced-repetition queue status and due cards from `<app-data>/review_schedule.db`. |
| `review.openDeck` | `limit?`, `workspaceId?`, `questionKind?`, `pruneOrphans?` | Compile due cross-workspace items via `BuildReviewDeckWorkflow` and serve them in the embedded Viewer. |

### `ShellRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `shell.window.minimize` / `maximize` / `close` / `drag` | — | Native Win32 window chrome controls. |
| `shell.dialog.openFile` / `saveFile` / `openFolder` | `title?`, `filter?`, `defaultFileName?`, `initialDirectory?` | Native Win32 file/folder dialogs (`comdlg32` / `shell32`). |
| `shell.openPath` | `path` | Open a file or folder in Windows Explorer / default handler. |
| `shell.assets.map` | `filePaths` | Register local image files under `https://assets.meloberry.local/`. |
| `shell.host.info` | — | Return host version, borderless state, and paths. |
| `shell.toolchain.status` | — | Return `mby` CLI availability and native PDF/ONNX runtime readiness. |

### Host -> WebView Push Events (`WorkspaceEventBridge`)
| Event Name | Source | Payload Summary |
| :--- | :--- | :--- |
| `workspace.draftUpdated` | `FileSystemWorkspaceSignalWatcher` / `IWorkspaceEventBus` | `{ workspacePath, op, summary, targetComponentId?, targetSpecId?, source, signalPath?, draft? }` |
| `workspace.assetsUpdated` | `FileSystemWorkspaceSignalWatcher` / `IWorkspaceEventBus` | `{ workspacePath, changedPaths, source }` |
| `workspace.webappBuilt` | `FileSystemWorkspaceSignalWatcher` / `IWorkspaceEventBus` | `{ workspaceId, webOutputPath, title, source }` |
| `pdf.progress` | `PdfRpcController` | `{ stage, message, documentId?, figureCount?, current?, total?, percent? }` |
| `shell.window.stateChanged` | `Win32Window` | `{ maximized }` |
| `shell.workspace.switched` | `WM_COPYDATA` handoff | `{ workspacePath }` |

---

## Live Cross-Process Sync

When an external agent runs `mby draft`, `mby pdf extract`/`unpack`, or `mby build`, the CLI appends a JSON line to `<workspace>/.meloberry/events.jsonl` (unless `--no-signal` or `MBY_SIGNAL=0` is set). `FileSystemWorkspaceSignalWatcher` tails `.meloberry/events.jsonl` from EOF and watches `assets/`, forwarding events through `WorkspaceEventBridge` to the WebView UI so cards pulse and refresh in real time.
