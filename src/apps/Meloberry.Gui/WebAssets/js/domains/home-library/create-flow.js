import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, setState, subscribe, ensureSchemaCatalog, isDraftReadyForFinalize } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { mountCustomSelect, mountTaxonomyCombobox } from "../../core/dropdown.js";
import { renderOrganizeView } from "../authoring/organize-board.js";
import { renderFinalizeView } from "../authoring/finalize-view.js";
import { createSlidingPager } from "../../core/nav-transition.js";

const STAGE_ORDER = ["setup", "organize", "finalize"];
const IMAGE_EXT_RE = /\.(png|jpe?g|webp|gif|bmp|svg)$/i;
const PDF_EXT_RE = /\.pdf$/i;
const MD_EXT_RE = /\.(md|markdown)$/i;

function getFileName(p) {
  return String(p || "").split(/[\\/]/).pop() || String(p || "");
}

function getFileIconName(p) {
  if (PDF_EXT_RE.test(p)) return "ui/pdf-file";
  if (MD_EXT_RE.test(p)) return "ui/markdown-file";
  if (IMAGE_EXT_RE.test(p)) return "ui/image";
  return "ui/file";
}

export function createCreateFlowController(
  containerEl,
  { onOpenInViewer, onStudySession, onStepperUpdate, onWorkspaceChanged, onCheckoutAiWorkbench }
) {
  let stage = "setup";
  let editingExisting = false;
  let titleInput = "";
  let subjectInput = "";
  let topicInput = "";
  let descInput = "";
  let selectedPresetId = "";
  let attachedFiles = []; // string[]
  let sourcePreviewUrls = new Map(); // path -> url
  let presetsCache = null;
  let presetsLoading = false;
  let taxonomyCache = null; // [{ name, status, activeSessionCount, topics: [{ name, status, activeSessionCount }] }]
  let taxonomyLoading = false;
  let fieldErrors = { subject: "", topic: "" };
  let busy = false;
  let active = false;
  let renderToken = 0;
  let cleanupStage = null;
  let setupControls = [];
  let slideDir = null;
  let autoSyncTimer = null;
  const pager = createSlidingPager(containerEl);

  const canAccessFinalize = () => isDraftReadyForFinalize(appState.draft);

  const triggerAutoLocalSync = (immediate = false) => {
    if (!rpc.isAvailable || !appState.activeWorkspaceDir) return;
    if (autoSyncTimer) {
      clearTimeout(autoSyncTimer);
      autoSyncTimer = null;
    }
    const run = () => {
      autoSyncTimer = null;
      const wsDir = appState.activeWorkspaceDir;
      const sid = appState.activeSessionId;
      if (!wsDir) return;
      rpc.call("draft.syncLocal", {
        workspacePath: wsDir,
        sessionId: sid || undefined
      }).catch(() => {});
    };
    if (immediate) run();
    else autoSyncTimer = setTimeout(run, 650);
  };

  const destroySetupControls = () => {
    for (const c of setupControls) {
      try { c?.destroy?.(); } catch { /* ignore */ }
    }
    setupControls = [];
  };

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
      if (reason === "draft-mutated" || reason === "preset-applied") {
        triggerAutoLocalSync(false);
      }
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
          { id: "setup", label: "New", enabled: true },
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
    if (stage === "organize") {
      triggerAutoLocalSync(true);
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
    subjectInput = "";
    topicInput = "";
    descInput = "";
    selectedPresetId = "";
    attachedFiles = [];
    sourcePreviewUrls.clear();
    fieldErrors = { subject: "", topic: "" };
    taxonomyCache = null;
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
    destroySetupControls();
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

  const buildPresetOptions = () => [
    { value: "", label: "Blank / Custom" },
    ...(presetsCache || []).map((p) => ({
      value: p.id,
      label: `${p.name}${p.isBuiltIn ? "" : " (Custom)"}`,
      description: p.description || ""
    }))
  ];

  const getSubjectSuggestions = () =>
    (taxonomyCache || []).map((s) => ({
      value: s.name,
      orphaned: String(s.status || "").toLowerCase() === "orphaned",
      count: Number(s.activeSessionCount || 0)
    }));

  const getTopicSuggestions = (subjName) => {
    const key = String(subjName || "").trim().toLowerCase();
    if (!key) return [];
    const match = (taxonomyCache || []).find((s) => String(s.name || "").trim().toLowerCase() === key);
    if (!match || !Array.isArray(match.topics)) return [];
    return match.topics.map((t) => ({
      value: t.name,
      orphaned: String(t.status || "").toLowerCase() === "orphaned",
      count: Number(t.activeSessionCount || 0)
    }));
  };

  let presetSelectCtrl = null;
  let subjectComboCtrl = null;
  let topicComboCtrl = null;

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
        if (active && stage === "setup" && host && presetSelectCtrl) {
          presetSelectCtrl.setOptions(buildPresetOptions(), selectedPresetId);
        }
      });
  };

  const ensureTaxonomyLoaded = (host) => {
    if (taxonomyCache !== null || taxonomyLoading) return;
    taxonomyLoading = true;
    rpc.call("taxonomy.list", { status: "all" })
      .then((res) => {
        taxonomyCache = Array.isArray(res?.subjects) ? res.subjects : [];
      })
      .catch(() => {
        taxonomyCache = [];
      })
      .finally(() => {
        taxonomyLoading = false;
        if (active && stage === "setup" && host) {
          subjectComboCtrl?.setSuggestions(getSubjectSuggestions());
          topicComboCtrl?.setSuggestions(getTopicSuggestions(subjectInput));
        }
      });
  };

  const mapNewSourcePreviews = async (host, paths) => {
    const imgPaths = paths.filter((p) => IMAGE_EXT_RE.test(p) && !sourcePreviewUrls.has(p));
    if (imgPaths.length === 0) return;
    try {
      const res = await rpc.call("shell.assets.map", { filePaths: imgPaths });
      const filesMap = res?.files || {};
      let updated = false;
      for (const p of imgPaths) {
        if (filesMap[p]) {
          sourcePreviewUrls.set(p, filesMap[p]);
          updated = true;
        }
      }
      if (updated && active && stage === "setup" && host) {
        renderSetup(host);
      }
    } catch {
      // Non-fatal fallback to file icon
    }
  };

  const createSessionAndOpen = async (host) => {
    titleInput = host.querySelector("#setup-title")?.value.trim() || "";
    descInput = host.querySelector("#setup-desc")?.value.trim() || "";
    subjectInput = (subjectComboCtrl?.getValue() ?? subjectInput).trim();
    topicInput = (topicComboCtrl?.getValue() ?? topicInput).trim();

    fieldErrors = {
      subject: subjectInput ? "" : "Subject is required.",
      topic: topicInput ? "" : "Topic is required."
    };
    if (fieldErrors.subject || fieldErrors.topic) {
      renderSetup(host);
      const focusId = fieldErrors.subject ? "#setup-subject" : "#setup-topic";
      host.querySelector(focusId)?.focus();
      return;
    }

    const token = renderToken;
    busy = true;
    renderSetup(host);
    try {
      await ensureSchemaCatalog();
      const res = await rpc.call("session.create", {
        title: titleInput || undefined,
        subject: subjectInput,
        topic: topicInput,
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
        activeSession: res.session || {
          id: res.sessionId,
          title: res.draft?.title || titleInput || res.sessionId,
          subject: res.draft?.subject || subjectInput,
          topic: res.draft?.topic || topicInput
        },
        activeWorkspaceDir: res.storageDirectory,
        agentsContract: { exists: false, path: "" },
        draft: res.draft,
        activation: null,
        lastEditPackagePath: "",
        pendingExternalDraft: null,
        lastPulseIds: new Map()
      }, "session-opened");
      onWorkspaceChanged?.();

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
    destroySetupControls();
    ensurePresetsLoaded(host);
    ensureTaxonomyLoaded(host);

    host.innerHTML = `
      <div class="setup-grid">
        <header class="step-hero">
          <h1 class="step-hero-title">Create New Study Session</h1>
          <p class="step-hero-sub">Create new sessions with Articles, Quizzes, Case Studies, or any combination.</p>
        </header>

        <section class="card">
          <div class="card-head">
            <h3>Session Details</h3>
          </div>
          <div class="form-grid">
            <label class="field">
              <span>Session Title</span>
              <input class="input" type="text" id="setup-title" value="${esc(titleInput)}" placeholder="e.g. Cardiac Physiology" ${busy ? "disabled" : ""} />
            </label>
            <div class="field">
              <span>Starter Preset (optional)</span>
              <div id="setup-preset-host"></div>
            </div>
            <div class="field">
              <span>Subject <strong style="color:var(--accent);">*</strong></span>
              <div id="setup-subject-host"></div>
              ${fieldErrors.subject ? `<span class="mby-field-error-msg">${esc(fieldErrors.subject)}</span>` : ""}
            </div>
            <div class="field">
              <span>Topic <strong style="color:var(--accent);">*</strong></span>
              <div id="setup-topic-host"></div>
              ${fieldErrors.topic ? `<span class="mby-field-error-msg">${esc(fieldErrors.topic)}</span>` : ""}
            </div>
          </div>
          <div class="mt-8">
            <label class="field">
              <span>Description (optional)</span>
              <textarea class="textarea fixed-textarea setup-desc-textarea" id="setup-desc" rows="4" placeholder="Short study overview or learning objectives" ${busy ? "disabled" : ""}>${esc(descInput)}</textarea>
            </label>
          </div>

          <div class="row-end wrap gap-8 mt-10" style="padding-top:12px;border-top:1px solid var(--border);">
            <button class="btn btn-h32 btn-ghost" type="button" id="setup-attach-files" ${busy ? "disabled" : ""}>
              <span class="icon-slot" data-icon="ui/plus"></span>
              <span>Add Sources</span>
            </button>
            <button class="btn btn-h32 btn-primary" type="button" id="setup-create-studio" ${busy ? "disabled" : ""}>
              ${busy ? "Creating..." : "Create"}
            </button>
          </div>
        </section>

        ${attachedFiles.length > 0 ? `
          <section class="card setup-sources-card">
            <div class="card-head">
              <h3>Sources <span class="pill">${attachedFiles.length}</span></h3>
            </div>
            <div class="setup-sources-list">
              ${attachedFiles.map((filePath, idx) => {
                const name = getFileName(filePath);
                const thumbUrl = sourcePreviewUrls.get(filePath);
                const iconName = getFileIconName(filePath);
                return `
                  <div class="setup-source-row">
                    <button type="button" class="setup-source-preview-btn" data-setup-open-file="${idx}" title="Preview ${esc(name)}">
                      <span class="setup-source-thumb">
                        ${thumbUrl
                          ? `<img src="${esc(thumbUrl)}" alt="${esc(name)}" />`
                          : `<span class="icon-slot" data-icon="${esc(iconName)}"></span>`}
                      </span>
                      <span class="setup-source-meta">
                        <span class="setup-source-name">${esc(name)}</span>
                        <span class="muted setup-source-path">${esc(filePath)}</span>
                      </span>
                    </button>
                    <button type="button" class="btn btn-xs btn-danger-ghost" data-setup-rm-file="${idx}" title="Remove source" ${busy ? "disabled" : ""}>Remove</button>
                  </div>
                `;
              }).join("")}
            </div>
          </section>
        ` : ""}
      </div>
    `;

    hydrateIcons(host);

    presetSelectCtrl = mountCustomSelect(host.querySelector("#setup-preset-host"), {
      id: "setup-preset",
      value: selectedPresetId,
      options: buildPresetOptions(),
      placeholder: "Blank / Custom",
      ariaLabel: "Starter Preset",
      disabled: busy,
      onChange: (val) => { selectedPresetId = val; }
    });
    setupControls.push(presetSelectCtrl);

    subjectComboCtrl = mountTaxonomyCombobox(host.querySelector("#setup-subject-host"), {
      id: "setup-subject",
      value: subjectInput,
      suggestions: getSubjectSuggestions(),
      placeholder: "e.g. Cardiology",
      ariaLabel: "Subject",
      disabled: busy,
      onChange: (val) => {
        subjectInput = val;
        if (fieldErrors.subject && val.trim()) {
          fieldErrors.subject = "";
          host.querySelector("#setup-subject")?.classList.remove("mby-field-error");
        }
        topicComboCtrl?.setSuggestions(getTopicSuggestions(val));
      }
    });
    setupControls.push(subjectComboCtrl);
    if (fieldErrors.subject) host.querySelector("#setup-subject")?.classList.add("mby-field-error");

    topicComboCtrl = mountTaxonomyCombobox(host.querySelector("#setup-topic-host"), {
      id: "setup-topic",
      value: topicInput,
      suggestions: getTopicSuggestions(subjectInput),
      placeholder: "e.g. Cardiac Cycle",
      ariaLabel: "Topic",
      disabled: busy,
      onChange: (val) => {
        topicInput = val;
        if (fieldErrors.topic && val.trim()) {
          fieldErrors.topic = "";
          host.querySelector("#setup-topic")?.classList.remove("mby-field-error");
        }
      }
    });
    setupControls.push(topicComboCtrl);
    if (fieldErrors.topic) host.querySelector("#setup-topic")?.classList.add("mby-field-error");

    host.querySelector("#setup-title")?.addEventListener("input", (e) => { titleInput = e.target.value; });
    host.querySelector("#setup-desc")?.addEventListener("input", (e) => { descInput = e.target.value; });

    host.querySelector("#setup-attach-files")?.addEventListener("click", async () => {
      try {
        const res = await rpc.call("shell.dialog.openFile", {
          title: "Add Source PDF, Image, or Markdown",
          filter: "Study Sources (*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md)|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md|All Files (*.*)|*.*"
        });
        if (res?.path && !attachedFiles.includes(res.path)) {
          attachedFiles.push(res.path);
          renderSetup(host);
          void mapNewSourcePreviews(host, [res.path]);
        }
      } catch (err) {
        toast(err?.message || "Could not pick file.", "error");
      }
    });

    for (const btn of host.querySelectorAll("[data-setup-open-file]")) {
      btn.addEventListener("click", async () => {
        const idx = Number(btn.dataset.setupOpenFile);
        const target = attachedFiles[idx];
        if (!target) return;
        try {
          await rpc.call("shell.openFile", { path: target });
        } catch (err) {
          toast(err?.message || "Could not preview file.", "error");
        }
      });
    }

    for (const rm of host.querySelectorAll("[data-setup-rm-file]")) {
      rm.addEventListener("click", () => {
        const idx = Number(rm.dataset.setupRmFile);
        if (Number.isInteger(idx)) {
          attachedFiles.splice(idx, 1);
          renderSetup(host);
        }
      });
    }

    host.querySelector("#setup-create-studio")?.addEventListener("click", () => void createSessionAndOpen(host));
  };

  return {
    render,
    setStage,
    goBack,
    startNewSession,
    openExistingSession,
    onDeactivate: () => {
      if (stage === "organize") {
        triggerAutoLocalSync(true);
      }
      active = false;
      renderToken++;
      destroySetupControls();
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
