# Meloberry GUI Bug Audit & TDD Implementation Plan

**Export Location:** `IMPLEMENTATION_PLAN_GUI_BUGFIXES.md` (Repository Root)  
**Scope:** Full-stack audit of `src/apps/Meloberry.Gui` — Win32 Windowing (`Windowing/`), WebView2 Bridge (`Bridge/`), Hosting (`Hosting/`), all 11 C# JSON-RPC Controllers, `WebAssets/index.html`, `js/main.js`, `js/core/`, and all 8 frontend domains (`shell/`, `home-library/`, `authoring/`, `pdf-workbench/`, `media/`, `viewer/`, `analytics/`, `layout-editor/`).  
**Total Verified Bugs:** **56** (**P0 Critical:** 6 | **P1 High:** 28 | **P2 Medium:** 22)  
**Engineering Constraints:**
1. **Failing Tests First (Strict Red → Green → Refactor)** for every single phase and bug cluster.
2. **Zero Architectural Contract Violations** against `AGENTS.md` and `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`.

---

## 1. Non-Negotiable Architectural Contracts

Every test and code change in this plan **must** preserve all compile-time, IL-level, and runtime invariants:

| Contract ID | Invariant | Automated Guard | Plan Compliance Rule |
| :--- | :--- | :--- | :--- |
| **C1** | **GUI Layer Isolation** | `GuiOutsideHosting_DoesNotReferenceInfrastructureOrSqliteOrPdfNative` | Only `Meloberry.Gui.Hosting` may reference `Meloberry.Infrastructure`, `Microsoft.Data.Sqlite`, `PDFiumCore`, `Microsoft.ML.OnnxRuntime`, or `SkiaSharp`. All controller, windowing, and bridge fixes consume `Meloberry.Application` and `Meloberry.Domain` ports only. |
| **C2** | **Pure Win32 + WebView2 (No WinRT / WinForms / WPF)** | `GuiAssembly_DoesNotReferenceWinRtAssemblies` | Zero WinRT projections, WinForms, or WPF references. |
| **C3** | **Zero-Exception 11-Domain Vertical Isolation** | `VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies` | Any supporting port changes in `Application`/`Infrastructure` (e.g., `GUI-16` taxonomy clear semantics in `Workspaces`, `GUI-21` temp-preview cleanup in `Pdf`) stay strictly within their domain's allowed edge set (`0` temporary exceptions). |
| **C4** | **Domain Entity Encapsulation** | `DomainEntities_HaveNoPublicConstructorsAndNoPublicPropertySetters` | Never add public constructors or public setters to domain entities. |
| **C5** | **Warnings as Errors & Frozen Tests** | `src/Directory.Build.props` (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`) | Never add `#pragma warning disable` or `<NoWarn>`, and never weaken existing Unit, CLI, GUI, or Architecture tests. |
| **C6** | **Security Invariants** | `AGENTS.md` Directive #4 & `docs/GUI.md` | Enforce `PathConfinement` on host file reads and asset mapping, validate `postMessage` origin/source, and bound `WM_COPYDATA` allocations. |
| **C7** | **Zero Backward-Compatibility Shims** | `AGENTS.md` Directive #1 | Fix wire/parameter mismatches outright (e.g., `copySessionJson`, `res?.session`) with no deprecated alias shims or fallback glue. |
| **C8** | **Zero Node Dependency in Debug/Test** | `AGENTS.md` Directive #4 | All automated tests live in `tests/Meloberry.GuiTests` (xUnit, `net10.0-windows`) and execute cleanly via `dotnet test Meloberry.sln` with zero Node/npm runtime dependency. |

---

## 2. Verified GUI Bug Catalog (56 Bugs)

### Distribution by Domain & Severity

| Group | Domain | P0 | P1 | P2 | Total |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **A** | Security & Origin Confinement (`GUI-01`..`GUI-04`) | 3 | 1 | 0 | **4** |
| **B** | Win32 Windowing, WebView2 & Hosting (`GUI-05`..`GUI-12`) | 2 | 4 | 2 | **8** |
| **C** | C# JSON-RPC Controllers & Wire Contracts (`GUI-13`..`GUI-21`) | 0 | 5 | 4 | **9** |
| **D** | Frontend Core, RPC Client & Navigation (`GUI-22`..`GUI-25`) | 0 | 2 | 2 | **4** |
| **E** | Shell Chrome, Menus, Notifications & Settings (`GUI-26`..`GUI-32`) | 0 | 2 | 5 | **7** |
| **F** | Home & Sessions Library (`GUI-33`..`GUI-36`) | 0 | 1 | 3 | **4** |
| **G** | Create Flow, Organize Board, Canvas & Export (`GUI-37`..`GUI-43`) | 1 | 5 | 1 | **7** |
| **H** | PDF Figure & Mask Workbench (`GUI-44`..`GUI-49`) | 0 | 4 | 2 | **6** |
| **I** | Media Library & Analytics (`GUI-50`..`GUI-56`) | 0 | 4 | 3 | **7** |
| **Total** | **Full `Meloberry.Gui` Application** | **6** | **28** | **22** | **56** |

---

### Group A — Security & Origin Confinement (`GUI-01`..`GUI-04`)

#### `GUI-01` [P0] Arbitrary Host Filesystem Exposure via `shell.assets.map`
- **Location:** `Bridge/Controllers/Shell/ShellRpcController.cs:139-171`, `Bridge/WebViewHost.cs:142-227`
- **Root Cause:** `HandleMapAssets` passes arbitrary `directoryPath`, `filePath`, and `filePaths` directly into `IAssetPreviewHost.MapAssetDirectory` / `BuildAssetUrl` with zero `PathConfinement` check. Violates `docs/GUI.md` ("never exposing arbitrary host filesystem paths") and `AGENTS.md` security invariants.
- **Contract-Safe Fix:** Introduce `AssetPathConfinement` in `Meloberry.Gui.Bridge` (using `IStoragePathProvider`, `IMutableWorkingDirectoryProvider`, `IWorkspaceRepository`, and `Meloberry.Domain.Kernel.PathConfinement`) to confine mapped paths to AppData (`uploads/`, `sessions/`, `pdf_cache/`), the active workspace, registered workspaces, or explicitly user-picked session source paths, returning `Error("Security.PathOutsideAllowedRoots", ..., ErrorType.Validation)` otherwise.

#### `GUI-02` [P0] Arbitrary Host Text File Read & Unhandled Path Exception in `media.file.readText`
- **Location:** `Bridge/Controllers/Media/MediaRpcController.cs:277-296`
- **Root Cause:** `Path.GetFullPath(rawPath.Trim())` has no `try/catch` (malformed paths throw `Rpc.UnhandledException`) and zero `PathConfinement` enforcement, allowing any `.json`, `.md`, `.txt`, or `.svg` file anywhere on disk to be read over RPC.
- **Contract-Safe Fix:** Validate path syntax safely and enforce `AssetPathConfinement` against `storagePathProvider.AppDataDirectory` and active/registered workspace directories before `File.Exists`.

#### `GUI-03` [P0] Unvalidated `window.addEventListener("message")` for `meloberry.openCitation`
- **Location:** `WebAssets/js/domains/shell/live-events.js:43-70`
- **Root Cause:** Accepts `meloberry.openCitation` from any `ev.origin` and any `ev.source`, forwarding untrusted `sourcePath`/`documentId` straight to `pdf.citation.open`.
- **Contract-Safe Fix:** Validate `ev.source` against host-owned iframes (`#vw-frame`, `#orgCanvasFrame`) and verify `ev.origin` is `"null"` (for `srcdoc` canvas), `window.location.origin` (`https://app.meloberry.local`), or loopback `http://127.0.0.1:<port>` / `http://localhost:<port>`.

#### `GUI-04` [P1] `WM_COPYDATA` Payload Truncation & Unbounded Allocation
- **Location:** `Windowing/Win32Window.cs:428-445`
- **Root Cause:** `charCount = Math.Max(0, (cds.CbData / sizeof(char)) - 1)` strips the last character if a sender omits a trailing NUL, and applies no max byte cap before allocating `new string(...)`.
- **Contract-Safe Fix:** Extract internal `Win32Window.TryDecodeWorkspaceHandoffPayload(ReadOnlySpan<byte> payload, out string workspacePath)` enforcing a 64 KB cap, even byte length, full UTF-16 decoding, and `.TrimEnd('\0')`.

---

### Group B — Win32 Windowing, WebView2 Lifecycle & Hosting (`GUI-05`..`GUI-12`)

#### `GUI-05` [P0] WebView2 `WebResourceRequested` Deferral Leak on Window Close
- **Location:** `Bridge/WebViewHost.cs:270-338`, `Windowing/Win32SynchronizationContext.cs:28-35`
- **Root Cause:** `OnAssetWebResourceRequested` calls `e.GetDeferral()`, reads bytes on `Task.Run`, and posts `deferral.Complete()` via `InvokeOnUiThread`. When `Win32SynchronizationContext` is closed (`_closed == true`) or `PostMessageW` returns `false`, `TryPost` silently drops the delegate and `deferral.Complete()` never runs, leaking the COM deferral.
- **Contract-Safe Fix:** Expose `internal bool TryPost(SendOrPostCallback d, object? state)` on `Win32SynchronizationContext`; if UI marshalling fails or `IsDisposed`, complete the deferral in a guarded fallback and dispose any unused `MemoryStream` on failure.

#### `GUI-06` [P0] `--workspace` Boot & Second-Instance `WM_COPYDATA` Handoff Leave Stale/Empty `activeSessionId`
- **Location:** `WebAssets/js/domains/shell/live-events.js:7-30`, `WebAssets/js/main.js:514-529`, `Hosting/GuiApplicationHost.cs:66-71`
- **Root Cause:** Both paths call `session.editor.get` and set `activeWorkspaceDir` and `draft`, but never update `activeSessionId` or `activeSession`. After a second-instance handoff, `appState.activeSessionId` retains the *previous* session ID—causing Pull Session, Checkout AI Workbench, and Reload Draft to target the wrong session. On CLI `--workspace` boot, `activeSessionId` remains `""`, disabling session actions.
- **Contract-Safe Fix:** Set `activeSessionId: editorRes?.sessionId || ""` and resolve matching `activeSession` from `sessionsCatalog` (or clear both to `""` / `null` for unmanaged folders) in both boot and `shell.workspace.switched`.

#### `GUI-07` [P1] Unbounded Memory Growth in `WebViewHost._registeredAssetFiles`
- **Location:** `Bridge/WebViewHost.cs:24, 199-227, 476`
- **Root Cause:** Every `BuildAssetUrl()` call inserts into `_registeredAssetFiles` and entries are never evicted until process exit—growing unboundedly across PDF page renders and staying servable after `pdf.cache.clear`.
- **Contract-Safe Fix:** Add bounded FIFO/LRU eviction (e.g., max 2,048 entries) plus `void ClearRegisteredAssets(string? directoryPrefix = null)` on `IAssetPreviewHost`, called on `pdf.cache.clear` and workspace switches.

#### `GUI-08` [P1] `--smoke-report` False-Positive Pass on Failed RPC Responses
- **Location:** `Hosting/GuiApplicationHost.cs:76-119`
- **Root Cause:** Smoke mode inspects inbound `webViewHost.MessageReceived` for request method substrings (`"workspace.list"`, `"pdf.runtime.status"`) rather than verifying `RpcResponseEnvelope.Ok == true`. A broken controller returning an error still yields `ok: true` and exit code `0`.
- **Contract-Safe Fix:** Add an internal `SmokeCheckTracker` in `Meloberry.Gui.Hosting` subscribed to an `RpcDispatched` event on `RpcRouter` requiring `response.Ok == true` for both `workspace.list` and `pdf.runtime.status`.

#### `GUI-09` [P1] `WM_SIZE` on Minimize (`SIZE_MINIMIZED`) Resizes WebView2 to `1x1`
- **Location:** `Windowing/Win32Window.cs:470-489`, `Bridge/WebViewHost.cs:108-123`
- **Root Cause:** `WM_SIZE` with `wParam == SIZE_MINIMIZED (1)` passes `(0, 0)` to `Resized`, forcing `_controller.Bounds = new Rectangle(0, 0, 1, 1)` and triggering responsive layout collapse in WebView2.
- **Contract-Safe Fix:** Skip `Resized?.Invoke(...)` when `wParam == NativeMethods.SIZE_MINIMIZED` or `(width == 0 && height == 0)`, while still firing `MaximizedStateChanged` when transitioning out of maximized.

#### `GUI-10` [P1] `ToggleMaximize()` Returns Speculative Boolean & Boot Hardcodes Maximized Icon
- **Location:** `Windowing/Win32Window.cs:137-143`, `WebAssets/js/main.js:486`
- **Root Cause:** `ToggleMaximize()` returns `!currentlyMaximized` instead of re-querying `NativeMethods.IsZoomed(Hwnd)` after `ShowWindow`. `main.js:486` hardcodes `updateMaximizeButton(true)` before `shell.host.info` resolves.
- **Contract-Safe Fix:** Return `NativeMethods.IsZoomed(Hwnd)` from `ToggleMaximize()`, and let `shell.host.info.isMaximized` drive the initial maximize icon state cleanly.

#### `GUI-11` [P2] Startup Theme Frame Flash (`TryApplyDarkMicaChrome` Forced Over Light Berry Brush)
- **Location:** `Windowing/Win32Window.cs:39, 76, 171-197`
- **Root Cause:** Constructor creates the light Berry brush (`0x00F9F6FD`) but unconditionally enables dark DWM chrome (`TryApplyDarkMicaChrome`), flashing dark chrome before `shell.window.setTheme` arrives.
- **Contract-Safe Fix:** Align initial DWM light/dark mode with the initial surface brush (`isDark: false` for default Berry).

#### `GUI-12` [P2] Unbounded Blocking Shutdown & Redundant Disposal in `GuiApplicationHost.Run`
- **Location:** `Hosting/GuiApplicationHost.cs:72, 145-157`
- **Root Cause:** `window.Closed` disposes `webViewHost`, then lines 148-156 block indefinitely on `viewerSessions.CloseAsync().GetAwaiter().GetResult()` and `provider.DisposeAsync()`, and dispose `webViewHost` twice.
- **Contract-Safe Fix:** Centralize single-pass teardown in `finally` with a bounded shutdown timeout (e.g., 5 seconds).

---

### Group C — C# JSON-RPC Controllers & Wire Contracts (`GUI-13`..`GUI-21`)

#### `GUI-13` [P1] `session.workbench.checkout` Parameter Mismatch (`copyDraftSnapshot` vs `copySessionJson`)
- **Location:** `WebAssets/js/main.js:100-105` vs `Bridge/Controllers/Sessions/SessionRpcController.cs:292`
- **Root Cause:** Frontend sends retired `copyDraftSnapshot: true` while `SessionRpcController` reads `copySessionJson`.
- **Contract-Safe Fix:** Update `main.js` to send canonical `copySessionJson: true` (zero legacy aliases per `C7`).

#### `GUI-14` [P1] `move-spec-to` Error Text Contradicts Parameter Name (`sourceComponentId` vs `componentId`)
- **Location:** `Bridge/Controllers/Authoring/AuthoringRpcController.cs:407-415`
- **Root Cause:** Reads `"componentId"` on line 409, but line 413 returns `"'move-spec-to' requires sourceComponentId, specId, and targetComponentId."`
- **Contract-Safe Fix:** Change error text to `"'move-spec-to' requires componentId, specId, and targetComponentId."`

#### `GUI-15` [P1] `session.delete` Leaves `activeWorkspaceDirectory` Pointing at Deleted Folder
- **Location:** `Bridge/Controllers/Sessions/SessionRpcController.cs:244-256`
- **Root Cause:** Deleting the active session removes its storage directory from disk without resetting `activeWorkspaceDirectory.ActiveDirectory`, causing subsequent directory-defaulting RPCs (`shell.dialog.openFile`, `workspace.discoverPdfs`, `media.session.assets.scan`) to target a deleted path.
- **Contract-Safe Fix:** When `entry.StorageDirectory` matches `activeWorkspaceDirectory.ActiveDirectory`, clear/reset the active directory via `IMutableWorkingDirectoryProvider`.

#### `GUI-16` [P1] `session.rename` Silently Ignores Explicit `null` `subject` or `topic` Properties
- **Location:** `Bridge/Controllers/Sessions/SessionRpcController.cs:225-238`
- **Root Cause:** Computes `hasSubject` and `hasTopic` booleans, then passes `subject: hasSubject ? subject : null` to `workspaceRepository.UpdateSessionMetadataAsync`. When a caller explicitly sends `{ subject: null }` or `{ topic: null }` (or non-string JSON values), `RpcParams.GetString` returns `null`, `UpdateSessionMetadataAsync` treats `null` as omitted, and returns `ok: true` instead of a validation error (inconsistent with `subject: ""` which fails `TaxonomyNameValidator.ValidateRequired`).
- **Contract-Safe Fix:** When `hasSubject` is `true` and `subject` is `null`/blank (or `hasTopic` is `true` and `topic` is `null`/blank), return a structured `ErrorType.Validation` error (or forward `hasSubject`/`hasTopic` to `UpdateSessionMetadataAsync` within `Workspaces` per `C3`).

#### `GUI-17` [P1] `layout.set` Rejects Numeric & Boolean JSON Values Accepted by `layout.save`
- **Location:** `Bridge/Controllers/Layouts/LayoutRpcController.cs:33-45` vs `61-74`
- **Root Cause:** `layout.set` calls `RpcParams.GetString(parameters, "value")`, rejecting JSON numbers (`720`) and booleans (`true`), whereas `layout.save` validates and converts them using `LayoutBoundsCatalog.FindSpec(...)`.
- **Contract-Safe Fix:** Extract a shared typed value parser in `LayoutRpcController` and use it in both `layout.set` and `layout.save`.

#### `GUI-18` [P2] Unguarded `Path.GetFullPath` / `Directory.CreateDirectory` in Export Controllers Throws `Rpc.UnhandledException`
- **Location:** `AuthoringRpcController.cs:199-205`, `PackageRpcController.cs:80-89`, `ReviewRpcController.cs:139-145`
- **Root Cause:** Invalid path characters or unwritable drives throw raw `ArgumentException`/`IOException`, surfacing `Rpc.UnhandledException` instead of a typed validation/IO error.
- **Contract-Safe Fix:** Add `GuiControllerHelpers.TryEnsureExportDirectory(string rawPath)` returning `Result<string>` (`Export.InvalidOutputDirectory`) and use it across all three controllers.

#### `GUI-19` [P2] `pdf.mask.add` Silently Falls Back to `(0, 0, 0, 0)` on Malformed Polygon
- **Location:** `Bridge/Controllers/Pdf/PdfRpcController.cs:527-570`
- **Root Cause:** If `polygon` is supplied with `< 3` valid points and `x/y/width/height` are omitted, `polygon` silently becomes `null` and rect defaults to `0,0,0,0`.
- **Contract-Safe Fix:** Return `Rpc.InvalidParams` if `polygon` is present with `< 3` valid points, or if neither a valid polygon nor positive `width` and `height` are supplied.

#### `GUI-20` [P2] `pdf.workbench.batchApplyToSpec` Silently Drops Invalid Queue Entries
- **Location:** `Bridge/Controllers/Pdf/PdfRpcController.cs:711-767`
- **Root Cause:** Silently `continue`s past non-object items or blank `figureId` entries, allowing invalid or empty batches to proceed silently.
- **Contract-Safe Fix:** Reject empty `items[]` and return index-specific `Rpc.InvalidParams` for non-object items or missing `figureId`.

#### `GUI-21` [P2] `pdf.figure.extract` (`useTempOutput`) Leaks Temp Preview Folders & `review.reconcile` Scans Damaged Sessions
- **Location:** `PdfRpcController.cs:578-581`, `ReviewRpcController.cs:161-182`
- **Root Cause:** (a) Temp preview folders under `%TEMP%/meloberry-pdf-preview/*` accumulate indefinitely; (b) global `review.reconcile` iterates all workspaces including `Status == "Damaged"` without skipping them.
- **Contract-Safe Fix:** (a) Prune expired `meloberry-pdf-preview` subfolders on temp preview allocation; (b) Skip `Damaged` sessions in `ReviewRpcController.review.reconcile` and report `skippedDamagedWorkspaces`.

---

### Group D — Frontend Core, RPC Client & Navigation (`GUI-22`..`GUI-25`)

#### `GUI-22` [P1] `MeloberryRpcClient.call()` Lacks Timeout — Hung RPCs Leak `_pending` & Deadlock UI Locks
- **Location:** `WebAssets/js/core/rpc.js:18-35`
- **Root Cause:** `_pending` Map entries never expire; any stalled host call leaves `layoutSaveInFlight`, `bundling`, `importing`, or `saving` locked forever.
- **Contract-Safe Fix:** Add optional `timeoutMs` parameter to `rpc.call(method, params, options)` (default e.g. `30000` ms, with higher/disabled timeout for long-running streaming/download/export methods), cleaning up `_pending` and rejecting with `code = "Rpc.Timeout"`.

#### `GUI-23` [P1] Interrupted View/Pager Transitions Leave Stale `animationend` Listeners
- **Location:** `WebAssets/js/core/nav-transition.js:18-81, 115-191`
- **Root Cause:** Clearing `_navCleanupTimer` on re-entry never detaches prior `animationend` listeners from `prevPanel`/`nextPanel` (and `prevPage`/`nextPage`), causing stale closures to strip active transition classes prematurely on rapid navigation.
- **Contract-Safe Fix:** Store a `_navCancelFn` cleanup closure on each transitioning element that removes both `animationend` listeners and clears timers before starting a new transition.

#### `GUI-24` [P2] `positionPopover()` Yields Negative Coordinates on Narrow Viewports
- **Location:** `WebAssets/js/core/utils.js:24-35`
- **Root Cause:** `Math.min(window.innerWidth - pw - 12, Math.max(12, r.left))` computes a negative `left` whenever `pw + 24 > window.innerWidth`, clipping the popover off the left edge.
- **Contract-Safe Fix:** Clamp upper bound first, then floor to `12`: `Math.max(12, Math.min(window.innerWidth - pw - 12, r.left))` (and apply matching safe clamping to `top`).

#### `GUI-25` [P2] `closeOverlayModals()` Omits `#specContentModal` & Dynamic Overlays (Leaking Their Listeners)
- **Location:** `WebAssets/js/main.js:127-146`, `WebAssets/js/domains/authoring/spec-modal.js:611-622`
- **Root Cause:** View switches never close `#specContentModal`, `#pkgImportModalOverlay`, `#sessionsBundleModalOverlay`, `#mediaUsageModalOverlay`, or `#finReadinessModalOverlay`; hiding `#specContentModal` externally without calling its `close()` also leaks its `window` `keydown` listener.
- **Contract-Safe Fix:** Create a small shared modal-registry helper (or custom `meloberry:close-overlays` event) that invokes each open modal's proper `close()` teardown inside `closeOverlayModals()`.

---

### Group E — Shell Chrome, Menus, Notifications & Settings (`GUI-26`..`GUI-32`)

#### `GUI-26` [P1] Missing `#topbarAnalyticsBadge` in `index.html` Breaks Titlebar Due-Review Counter
- **Location:** `WebAssets/index.html:59-61` vs `WebAssets/js/domains/shell/chrome.js:214-219`
- **Root Cause:** `chrome.js` updates `$("topbarAnalyticsBadge")`, which does not exist in `index.html`.
- **Contract-Safe Fix:** Add `<span id="topbarAnalyticsBadge" class="notif-badge hidden">0</span>` inside `#btnTopbarAnalytics` with relative positioning matching `#btnNotifications`.

#### `GUI-27` [P1] Closed Settings Modal Pops Back Open After Async Failures & Leaks `settingsUnsub`
- **Location:** `WebAssets/js/domains/shell/settings-modal.js:428-543, 608-611`
- **Root Cause:** (a) Closing `#settingsModal` never increments `settingsReqId` or unsubscribes `settingsUnsub`; (b) `pickCustomModel`, `selectCatalog` catch, `btnSpdfResetDefaults`, and `btnSpdfResetModel` invoke `reopen()` without checking if the modal is still open, re-opening a closed modal; (c) Canceling the Custom `.onnx` file dialog calls `reopen()`, needlessly collapsing `<details>`.
- **Contract-Safe Fix:** Export `closeSettingsModal()` (increments `settingsReqId`, unsubscribes `settingsUnsub`, hides modal), wire all close triggers (button, backdrop, `Escape`, `closeOverlayModals`) through it, guard every async `reopen()`, and restore the `<select>` value in place on dialog cancel.

#### `GUI-28` [P2] "Reload Draft from Disk" Toasts Success Before Async Reload Finishes
- **Location:** `WebAssets/js/domains/shell/workspace-menu.js:182-190`, `WebAssets/js/main.js:350`
- **Root Cause:** `main.js:350` drops the Promise via `void openManagedSessionForEdit(id)` and `workspace-menu.js:188` immediately toasts `"Reloaded session from disk."` even if `session.open` fails.
- **Contract-Safe Fix:** Return `Promise<boolean>` from `openManagedSessionForEdit`, `await` it in `workspace-menu.js`, and toast success only on `true`.

#### `GUI-29` [P2] `renderSwitchSessionMenu` Async Race & Off-Screen Submenu Overflow
- **Location:** `WebAssets/js/domains/shell/workspace-menu.js:63-101, 115-132`
- **Root Cause:** Missing sequence token lets stale `session.list` responses render into a closed/reopened submenu, and `left = mainRect.width + 6` is never clamped to viewport width.
- **Contract-Safe Fix:** Add monotonic `switchMenuSeq` + hidden check before DOM write, and flip/clamp `#wsRecentSubmenu` within viewport bounds.

#### `GUI-30` [P2] `updateChrome()` Rebuilds `#notifList` DOM on Every State Event (Including `pdf-progress`)
- **Location:** `WebAssets/js/main.js:477`, `WebAssets/js/domains/shell/chrome.js:152-222`
- **Root Cause:** `subscribe(updateChrome)` unconditionally calls `renderNotifications()` on every `setState()` reason, thrashing DOM during high-frequency `pdf-progress` updates.
- **Contract-Safe Fix:** Accept `(_state, reason)` in `updateChrome` — early-return on `pdf-progress`, and invoke `renderNotifications()` only on initial boot or `reason === "notifications"`.

#### `GUI-31` [P2] Opening Notification Popover Immediately Marks All Items Read (Dead Controls)
- **Location:** `WebAssets/js/domains/shell/notifications.js:36-49, 58-63`
- **Root Cause:** Auto-marking all items read on popover open prevents users from seeing unread items and makes `#btnNotifReadAll` and per-item click handlers unreachable no-ops.
- **Contract-Safe Fix:** Remove auto-read-all on open so unread items display their indicator until clicked individually or cleared via `#btnNotifReadAll`.

#### `GUI-32` [P2] Settings Modal Partial Mutations Wipe Scroll Position & Collapse `<details>` Sections
- **Location:** `WebAssets/js/domains/shell/settings-modal.js:46-612`
- **Root Cause:** Minor actions (`setExportDirectory`, `resetDefaults`, `selectCatalog`) call full `reopen()`, resetting `body.scrollTop = 0`, re-fetching all 5 RPCs, and collapsing `#settingsPdfAdvancedDetails` and the OSS notice `<details>`.
- **Contract-Safe Fix:** Snapshot and restore `scrollTop` and `<details>` open flags across refresh (or patch targeted sections in place).

---

### Group F — Home & Sessions Library (`GUI-33`..`GUI-36`)

#### `GUI-33` [P1] Leaked Window-Capture `Escape` Listeners in `package-import-modal.js` & `sessions-view.js`
- **Location:** `package-import-modal.js:74-75, 92-103`; `sessions-view.js:130-131, 150-160`
- **Root Cause:** Both modals attach `window.addEventListener("keydown", ..., true)` and remove it only inside local `close()`. Calling `existing.remove()` on re-open or removing the DOM node leaks the capture listener forever, swallowing `Escape` globally.
- **Contract-Safe Fix:** Attach `overlay._closeModal = close` and call `existing._closeModal?.()` before mounting a new instance or tearing down via `closeOverlayModals()`.

#### `GUI-34` [P2] Deleting Active Session Leaves Stale `activeWorkspaceDir`, `agentsContract`, and `activation`
- **Location:** `WebAssets/js/domains/home-library/sessions-view.js:116-118`, `WebAssets/js/domains/shell/chrome.js:161`
- **Root Cause:** Clears `activeSessionId`/`activeSession`/`draft` but leaves `activeWorkspaceDir`, `agentsContract`, and `activation` pointing at the deleted folder, keeping the green "Active" workspace dot and broken folder links enabled.
- **Contract-Safe Fix:** Also reset `activeWorkspaceDir: ""`, `agentsContract: { exists: false, path: "" }`, `activation: null`, and `pendingExternalDraft: null`.

#### `GUI-35` [P2] `sessions-view.js` Uses Blocking Unthemed `window.confirm()` & Full-DOM Re-Render Per Search Keystroke
- **Location:** `WebAssets/js/domains/home-library/sessions-view.js:109-111, 455-465`
- **Root Cause:** (a) `window.confirm()` blocks WebView2 with an unthemed native dialog; (b) `#sessionsSearchInput` re-renders the entire view on every `input` event, breaking IME composition, resetting scroll, re-hydrating icons, and recreating `ResizeObserver`.
- **Contract-Safe Fix:** (a) Introduce a shared themed confirmation modal helper (`openConfirmModal`); (b) Isolate `#sessionsListHost` rendering so typing in `#sessionsSearchInput` updates only the session list.

#### `GUI-36` [P2] Double Render on Home Landing Activation
- **Location:** `WebAssets/js/main.js:197-200`, `WebAssets/js/domains/home-library/home-view.js:133-146`
- **Root Cause:** `switchViewImmediate` calls `render()` then `onActivate()`, and `home-view.js`'s `onActivate` calls `render()` a second time unconditionally—duplicating DOM creation and icon hydration.
- **Contract-Safe Fix:** Rotate `subPrompt` and update only `.home-sub` (or call `onActivate` before `render` in `switchViewImmediate` / guard initial render).

---

### Group G — Create Flow, Organize Board, Canvas & Export (`GUI-37`..`GUI-43`)

#### `GUI-37` [P0] Uncaught `ReferenceError: triggerAutoLocalSync is not defined` Leaving Organize Stage
- **Location:** `WebAssets/js/domains/home-library/create-flow.js:101-117` (specifically line `108`)
- **Root Cause:** `setStage()` calls `triggerAutoLocalSync(true)` whenever leaving `stage === "organize"` (clicking **Export** in the stepper/toolbar or pressing `Alt+ArrowLeft`), but `triggerAutoLocalSync` is neither imported nor defined anywhere in the codebase (leftover from retired LiveSync). Throws an uncaught `ReferenceError` and aborts navigation!
- **Contract-Safe Fix:** Delete the dead `triggerAutoLocalSync(true)` call (auto-save now happens atomically on every `session.mutate`).

#### `GUI-38` [P1] Organize Toolbar "Export" Button Silently Dead When Session Has Incomplete Specs
- **Location:** `WebAssets/js/domains/authoring/organize-board.js:528` vs `572-574` (and `231`, `908`)
- **Root Cause:** Line 528 enables `#org-next-finalize` whenever `(appState.draft?.components || []).length > 0` (matching Export view's partial-export `Force Export (Skip Incomplete)` workflow), but its click handler on line 573 aborts silently with `if (!isDraftReadyForFinalize(appState.draft)) return;`!
- **Contract-Safe Fix:** Align line 573 (and lines 231, 908) with `canAccessFinalize()` (`(appState.draft?.components || []).length > 0`) so clicking Export opens the Export view and its readiness modal.

#### `GUI-39` [P1] Stale Disposed `mutate` Closure After Canceling PDF Workbench Back to Spec Modal
- **Location:** `WebAssets/js/domains/authoring/spec-modal.js:751-765`
- **Root Cause:** Navigating from `#specContentModal` to `pdf-workbench` calls `create-flow.onDeactivate()` → `organize-board` `cleanup()` (`disposed = true`). Clicking Back/Cancel invokes `onCancel` → `openSpecContentModal(targetCompId, targetSpecId, mutate, onClosed)` using the **disposed** `mutate` and `onClosed` from the unmounted board instance! Saves in the reopened modal never re-render the new Organize view and aren't tracked by `closeActiveModal`.
- **Contract-Safe Fix:** Route `onCancel` through the active `create` controller (`controllers.create?.openSpec?.(targetCompId, targetSpecId)` / `cleanupStage.openSpec`) so the modal binds to the freshly mounted Organize board's live `mutate` and `closeActiveModal`.

#### `GUI-40` [P1] Leaked Window-Capture `Escape` Listener in `openReadinessBlockingModal`
- **Location:** `WebAssets/js/domains/authoring/export-view.js:5-25`
- **Root Cause:** Same pattern as `GUI-33`: `if (existing) existing.remove()` leaks `window.addEventListener("keydown", onKey, true)`, and `renderExportView`'s cleanup never closes the modal.
- **Contract-Safe Fix:** Attach `overlay._closeModal = close`, invoke `existing._closeModal?.()` before remounting, and close in both `renderExportView` cleanup and `closeOverlayModals()`.

#### `GUI-41` [P1] Canvas Mode Ignores `CaseStudy` Component Kind & Coerces New Case Studies to Article
- **Location:** `WebAssets/js/domains/authoring/organize-board.js:719-724`, `WebAssets/js/domains/authoring/organize-canvas.js:32, 70, 479`
- **Root Cause:** `organize-board.js:720` maps `onAddComponent(kind)` with `kind === "quiz" ? "quiz" : "article"`, turning `"case-study"` into `"article"`. `organize-canvas.js` similarly checks only `comp.kind === "quiz"` vs `"Article"`, mislabeling Case Study headers, rename popovers, and add-item prompts.
- **Contract-Safe Fix:** Support all three canonical kinds (`article`, `quiz`, `case-study`/`casestudy`) across `onAddComponent`, Canvas rail/rename labels, and spec-addition popover triggers.

#### `GUI-42` [P1] Canvas Rail Drag Leaks Window Pointer Listeners & Ghost Element on Blur/Dispose
- **Location:** `WebAssets/js/domains/authoring/organize-canvas.js:541-624`
- **Root Cause:** `attachRailDrag` binds `window.addEventListener("pointermove" / "pointerup" / "pointercancel")` inside `pointerdown` with no `blur` listener and no teardown hook in `dispose()`. Losing window focus or switching views mid-drag leaves `.cv-rail-drag-ghost` stuck on `document.body` and leaks window listeners.
- **Contract-Safe Fix:** Track an active drag-cancel callback in `organize-canvas.js`, bind `window.addEventListener("blur", finish)`, and call the cancel callback in `dispose()`.

#### `GUI-43` [P2] Stale Retired CLI Command (`mby draft`) Displayed in Empty Card Hint
- **Location:** `WebAssets/js/domains/authoring/organize-board.js:372`
- **Root Cause:** Empty component cards instruct users to populate via `<code>mby draft</code>`, which was retired in the 14-verb CLI consolidation (`mby session save` / `mby apply`).
- **Contract-Safe Fix:** Update copy to `<code>mby session save</code>`.

---

### Group H — PDF Figure & Mask Workbench (`GUI-44`..`GUI-49`)

#### `GUI-44` [P1] `pdf.workbench.applyToSpec` Reads `res?.draft` Instead of `res?.session`
- **Location:** `WebAssets/js/domains/pdf-workbench/workbench-controller.js:810-812` vs `Bridge/Controllers/Pdf/PdfRpcController.cs:706`
- **Root Cause:** `PdfRpcController.HandleApplyToSpecAsync` returns `{ session = val.Draft, ... }`, but `workbench-controller.js:810` checks `if (res?.draft)` (missed when lines 403 and 465 were updated to `res?.session || res?.draft`). Applying a single figure never updates `appState.draft` in memory!
- **Contract-Safe Fix:** Read `const updated = res?.session;` and call `setState({ draft: updated }, "pdf-workbench-applied")`.

#### `GUI-45` [P1] Duplicate DOM IDs (`#wbOptMask`, `#wbOptTightMasks`) Between Options Popover & Mask Inspector
- **Location:** `workbench-controller.js:954, 957` vs `mask-stage.js:145-146`
- **Root Cause:** Both render checkboxes with identical IDs `#wbOptMask` and `#wbOptTightMasks`. When in Mask stage with the Options popover open, `containerEl.querySelector("#wbOptMask")` binds only the first match, leaving the second checkbox dead and out of sync.
- **Contract-Safe Fix:** Give Options popover controls distinct IDs (`#wbPopOptMask`, `#wbPopOptTightMasks`) or shared `data-wb-opt="obfuscateLabels"` / `data-wb-opt="tightLabelMasks"` attributes bound via `querySelectorAll` and synchronized on change.

#### `GUI-46` [P1] Double Full-DOM `render()` Thrashing on Every `pdf.progress` Event & Stuck `busyMessage`
- **Location:** `WebAssets/js/domains/shell/live-events.js:32-35`, `workbench-controller.js:136-144, 1815-1819`
- **Root Cause:** `live-events.js` calls `setState({ pdfProgress }, "pdf-progress")` (triggering `workbench-controller.js`'s subscriber → `render()`), then immediately calls `controllers["pdf-workbench"].setProgress(payload)` (triggering a **second** full `render()`!). Every progress tick destroys and rebuilds the entire workbench DOM twice, dropping user focus and leaving `busyMessage` stuck when progress finishes from another view (e.g., Settings).
- **Contract-Safe Fix:** Remove the duplicate `setProgress` call in `live-events.js`, patch only the progress banner/text DOM node in place (`#wbBusyBannerText` / `#wbModelProgress`) without rebuilding `containerEl.innerHTML`, and clear `busyMessage` on terminal progress stages (`pdf.ingest.completed`).

#### `GUI-47` [P1] Missing Async Request Sequence Guards in PDF Workbench Loaders
- **Location:** `WebAssets/js/domains/pdf-workbench/workbench-controller.js:180-220, 566-732`
- **Root Cause:** `loadDocument`, `renderCurrentPage`, `refreshFigureMaskStage`, `loadOutline`, and `loadSessionsForPicker` have no monotonic sequence guards (`reqSeq`). Switching PDFs, stepping pages rapidly, or switching figures lets slower earlier RPCs overwrite newer state.
- **Contract-Safe Fix:** Add dedicated sequence counters (`docReqSeq`, `pageRenderSeq`, `maskStageSeq`, `outlineReqSeq`, `sessionPickerSeq`) and bail out whenever a response is stale or `!active`.

#### `GUI-48` [P2] Page & Mask Box-Draw Interactions Leak Window Mouse Listeners & Ghost Boxes on Blur/Deactivate
- **Location:** `WebAssets/js/domains/pdf-workbench/page-stage.js:143-170`, `mask-stage.js:293-343`
- **Root Cause:** Dragging to draw a bounding box or rectangle mask registers `window.addEventListener("mousemove")` and `window.addEventListener("mouseup")` without a `blur` handler or cleanup callback returned to `workbench-controller.onDeactivate()`.
- **Contract-Safe Fix:** Add `window.addEventListener("blur", cancelDraw)` and return a cleanup function from `bindPageBoxInteractions` / `bindMaskStageInteractions` invoked before re-render and in `onDeactivate()`.

#### `GUI-49` [P2] Global `Ctrl+Enter` Shortcut in PDF Workbench Fires Inside Textareas & Open Modals
- **Location:** `WebAssets/js/domains/pdf-workbench/workbench-controller.js:1830-1836`
- **Root Cause:** `onKeyDownHandler` intercepts `Ctrl+Enter` regardless of whether focus is inside `#wbFigCaption`, `#wbEquationLatex`, or a higher modal (`#settingsModal`, `#inputPromptModal`), unexpectedly triggering Apply/Export.
- **Contract-Safe Fix:** Ignore `Ctrl+Enter` when any modal backdrop is visible or when `e.target` is inside a `textarea`/`input` (unless explicitly opted in).

---

### Group I — Media Library & Analytics (`GUI-50`..`GUI-56`)

#### `GUI-50` [P1] Leaked Window-Capture `Escape` Listener in `openAssetUsageModal` & Missing View-Switch Teardown
- **Location:** `WebAssets/js/domains/media/media-library.js:6-26`
- **Root Cause:** `if (existing) existing.remove()` leaks `window.addEventListener("keydown", onKey, true)`, and navigating away from Media Library leaves `#mediaUsageModalOverlay` stuck open.
- **Contract-Safe Fix:** Attach `overlay._closeModal = close`, invoke `existing._closeModal?.()` on remount, and close in `onDeactivate()` and `closeOverlayModals()`.

#### `GUI-51` [P1] Missing Async Sequence Guard in `media-library.js` `refreshLibrary()`
- **Location:** `WebAssets/js/domains/media/media-library.js:89-104`
- **Root Cause:** Rapidly switching kind tabs (`All` → `Images` → `PDFs`) lets out-of-order `media.library.get` responses overwrite `libraryData` with the wrong filter results.
- **Contract-Safe Fix:** Add a monotonic `refreshSeq` token and discard stale responses.

#### `GUI-52` [P1] Destructive Media Vault `Remove` Executes Immediately With Zero Confirmation
- **Location:** `WebAssets/js/domains/media/media-library.js:397-416`
- **Root Cause:** Clicking `Remove` in a card's overflow menu immediately invokes `media.asset.delete` and permanently deletes the asset from disk with no confirmation prompt (unlike session deletion).
- **Contract-Safe Fix:** Prompt with the shared themed `openConfirmModal` showing asset filename and reference count before calling `media.asset.delete`.

#### `GUI-53` [P2] Media Library `#ml-search` Rebuilds Full DOM & Refetches Images on Every Keystroke
- **Location:** `WebAssets/js/domains/media/media-library.js:305-314`
- **Root Cause:** Calling full `render()` on every `input` event recreates all `<img>` thumbnails (causing visual flicker), breaks IME composition, and resets scroll position.
- **Contract-Safe Fix:** Update only `.ml-gallery-body` when `#ml-search` changes, keeping the header and search input mounted in place.

#### `GUI-54` [P1] Exam Tab `#btnExportReviewPackExam` Enabled When `dueTodayCount === 0`
- **Location:** `WebAssets/js/domains/analytics/analytics-view.js:359` vs `856`
- **Root Cause:** Header `#btnAnExportReviewPack` disables itself when `kpis.dueTodayCount === 0`, but Exam tab's `#btnExportReviewPackExam` disables only when `totalCards === 0`—allowing clicks that fail in `review.exportDeck` when zero cards are due.
- **Contract-Safe Fix:** Gate `#btnExportReviewPackExam` on `dueTodayCount === 0` (matching `#btnAnExportReviewPack`) with a clear tooltip when disabled.

#### `GUI-55` [P2] `analytics-view.js` `loadData()` Renders Into Deactivated Panel & Mounts Orphaned Selects
- **Location:** `WebAssets/js/domains/analytics/analytics-view.js:72-119`
- **Root Cause:** Leaving Analytics while `analytics.ingestFolder` / `analytics.dashboard` is in flight still runs `finally { render(); }` without checking `if (active)`, mounting `mountCustomSelect` instances into an inactive view after `onDeactivate()` already ran `destroySelects()`.
- **Contract-Safe Fix:** Guard all post-`await` `render()` calls in `loadData()` with `if (!active || mySeq !== reqSeq) return;`.

#### `GUI-56` [P2] Invalid `targetDateUtc` Renders `NaN days left` & `NaN card(s)/day` in Exam Countdown
- **Location:** `WebAssets/js/domains/analytics/analytics-view.js:367-380`
- **Root Cause:** `Math.max(0, Math.ceil((targetMs - Date.now()) / 86400_000))` produces `NaN` when `targetMs` is `NaN`, rendering `NaN days left` and `Recommended pace: NaN card(s)/day`.
- **Contract-Safe Fix:** Validate `Number.isFinite(targetMs)` and fall back gracefully to `"Date TBD"` / `"—"` when unparseable.

---

## 3. Strict TDD Execution Protocol (Failing Tests First)

Every phase below **must** execute in this exact order:

1. **RED (Failing Tests First):**
   - Create the phase's test file in `tests/Meloberry.GuiTests/` before touching any file under `src/`.
   - Run `dotnet test tests/Meloberry.GuiTests/Meloberry.GuiTests.csproj --filter "<PhaseTestClass>"` and **verify every new test fails** for the exact bug being addressed.
2. **GREEN (Minimal Contract-Safe Fix):**
   - Implement fixes in `src/apps/Meloberry.Gui` (and `Application`/`Infrastructure` only where explicitly listed under `GUI-16` / `GUI-21`, keeping vertical domain isolation intact).
   - Re-run the phase's tests and verify **100% pass with 0 warnings**.
3. **ARCHITECTURAL CONTRACT CHECK (After Every Phase):**
   - Run `dotnet test tests/Meloberry.ArchitectureTests/Meloberry.ArchitectureTests.csproj` and verify **0 violations**.
4. **FINAL FULL GATE (After Phase 8):**
   - Run `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -SmokeTest`.

---

## 4. Phased Implementation Plan

### Phase 1 — Security & Origin Confinement (`GUI-01`..`GUI-04`)
- **Step 1.1 (RED):** Add `tests/Meloberry.GuiTests/GuiSecurityContractTests.cs`:
  - `ShellAssetsMap_RejectsPathsOutsideAllowedRoots_AndAllowsVaultAndWorkspace` (`GUI-01`)
  - `MediaReadText_RejectsOutsideRoots_AndReturnsValidationErrorOnMalformedPath` (`GUI-02`)
  - `LiveEvents_OpenCitation_ValidatesOriginAndTrustedFrameSource` (`GUI-03`)
  - `Win32Window_TryDecodeWorkspaceHandoffPayload_PreservesLastCharWithoutNullAndCapsLength` (`GUI-04`)
- **Step 1.2 (GREEN):**
  - Add `src/apps/Meloberry.Gui/Bridge/AssetPathConfinement.cs` (depends only on `Meloberry.Domain.Kernel.PathConfinement` and `Meloberry.Application` ports — obeys `C1`).
  - Enforce confinement in `ShellRpcController.HandleMapAssets` and `MediaRpcController.media.file.readText`.
  - Add origin + iframe `ev.source` validation in `WebAssets/js/domains/shell/live-events.js`.
  - Extract & wire `Win32Window.TryDecodeWorkspaceHandoffPayload` in `Windowing/Win32Window.cs`.
- **Step 1.3 (GATE):** Run `GuiSecurityContractTests` + `Meloberry.ArchitectureTests`.

---

### Phase 2 — Win32 Windowing, WebView2 Lifecycle & Hosting (`GUI-05`..`GUI-12`)
- **Step 2.1 (RED):** Add `tests/Meloberry.GuiTests/GuiLifecycleAndWindowingTests.cs`:
  - `Win32SyncContext_TryPost_ReturnsFalseAfterMarkClosed` (`GUI-05`)
  - `WebViewHost_RegisteredAssets_RespectsCapacityLimitAndClearRegisteredAssets` (`GUI-07`)
  - `SmokeCheckTracker_FailsWhenRequiredRpcReturnsErrorEnvelope` (`GUI-08`)
  - `Win32Window_ShouldEmitResize_ReturnsFalseWhenMinimizedOrZeroSized` (`GUI-09`)
  - `BootAndWorkspaceSwitched_UpdateAndClearActiveSessionId` (`GUI-06`)
- **Step 2.2 (GREEN):**
  - Expose `TryPost` on `Win32SynchronizationContext`; guarantee `deferral.Complete()` and stream disposal on failure/close in `WebViewHost.OnAssetWebResourceRequested` (`GUI-05`).
  - Add bounded LRU/FIFO cap + `ClearRegisteredAssets` on `IAssetPreviewHost` / `WebViewHost`, invoked by `PdfRpcController` on `pdf.cache.clear` (`GUI-07`).
  - Add `RpcRouter.RpcDispatched` event + `SmokeCheckTracker` in `Meloberry.Gui.Hosting` requiring `Ok == true` (`GUI-08`) and bounded shutdown timeout (`GUI-12`).
  - Filter `SIZE_MINIMIZED` in `Win32Window.HandleMessage` (`GUI-09`), return `IsZoomed(Hwnd)` in `ToggleMaximize()` (`GUI-10`), match initial DWM light/dark mode to Berry brush (`GUI-11`), and sync `activeSessionId`/`activeSession` in `main.js` + `live-events.js` (`GUI-06`).
- **Step 2.3 (GATE):** Run `GuiLifecycleAndWindowingTests` + `Meloberry.ArchitectureTests`.

---

### Phase 3 — C# JSON-RPC Controller Contracts (`GUI-13`..`GUI-21`)
- **Step 3.1 (RED):** Add `tests/Meloberry.GuiTests/GuiRpcContractsRegressionTests.cs`:
  - `Frontend_SessionWorkbenchCheckout_UsesCanonicalCopySessionJson` (`GUI-13`)
  - `Authoring_MoveSpecTo_MissingParamErrorNamesComponentId` (`GUI-14`)
  - `SessionDelete_WhenDeletingActiveSession_ClearsActiveWorkspaceDirectory` (`GUI-15`)
  - `SessionRename_ExplicitNullSubjectOrTopic_ReturnsValidationError_WhileOmittedPreserves` (`GUI-16`)
  - `LayoutSet_AcceptsJsonNumberAndBooleanValuesMatchingBoundsCatalog` (`GUI-17`)
  - `ExportControllers_InvalidOutputDirectory_ReturnTypedValidationError` (`GUI-18`)
  - `PdfMaskAdd_TwoPointPolygonWithoutDimensions_ReturnsInvalidParams` (`GUI-19`)
  - `PdfBatchApply_EmptyOrMalformedItems_ReturnsInvalidParams` (`GUI-20`)
  - `ReviewReconcile_GlobalScan_SkipsDamagedWorkspacesAndSucceeds` (`GUI-21`)
- **Step 3.2 (GREEN):**
  - Update `main.js` (`copySessionJson`), `AuthoringRpcController.cs` (`move-spec-to` error text + export dir guard), `SessionRpcController.cs` (active dir reset + `hasSubject`/`hasTopic` forwarded to `IWorkspaceRepository.UpdateSessionMetadataAsync`), `LayoutRpcController.cs` (shared typed value coercion), `PackageRpcController.cs` & `ReviewRpcController.cs` (export dir guard + skip damaged workspaces), and `PdfRpcController.cs` (polygon validation, batch validation, expired temp-preview pruning).
- **Step 3.3 (GATE):** Run `GuiRpcContractsRegressionTests` + `GuiRpcRouterAndControllersTests` + `Meloberry.ArchitectureTests`.

---

### Phase 4 — Frontend Core, RPC Timeout & Overlay/Transition Hygiene (`GUI-22`..`GUI-25`)
- **Step 4.1 (RED):** Add `tests/Meloberry.GuiTests/GuiFrontendCoreContractTests.cs`:
  - `RpcClient_SupportsTimeoutAndDeletesExpiredPendingEntries` (`GUI-22`)
  - `NavTransition_RemovesPriorAnimationEndListenersOnReentry` (`GUI-23`)
  - `Utils_PositionPopover_NeverReturnsNegativeCoordinatesOnNarrowViewport` (`GUI-24`)
  - `Main_CloseOverlayModals_TearsDownSpecAndDynamicModalsCleanly` (`GUI-25`)
- **Step 4.2 (GREEN):**
  - Add configurable `timeoutMs` with long-running exemptions in `core/rpc.js` (`GUI-22`).
  - Store `_navCancelFn` cleanup hooks in `core/nav-transition.js` (`GUI-23`).
  - Fix clamp ordering in `core/utils.js` `positionPopover` (`GUI-24`).
  - Add shared overlay teardown hook (`meloberry:close-overlays` + `openConfirmModal`) in `core/` and invoke from `main.js` `closeOverlayModals()` (`GUI-25`).
- **Step 4.3 (GATE):** Run `GuiFrontendCoreContractTests` + `Meloberry.ArchitectureTests`.

---

### Phase 5 — Shell Chrome, Workspace Menu, Notifications & Settings (`GUI-26`..`GUI-32`)
- **Step 5.1 (RED):** Add `tests/Meloberry.GuiTests/GuiShellContractTests.cs`:
  - `IndexHtml_TopbarAnalyticsButton_ContainsTopbarAnalyticsBadge` (`GUI-26`)
  - `SettingsModal_ExportsCloseCleanupAndGuardsAllAsyncReopens` (`GUI-27`, `GUI-32`)
  - `WorkspaceMenu_ReloadDraft_AwaitsSessionOpenBeforeToasting` (`GUI-28`)
  - `WorkspaceMenu_SwitchSessionSubmenu_UsesSeqGuardAndClampsViewport` (`GUI-29`)
  - `Chrome_UpdateChrome_SkipsNotificationRerenderOnPdfProgress` (`GUI-30`)
  - `Notifications_OpeningPopover_PreservesUnreadState` (`GUI-31`)
- **Step 5.2 (GREEN):**
  - Add `#topbarAnalyticsBadge` to `index.html`; filter `updateChrome(state, reason)` in `chrome.js`; remove auto-read-all on open in `notifications.js`; fix `workspace-menu.js` reload await, submenu sequence guard, and clamping; add `closeSettingsModal()`, stale guards, cancel handling, and scroll/`<details>` preservation in `settings-modal.js`.
- **Step 5.3 (GATE):** Run `GuiShellContractTests` + `Phase1RedesignTests` + `Meloberry.ArchitectureTests`.

---

### Phase 6 — Home & Sessions Library (`GUI-33`..`GUI-36`)
- **Step 6.1 (RED):** Add `tests/Meloberry.GuiTests/GuiHomeLibraryContractTests.cs`:
  - `DynamicModals_HomeLibrary_InvokePriorCloseBeforeRemount` (`GUI-33`)
  - `SessionsView_DeleteActiveSession_ResetsWorkspaceDirAndAgentsState` (`GUI-34`)
  - `SessionsView_UsesThemedConfirmNotWindowConfirm_AndUpdatesListOnlyOnSearch` (`GUI-35`)
  - `HomeView_DoesNotDoubleRenderOnActivation` (`GUI-36`)
- **Step 6.2 (GREEN):**
  - Attach `_closeModal` teardown handles in `package-import-modal.js` and `sessions-view.js` (`GUI-33`).
  - Clear `activeWorkspaceDir`/`agentsContract`/`activation` on active-session delete (`GUI-34`).
  - Replace `window.confirm()` with themed `openConfirmModal()` and isolate `#sessionsListHost` rendering on search input (`GUI-35`).
  - Eliminate double render on Home activation (`GUI-36`).
- **Step 6.3 (GATE):** Run `GuiHomeLibraryContractTests` + `Meloberry.ArchitectureTests`.

---

### Phase 7 — Create Flow, Organize Board, Canvas & Export (`GUI-37`..`GUI-43`)
- **Step 7.1 (RED):** Add `tests/Meloberry.GuiTests/GuiAuthoringFlowContractTests.cs`:
  - `CreateFlow_HasNoUndefinedTriggerAutoLocalSyncReference` (`GUI-37`)
  - `OrganizeBoard_ExportButtonClick_MatchesEnabledCondition` (`GUI-38`)
  - `SpecModal_PdfWorkbenchCancel_ReopensViaLiveControllerNotStaleMutate` (`GUI-39`)
  - `ExportView_ReadinessModal_CleansUpCaptureKeydownListenerOnRemountAndDispose` (`GUI-40`)
  - `OrganizeCanvas_SupportsCaseStudyKindInAddRenameAndLabels` (`GUI-41`)
  - `OrganizeCanvas_RailDrag_CleansUpGhostAndListenersOnBlurAndDispose` (`GUI-42`)
  - `OrganizeBoard_EmptyHint_ReferencesCanonicalCliNotRetiredMbyDraft` (`GUI-43`)
- **Step 7.2 (GREEN):**
  - Remove dead `triggerAutoLocalSync(true)` from `create-flow.js` (`GUI-37`).
  - Align `#org-next-finalize` click guard with component-count readiness (`GUI-38`).
  - Route `spec-modal.js` PDF Workbench `onCancel` through `controllers.create.openSpec` (`GUI-39`).
  - Fix `export-view.js` readiness modal teardown (`GUI-40`).
  - Add first-class `case-study` handling in `organize-board.js` `onAddComponent` and `organize-canvas.js` (`GUI-41`), plus rail-drag blur/dispose cleanup (`GUI-42`), and update empty card hint (`GUI-43`).
- **Step 7.3 (GATE):** Run `GuiAuthoringFlowContractTests` + `ContentSpecFormsContractTests` + `Meloberry.ArchitectureTests`.

---

### Phase 8 — PDF Workbench, Media Library & Analytics (`GUI-44`..`GUI-56`)
- **Step 8.1 (RED):** Add `tests/Meloberry.GuiTests/GuiWorkbenchMediaAnalyticsContractTests.cs`:
  - `PdfWorkbench_ApplyToSpec_UpdatesStateFromResponseSessionProperty` (`GUI-44`)
  - `PdfWorkbench_OptionsPopoverAndMaskInspector_HaveNoDuplicateElementIds` (`GUI-45`)
  - `PdfWorkbench_ProgressEvent_UpdatesProgressInPlaceWithoutDoubleRender` (`GUI-46`)
  - `PdfWorkbench_AsyncLoaders_UseMonotonicSequenceGuards` (`GUI-47`)
  - `PdfWorkbench_PageAndMaskDrawing_CleanUpWindowListenersOnBlurAndDeactivate` (`GUI-48`)
  - `PdfWorkbench_CtrlEnterShortcut_IgnoresTextInputsAndOpenModals` (`GUI-49`)
  - `MediaLibrary_UsageModal_TearsDownCaptureListener_AndRefreshUsesSeqGuard` (`GUI-50`, `GUI-51`)
  - `MediaLibrary_DeleteRequiresConfirmation_AndSearchUpdatesGalleryOnly` (`GUI-52`, `GUI-53`)
  - `Analytics_ExamExportMatchesDueGuard_LoadChecksActive_AndHandlesInvalidTargetDate` (`GUI-54`, `GUI-55`, `GUI-56`)
- **Step 8.2 (GREEN):**
  - Fix `workbench-controller.js`, `page-stage.js`, `mask-stage.js`, and `live-events.js` (`GUI-44`..`GUI-49`).
  - Fix `media-library.js` modal cleanup, `refreshSeq`, themed delete confirm, and targeted gallery search update (`GUI-50`..`GUI-53`).
  - Fix `analytics-view.js` exam export guard, `active` guard in `loadData()`, and `Number.isFinite(targetMs)` date guard (`GUI-54`..`GUI-56`).
- **Step 8.3 (GATE):** Run `GuiWorkbenchMediaAnalyticsContractTests` + `PdfWorkbenchRedesignTests` + `Meloberry.ArchitectureTests`.

---

## 5. Final Verification & Release Sign-Off

All gates must pass with **0 warnings** and **0 failures**:

```powershell
# 1. All GUI tests (existing + 8 new phase test suites)
dotnet test tests/Meloberry.GuiTests/Meloberry.GuiTests.csproj --nologo

# 2. All Architecture invariants (layer isolation, 11-domain matrix, WinRT, entity encapsulation)
dotnet test tests/Meloberry.ArchitectureTests/Meloberry.ArchitectureTests.csproj --nologo

# 3. Full monorepo verification gate (Unit + CLI + GUI + Architecture + Version Sync + Headless GUI Smoke)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1 -SmokeTest

# 4. Optional frontend static lint (opt-in Biome check)
npm --prefix tools/frontend run lint
```
