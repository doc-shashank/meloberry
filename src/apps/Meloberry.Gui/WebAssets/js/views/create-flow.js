import { rpc, toast, esc } from "../rpc.js";
import { appState, setState, subscribe, ensureSchemaCatalog, recordRecentWorkspace, addNotification } from "../state.js";
import { renderOrganizeView, renderFinalizeView, openAgentPromptModal } from "./organize-shared.js";
import { createSlidingPager } from "../nav-transition.js";

const STAGE_ORDER = ["setup", "organize", "finalize"];

export function createCreateFlowController(containerEl, { onOpenInViewer, onStepperUpdate, onWorkspaceChanged, onRefreshToolchain }) {
  let stage = "setup";
  let dirInput = "";
  let titleInput = "";
  let descInput = "";
  let selectedPresetId = "";
  let presetsCache = null;
  let presetsLoading = false;
  let buildManually = false;
  let inputsSynced = false;
  let busy = false;
  let active = false;
  let renderToken = 0;
  let cleanupStage = null;
  let slideDir = null;
  const pager = createSlidingPager(containerEl);

  const syncInputsFromState = () => {
    dirInput = appState.activeWorkspaceDir || "";
    titleInput = appState.draft?.title || "";
    descInput = appState.draft?.description || "";
    inputsSynced = true;
  };

  subscribe((_state, reason) => {
    if (reason === "preset-applied" || reason === "draft-external") {
      inputsSynced = false;
    } else if (reason === "presets-changed") {
      presetsCache = null;
      if (active && stage === "setup") {
        const page = pager.getActivePage();
        if (page) ensurePresetsLoaded(page);
      }
    } else if (reason === "toolchain" && active && stage === "setup") {
      const page = pager.getActivePage();
      if (page) renderSetup(page);
    }
  });

  const getStepper = () => {
    const activated = Boolean(appState.draft && appState.activeWorkspaceDir);
    return {
      visible: true,
      activeStepId: stage,
      steps: [
        { id: "setup", label: "Setup", enabled: true },
        { id: "organize", label: "Organize", enabled: activated },
        { id: "finalize", label: "Finalize", enabled: activated }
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
      if (stage === "setup") {
        renderSetup(pageHost);
      } else if (stage === "organize") {
        cleanupStage = renderOrganizeView(pageHost, {
          onBack: () => setStage("setup"),
          onContinueToFinalize: () => setStage("finalize")
        });
      } else {
        cleanupStage = renderFinalizeView(pageHost, {
          defaultTarget: "webApp",
          onBack: () => setStage("organize"),
          onOpenInViewer
        });
      }
    }, direction);
  };

  const buildPresetOptionsHtml = () => `
    <option value="" ${!selectedPresetId ? "selected" : ""}>Blank / Custom (let agent design structure)</option>
    ${(presetsCache || []).map((p) => `<option value="${esc(p.id)}" ${selectedPresetId === p.id ? "selected" : ""}>${esc(p.name)}${p.isBuiltIn ? "" : " (Custom)"} — ${esc(p.description || "")}</option>`).join("")}
  `;

  const ensurePresetsLoaded = (host) => {
    if (presetsCache !== null || presetsLoading) return;
    presetsLoading = true;
    rpc.call("preset.list", {})
      .then((res) => {
        presetsCache = Array.isArray(res?.presets) ? res.presets : [];
      })
      .catch(() => {
        presetsCache = [];
      })
      .finally(() => {
        presetsLoading = false;
        if (active && stage === "setup" && host) {
          const selectEl = host.querySelector("#setup-preset");
          if (selectEl) {
            selectEl.innerHTML = buildPresetOptionsHtml();
          } else {
            renderSetup(host);
          }
        }
      });
  };

  const renderSetup = (host) => {
    if (!inputsSynced) syncInputsFromState();
    ensurePresetsLoaded(host);
    const tc = appState.toolchain || {};
    const cliReady = !tc.checked || tc.cliInstalled;
    const effectiveManual = !cliReady || buildManually;

    let toolchainBanner = "";
    if (tc.checked && !tc.cliInstalled) {
      toolchainBanner = `
        <div class="outdated-bar incompatible-bar mt-8 row-between gap-8 wrap" style="border-radius:8px;">
          <span><strong>Meloberry CLI (mby) not detected.</strong> Agentic Pipeline is disabled and Manual Studio mode is locked (no <code>AGENTS.md</code> will be written).</span>
          <button class="btn btn-xs btn-ghost" type="button" id="setup-recheck-tc">Re-check</button>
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
          <button class="btn btn-xs btn-primary" type="button" id="setup-download-runtime">Download Runtime</button>
        </div>`;
    }

    host.innerHTML = `
      <div class="setup-grid">
        <header class="step-hero">
          <h1 class="step-hero-title">Setup Workspace</h1>
          <p class="step-hero-sub">Choose a project folder for your study session and configure optional metadata.</p>
        </header>

        <section class="card">
          <div class="card-head">
            <h3>Project Directory &amp; Metadata</h3>
          </div>
          <div class="row gap-8">
            <input class="input" style="flex:1 1 auto" type="text" id="setup-dir" value="${esc(dirInput)}" placeholder="Choose a project directory..." />
            <button class="btn btn-h30 btn-ghost" type="button" id="setup-browse">Browse Folder</button>
          </div>
          <div class="form-grid mt-8">
            <label class="field">
              <span>Project Title (optional)</span>
              <input class="input" type="text" id="setup-title" value="${esc(titleInput)}" placeholder="e.g. Cardiac Physiology" />
            </label>
            <label class="field">
              <span>Description (optional)</span>
              <input class="input" type="text" id="setup-desc" value="${esc(descInput)}" placeholder="Short study overview" />
            </label>
          </div>
          <div class="mt-8">
            <label class="field">
              <span>Starter Preset (optional)</span>
              <select class="input" id="setup-preset">
                ${buildPresetOptionsHtml()}
              </select>
            </label>
          </div>

          ${toolchainBanner}

          <div class="row-between wrap gap-8 mt-8" style="padding-top:10px;border-top:1px solid var(--border);">
            <label class="check-label">
              <input type="checkbox" id="setup-build-manually" ${effectiveManual ? "checked" : ""} ${!cliReady ? "disabled" : ""} />
              Build manually (skip AGENTS.md)
            </label>
            <button class="btn btn-h32 btn-primary" type="button" id="setup-activate" ${busy ? "disabled" : ""}>
              ${busy ? "Activating..." : "Activate Project"}
            </button>
          </div>
        </section>
      </div>
    `;

    host.querySelector("#setup-dir")?.addEventListener("input", (e) => {
      dirInput = e.target.value;
    });
    host.querySelector("#setup-title")?.addEventListener("input", (e) => {
      titleInput = e.target.value;
    });
    host.querySelector("#setup-desc")?.addEventListener("input", (e) => {
      descInput = e.target.value;
    });
    host.querySelector("#setup-preset")?.addEventListener("change", (e) => {
      selectedPresetId = e.target.value;
    });
    host.querySelector("#setup-build-manually")?.addEventListener("change", (e) => {
      buildManually = e.target.checked;
      renderSetup(host);
    });
    host.querySelector("#setup-recheck-tc")?.addEventListener("click", async () => {
      const token = renderToken;
      await onRefreshToolchain?.();
      if (!active || token !== renderToken || stage !== "setup") return;
      renderSetup(host);
    });
    host.querySelector("#setup-download-runtime")?.addEventListener("click", async (e) => {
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
        if (active && token === renderToken && stage === "setup") {
          renderSetup(host);
        }
      }
    });

    host.querySelector("#setup-browse")?.addEventListener("click", async () => {
      const token = renderToken;
      try {
        const res = await rpc.call("shell.dialog.openFolder", { title: "Select Project Directory" });
        if (!active || token !== renderToken || stage !== "setup") return;
        if (res?.path) {
          const norm = (p) => String(p || "").trim().replace(/[\\/]+/g, "\\").replace(/\\+$/, "").toLowerCase();
          const changed = norm(res.path) !== norm(appState.activeWorkspaceDir);
          if (changed) {
            const dirRes = await rpc.call("workspace.directory.set", { directory: res.path });
            if (!active || token !== renderToken || stage !== "setup") return;
            const nextDir = dirRes?.directory || res.path;
            dirInput = nextDir;
            recordRecentWorkspace(nextDir);

            let nextDraft = null;
            try {
              const draftRes = await rpc.call("draft.get", { workspacePath: nextDir });
              nextDraft = draftRes?.draft || null;
            } catch {
              nextDraft = null;
            }
            if (!active || token !== renderToken || stage !== "setup") return;

            titleInput = nextDraft?.title || "";
            descInput = nextDraft?.description || "";
            selectedPresetId = "";
            inputsSynced = true;
            setState({
              activeWorkspaceDir: nextDir,
              watchedDirectory: dirRes?.watchedDirectory || "",
              liveSyncActive: Boolean(dirRes?.liveSyncActive),
              draft: nextDraft,
              activation: null,
              lastEditPackagePath: "",
              pendingExternalDraft: null,
              lastPulseIds: new Map()
            }, "dir-picked");
            onWorkspaceChanged?.();
            if (active && token === renderToken) render();
          } else {
            dirInput = res.path;
            const dirEl = host.querySelector("#setup-dir");
            if (dirEl) dirEl.value = res.path;
            setState({ activeWorkspaceDir: res.path }, "dir-picked");
          }
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    host.querySelector("#setup-activate")?.addEventListener("click", async () => {
      const dir = host.querySelector("#setup-dir").value.trim();
      dirInput = dir;
      titleInput = host.querySelector("#setup-title").value.trim();
      descInput = host.querySelector("#setup-desc").value.trim();
      if (!dir) {
        toast("Choose a project directory first.", "warn");
        return;
      }

      const token = renderToken;
      busy = true;
      renderSetup(host);
      try {
        await ensureSchemaCatalog();
        const res = await rpc.call("workflow.activate", {
          workspacePath: dir,
          container: "session",
          title: titleInput,
          description: descInput,
          ensureDefaultComponent: false,
          agenticMode: !effectiveManual,
          presetId: selectedPresetId || null
        });

        dirInput = res.workspacePath || dir;
        titleInput = res.draft?.title || "";
        descInput = res.draft?.description || "";
        selectedPresetId = "";
        inputsSynced = true;
        recordRecentWorkspace(res.workspacePath);
        setState({
          activeWorkspaceDir: res.workspacePath,
          watchedDirectory: res.watchedDirectory || res.workspacePath,
          liveSyncActive: Boolean(res.liveSyncActive),
          draft: res.draft,
          activation: res,
          lastEditPackagePath: ""
        }, "workflow-activated");
        onWorkspaceChanged?.();

        addNotification({ title: "Workspace Activated", message: res.workspacePath, kind: "ok" });
        toast("Project activated with live sync.", "ok");
        busy = false;
        if (active && token === renderToken && stage === "setup") {
          if (effectiveManual) {
            setStage("organize");
          } else {
            onStepperUpdate?.(getStepper());
            renderSetup(host);
            void openAgentPromptModal({
              workspacePath: res.workspacePath,
              onOpenOrganize: () => setStage("organize")
            });
          }
        }
      } catch (err) {
        toast(err.message, "error");
        busy = false;
        if (active && token === renderToken && stage === "setup") {
          renderSetup(host);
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
      syncInputsFromState();
      if (!appState.draft && stage !== "setup") {
        stage = "setup";
      }
      if (isActive) render();
    },
    onEscape: () => cleanupStage?.onEscape?.() || false,
    onDraftExternalUpdate: () => {
      syncInputsFromState();
      if (stage === "setup") {
        if (active) {
          onStepperUpdate?.(getStepper());
          const page = pager.getActivePage();
          if (page) renderSetup(page);
        }
      } else if (stage === "organize" || stage === "finalize") {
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
