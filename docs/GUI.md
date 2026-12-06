# Meloberry GUI Studio (`Meloberry.Gui`)

`Meloberry.Gui` (`Meloberry.exe`) is a Windows desktop authoring studio built on a **pure Win32 HWND + Microsoft Edge WebView2** shell (`net10.0-windows`, zero WinForms/WPF, zero in-process WinRT/ONNX dependencies).

---

## Launch Flags & Single-Instance Handoff

| Flag | Description |
| :--- | :--- |
| `--workspace <dir>` | Activate `<dir>` on launch (or hand off to the already-running instance via `WM_COPYDATA`). |
| `--app-data <dir>` | Override the `app_settings.db` and `webview2/` user-data directory. |
| `--borderless` | Use the default 50px extended titlebar chrome (enabled by default). |
| `--native-frame` | Opt out of custom borderless chrome and render the standard OS window frame. |
| `--smoke-report <path>` | Boot Win32 + WebView2, verify `workspace.list` and `melomg.runtime.status` RPC round-trips, write a JSON report to `<path>`, and exit. |

### Single-Instance Mutex & `WM_COPYDATA`
Each `--app-data` scope acquires a named mutex (`Local\Meloberry.Gui.SingleInstance.<hash>` or `Default`). Launching a second instance with the same `--app-data` focuses the existing window and forwards `--workspace <dir>` over `WM_COPYDATA`, triggering the `shell.workspace.switched` push event.

---

## Virtual Hosts & Asset Security

WebView2 maps two local virtual origins (never exposing arbitrary host filesystem paths):
- **`https://app.meloberry.local/`** — Serves `WebAssets/` (`index.html`, `styles/`, `js/`, `icons/ui/`).
- **`https://assets.meloberry.local/__mby_file__/<token>/<filename>`** — Serves registered workspace image previews (`IAssetPreviewHost`) with file-version cache busting (`?v=<ticks>-<bytes>`).

---

## Workflows & UI Features

1. **Landing Page:** 4 workflow cards (*Create New*, *Edit Existing*, *Viewer*, *Image Extractor*) plus a right-aligned *Layout Editor* card, recent workspaces switcher, and live sync status pill.
2. **Create New (`create-flow.js`):**
   - **Agentic Pipeline** (requires `mby` CLI; optionally writes `AGENTS.md` and generates AI handoff prompts).
   - **Manual Studio** (skips `AGENTS.md`; full visual component/spec organizer, drag-and-drop FLIP reordering, subtype picker with 31 subtype `SpecIcons`, inline Markdown/image/starter editor, and integrated `melomg` quick-extractor).
3. **Edit Existing (`edit-flow.js`):** Opens an existing `.mbypkg` archive or workspace folder into a mutable draft, preserving assets and layout overrides.
4. **Viewer (`viewer.js`):** Opens compiled WebApp directories or `.mbypkg` archives in an embedded local HTTP preview (`IViewerSessionManager`) with live theme switching (`postMessage`).
5. **Image Extractor (`extractor.js`):** Standalone PDF figure ingestion, preview, auto-masking, and label obfuscation via `ProcessMelomgAdapter` (`melomg.exe --json`).
6. **Direct-Core 19-Spec Layout Editor (`layout-editor.js`):**
   - Requests HTML directly from `GetLayoutEditorHtmlHandler` (`LayoutEditorTransportMode.HostBridge`) via the `layout.editor.html` RPC and renders it in `<iframe srcdoc>` without starting `HttpLocalWebHost`.
   - Communicates via `window.parent.postMessage` (`mby-layout-rpc` / `mby-layout-rpc-res`) bridged to `layout.get` (`includeAllSpecs: true`), `layout.save`, and `layout.reset`.
7. **4 Themes:** `Berry` (default), `Light`, `Dark`, and `Paper`, persisted in `localStorage` (`meloberry.gui.theme`) and forwarded to embedded previews.

---

## JSON-RPC Bridge Reference

All WebView -> Host requests use `RpcMessageEnvelope` (`{ id, method, params }`) and receive `{ id, ok, data, error }`.

### `WorkflowRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `workflow.activate` | `workspacePath?`, `container?`, `title?`, `description?`, `agenticMode?` | Activate workspace, initialize draft, optionally write `AGENTS.md`, and start file watcher. |
| `workflow.openPackageForEdit` | `packagePath`, `workingDirectory?`, `activateAgentBridge?` | Unpack `.mbypkg` into an editable workspace draft and start watching. |
| `viewer.open` | `targetPath` | Serve a WebApp directory or `.mbypkg` via `IViewerSessionManager`. |
| `viewer.close` | — | Close the active viewer session. |

### `WorkspaceRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `workspace.list` | `directory?`, `includeAll?` | List discovered workspaces in `directory` or `.meloberry/workspaces/`. |
| `workspace.discoverWebApps` | `directory?` | Discover compiled WebApp folders (`index.html`). |
| `workspace.discoverPdfs` | `directory?` | Discover `.pdf` files in workspace. |
| `workspace.assets.add` | `sourceFilePath`, `address?`, `targetDirectory?`, `kind?` | Copy/hash an image or Markdown file into workspace `assets/` or `notes/`. |
| `spec.get` | `topics?` / `topic?`, `includeIcons?`, `includeNested?`, `includeTemplates?` | Load spec schemas, mode groups, templates, and embedded `SpecIcons` SVGs. |
| `prime.generate` | `topics?`, `container?`, `format?`, `mode?`, `plainText?`, `blueprint?` | Generate `card`, `AGENTS.md`, or workflow prompt. |
| `workspace.agents.read` | `workspacePath?`, `container?`, `cliPrefix?` | Read `AGENTS.md` from workspace. |
| `workspace.directory.set` | `directory`, `watch?` | Retarget active workspace directory and `IWorkspaceSignalWatcher`. |

