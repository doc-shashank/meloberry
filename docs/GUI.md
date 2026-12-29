# Meloberry GUI Studio (`Meloberry.Gui`)

`Meloberry.Gui` (`Meloberry.exe`) is a Windows desktop authoring studio built on a **pure Win32 HWND + Microsoft Edge WebView2** shell (`net10.0-windows`, zero WinForms/WPF, zero WinRT projections).

---

## Internal 8-Domain Architecture

Both the C# JSON-RPC controllers (`Bridge/Controllers/<Domain>/`) and frontend ES modules (`WebAssets/js/core/` + `WebAssets/js/domains/<domain>/`) are organized into 8 clean internal domains inside the single `Meloberry.Gui` host:

1. **`shell/`** — Extended 50px titlebar chrome, 4 themes, Settings modal, Notifications, Active Session / AI Workbench menu, and in-process `WorkspaceEventBridge` listeners (`pdf.progress`, `shell.window.stateChanged`, `meloberry.openCitation`, `shell.workspace.switched`).
2. **`home-library/`** — Centered time-aware Home screen (`home-view.js`), dedicated **Sessions** view (`sessions-view.js`, backed by `session.*` with Refresh & window-focus reload), Library-first Create New (no folder picking), `.mbypkg` SHA-256 inspector & conflict resolution import modal, and multi-session Course Pack bundler.
3. **`authoring/`** — Drag-and-drop Board & 1:1 19-spec Canvas modes, guided point-and-click forms for **all 19 ContentSpecs** (including image flashcards/MCQs and recursive `case` sub-questions), lossless auto-save directly to `<SessionId>.db` + `PendingSpecs` (`session.mutate`), live readiness diagnostics, `.mbypreset` library + import/export, and Export (`session.export`, supporting strict or opt-in `skipInvalid` export).
4. **`pdf-workbench/`** — Full-bleed sliding PDF Figure & Mask Workbench (`spec-presets`, `page-stage`, `mask-stage`, `outline-panel`, `batch-queue`, `workbench-controller`).
5. **`media/`** — Deduplicated SHA-256 Media Library Vault browser with direct **Upload to Vault**, image optimization, orphan cleanup, and active-session asset hygiene.
6. **`viewer/`** — Embedded local HTTP Study Reader for Managed Library sessions (`session.study` with automatic partial rendering + `skippedItems[]` notice), standalone `.mbypkg` archives / WebApp folders, and spaced-repetition Review/Cram decks.
7. **`analytics/`** — Spaced-Repetition Dashboard with KPIs, 14-day forecast & accuracy SVGs, Topic Knowledge Map, hydrated leech diagnostics, exam cramming, mobile `.mbypkg` Review Pack export, refKey card link repair, and offline/Android `.analysis.json` sync.
8. **`layout-editor/`** — Direct-core 19-spec visual layout customizer (`HostBridge` `postMessage`).

---

## Launch Flags & Single-Instance Handoff

| Flag | Description |
| :--- | :--- |
| `--workspace <dir>` | Activate `<dir>` on launch (or hand off to the already-running instance via `WM_COPYDATA`). |
| `--app-data <dir>` | Override the `%LOCALAPPDATA%\Meloberry\studio` user-data directory (`app_settings.db`, `review_schedule.db`, `uploads/`, `sessions/`, `pdf_cache/`, `onnx/`, `webview2/`). |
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

