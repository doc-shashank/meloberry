import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, addNotification, getEffectiveExportDirectory } from "../../core/state.js";

function deriveEditedPackageFileName(originalPackagePath) {
  if (originalPackagePath) {
    const fileName = String(originalPackagePath).split(/[\\/]/).pop() || "";
    const stem = fileName.replace(/\.mbypkg$/i, "");
    if (stem) return stem.toLowerCase().endsWith("-edited") ? `${stem}.mbypkg` : `${stem}-edited.mbypkg`;
  }
  const title = appState.draft?.title || appState.activeSession?.title || "study";
  const slug = String(title).toLowerCase().replace(/[^a-z0-9_-]+/g, "-").replace(/^-+|-+$/g, "") || "study";
  return `${slug}.mbypkg`;
}

function isSamePath(a, b) {
  if (!a || !b) return false;
  const norm = (p) => String(p).trim().replace(/\//g, "\\").toLowerCase();
  return norm(a) === norm(b);
}

export function renderFinalizeView(hostEl, options = {}) {
  const { defaultTarget = "webApp", originalPackagePath = "", onOpenInViewer, onStudySession, onJumpToSpec } = options;
  let disposed = false;
  let exportTarget = defaultTarget;
  let lastResult = null;
  let busy = false;
  let readinessLoading = true;
  let readiness = null;
  let readinessError = "";
  let outDir = "";
  let defaultTheme = appState.theme || "berry";
  let includeAllThemes = true;
  let singleFile = false;
  let verifyWeb = false;
  let pkgPath = "";
  let targetPlatform = "desktop";
  let includeLayout = true;

  const checkReadiness = async () => {
    readinessLoading = true;
    readinessError = "";
    paint();
    try {
      const res = await rpc.call("draft.readiness", {
        workspacePath: appState.activeWorkspaceDir || undefined
      });
      if (disposed) return;
      readiness = res;
    } catch (err) {
      if (disposed) return;
      readiness = null;
      readinessError = err?.message || "Could not check readiness.";
    } finally {
      if (!disposed) {
        readinessLoading = false;
        paint();
      }
    }
  };

  const getReadinessIssues = () => {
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

  const captureFormValues = () => {
    const outEl = hostEl.querySelector("#fin-out-dir");
    if (outEl) outDir = outEl.value;
    const themeEl = hostEl.querySelector("#fin-theme");
    if (themeEl) defaultTheme = themeEl.value;
    const themesEl = hostEl.querySelector("#fin-all-themes");
    if (themesEl) includeAllThemes = themesEl.checked;
    const singleFileEl = hostEl.querySelector("#fin-single-file");
    if (singleFileEl) singleFile = singleFileEl.checked;
    const verifyEl = hostEl.querySelector("#fin-verify");
    if (verifyEl) verifyWeb = verifyEl.checked;
    const pkgEl = hostEl.querySelector("#fin-pkg-path");
    if (pkgEl) pkgPath = pkgEl.value;
    const platEl = hostEl.querySelector("#fin-platform");
    if (platEl) targetPlatform = platEl.value;
    const layEl = hostEl.querySelector("#fin-layout");
    if (layEl) includeLayout = layEl.checked;
  };

  const renderResultBadges = (res) => {
    const badges = [`<span class="pill pill-ok">Success</span>`];
    if (res?.lint) {
      const lintOk = res.lint.isClean && (res.lint.errors ?? 0) === 0;
      const lintText = lintOk
        ? ((res.lint.warnings ?? 0) > 0 ? `Lint: ${res.lint.warnings} warn` : "Lint Clean")
        : `Lint: ${res.lint.errors ?? 0} err`;
      badges.push(`<span class="pill ${lintOk ? "pill-ok" : "pill-warn"}">${esc(lintText)}</span>`);
    }
    if (res?.verify) {
      const vOk = Boolean(res.verify.passed);
      badges.push(`<span class="pill ${vOk ? "pill-ok" : "pill-warn"}">${vOk ? "Verify Passed" : "Verify Failed"}</span>`);
    }
    return badges.join("");
  };

  const bindEvents = (viewerTarget, folderTarget) => {
    hostEl.querySelector("#fin-recheck-readiness")?.addEventListener("click", () => void checkReadiness());

    for (const fixBtn of hostEl.querySelectorAll("[data-fix-comp]")) {
      fixBtn.addEventListener("click", () => {
        onJumpToSpec?.(fixBtn.dataset.fixComp, fixBtn.dataset.fixSpec);
      });
    }

    for (const btn of hostEl.querySelectorAll("[data-fin-target]")) {
      btn.addEventListener("click", () => {
        captureFormValues();
        exportTarget = btn.dataset.finTarget;
        paint();
      });
    }

    hostEl.querySelector("#fin-pkg-path")?.addEventListener("input", (e) => {
      pkgPath = e.target.value;
      const warn = hostEl.querySelector("#fin-pkg-overwrite-warn");
      if (warn) {
        warn.classList.toggle("hidden", !isSamePath(pkgPath, originalPackagePath));
      }
    });

    hostEl.querySelector("#fin-pick-out-dir")?.addEventListener("click", async () => {
      try {
        const res = await rpc.call("shell.dialog.openFolder", { title: "Select WebApp Output Folder" });
        if (disposed) return;
        if (res?.path) {
          captureFormValues();
          outDir = res.path;
          paint();
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    hostEl.querySelector("#fin-pick-pkg-path")?.addEventListener("click", async () => {
      try {
        const res = await rpc.call("shell.dialog.saveFile", {
          title: "Save Meloberry Package (.mbypkg)",
          filter: "Meloberry Package (*.mbypkg)|*.mbypkg",
          defaultFileName: deriveEditedPackageFileName(originalPackagePath),
          initialDirectory: getEffectiveExportDirectory() || undefined
        });
        if (disposed) return;
        if (res?.path) {
          captureFormValues();
          pkgPath = res.path;
          paint();
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    hostEl.querySelector("#fin-run")?.addEventListener("click", async () => {
      captureFormValues();
      busy = true;
      paint();
      try {
        const defaultExportDir = getEffectiveExportDirectory();
        const result = await rpc.call("draft.finalize", {
          workspacePath: appState.activeWorkspaceDir || undefined,
          allowPlaceholders: false,
          exportTarget,
          outputDirectory: exportTarget !== "mbypkg" ? (outDir.trim() || undefined) : undefined,
          defaultExportDirectory: defaultExportDir || undefined,
          themeOverride: exportTarget !== "mbypkg" ? (defaultTheme || undefined) : undefined,
          includeAllThemes,
          singleFile,
          verifyWeb,
          packageOutputPath: exportTarget !== "webApp" ? (pkgPath.trim() || undefined) : undefined,
          targetPlatform,
          includeLayout
        });
        const finalTarget = result?.webAppDirectory || result?.packagePath || result?.workspacePath || "";
        toast("Export completed successfully.", "ok");
        addNotification({ title: "Export Complete", message: finalTarget || "Build finished.", kind: "ok" });
        if (disposed) return;
        lastResult = result;
      } catch (err) {
        toast(err.message, "error");
        addNotification({ title: "Export Failed", message: err.message, kind: "err" });
      } finally {
        busy = false;
        if (!disposed) paint();
      }
    });

    hostEl.querySelector("#fin-open-viewer")?.addEventListener("click", () => {
      if (viewerTarget) onOpenInViewer?.(viewerTarget);
    });

    hostEl.querySelector("#fin-study-session")?.addEventListener("click", () => {
      if (appState.activeSessionId) onStudySession?.(appState.activeSessionId);
    });

    hostEl.querySelector("#fin-open-folder")?.addEventListener("click", async () => {
      if (folderTarget) {
        try {
          await rpc.call("shell.openPath", { path: folderTarget });
        } catch (err) {
          toast(err.message, "error");
        }
      }
    });
  };

  const paint = () => {
    if (disposed) return;
    const viewerTarget = lastResult?.webAppDirectory || lastResult?.packagePath || lastResult?.workspacePath || "";
    const folderTarget = lastResult?.packagePath || lastResult?.webAppDirectory || lastResult?.workspacePath || "";
    const defaultExportDir = getEffectiveExportDirectory() || "Downloads\\Meloberry";
    const issues = getReadinessIssues();
    const isBlocked = Boolean(readiness && (!readiness.isReady || issues.length > 0));

    hostEl.innerHTML = `
      <div class="step-centered-grid review-grid">
        <div class="step-hero-row">
          <header class="step-hero">
            <h1 class="step-hero-title">Finalize &amp; Export</h1>
            <p class="step-hero-sub">Verify readiness and export your study session as an offline WebApp or <code>.mbypkg</code> archive.</p>
          </header>
        </div>

        <section class="card" style="padding:12px 16px;">
          <div class="row-between wrap gap-8">
            <div class="row gap-8 wrap">
              <strong style="font-size:13.5px;">Pre-Export Readiness</strong>
              ${readinessLoading ? `<span class="pill">Checking...</span>` : readinessError ? `<span class="pill pill-warn">Check Failed</span>` : isBlocked ? `<span class="pill pill-warn">${issues.length} issue(s) found</span>` : `<span class="pill pill-ok">Ready (${readiness?.filledSpecs ?? 0}/${readiness?.totalSpecs ?? 0} specs valid)</span>`}
            </div>
            <button type="button" class="btn btn-xs btn-ghost" id="fin-recheck-readiness" ${readinessLoading ? "disabled" : ""}>Re-check</button>
          </div>
          ${readinessError ? `<div class="muted mt-6" style="font-size:12px;">${esc(readinessError)}</div>` : ""}
          ${!readinessLoading && issues.length > 0 ? `
            <div style="display:flex;flex-direction:column;gap:6px;margin-top:10px;">
              ${issues.map((it) => `
                <div class="row-between gap-8" style="padding:7px 10px;border-radius:8px;border:1px solid var(--border);background:var(--bg);">
                  <div style="min-width:0;">
                    <div style="font-size:12.5px;font-weight:600;">${esc(it.componentTitle || it.componentId)} &rsaquo; ${esc(it.topic)} #${it.instanceNumber ?? 1}</div>
                    <div class="muted" style="font-size:11.5px;">${esc(it.reason || (it.isFilled ? "Validation error" : "Empty spec content"))}</div>
                  </div>
                  ${onJumpToSpec ? `<button type="button" class="btn btn-xs btn-primary" data-fix-comp="${esc(it.componentId)}" data-fix-spec="${esc(it.specId)}">Fix</button>` : ""}
                </div>
              `).join("")}
            </div>
          ` : ""}
        </section>

        <section class="card preview-card review-preview-card">
          <div class="card-head row-between wrap gap-8">
            <div class="segmented segmented-inline">
              <button class="seg-btn ${exportTarget === "webApp" ? "active" : ""}" type="button" data-fin-target="webApp">WebApp</button>
              <button class="seg-btn ${exportTarget === "mbypkg" ? "active" : ""}" type="button" data-fin-target="mbypkg">.mbypkg</button>
              <button class="seg-btn ${exportTarget === "both" ? "active" : ""}" type="button" data-fin-target="both">Both</button>
            </div>
          </div>

          <div class="direct-readiness-panel">
            <div class="form-grid">
              ${exportTarget !== "mbypkg" ? `
                <label class="field field-span2">
                  <span>WebApp Output Directory (optional)</span>
                  <div class="row gap-6">
                    <input class="input" type="text" id="fin-out-dir" value="${esc(outDir)}" placeholder="Defaults to ${esc(defaultExportDir)}" style="flex:1 1 auto" />
                    <button class="btn btn-h30 btn-ghost" type="button" id="fin-pick-out-dir">Browse</button>
                  </div>
                </label>
              ` : ""}
              ${exportTarget !== "webApp" ? `
                <label class="field field-span2">
                  <span>.mbypkg Save Path (optional)</span>
                  <div class="row gap-6">
                    <input class="input" type="text" id="fin-pkg-path" value="${esc(pkgPath)}" placeholder="Defaults to ${esc(defaultExportDir)}" style="flex:1 1 auto" />
                    <button class="btn btn-h30 btn-ghost" type="button" id="fin-pick-pkg-path">Browse</button>
                  </div>
                </label>
              ` : ""}
            </div>

            ${exportTarget !== "webApp" ? `
              <div id="fin-pkg-overwrite-warn" class="outdated-bar ${isSamePath(pkgPath, originalPackagePath) ? "" : "hidden"}">This will overwrite the original <code>.mbypkg</code> archive.</div>
            ` : ""}

            <div class="row gap-12 wrap">
              ${exportTarget !== "mbypkg" ? `
                <label class="row gap-6 muted">
                  <span>Default Theme</span>
                  <select id="fin-theme" class="select select-h30">
                    <option value="berry" ${defaultTheme === "berry" ? "selected" : ""}>Berry</option>
                    <option value="light" ${defaultTheme === "light" ? "selected" : ""}>Light</option>
                    <option value="dark" ${defaultTheme === "dark" ? "selected" : ""}>Dark</option>
                    <option value="paper" ${defaultTheme === "paper" ? "selected" : ""}>Paper</option>
                  </select>
                </label>
                <label class="check-label"><input type="checkbox" id="fin-single-file" ${singleFile ? "checked" : ""} /> Single-File Portable HTML</label>
                <label class="check-label"><input type="checkbox" id="fin-all-themes" ${includeAllThemes ? "checked" : ""} /> All Themes</label>
                <label class="check-label"><input type="checkbox" id="fin-verify" ${verifyWeb ? "checked" : ""} /> Verify WebApp</label>
              ` : ""}
              ${exportTarget !== "webApp" ? `
                <label class="row gap-6 muted">
                  <span>Platform</span>
                  <select id="fin-platform" class="select select-h30">
                    <option value="desktop" ${targetPlatform === "desktop" ? "selected" : ""}>Desktop</option>
                    <option value="android" ${targetPlatform === "android" ? "selected" : ""}>Android</option>
                  </select>
                </label>
                <label class="check-label"><input type="checkbox" id="fin-layout" ${includeLayout ? "checked" : ""} /> Include Layout</label>
              ` : ""}
            </div>

            <div class="row-end mt-8" style="padding-top:12px;border-top:1px solid var(--border);">
              <button class="btn btn-h32 btn-primary btn-finalize" type="button" id="fin-run" ${busy || isBlocked ? "disabled" : ""} title="${isBlocked ? "Fix the readiness issues above before exporting" : ""}">
                ${busy ? "Finalizing..." : "Finalize & Export"}
              </button>
            </div>
          </div>
        </section>

        ${lastResult ? `
          <section class="card" style="padding:12px 16px;">
            <div class="row-between wrap gap-8">
              <div class="row gap-6 wrap">${renderResultBadges(lastResult)}</div>
              <div class="row gap-8">
                ${appState.activeSessionId && onStudySession ? `<button class="btn btn-h30 btn-primary" type="button" id="fin-study-session">Study in Reader</button>` : (viewerTarget && onOpenInViewer ? `<button class="btn btn-h30 btn-primary" type="button" id="fin-open-viewer">Open in Viewer</button>` : "")}
                ${folderTarget ? `<button class="btn btn-h30 btn-ghost" type="button" id="fin-open-folder">Open Folder</button>` : ""}
              </div>
            </div>
            ${lastResult.webAppDirectory ? `<div class="muted mt-8">WebApp: <code>${esc(lastResult.webAppDirectory)}</code></div>` : ""}
            ${lastResult.packagePath ? `<div class="muted mt-8">Package: <code>${esc(lastResult.packagePath)}</code></div>` : ""}
          </section>
        ` : ""}
      </div>
    `;

    bindEvents(viewerTarget, folderTarget);
  };

  void checkReadiness();
  const cleanup = () => {
    disposed = true;
  };
  cleanup.onExternalDraftUpdate = () => { void checkReadiness(); };
  cleanup.onAssetsExternalUpdate = () => {};
  return cleanup;
}
