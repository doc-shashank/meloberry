import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, addNotification, getEffectiveExportDirectory } from "../../core/state.js";
import { mountCustomSelect } from "../../core/dropdown.js";
import { closeDynamicOverlayById } from "../../core/modal.js";

function openReadinessBlockingModal(issues, { onJumpToSpec, onForceExport } = {}) {
  closeDynamicOverlayById("finReadinessModalOverlay");

  const overlay = document.createElement("div");
  overlay.id = "finReadinessModalOverlay";
  overlay.className = "modal-backdrop";

  let closed = false;
  const close = () => {
    if (closed) return;
    closed = true;
    window.removeEventListener("keydown", onKey, true);
    overlay.remove();
  };
  const onKey = (e) => {
    if (e.key === "Escape") {
      e.preventDefault();
      e.stopImmediatePropagation();
      close();
    }
  };
  overlay._closeModal = close;
  window.addEventListener("keydown", onKey, true);

  overlay.innerHTML = `
    <div class="modal-card" style="max-width:560px;">
      <div class="modal-head">
        <h3>Incomplete Items Detected</h3>
        <button type="button" class="btn btn-xs btn-ghost" id="finBlockClose">Close</button>
      </div>
      <div class="modal-body" style="gap:8px;">
        <p class="muted" style="margin:0;">${issues.length} item${issues.length === 1 ? "" : "s"} ${issues.length === 1 ? "is" : "are"} incomplete or invalid. Fix them below, or force export to omit incomplete items:</p>
        <div class="fin-block-list">
          ${issues.map((it) => `
            <div class="fin-block-row">
              <div style="min-width:0;">
                <div style="font-size:12.5px;font-weight:650;">${esc(it.componentTitle || it.componentId)} &rsaquo; ${esc(it.topic)} #${it.instanceNumber ?? 1}</div>
                <div class="muted" style="font-size:11.5px;">${esc(it.reason || (it.isFilled ? "Validation error" : "Empty spec content"))}</div>
              </div>
              ${onJumpToSpec ? `<button type="button" class="btn btn-xs btn-primary" data-block-fix-comp="${esc(it.componentId)}" data-block-fix-spec="${esc(it.specId)}">Fix</button>` : ""}
            </div>
          `).join("")}
        </div>
      </div>
      <div class="modal-foot" style="justify-content:space-between;">
        <button type="button" class="btn btn-h30 btn-ghost" id="finBlockDone">Cancel</button>
        ${onForceExport ? `<button type="button" class="btn btn-h30 btn-primary" id="finBlockForceExport">Force Export (Skip Incomplete)</button>` : ""}
      </div>
    </div>
  `;

  document.body.appendChild(overlay);
  overlay.addEventListener("click", (e) => { if (e.target === overlay) close(); });
  overlay.querySelector("#finBlockClose")?.addEventListener("click", close);
  overlay.querySelector("#finBlockDone")?.addEventListener("click", close);
  overlay.querySelector("#finBlockForceExport")?.addEventListener("click", () => {
    close();
    onForceExport?.();
  });
  for (const btn of overlay.querySelectorAll("[data-block-fix-comp]")) {
    btn.addEventListener("click", () => {
      const compId = btn.dataset.blockFixComp;
      const specId = btn.dataset.blockFixSpec;
      close();
      onJumpToSpec?.(compId, specId);
    });
  }
}