1. **Centered Home & Dedicated Sessions View (`domains/home-library/home-view.js` & `sessions-view.js`):**
   - **Home (`#view-landing`):** Displays a time-based greeting (`Good morning!`, `Good afternoon!`, `Good evening!`, `A night's work?`) and rotating prompt above a centered single-column stack of 7 uniform-height action buttons: *Create new sessions*, *All sessions*, *Analytics & Review* (with inline due badge), *PDF Workbench*, *Media vault*, *Layout Editor*, and *Reader*.
   - **Sessions (`#view-sessions`):** Lists all Managed Sessions from `%LOCALAPPDATA%\Meloberry\studio\sessions\` (`session.list`) with live search, completeness filter (`All` / `Complete` / `Incomplete` driven by `pendingSpecCount`), explicit **Refresh** button + window-focus reload, inline **Study** (enabled on any non-damaged session with ≥1 valid component), **Edit**, **AI Workbench**, **Rename**, and **Delete** actions, plus top-bar **Import `.mbypkg`** (with SHA-256 verification & copy/overwrite conflict resolution) and **Bundle Course Pack** multi-select export.
2. **Library-First Auto-Save Authoring Studio (`domains/home-library/create-flow.js` & `domains/authoring/`):**
   - **Create New** requires no raw folder picking: enter a title, Subject/Topic taxonomy, description, optional starter preset, and optional source PDFs/images (ingested into the Vault). **Create & Open Studio** initializes `<SessionId>.db` immediately and launches Manual Studio, while **Checkout AI Workbench...** exports a disposable `.meloberry-session` + `AGENTS.md` + `docs/` + `uploads/` + `session.json` folder and opens the AI Handoff Prompt.
   - **Organize** offers Board & 1:1 19-spec Canvas modes, a direct **Import from PDF** toolbar CTA, **Presets** menu (save/import/export `.mbypreset`, with a destructive confirmation modal before `preset.apply` sends `force: true` to replace existing authored content), a quiet **"Saved"** auto-save indicator on every `session.mutate` write, live readiness diagnostics, and guided point-and-click forms for all 19 ContentSpecs (plus a raw JSON tab). Incomplete items auto-save to `PendingSpecs` inside `<SessionId>.db` without losing `SortIndex` or SRS `RefKey`.
   - **Export (`export-view.js`)** runs pre-export readiness checks with one-click **Fix** jumps, offers an opt-in **"Force Export (Skip Incomplete)"** action (`skipInvalid: true`), respects Settings' **Default Export Folder** (`Downloads\Meloberry`), and offers **Study in Reader** immediately on completion.
3. **Contextual & Standalone PDF Figure & Mask Workbench (`domains/pdf-workbench/`):**
   - Directly accessible standalone from the Landing Page (**PDF Workbench** card) or Media Library, or pre-configured in context for a target spec (`relabel`, `diagram-explore`, `table`, `equation`, `image`, or question specs) from Organize / Spec Editor.
   - Compact single-row header with mutually exclusive popovers (`PDF` source menu, curated `Model` selector with `DocStructBench`, `DocLayNet`, `Dynamic Aspect`, `Built-in Geometric`, and custom `.onnx` picker, `Quality` notices, `Options`, filterable `Jump to page...`, and standalone `Send to Session...` picker with inline **+ Create New Session**), collapsible left rail and right inspector, floating bottom-center zoom bar, non-blocking re-index prompt on model changes, and native folder export via `shell.dialog.openFolder`.
   - Supports bounding-box editing, rectangle/polygon label masks, local Windows OCR, KaTeX equation reconstruction, bookmark/heading Outline chapter unpacking (`pdf.workbench.unpackToSession`), and multi-figure Batch Queue import (`pdf.workbench.batchApplyToSpec`) with full single-figure extraction option parity.
4. **Media Library (`domains/media/media-library.js`):** Upload PDFs/images/Markdown directly to the deduplicated Vault (`session.upload`), launch **Open in PDF Workbench**, optimize large images, clean up orphans, and prune unused session assets.
5. **Analytics & Spaced Repetition (`domains/analytics/`):** KPIs, 14-day review forecast & pass-rate SVGs, Topic Knowledge Map, hydrated leech remediation prompts, exam countdown & non-destructive cram decks, portable **Export Review Pack (`.mbypkg`)**, **Repair Card Links** (`review.reconcile`), and offline/Android `.analysis.json` dropzone + watched folder sync.
6. **Direct-Core 19-Spec Layout Editor (`domains/layout-editor/layout-editor.js`):** Renders `GetLayoutEditorHtmlHandler` (`LayoutEditorTransportMode.HostBridge`) in `<iframe srcdoc>` bridged over `postMessage`.
7. **Native Settings Modal (`#settingsModal`):** 4 themes (`Berry`, `Light`, `Dark`, `Paper`), host/CLI paths, **Default Export Folder** (`Downloads\Meloberry`, wired into all exports), the **PDF Extraction & ONNX Engine** panel (DirectML/CPU runtime download/switch/remove, document cache status & clear, extraction defaults, curated Layout Model Selector with multi-file sidecar download progress and Reset to Built-in Geometric, and confidence/IoU thresholds), and **Open Source Notice** (`shell.notices.get`, listing all bundled third-party libraries and the full copyable `NOTICE.txt` license text). Idle ONNX DirectML GPU sessions automatically evict after 2 minutes of inactivity.

---

## JSON-RPC Bridge Reference

All WebView -> Host requests use `RpcMessageEnvelope` (`{ id, method, params }`) and receive `{ id, ok, data, error }`.