### `DraftRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `draft.get` | `workspacePath?` | Load `.meloberry/draft.json`. |
| `draft.mutate` | `op`, `workspacePath?`, `componentId?`, `specId?`, ... | Apply a single draft mutation (component/spec add, update, move, clone, set-content, etc.). |
| `draft.readiness` | `workspacePath?` | Evaluate draft readiness and content validation issues. |
| `draft.finalize` | `workspacePath?`, `outputDirectory?`, `outputParentDirectory?`, `includeAllThemes?`, `verifyWeb?`, `staticVerifyOnly?`, `allowPlaceholders?`, `exportTarget?`, `packageOutputPath?`, `targetPlatform?`, `includeLayout?` | Compile `.meloberry/draft.json` into a workspace DB + WebApp or `.mbypkg`. |
| `preset.list` | — | List built-in and custom `.mbypreset` blueprints. |
| `preset.save` | `inputFilePath?`, `preset` / `inlineJson` | Save a custom workflow preset. |
| `preset.delete` | `presetId` | Delete a custom preset. |
| `preset.apply` | `presetIdOrFilePath` (or `presetId`), `workspacePath?`, `targetComponentId?`, `emitSignal?` | Apply a preset to the active draft. |

### `LayoutRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `layout.get` | `targetType?`, `includeAllSpecs?` | Read layout bounds and current/default values (`app_settings.db`). |
| `layout.set` | `targetType`, `property`, `value` | Update one bounded layout property. |
| `layout.save` | `profiles` | Batch-save Tier-1/Tier-2 layout profiles. |
| `layout.reset` | `targetType`, `keys?` | Reset one profile (or specific keys) to defaults. |
| `layout.editor.html` | `targetComponent?` | Return self-contained Layout Editor HTML configured for `HostBridge` `postMessage`. |

### `MelomgRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `melomg.runtime.status` | — | Check `melomg.exe` availability and ONNX runtime/model status. |
| `melomg.runtime.install` | `provider?`, `includeModel?` | Download ONNX runtime (`directml`/`cpu`) and YOLO model. |
| `melomg.pdf.ingest` | `pdfPath`, `workspaceDirectory?`, `confidenceOverride?` | Index figures in a PDF. |
| `melomg.pdf.extract` | `target`, `selectors?`, `outputDirectory?`, `format?`, `dpi?`, `obfuscateAllLabels?`, ... | Extract figures via `ExtractPdfFiguresHandler` and emit `assets_updated` signals. |
| `melomg.figure.automask` | `figureId` | Run automatic label box detection on an indexed figure. |
| `melomg.cache.status` | — | Report MELOMG document cache count and byte size. |
| `melomg.cache.clear` | — | Clear cached MELOMG documents. |

### `ShellRpcController`
| Method | Key Parameters | Purpose |
| :--- | :--- | :--- |
| `shell.window.minimize` / `maximize` / `close` / `drag` | — | Native Win32 window chrome controls. |
| `shell.dialog.openFile` / `saveFile` / `openFolder` | `title?`, `filter?`, `defaultFileName?`, `initialDirectory?` | Native Win32 file/folder dialogs (`comdlg32` / `shell32`). |
| `shell.openPath` | `path` | Open a file or folder in Windows Explorer / default handler. |
| `shell.assets.map` | `filePaths` | Register local image files under `https://assets.meloberry.local/`. |
| `shell.host.info` | — | Return host version, borderless state, and paths. |
| `shell.toolchain.status` | — | Return `mby` CLI and `melomg` runtime availability. |

### Host -> WebView Push Events (`WorkspaceEventBridge`)
| Event Name | Source | Payload Summary |
| :--- | :--- | :--- |
| `workspace.draftUpdated` | `FileSystemWorkspaceSignalWatcher` / `IWorkspaceEventBus` | `{ workspacePath, op, summary, targetComponentId?, targetSpecId?, source, signalPath?, draft? }` |
| `workspace.assetsUpdated` | `FileSystemWorkspaceSignalWatcher` / `IWorkspaceEventBus` | `{ workspacePath, changedPaths, source }` |
| `workspace.webappBuilt` | `FileSystemWorkspaceSignalWatcher` / `IWorkspaceEventBus` | `{ workspaceId, webOutputPath, title, source }` |
| `melomg.progress` | `MelomgRpcController` | `{ stage, message, documentId?, figureCount? }` |
| `shell.window.stateChanged` | `Win32Window` | `{ maximized }` |
| `shell.workspace.switched` | `WM_COPYDATA` handoff | `{ workspacePath }` |

---

## Live Cross-Process Sync

When an external agent runs `mby draft`, `mby pdf extract`, or `mby build`, the CLI appends a JSON line to `<workspace>/.meloberry/events.jsonl` (unless `--no-signal` or `MBY_SIGNAL=0` is set). `FileSystemWorkspaceSignalWatcher` tails `.meloberry/events.jsonl` from EOF and watches `assets/`, forwarding events through `WorkspaceEventBridge` to the WebView UI so cards pulse and refresh in real time.
