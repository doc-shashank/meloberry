import { rpc, toast, esc } from "../rpc.js";
import { appState, setState, subscribe, ensureSchemaCatalog, recordRecentWorkspace, addNotification } from "../state.js";
import { renderOrganizeView, renderFinalizeView, openAgentPromptModal } from "./organize-shared.js";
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
  let active = false;
  let renderToken = 0;
  let cleanupStage = null;
  let slideDir = null;
  const pager = createSlidingPager(containerEl);

  subscribe((_state, reason) => {
    if (reason === "toolchain" && active && stage === "pick") {
      const page = pager.getActivePage();
      if (page) renderPicker(page);
    }
  });

  const getStepper = () => {
    const loaded = Boolean(appState.draft && (appState.lastEditPackagePath || stage !== "pick"));
    return {
      visible: true,
      activeStepId: stage,
      steps: [
        { id: "pick", label: "Load .mbypkg", enabled: true },
        { id: "organize", label: "Organize", enabled: loaded },
        { id: "finalize", label: "Finalize", enabled: loaded }
      ]
    };
  };

  const setStage = (nextStage) => {
    if (nextStage === stage) return;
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

    let toolchainBanner = "";
    if (tc.checked && !tc.cliInstalled) {
      toolchainBanner = `
        <div class="outdated-bar incompatible-bar mt-8 row-between gap-8 wrap" style="border-radius:8px;">
          <span><strong>Meloberry CLI (mby) not detected.</strong> Exporting <code>AGENTS.md</code> is disabled until <code>mby</code> is installed.</span>
          <button class="btn btn-xs btn-ghost" type="button" id="edit-recheck-tc">Re-check</button>
        </div>`;
    } else if (tc.checked && tc.cliInstalled && !tc.melomgInstalled && !effectiveManual) {
      toolchainBanner = `
        <div class="outdated-bar mt-8" style="border-radius:8px;">
          <span><strong>MELOMG is not installed.</strong> AI agents will consume significantly more tokens manually extracting images from PDF/textbook resources.</span>
        </div>`;
    } else if (tc.checked && tc.cliInstalled && tc.melomgInstalled && !tc.melomgRuntimeReady && !effectiveManual) {
      toolchainBanner = `
        <div class="outdated-bar mt-8 row-between gap-8 wrap" style="border-radius:8px;">
          <span><strong>MELOMG ONNX runtime/model is not downloaded yet.</strong> Download it for accurate PDF figure &amp; mask detection.</span>
          <button class="btn btn-xs btn-primary" type="button" id="edit-download-runtime">Download Runtime</button>
        </div>`;
    }

    host.innerHTML = `
      <div class="setup-grid">
        <header class="step-hero">
          <h1 class="step-hero-title">Edit Existing Package</h1>
          <p class="step-hero-sub">Reopen a <code>.mbypkg</code> archive into the visual organizer and export an updated build.</p>
        </header>

        <section class="card">
          <div id="edit-drop-zone" style="border:2px dashed var(--border);border-radius:12px;padding:24px;text-align:center;display:flex;flex-direction:column;align-items:center;gap:8px;background:var(--bg);transition:border-color 140ms ease,background 140ms ease;">
            <strong style="font-size:14px;">Select a Meloberry Package (.mbypkg)</strong>
            <span class="muted">Only <code>.mbypkg</code> archives are supported for editing.</span>
            <button class="btn btn-h32 btn-primary" type="button" id="edit-browse-pkg">Choose .mbypkg File</button>
            ${packagePath ? `<span class="pill pill-accent" style="max-width:100%;overflow:hidden;text-overflow:ellipsis">${esc(packagePath)}</span>` : ""}
          </div>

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
            <button class="btn btn-h32 btn-primary" type="button" id="edit-open-btn" ${busy || !packagePath ? "disabled" : ""}>
              ${busy ? "Opening..." : "Open for Editing"}
            </button>
          </div>

          ${editSession ? `
            <div class="row gap-6 wrap mt-8">
              ${editSession.agentsMdPath ? `<span class="pill pill-ok">AGENTS.md ready</span>` : ""}
              ${appState.liveSyncActive ? `<span class="pill pill-ok">Live Sync On</span>` : ""}
            </div>
          ` : ""}
        </section>
      </div>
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
    host.querySelector("#edit-recheck-tc")?.addEventListener("click", async () => {
      const token = renderToken;
      await onRefreshToolchain?.();
      if (!active || token !== renderToken || stage !== "pick") return;
      renderPicker(host);
    });
    host.querySelector("#edit-download-runtime")?.addEventListener("click", async (e) => {
      const token = renderToken;
      const btn = e.currentTarget;
      btn.disabled = true;
      btn.textContent = "Downloading...";
      try {
        await rpc.call("melomg.runtime.install", { provider: "directml", includeModel: true });
        await onRefreshToolchain?.();
        toast("MELOMG ONNX runtime downloaded.", "ok");
      } catch (err) {
        toast(err.message, "error");
      } finally {
        if (active && token === renderToken && stage === "pick") {
          renderPicker(host);
        }
      }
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
        resolvedPath = (await rpc.resolveDroppedFile(file)) || file.path || "";
      } catch {
        resolvedPath = file.path || "";
      }
      if (!active || token !== renderToken || stage !== "pick") return;

      if (resolvedPath) {
        capturePickerInputs();
        packagePath = resolvedPath;
        renderPicker(host);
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
          } else {
            errorMsg = "";
            packagePath = res.path;
          }
          renderPicker(host);
        }
      } catch (err) {
        toast(err.message, "error");
      }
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
          watchedDirectory: res.watchedDirectory || res.workspacePath,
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
