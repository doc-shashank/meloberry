import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, setState, subscribe, ensureSchemaCatalog, addNotification, isDraftReadyForFinalize } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { renderOrganizeView } from "../authoring/organize-board.js";
import { renderFinalizeView } from "../authoring/finalize-view.js";
import { openAgentPromptModal } from "../authoring/agent-prompt-modal.js";
import { createSlidingPager } from "../../core/nav-transition.js";

const STAGE_ORDER = ["setup", "organize", "finalize"];

export function createCreateFlowController(
  containerEl,
  { onOpenInViewer, onStudySession, onStepperUpdate, onWorkspaceChanged, onCheckoutAiWorkbench }
) {
  let stage = "setup";
  let editingExisting = false;
  let titleInput = "";
  let descInput = "";
  let selectedPresetId = "";
  let attachedFiles = []; // string[]
  let presetsCache = null;
  let presetsLoading = false;
  let busy = false;
  let active = false;
  let renderToken = 0;
  let cleanupStage = null;
  let slideDir = null;
  const pager = createSlidingPager(containerEl);

  const canAccessFinalize = () => isDraftReadyForFinalize(appState.draft);

  subscribe((_state, reason) => {
    if (reason === "presets-changed") {
      presetsCache = null;
      if (active && stage === "setup") {
        const page = pager.getActivePage();
        if (page) ensurePresetsLoaded(page);
      }
    }

    if (
      active &&
      (reason === "draft-mutated" || reason === "draft-external" || reason === "preset-applied" || reason === "session-opened")
    ) {
      if (stage === "finalize" && !canAccessFinalize()) {
        setStage("organize");
      } else {
        onStepperUpdate?.(getStepper());
      }
    }
  });

  const getStepper = () => {
    const hasDraft = Boolean(appState.draft && appState.activeWorkspaceDir);
    const canFinalize = hasDraft && canAccessFinalize();
    const steps = editingExisting
      ? [
          { id: "organize", label: "Organize", enabled: hasDraft },
          { id: "finalize", label: "Finalize", enabled: canFinalize }
        ]
      : [
          { id: "setup", label: "New Session", enabled: true },
          { id: "organize", label: "Organize", enabled: hasDraft },
          { id: "finalize", label: "Finalize", enabled: canFinalize }
        ];
    return {
      visible: true,
      activeStepId: stage,
      steps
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

  const goBack = () => {
    if (editingExisting && stage === "organize") return false;
    const idx = STAGE_ORDER.indexOf(stage);
    if (idx <= 0) return false;
    setStage(STAGE_ORDER[idx - 1]);
    return true;
  };

  const startNewSession = () => {
    editingExisting = false;
    stage = "setup";
    titleInput = "";
    descInput = "";
    selectedPresetId = "";
    attachedFiles = [];
    slideDir = "none";
  };

  const openExistingSession = () => {
    editingExisting = true;
    stage = "organize";
    slideDir = "none";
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
          onContinueToFinalize: () => setStage("finalize"),
          onCheckoutAiWorkbench: () => {
            if (appState.activeSessionId) {
              onCheckoutAiWorkbench?.(appState.activeSessionId, appState.activeSession?.title || appState.draft?.title || "");
            }
          }
        });
      } else {
        cleanupStage = renderFinalizeView(pageHost, {
          defaultTarget: "webApp",
          onBack: () => setStage("organize"),
          onOpenInViewer,
          onStudySession,
          onJumpToSpec: (compId, specId) => {
            stage = "organize";
            slideDir = "back";
            render();
            if (compId && specId) {
              setTimeout(() => cleanupStage?.openSpec?.(compId, specId), 120);
            }
          }
        });
      }
    }, direction);
  };

  const buildPresetOptionsHtml = () => `
    <option value="" ${!selectedPresetId ? "selected" : ""}>Blank / Custom</option>
    ${(presetsCache || []).map((p) => `<option value="${esc(p.id)}" ${selectedPresetId === p.id ? "selected" : ""} title="${esc(p.description || "")}">${esc(p.name)}${p.isBuiltIn ? "" : " (Custom)"}</option>`).join("")}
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
          if (selectEl) selectEl.innerHTML = buildPresetOptionsHtml();
          else renderSetup(host);
        }
      });
  };

  const createSessionAndOpen = async (host, { checkoutAi = false } = {}) => {
    titleInput = host.querySelector("#setup-title")?.value.trim() || "";
    descInput = host.querySelector("#setup-desc")?.value.trim() || "";

    let aiTargetDir = "";
    if (checkoutAi) {
      const tc = appState.toolchain || {};
      if (tc.checked && !tc.cliInstalled) {
        toast("Install the Meloberry CLI (mby) before checking out an AI Workbench.", "warn");
        return;
      }
      const picked = await rpc.call("shell.dialog.openFolder", {
        title: "Choose Disposable Folder for AI Workbench (AGENTS.md + docs/)"
      });
      if (!picked?.path) return;
      aiTargetDir = picked.path;
    }

    const token = renderToken;
    busy = true;
    renderSetup(host);
    try {
      await ensureSchemaCatalog();
      const res = await rpc.call("session.create", {
        title: titleInput || undefined,
        description: descInput || undefined,
        presetId: selectedPresetId || undefined,
        ensureDefaultComponent: false,
        initialUploads: attachedFiles.length > 0 ? attachedFiles : undefined
      });

      if (Array.isArray(res?.uploadWarnings) && res.uploadWarnings.length > 0) {
        toast(`Some files could not be uploaded: ${res.uploadWarnings.join("; ")}`, "warn");
      }

      setState({
        activeSessionId: res.sessionId,
        activeSession: res.session || { id: res.sessionId, title: res.draft?.title || titleInput || res.sessionId },
        activeWorkspaceDir: res.storageDirectory,
        watchedDirectory: res.watchedDirectory || "",
        liveSyncActive: Boolean(res.liveSyncActive),
        agentsContract: { exists: false, path: "" },
        draft: res.draft,
        activation: null,
        lastEditPackagePath: "",
        pendingExternalDraft: null,
        lastPulseIds: new Map()
      }, "session-opened");
      onWorkspaceChanged?.();

      addNotification({
        title: "Session Created",
        message: res.draft?.title || res.sessionId,
        kind: "ok"
      });
      toast(`Created '${res.draft?.title || res.sessionId}' in Study Library.`, "ok");

      if (checkoutAi && aiTargetDir) {
        const wb = await rpc.call("session.workbench.checkout", {
          sessionId: res.sessionId,
          targetDirectory: aiTargetDir,
          copyUploads: true,
          copyDraftSnapshot: true
        });
        setState({
          activation: { agentsMdPath: wb.agentsMdPath, workspacePath: wb.targetDirectory },
          agentsContract: { exists: true, path: wb.agentsMdPath },
          liveSyncActive: Boolean(wb.liveSyncActive ?? true),
          watchedDirectory: wb.watchedDirectory || appState.watchedDirectory
        }, "workflow-activated");
        toast(`AI Workbench exported to ${wb.targetDirectory}.`, "ok");
        editingExisting = true;
        busy = false;
        if (active && token === renderToken) {
          setStage("organize");
          void openAgentPromptModal({
            workspacePath: wb.targetDirectory,
            onOpenOrganize: () => setStage("organize")
          });
        }
        return;
      }

      editingExisting = true;
      busy = false;
      if (active && token === renderToken) {
        setStage("organize");
      }
    } catch (err) {
      toast(err?.message || "Could not create session.", "error");
      busy = false;
      if (active && token === renderToken && stage === "setup") {
        renderSetup(host);
      }
    } finally {
      busy = false;
    }
  };

  const renderSetup = (host) => {
    ensurePresetsLoaded(host);
    const tc = appState.toolchain || {};
    const cliReady = !tc.checked || tc.cliInstalled;

    host.innerHTML = `
      <div class="setup-grid">
        <header class="step-hero">
          <h1 class="step-hero-title">Create New Study Session</h1>
          <p class="step-hero-sub">Saved automatically to your built-in Meloberry Study Library — no folders to manage.</p>
        </header>

        <section class="card">
          <div class="card-head">
            <h3>Session Details</h3>
          </div>
          <div class="form-grid">
            <label class="field">
              <span>Session Title</span>
              <input class="input" type="text" id="setup-title" value="${esc(titleInput)}" placeholder="e.g. Cardiac Physiology" />
            </label>
            <label class="field">
              <span>Starter Preset (optional)</span>
              <select class="input" id="setup-preset">
                ${buildPresetOptionsHtml()}
              </select>
            </label>
          </div>
          <div class="mt-8">
            <label class="field">
              <span>Description (optional)</span>
              <textarea class="textarea" id="setup-desc" rows="2" placeholder="Short study overview">${esc(descInput)}</textarea>
            </label>
          </div>

          <div class="mt-10" style="padding-top:10px;border-top:1px solid var(--border);">
            <div class="row-between wrap gap-8">
              <div>
                <strong style="font-size:12.5px;">Source PDFs or Images (optional)</strong>
                <div class="muted" style="font-size:11.5px;">Uploaded directly into the deduplicated Media Vault and attached to this session.</div>
              </div>
              <button class="btn btn-xs btn-ghost" type="button" id="setup-attach-files" ${busy ? "disabled" : ""}>+ Attach PDF / Image...</button>
            </div>
            ${attachedFiles.length > 0 ? `
              <div class="row gap-6 wrap mt-8">
                ${attachedFiles.map((f, idx) => `
                  <span class="setup-upload-chip">
                    <span title="${esc(f)}">${esc(f.split(/[\\/]/).pop() || f)}</span>
                    <button type="button" class="btn btn-xs btn-ghost" style="padding:0 4px;height:18px;" data-setup-rm-file="${idx}">&times;</button>
                  </span>
                `).join("")}
              </div>
            ` : ""}
          </div>

          <div class="row-between wrap gap-8 mt-10" style="padding-top:12px;border-top:1px solid var(--border);">
            <button class="btn btn-h32 btn-ghost" type="button" id="setup-create-ai" ${busy || !cliReady ? "disabled" : ""} title="${cliReady ? "Create session and export a disposable AGENTS.md AI Workbench folder" : "Install mby CLI to use AI Workbench"}">
              Checkout AI Workbench...
            </button>
            <button class="btn btn-h32 btn-primary" type="button" id="setup-create-studio" ${busy ? "disabled" : ""}>
              ${busy ? "Creating..." : "Create & Open Studio"}
            </button>
          </div>
        </section>
      </div>
    `;

    hydrateIcons(host);

    host.querySelector("#setup-title")?.addEventListener("input", (e) => { titleInput = e.target.value; });
    host.querySelector("#setup-desc")?.addEventListener("input", (e) => { descInput = e.target.value; });
    host.querySelector("#setup-preset")?.addEventListener("change", (e) => { selectedPresetId = e.target.value; });

    host.querySelector("#setup-attach-files")?.addEventListener("click", async () => {
      try {
        const res = await rpc.call("shell.dialog.openFile", {
          title: "Attach Source PDF or Image to Vault",
          filter: "Study Sources (*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md)|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md|All Files (*.*)|*.*"
        });
        if (res?.path && !attachedFiles.includes(res.path)) {
          attachedFiles.push(res.path);
          renderSetup(host);
        }
      } catch (err) {
        toast(err?.message || "Could not pick file.", "error");
      }
    });

    for (const rm of host.querySelectorAll("[data-setup-rm-file]")) {
      rm.addEventListener("click", () => {
        const idx = Number(rm.dataset.setupRmFile);
        if (Number.isInteger(idx)) {
          attachedFiles.splice(idx, 1);
          renderSetup(host);
        }
      });
    }

    host.querySelector("#setup-create-studio")?.addEventListener("click", () => void createSessionAndOpen(host, { checkoutAi: false }));
    host.querySelector("#setup-create-ai")?.addEventListener("click", () => void createSessionAndOpen(host, { checkoutAi: true }));
  };

  return {
    render,
    setStage,
    goBack,
    startNewSession,
    openExistingSession,
    onDeactivate: () => {
      active = false;
      renderToken++;
      cleanupStage?.();
      cleanupStage = null;
    },
    onWorkspaceSwitched: (isActive = true) => {
      if (!appState.draft && stage !== "setup") {
        stage = "setup";
        editingExisting = false;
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