export function renderExportView(hostEl, options = {}) {
  const { defaultTarget = "webApp", onOpenInViewer, onJumpToSpec } = options;
  let disposed = false;
  let exportTarget = defaultTarget === "mbypkg" ? "mbypkg" : "webApp";
  let busy = false;
  let webOutDir = "";
  let pkgOutDir = "";
  let defaultTheme = appState.theme || "berry";
  let includeAllThemes = true;
  let singleFile = false;
  let verifyWeb = false;
  let targetPlatform = "desktop";
  let includeLayout = true;
  let mountedControls = [];

  const destroyControls = () => {
    for (const c of mountedControls) {
      try { c?.destroy?.(); } catch { /* ignore */ }
    }
    mountedControls = [];
  };

  const captureFormValues = () => {
    const outEl = hostEl.querySelector("#fin-out-dir");
    if (outEl) {
      if (exportTarget === "webApp") webOutDir = outEl.value;
      else pkgOutDir = outEl.value;
    }
    const themesEl = hostEl.querySelector("#fin-all-themes");
    if (themesEl) includeAllThemes = themesEl.checked;
    const singleFileEl = hostEl.querySelector("#fin-single-file");
    if (singleFileEl) singleFile = singleFileEl.checked;
    const verifyEl = hostEl.querySelector("#fin-verify");
    if (verifyEl) verifyWeb = verifyEl.checked;
    const layEl = hostEl.querySelector("#fin-layout");
    if (layEl) includeLayout = layEl.checked;
  };

  const collectReadinessIssues = (readiness) => {
    const issues = [];
    for (const comp of readiness?.components || []) {
      for (const spec of comp.specs || []) {
        if (!spec.isFilled || spec.isValid === false) {
          issues.push(spec);
        }
      }
    }
    return issues;
  };

  const executeExportRpc = async (skipInvalid) => {
    const defaultExportDir = getEffectiveExportDirectory();
    const chosenDir = (exportTarget === "webApp" ? webOutDir : pkgOutDir).trim();
    const result = await rpc.call("session.export", {
      sessionId: appState.activeSessionId || undefined,
      workspacePath: appState.activeWorkspaceDir || undefined,
      exportTarget,
      skipInvalid: Boolean(skipInvalid),
      outputParentDirectory: chosenDir || undefined,
      defaultExportDirectory: chosenDir ? undefined : (defaultExportDir || undefined),
      themeOverride: exportTarget === "webApp" ? (defaultTheme || undefined) : undefined,
      includeAllThemes,
      singleFile,
      verifyWeb,
      targetPlatform,
      includeLayout
    });

    const viewerTarget = exportTarget === "mbypkg"
      ? (result?.packagePath || "")
      : (result?.webAppDirectory || result?.indexHtmlPath || "");

    const skippedCount = Array.isArray(result?.skippedItems) ? result.skippedItems.length : 0;
    const skipSuffix = skippedCount > 0 ? ` (${skippedCount} incomplete item${skippedCount === 1 ? "" : "s"} skipped)` : "";
    const toastMsg = exportTarget === "mbypkg"
      ? `Meloberry package exported successfully${skipSuffix}.`
      : `WebApp exported successfully${skipSuffix}.`;

    toast(toastMsg, "ok", {
      durationMs: 5000,
      actionLabel: viewerTarget && onOpenInViewer ? "View" : undefined,
      onAction: viewerTarget && onOpenInViewer ? () => onOpenInViewer(viewerTarget) : undefined
    });
    addNotification({
      title: exportTarget === "mbypkg" ? "Package Exported" : "WebApp Exported",
      message: `${viewerTarget || "Export finished."}${skipSuffix}`,
      kind: "ok"
    });
  };

  const runExport = async (forceSkipInvalid = false) => {
    captureFormValues();
    busy = true;
    paint();
    try {
      if (!forceSkipInvalid) {
        const editorRes = await rpc.call("session.editor.get", {
          sessionId: appState.activeSessionId || undefined,
          workspacePath: appState.activeWorkspaceDir || undefined
        });
        if (disposed) return;

        const readiness = editorRes?.readiness;
        const issues = collectReadinessIssues(readiness);
        if (readiness && (!readiness.isReady || issues.length > 0)) {
          busy = false;
          paint();
          if (issues.length > 0) {
            openReadinessBlockingModal(issues, {
              onJumpToSpec,
              onForceExport: () => void runExport(true)
            });
          } else {
            toast("Session has incomplete components. Add at least one valid Article, Quiz, or Case Study.", "warn");
          }
          return;
        }
      }

      await executeExportRpc(forceSkipInvalid);
    } catch (err) {
      toast(err?.message || "Export failed.", "error");
      addNotification({ title: "Export Failed", message: err?.message || "Export failed.", kind: "err" });
    } finally {
      busy = false;
      if (!disposed) paint();
    }
  };

  const paint = () => {
    if (disposed) return;
    destroyControls();

    const defaultExportDir = getEffectiveExportDirectory() || "Downloads\\Meloberry";
    const currentDir = exportTarget === "webApp" ? webOutDir : pkgOutDir;

    hostEl.innerHTML = `
      <div class="step-centered-grid review-grid">
        <div class="step-hero-row">
          <header class="step-hero">
            <h1 class="step-hero-title">Export Session</h1>
            <p class="step-hero-sub">Export your study session as an offline WebApp or portable <code>.mbypkg</code> archive.</p>
          </header>
        </div>

        <section class="card fin-export-card">
          <div class="card-head row-between wrap gap-8">
            <div class="segmented segmented-inline" role="tablist" aria-label="Export target">
              <button class="seg-btn ${exportTarget === "webApp" ? "active" : ""}" type="button" data-fin-target="webApp" role="tab" aria-selected="${exportTarget === "webApp"}">WebApp</button>
              <button class="seg-btn ${exportTarget === "mbypkg" ? "active" : ""}" type="button" data-fin-target="mbypkg" role="tab" aria-selected="${exportTarget === "mbypkg"}">.mbypkg</button>
            </div>
          </div>

          <div class="fin-vertical-stack">
            <label class="field">
              <span>Output directory (optional)</span>
              <div class="row gap-6">
                <input class="input" type="text" id="fin-out-dir" value="${esc(currentDir)}" placeholder="Defaults to ${esc(defaultExportDir)}" style="flex:1 1 auto" ${busy ? "disabled" : ""} />
                <button class="btn btn-h30 btn-ghost" type="button" id="fin-pick-out-dir" ${busy ? "disabled" : ""}>Browse</button>
              </div>
            </label>

            ${exportTarget === "webApp" ? `
              <div class="field fin-narrow-field">
                <span>Default Theme</span>
                <div id="fin-theme-host"></div>
              </div>
              <div class="fin-check-stack">
                <label class="check-label"><input type="checkbox" id="fin-single-file" ${singleFile ? "checked" : ""} ${busy ? "disabled" : ""} /> Single-File Portable HTML</label>
                <label class="check-label"><input type="checkbox" id="fin-all-themes" ${includeAllThemes ? "checked" : ""} ${busy ? "disabled" : ""} /> All Themes</label>
                <label class="check-label"><input type="checkbox" id="fin-verify" ${verifyWeb ? "checked" : ""} ${busy ? "disabled" : ""} /> Verify WebApp</label>
              </div>
            ` : `
              <div class="field fin-narrow-field">
                <span>Platform</span>
                <div id="fin-platform-host"></div>
              </div>
              <div class="fin-check-stack">
                <label class="check-label"><input type="checkbox" id="fin-layout" ${includeLayout ? "checked" : ""} ${busy ? "disabled" : ""} /> Include Layout</label>
              </div>
            `}
          </div>

          <div class="row-end mt-10" style="padding-top:12px;border-top:1px solid var(--border);">
            <button class="btn btn-h32 btn-primary btn-finalize" type="button" id="fin-run" ${busy ? "disabled" : ""}>
              ${busy ? "Exporting..." : "Export"}
            </button>
          </div>
        </section>
      </div>
    `;

    if (exportTarget === "webApp") {
      mountedControls.push(mountCustomSelect(hostEl.querySelector("#fin-theme-host"), {
        id: "fin-theme",
        value: defaultTheme,
        options: [
          { value: "berry", label: "Berry" },
          { value: "light", label: "Light" },
          { value: "dark", label: "Dark" },
          { value: "paper", label: "Paper" }
        ],
        ariaLabel: "Default Theme",
        compact: true,
        disabled: busy,
        onChange: (val) => { defaultTheme = val; }
      }));
    } else {
      mountedControls.push(mountCustomSelect(hostEl.querySelector("#fin-platform-host"), {
        id: "fin-platform",
        value: targetPlatform,
        options: [
          { value: "desktop", label: "Desktop" },
          { value: "android", label: "Android" }
        ],
        ariaLabel: "Target Platform",
        compact: true,
        disabled: busy,
        onChange: (val) => { targetPlatform = val; }
      }));
    }

    for (const btn of hostEl.querySelectorAll("[data-fin-target]")) {
      btn.addEventListener("click", () => {
        if (busy) return;
        captureFormValues();
        exportTarget = btn.dataset.finTarget === "mbypkg" ? "mbypkg" : "webApp";
        paint();
      });
    }

    hostEl.querySelector("#fin-pick-out-dir")?.addEventListener("click", async () => {
      try {
        const res = await rpc.call("shell.dialog.openFolder", {
          title: exportTarget === "mbypkg" ? "Select .mbypkg Output Directory" : "Select WebApp Output Directory"
        });
        if (disposed || !res?.path) return;
        captureFormValues();
        if (exportTarget === "webApp") webOutDir = res.path;
        else pkgOutDir = res.path;
        paint();
      } catch (err) {
        toast(err?.message || "Could not open folder picker.", "error");
      }
    });

    hostEl.querySelector("#fin-run")?.addEventListener("click", () => void runExport(false));
  };

  paint();
  const cleanup = () => {
    disposed = true;
    closeDynamicOverlayById("finReadinessModalOverlay");
    destroyControls();
  };
  return cleanup;
}