### `SessionRpcController` (`Bridge/Controllers/Sessions/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `session.list` | `includeAll?`, `limit?` | List managed study sessions in the built-in Study Library. |
| `session.create` | `title?`, `description?`, `presetId?`, `ensureDefaultComponent?`, `initialUploads?` | Create a managed study session (optionally uploading initial files to the Vault). |
| `session.open` | `sessionId` | Open a managed session into the Authoring Studio, returning `editor`, `readiness`, `uploads`, and `agentsContract`. |
| `session.study` | `sessionId`, `themeOverride?` | Compile a managed session (skipping incomplete items via `SessionRenderSanitizer`) into `session_preview_web` and serve it in the Study Reader, returning `url` and `skippedItems[]`. |
| `session.rename` / `delete` | `sessionId`, `title?`, `description?`, `subject?`, `topic?` | Update metadata or delete a managed study session. |
| `session.upload` / `uploads.list` | `sessionId?`, `sourceFilePath`, `role?` | Upload files into the deduplicated SHA-256 Vault or list a session's linked uploads. |
| `session.workbench.checkout` | `sessionId?`, `targetDirectory`, `copyUploads?`, `copySessionJson?` | Export a disposable AI Workbench (`.meloberry-session`, `AGENTS.md`, `docs/`, `uploads/`, canonical `session.json`). |
| `session.pull` | `sessionId?`, `outputDirectory`, `includeUploads?` | Pull raw `session-metadata.json` & canonical `session.json` into a folder. |
| `session.vault.cleanup` | — | Remove unreferenced orphaned Vault files. |
| `taxonomy.list` / `pruneOrphans` | `subject?`, `status?` | Inspect canonical Subject/Topic hierarchy or prune unused orphaned taxonomy entries. |

### `PackageRpcController` (`Bridge/Controllers/Sessions/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `pkg.inspect` | `packagePath`, `includeCoverThumbnail?`, `checkConflicts?` | Inspect `.mbypkg` metadata, verify SHA-256 manifest integrity, and detect ID conflicts. |
| `pkg.import` | `packagePath`, `conflictPolicy?` (`fail`/`copy`/`overwrite`), `applyGlobalLayouts?` | Import a single session or Course Pack `.mbypkg` into the Study Library. |
| `pkg.exportCourse` | `sessionIds[]`, `title?`, `description?`, `outputPath?`, `defaultExportDirectory?`, `targetPlatform?`, `includeLayout?` | Bundle multiple Published sessions into a single Course Pack `.mbypkg`. |

### `WorkflowRpcController` & `WorkspaceRpcController` (`Bridge/Controllers/Sessions/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `workflow.activate` / `openPackageForEdit` | `workspacePath?`, `packagePath?`, `agenticMode?`, `presetId?` | Activate a raw workspace directory or unpack a `.mbypkg` for editing. |
| `viewer.open` / `close` | `targetPath` | Serve a standalone WebApp directory or `.mbypkg` via `IViewerSessionManager`. |
| `workspace.list` / `discoverWebApps` / `discoverPdfs` | `directory?`, `includeAll?` | Discover workspaces, compiled WebApps, and Vault/local PDFs. |
| `workspace.assets.add` | `sourceFilePath`, `targetDirectory?`, `kind?` | Copy/hash an image or Markdown file into workspace `assets/` or `notes/`. |
| `spec.get` / `prime.generate` / `workspace.agents.read` / `workspace.directory.set` | `topics?`, `format?`, `workspacePath?`, `directory` | Load 19-spec schemas & icons, generate AI handoff prompts, read `AGENTS.md`, or retarget watcher. |

### `AuthoringRpcController` (`Bridge/Controllers/Authoring/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `session.editor.get` / `canvas.html` / `mutate` / `spec.validate` | `sessionId?`, `workspacePath?`, `op`, `topic`, `data?`, ... | Read, render 1:1 canvas, auto-save mutate (valid rows to `ArticleBlocks`/`Questions`, incomplete items to `PendingSpecs`), and live-validate specs directly against `<SessionId>.db`. |
| `session.export` | `sessionId?`, `workspacePath?`, `exportTarget?` (`webApp`/`mbypkg`), `skipInvalid?`, `outputDirectory?`, `defaultExportDirectory?`, `packageOutputPath?`, `targetPlatform?`, `includeLayout?`, ... | Export a managed session as a standalone WebApp or `.mbypkg` (strict by default; opt-in `skipInvalid: true` returns `skippedItems[]`). |
| `preset.list` / `save` / `delete` / `apply` / `import` / `export` | `presetId?`, `filePath?`, `outputFilePath?`, `sessionId?`, `workspacePath?` | Manage, apply (appending preset `PendingSpecs` to `<SessionId>.db`), import, and export `.mbypreset` blueprints. |

