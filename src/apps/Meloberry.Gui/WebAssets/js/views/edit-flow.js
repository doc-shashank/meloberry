import { rpc, toast, esc } from "../rpc.js";
import { appState, setState, subscribe, ensureSchemaCatalog, recordRecentWorkspace, addNotification, isDraftReadyForFinalize } from "../state.js";
import { renderOrganizeView, renderFinalizeView, openAgentPromptModal } from "./organize-shared.js";
import { renderToolchainBannerHtml, bindToolchainBannerEvents } from "./toolchain-banner.js";
import { createSlidingPager } from "../nav-transition.js";

const STAGE_ORDER = ["pick", "organize", "finalize"];

export function createEditFlowController(containerEl, { onOpenInViewer, onStepperUpdate, onWorkspaceChanged, onRefreshToolchain }) {
  let stage = "pick";
  let packagePath = "";
  let workingDirectory = "";
  let editManually = false;
  let editSession = null;
  let errorMsg = "";
  let busy = false;
  let inspecting = false;
  let importing = false;
  let inspectedPkg = null;
  let conflictModalOpen = false;
  let active = false;
  let renderToken = 0;
  let cleanupStage = null;
  let slideDir = null;
  const pager = createSlidingPager(containerEl);

  const formatBytes = (bytes) => {
    const n = Number(bytes || 0);
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
    return `${(n / (1024 * 1024)).toFixed(2)} MB`;
  };

  const inspectSelectedPackage = async (host, pathToInspect) => {
    inspectedPkg = null;
    conflictModalOpen = false;
    if (!pathToInspect) {
      inspecting = false;
      renderPicker(host);
      return;
    }
    const token = renderToken;
    inspecting = true;
    renderPicker(host);
    try {
      const info = await rpc.call("pkg.inspect", {
        packagePath: pathToInspect,
        includeCoverThumbnail: true,
        checkConflicts: true
      });
      if (!active || token !== renderToken || stage !== "pick" || packagePath !== pathToInspect) return;
      inspectedPkg = info;
      errorMsg = "";
    } catch (err) {
      if (!active || token !== renderToken || stage !== "pick" || packagePath !== pathToInspect) return;
      inspectedPkg = null;
      errorMsg = err.message || "Failed to inspect package.";
    } finally {
      if (active && token === renderToken && stage === "pick") {
        inspecting = false;
        renderPicker(host);
      }
    }
  };

  const executePackageImport = async (host, conflictPolicy) => {
    if (!packagePath || importing) return;
    const token = renderToken;
    importing = true;
    conflictModalOpen = false;
    errorMsg = "";
    renderPicker(host);
    try {
      const res = await rpc.call("pkg.import", {
        packagePath,
        conflictPolicy,
        applyGlobalLayouts: true
      });
      if (!active || token !== renderToken || stage !== "pick") return;
      const count = Array.isArray(res?.sessions) && res.sessions.length > 0 ? res.sessions.length : 1;
      const label = count > 1 ? `${count} sessions from course pack` : `session '${res.importedId}'`;
      toast(`Imported ${label} into your library.`, "ok");
      addNotification({ title: "Package Imported", message: `${label} (${conflictPolicy})`, kind: "ok" });
      onWorkspaceChanged?.();
      await inspectSelectedPackage(host, packagePath);
    } catch (err) {
      if (!active || token !== renderToken || stage !== "pick") return;
      errorMsg = err.message || "Import failed.";
      toast(errorMsg, "error");
    } finally {
      if (active && token === renderToken && stage === "pick") {
        importing = false;
        renderPicker(host);
      }
    }
  };

  const canAccessFinalize = () => isDraftReadyForFinalize(appState.draft);

  subscribe((_state, reason) => {
    if (reason === "toolchain" && active && stage === "pick") {
      const page = pager.getActivePage();
      if (page) renderPicker(page);
    }
    if (
      active &&
      (reason === "draft-mutated" || reason === "draft-external" || reason === "preset-applied" || reason === "edit-package-opened")
    ) {
      if (stage === "finalize" && !canAccessFinalize()) {
        setStage("organize");
      } else {
        onStepperUpdate?.(getStepper());
      }
    }
  });

  const getStepper = () => {
    const loaded = Boolean(appState.draft && (appState.lastEditPackagePath || stage !== "pick"));
    const canFinalize = loaded && canAccessFinalize();
    return {
      visible: true,
      activeStepId: stage,
      steps: [
        { id: "pick", label: "Load .mbypkg", enabled: true },
        { id: "organize", label: "Organize", enabled: loaded },
        { id: "finalize", label: "Finalize", enabled: canFinalize }
      ]
    };
  };

  const setStage = (nextStage) => {
    if (nextStage === stage) return;
    if (nextStage === "finalize" && !canAccessFinalize()) {
      toast("Fill all elements (with at least one Article or Quiz) before finalizing.", "warn");
      return;
    }
    const prevIdx = STAGE_ORDER.indexOf(stage);
    const nextIdx = STAGE_ORDER.indexOf(nextStage);
    slideDir = prevIdx >= 0 && nextIdx >= 0 && prevIdx !== nextIdx
      ? (nextIdx > prevIdx ? "forward" : "back")
      : "none";
    stage = nextStage;
    render();
  };

  const canGoBack = () => STAGE_ORDER.indexOf(stage) > 0;

  const goBack = () => {
    const idx = STAGE_ORDER.indexOf(stage);
    if (idx <= 0) return false;
    setStage(STAGE_ORDER[idx - 1]);
    return true;
  };

  const render = () => {
    active = true;
    renderToken++;
    cleanupStage?.();
    cleanupStage = null;
    onStepperUpdate?.(getStepper());

    const direction = slideDir || "none";
    slideDir = null;

    pager.transitionTo((pageHost) => {
      if (stage === "pick") {
        renderPicker(pageHost);
      } else if (stage === "organize") {
        cleanupStage = renderOrganizeView(pageHost, {
          onBack: () => setStage("pick"),
          onContinueToFinalize: () => setStage("finalize")
        });
      } else {
        cleanupStage = renderFinalizeView(pageHost, {
          defaultTarget: "mbypkg",
          originalPackagePath: appState.lastEditPackagePath,
          onBack: () => setStage("organize"),
          onOpenInViewer
        });
      }
    }, direction);
  };

  const renderPicker = (host) => {
    const tc = appState.toolchain || {};
    const cliReady = !tc.checked || tc.cliInstalled;
    const effectiveManual = !cliReady || editManually;

    const toolchainBanner = renderToolchainBannerHtml(tc, {
      effectiveManual,
      idPrefix: "edit",
      cliMissingMessage: "<strong>Meloberry CLI (mby) not detected.</strong> Exporting <code>AGENTS.md</code> is disabled until <code>mby</code> is installed."
    });

    const previewHtml = (() => {
      if (!packagePath) return "";
      if (inspecting) {
        return `<div class="card mt-8" style="padding:14px;background:var(--bg);"><span class="muted">Inspecting package manifest &amp; verifying SHA-256 checksums...</span></div>`;
      }
      if (!inspectedPkg) return "";
      const prev = inspectedPkg.preview || {};
      const isCourse = inspectedPkg.kind === "course";
      const ok = Boolean(inspectedPkg.integrityVerified);
      const conflicts = Array.isArray(inspectedPkg.conflictingSessionIds) ? inspectedPkg.conflictingSessionIds : [];
      const integrityBadge = ok
        ? `<span class="pill" style="background:color-mix(in srgb, var(--good) 16%, transparent);color:var(--good);border:1px solid color-mix(in srgb, var(--good) 45%, transparent);">SHA-256 Verified</span>`
        : `<span class="pill" style="background:color-mix(in srgb, var(--bad) 16%, transparent);color:var(--bad);border:1px solid color-mix(in srgb, var(--bad) 45%, transparent);">Integrity ${esc(inspectedPkg.integrityStatus || "Failed")}</span>`;
      const typeBadge = isCourse
        ? `<span class="pill pill-accent">Course Pack (${prev.sessionCount || 1} sessions)</span>`
        : `<span class="pill">Single Session</span>`;
      return `
        <div id="edit-pkg-preview" class="mt-8" style="border:1px solid var(--border);border-radius:12px;padding:14px;background:var(--bg);display:flex;gap:14px;align-items:flex-start;">
          ${inspectedPkg.coverThumbnailDataUri ? `<img src="${esc(inspectedPkg.coverThumbnailDataUri)}" alt="Package cover" style="width:76px;height:76px;object-fit:cover;border-radius:8px;border:1px solid var(--border);flex-shrink:0;" />` : ""}
          <div style="flex:1 1 auto;min-width:0;display:flex;flex-direction:column;gap:6px;">
            <div class="row-between wrap gap-6">
              <strong style="font-size:14.5px;">${esc(prev.title || inspectedPkg.id)}</strong>
              <div class="row gap-6 wrap">${typeBadge}${integrityBadge}</div>
            </div>
            ${prev.description ? `<p class="muted" style="margin:0;font-size:12.5px;line-height:1.4;">${esc(prev.description)}</p>` : ""}
            <div class="row wrap gap-8 muted" style="font-size:12px;">
              <span>${prev.articleCount ?? 0} article(s)</span>
              <span>&middot;</span>
              <span>${prev.questionCount ?? 0} question(s)</span>
              <span>&middot;</span>
              <span>${prev.assetCount ?? 0} asset(s)</span>
              <span>&middot;</span>
              <span>${esc(formatBytes(prev.totalContentBytes))}</span>
              ${inspectedPkg.includedLayout ? `<span>&middot; Includes Layout</span>` : ""}
            </div>
            ${!ok && inspectedPkg.integrityError ? `<div class="outdated-bar incompatible-bar" style="border-radius:8px;margin-top:4px;">${esc(inspectedPkg.integrityError)}</div>` : ""}
            ${conflicts.length > 0 ? `<div class="outdated-bar" style="border-radius:8px;margin-top:4px;">Already in library: <code>${esc(conflicts.join(", "))}</code>. Importing will prompt to copy or update.</div>` : ""}
          </div>
        </div>
      `;
    })();

    const conflictModalHtml = conflictModalOpen && inspectedPkg ? `
      <div id="edit-conflict-modal" style="position:fixed;inset:0;z-index:120;background:rgba(0,0,0,0.52);display:flex;align-items:center;justify-content:center;padding:18px;">
        <div class="card" style="max-width:460px;width:100%;padding:20px;display:flex;flex-direction:column;gap:12px;box-shadow:0 18px 42px rgba(0,0,0,0.34);">
          <strong style="font-size:16px;">Session Already Exists</strong>
          <p class="muted" style="margin:0;font-size:13px;line-height:1.5;">
            One or more session IDs in <strong>${esc(inspectedPkg.preview?.title || inspectedPkg.id)}</strong> already exist in your workspace library:
            <code>${esc((inspectedPkg.conflictingSessionIds || []).join(", "))}</code>.
          </p>
          <div style="display:flex;flex-direction:column;gap:8px;">
            <button class="btn btn-h32 btn-primary" type="button" id="edit-conflict-copy">Import as New Copy (fresh IDs &amp; relinked)</button>
            <button class="btn btn-h32 btn-ghost" type="button" id="edit-conflict-overwrite">Update Existing Session (replace in place)</button>
            <button class="btn btn-h32 btn-ghost" type="button" id="edit-conflict-cancel">Cancel</button>
          </div>
        </div>
      </div>
    ` : "";

    host.innerHTML = `
      <div class="setup-grid">
        <header class="step-hero">
          <h1 class="step-hero-title">Edit Existing Package</h1>
          <p class="step-hero-sub">Inspect, import, or reopen a <code>.mbypkg</code> archive into the visual organizer and export an updated build.</p>
        </header>

        <section class="card">
          <div id="edit-drop-zone" style="border:2px dashed var(--border);border-radius:12px;padding:24px;text-align:center;display:flex;flex-direction:column;align-items:center;gap:8px;background:var(--bg);transition:border-color 140ms ease,background 140ms ease;">
            <strong style="font-size:14px;">Select a Meloberry Package (.mbypkg)</strong>
            <span class="muted">Single-session packages and multi-session Course Packs are supported.</span>
            <button class="btn btn-h32 btn-primary" type="button" id="edit-browse-pkg">Choose .mbypkg File</button>
            ${packagePath ? `<span class="pill pill-accent" style="max-width:100%;overflow:hidden;text-overflow:ellipsis">${esc(packagePath)}</span>` : ""}
          </div>

          ${previewHtml}

          ${errorMsg ? `<div class="outdated-bar incompatible-bar mt-8" style="border-radius:8px;">${esc(errorMsg)}</div>` : ""}

          <label class="field mt-8">
            <span>Working Folder (optional)</span>
            <div class="row gap-6">
              <input class="input" style="flex:1 1 auto" type="text" id="edit-workdir" value="${esc(workingDirectory)}" placeholder="Leave empty for a clean managed edit folder" />
              <button class="btn btn-h30 btn-ghost" type="button" id="edit-browse-dir">Browse</button>
            </div>
          </label>

          ${toolchainBanner}

          <div class="row-between wrap gap-8 mt-8" style="padding-top:10px;border-top:1px solid var(--border);">
            <label class="check-label">
              <input type="checkbox" id="edit-agent-bridge" ${effectiveManual ? "checked" : ""} ${!cliReady ? "disabled" : ""} />
              Edit manually (skip AGENTS.md)
            </label>
            <div class="row gap-8 wrap">
              <button class="btn btn-h32 btn-ghost" type="button" id="edit-import-btn" ${busy || importing || inspecting || !packagePath || (inspectedPkg && !inspectedPkg.integrityVerified) ? "disabled" : ""}>
                ${importing ? "Importing..." : "Import to Library"}
              </button>
              <button class="btn btn-h32 btn-primary" type="button" id="edit-open-btn" ${busy || importing || inspecting || !packagePath || (inspectedPkg && !inspectedPkg.integrityVerified) ? "disabled" : ""}>
                ${busy ? "Opening..." : "Open for Editing"}
              </button>
            </div>
          </div>
        </section>
      </div>
      ${conflictModalHtml}
    `;

    const capturePickerInputs = () => {
      const workDirEl = host.querySelector("#edit-workdir");
      if (workDirEl) workingDirectory = workDirEl.value;
      const bridgeEl = host.querySelector("#edit-agent-bridge");
      if (bridgeEl && !bridgeEl.disabled) editManually = bridgeEl.checked;
    };

    host.querySelector("#edit-workdir")?.addEventListener("input", (e) => {
      workingDirectory = e.target.value;
    });
    host.querySelector("#edit-agent-bridge")?.addEventListener("change", (e) => {
      editManually = e.target.checked;
      renderPicker(host);
    });
    const currentToken = renderToken;
    bindToolchainBannerEvents(host, {
      idPrefix: "edit",
      onRefreshToolchain,
      isStillCurrent: () => active && currentToken === renderToken && stage === "pick",
      onRerender: () => renderPicker(host)
    });

    const dropZone = host.querySelector("#edit-drop-zone");
    dropZone.addEventListener("dragover", (e) => {
      e.preventDefault();
      dropZone.classList.add("drop-target-active");
    });
    dropZone.addEventListener("dragleave", (e) => {
      if (!dropZone.contains(e.relatedTarget)) {
        dropZone.classList.remove("drop-target-active");
      }
    });
    dropZone.addEventListener("drop", async (e) => {
      e.preventDefault();
      dropZone.classList.remove("drop-target-active");
      const file = e.dataTransfer?.files?.[0];
      if (!file) return;
      capturePickerInputs();
      const token = renderToken;
      if (!file.name.toLowerCase().endsWith(".mbypkg")) {
        errorMsg = `Unsupported file '${file.name}'. Please choose a .mbypkg archive.`;
        renderPicker(host);
        return;
      }
      errorMsg = "";
      let resolvedPath = "";
      try {
        resolvedPath = (await rpc.resolveDroppedFile(file)) || "";
      } catch {
        resolvedPath = "";
      }
      if (!active || token !== renderToken || stage !== "pick") return;

      if (resolvedPath) {
        capturePickerInputs();
        packagePath = resolvedPath;
        void inspectSelectedPackage(host, resolvedPath);
      } else {
        toast("Use 'Choose .mbypkg File' to pick the full disk path.", "warn");
      }
    });

    host.querySelector("#edit-browse-pkg")?.addEventListener("click", async () => {
      capturePickerInputs();
      const token = renderToken;
      try {
        const res = await rpc.call("shell.dialog.openFile", {
          title: "Open Meloberry Package (.mbypkg)",
          filter: "Meloberry Package (*.mbypkg)|*.mbypkg"
        });
        if (!active || token !== renderToken || stage !== "pick") return;
        if (res?.path) {
          capturePickerInputs();
          if (!res.path.toLowerCase().endsWith(".mbypkg")) {
            errorMsg = "Only .mbypkg package files can be opened for editing.";
            inspectedPkg = null;
            renderPicker(host);
          } else {
            errorMsg = "";
            packagePath = res.path;
            void inspectSelectedPackage(host, res.path);
          }
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    host.querySelector("#edit-import-btn")?.addEventListener("click", () => {
      if (!packagePath || importing) return;
      const conflicts = Array.isArray(inspectedPkg?.conflictingSessionIds) ? inspectedPkg.conflictingSessionIds : [];
      if (conflicts.length > 0) {
        conflictModalOpen = true;
        renderPicker(host);
        return;
      }
      void executePackageImport(host, "fail");
    });

    host.querySelector("#edit-conflict-copy")?.addEventListener("click", () => void executePackageImport(host, "copy"));
    host.querySelector("#edit-conflict-overwrite")?.addEventListener("click", () => void executePackageImport(host, "overwrite"));
    host.querySelector("#edit-conflict-cancel")?.addEventListener("click", () => {
      conflictModalOpen = false;
      renderPicker(host);
    });

    host.querySelector("#edit-browse-dir")?.addEventListener("click", async () => {
      const token = renderToken;
      try {
        const res = await rpc.call("shell.dialog.openFolder", { title: "Select Edit Working Folder" });
        if (!active || token !== renderToken || stage !== "pick") return;
        if (res?.path) {
          workingDirectory = res.path;
          const workDirEl = host.querySelector("#edit-workdir");
          if (workDirEl) workDirEl.value = res.path;
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    host.querySelector("#edit-open-btn")?.addEventListener("click", async () => {
      workingDirectory = host.querySelector("#edit-workdir").value.trim();
      const bridgeEl = host.querySelector("#edit-agent-bridge");
      if (bridgeEl && !bridgeEl.disabled) editManually = bridgeEl.checked;
      const useManual = !cliReady || editManually;
      errorMsg = "";
      const token = renderToken;
      busy = true;
      renderPicker(host);

      try {
        await ensureSchemaCatalog();
        const res = await rpc.call("workflow.openPackageForEdit", {
          packagePath,
          workingDirectory: workingDirectory || undefined,
          activateAgentBridge: !useManual
        });

        editSession = res;
        recordRecentWorkspace(res.workspacePath);
        setState({
          activeWorkspaceDir: res.workspacePath,
          watchedDirectory: res.watchedDirectory,
          liveSyncActive: Boolean(res.liveSyncActive),
          draft: res.draft,
          activation: res.agentsMdPath ? res : null,
          lastEditPackagePath: packagePath
        }, "edit-package-opened");
        onWorkspaceChanged?.();

        addNotification({ title: "Package Loaded", message: packagePath, kind: "ok" });
        toast(`Loaded package (${res.copiedAssetCount || 0} assets copied).`, "ok");
        busy = false;
        if (active && token === renderToken && stage === "pick") {
          if (!useManual && res.agentsMdPath) {
            onStepperUpdate?.(getStepper());
            renderPicker(host);
            void openAgentPromptModal({
              workspacePath: res.workspacePath,
              sourcePkgPath: packagePath,
              onOpenOrganize: () => setStage("organize")
            });
          } else {
            setStage("organize");
          }
        }
      } catch (err) {
        errorMsg = err.message;
        toast(err.message, "error");
        busy = false;
        if (active && token === renderToken && stage === "pick") {
          renderPicker(host);
        }
      } finally {
        busy = false;
      }
    });
  };

  return {
    render,
    setStage,
    goBack,
    onDeactivate: () => {
      active = false;
      renderToken++;
      cleanupStage?.();
      cleanupStage = null;
    },
    onWorkspaceSwitched: (isActive = true) => {
      editSession = null;
      if ((!appState.draft || !appState.lastEditPackagePath) && stage !== "pick") {
        stage = "pick";
      }
      if (isActive) render();
    },
    onEscape: () => cleanupStage?.onEscape?.() || false,
    onDraftExternalUpdate: () => {
      if (stage === "organize" || stage === "finalize") {
        if (cleanupStage?.onExternalDraftUpdate) {
          cleanupStage.onExternalDraftUpdate();
        } else {
          render();
        }
      }
    },
    onAssetsExternalUpdate: () => {
      if (stage === "organize" || stage === "finalize") {
        cleanupStage?.onAssetsExternalUpdate?.();
      }
    }
  };
}