### `MediaRpcController` (`Bridge/Controllers/Media/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `media.library.get` / `asset.optimize` / `asset.delete` / `vault.cleanup` | `mediaKind?`, `sha256`, `maxDimensionPx?` | Browse deduplicated Vault assets, optimize large images, delete assets, and clean orphans. |
| `media.session.assets.scan` / `prune` | `workspaceDirectory`, `relativePaths?`, `pruneVaultOrphans?` | Scan and prune unreferenced files in a session's `assets/` folder. |

### `AnalyticsRpcController` & `ReviewRpcController` (`Bridge/Controllers/Analytics/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `analytics.dashboard` / `insights` / `leechThreshold.set` | `workspaceId?`, `windowDays?`, `leechThreshold?`, `leechesOnly?` | Query analytics KPIs, forecast/accuracy charts, topic mastery, and hydrated weak/leech dossiers. |
| `analytics.examTarget.set` / `delete` | `workspaceId`, `examName`, `targetDateUtc`, `dailyCap?` | Configure exam countdown targets and daily review caps. |
| `analytics.ingestReport` / `ingestFolder` | `filePath?`, `inlineJson?`, `folderPath` | Ingest single or watched-folder `.analysis.json` reports (returning `scannedFiles`, `importedCount`, `duplicateCount`, `failedCount`, `totalCardsUpdated`). |
| `review.status` / `openDeck` / `openCramDeck` | `limit?`, `workspaceId?`, `questionKind?`, `leechesOnly?` | Query due queue or launch daily review / non-destructive exam cram decks in Viewer. |
| `review.exportDeck` / `reconcile` | `outputPath?`, `defaultExportDirectory?`, `targetPlatform?`, `workspaceId?` | Export due cards as a portable `.mbypkg` review pack or repair shifted refKey card links. |

### `LayoutRpcController` (`Bridge/Controllers/Layouts/`) & `PdfRpcController` (`Bridge/Controllers/Pdf/`)
- `layout.get`, `layout.set`, `layout.save`, `layout.reset`, `layout.editor.html`
- `pdf.runtime.*`, `pdf.model.*` (including `pdf.model.catalog`, `pdf.model.selectCatalog`, `pdf.model.info`, `pdf.model.set`, `pdf.model.threshold`, `pdf.model.reset`), `pdf.config.*`, `pdf.cache.*`, `pdf.doc.*`, `pdf.page.render`, `pdf.figure.*`, `pdf.equation.extract`, `pdf.mask.*`, `pdf.workbench.*`, `pdf.citation.open`

### `ShellRpcController` (`Bridge/Controllers/Shell/`)
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `shell.window.minimize` / `maximize` / `close` / `drag` / `setTheme` | `theme?` | Native Win32 window chrome controls. |
| `shell.dialog.openFile` / `saveFile` / `openFolder` | `title?`, `filter?`, `defaultFileName?`, `initialDirectory?` | Native Win32 file/folder dialogs (`comdlg32` / `shell32`). |
| `shell.openPath` / `assets.map` / `host.info` / `toolchain.status` / `notices.get` | `path`, `filePath?`, `filePaths?` | Reveal paths, map preview assets, return host metadata + `defaultExportDirectory`, probe CLI/ONNX readiness, and return bundled open-source library attributions + `NOTICE.txt`. |

### Host -> WebView Push Events (`WorkspaceEventBridge`)
- `workspace.draftUpdated`, `workspace.assetsUpdated`, `workspace.webappBuilt`, `pdf.progress`, `shell.window.stateChanged`, `shell.workspace.switched`.

---

## Live Cross-Process Sync

When an external agent runs `mby session save`, `mby pdf extract`/`unpack`, or `mby build`, the CLI appends a JSON line to `<workspace>/.meloberry/events.jsonl` (unless `--no-signal` or `MBY_SIGNAL=0` is set). `FileSystemWorkspaceSignalWatcher` tails `.meloberry/events.jsonl` from EOF and watches `assets/`, forwarding events through `WorkspaceEventBridge` to the WebView UI so cards pulse and refresh in real time.
