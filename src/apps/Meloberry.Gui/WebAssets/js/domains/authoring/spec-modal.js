import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, getTopicDefinition, getTopicIconSvg } from "../../core/state.js";
import { supportsGuidedForm, parseSpecToForm, renderSpecGuidedForm } from "./forms/index.js";
import { getSpecPdfPreset } from "../pdf-workbench/spec-presets.js";

export function openSpecContentModal(compId, specId, mutate, onClosed) {
  const modal = document.getElementById("specContentModal");
  if (!modal) return null;

  let activeCompId = compId;
  let activeSpecId = specId;
  let currentMode = "data"; // "data" | "bodyFile" | "none"
  let editorView = "source"; // "form" | "source"
  let formAvailable = false;
  let syntaxOpen = false;
  let selectedModes = new Set();
  let initialModesKey = "";
  let initialNotes = "";
  let imagePreviewReqId = 0;
  let validateReqId = 0;
  let validateTimer = null;
  let saving = false;
  let closed = false;

  const isHigherModalOpen = () => {
    for (const id of ["inputPromptModal", "settingsModal", "inspectAgentsModal", "agentPromptModal", "glossaryPopover"]) {
      const el = document.getElementById(id);
      if (el && !el.classList.contains("hidden")) return true;
    }
    return false;
  };

  const toWorkspaceRelativeIfInside = (diskPath) => {
    const cleanFile = String(diskPath || "").trim().replace(/\//g, "\\");
    const cleanWs = String(appState.activeWorkspaceDir || "").trim().replace(/\//g, "\\").replace(/\\+$/, "");
    if (!cleanWs || !cleanFile) return null;
    const prefix = `${cleanWs}\\`;
    if (cleanFile.toLowerCase().startsWith(prefix.toLowerCase())) {
      return cleanFile.slice(prefix.length).replace(/\\/g, "/");
    }
    return null;
  };

  const importOrRelativizeWorkspaceFile = async (pickedPath, kind) => {
    const existingRel = toWorkspaceRelativeIfInside(pickedPath);
    if (existingRel) return existingRel;
    if (!appState.activeWorkspaceDir) return pickedPath;

    const added = await rpc.call("workspace.assets.add", {
      sourceFilePath: pickedPath,
      targetDirectory: appState.activeWorkspaceDir,
      kind
    });
    if (appState.activeSessionId && (kind === "image" || kind === "markdown")) {
      rpc.call("session.upload", {
        sessionId: appState.activeSessionId,
        sourceFilePath: pickedPath,
        role: "asset"
      }).catch(() => {});
    }
    return added?.relativeAssetPath || pickedPath;
  };

  const resolvePreviewFilePath = (rawPath) => {
    const trimmed = String(rawPath || "").trim();
    if (!trimmed) return "";
    if (/^(?:[a-zA-Z]:[\\/]|\\\\|\/)/.test(trimmed)) return trimmed;
    if (appState.activeWorkspaceDir) {
      return `${appState.activeWorkspaceDir.replace(/[\\/]+$/, "")}\\${trimmed.replace(/^[\\/]+/, "").replace(/\//g, "\\")}`;
    }
    return trimmed;
  };

  const syncImagePreview = async () => {
    const reqId = ++imagePreviewReqId;
    const rawPath = modal.querySelector("#specContentImagePath")?.value.trim() || "";
    modal.querySelector("#btnClearSpecImageFile")?.classList.toggle("hidden", !rawPath);

    const wrap = modal.querySelector("#specImageDirectPreviewWrap");
    const img = modal.querySelector("#specImageDirectPreview");
    const pathLabel = modal.querySelector("#specImageDirectPreviewPath");
    if (!wrap || !img || !pathLabel) return;

    if (!rawPath) {
      wrap.classList.add("hidden");
      img.removeAttribute("src");
      pathLabel.textContent = "";
      return;
    }

    try {
      const resolved = resolvePreviewFilePath(rawPath);
      const mapped = await rpc.call("shell.assets.map", { filePath: resolved });
      if (reqId !== imagePreviewReqId) return;
      if (mapped?.url) {
        img.src = mapped.url;
        pathLabel.textContent = rawPath;
        wrap.classList.remove("hidden");
      } else {
        wrap.classList.add("hidden");
        img.removeAttribute("src");
        pathLabel.textContent = "";
      }
    } catch {
      if (reqId !== imagePreviewReqId) return;
      wrap.classList.add("hidden");
      img.removeAttribute("src");
      pathLabel.textContent = "";
    }
  };

  const getContext = () => {
    const comp = (appState.draft?.components || []).find((c) => c.id === activeCompId);
    const specs = Array.isArray(comp?.orderedItems) ? comp.orderedItems : [];
    const idx = specs.findIndex((s) => s.id === activeSpecId);
    const spec = idx >= 0 ? specs[idx] : null;
    return { comp, specs, idx, spec };
  };

  const clearValidationBanner = () => {
    const banner = modal.querySelector("#specContentValidationBanner");
    if (!banner) return;
    banner.classList.add("hidden");
    banner.classList.remove("is-error", "is-ok");
    banner.textContent = "";
  };

  const setValidationBanner = (valid, message, hint) => {
    const banner = modal.querySelector("#specContentValidationBanner");
    if (!banner) return;
    if (valid) {
      banner.classList.add("hidden");
      banner.classList.remove("is-error", "is-ok");
      banner.textContent = "";
      return;
    }
    banner.classList.remove("hidden", "is-ok");
    banner.classList.add("is-error");
    banner.innerHTML = `<strong>Syntax issue:</strong> ${esc(message || "Invalid spec syntax.")}${hint ? ` <span class="muted">${esc(hint)}</span>` : ""}`;
  };

  const parseJsonEditorData = () => {
    const raw = (modal.querySelector("#specContentRawInput")?.value || "").trim();
    if (!raw) return { ok: true, empty: true, data: null };
    try {
      const parsed = JSON.parse(raw);
      if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
        return { ok: false, error: "Spec data must be a JSON object." };
      }
      return { ok: true, empty: false, data: parsed };
    } catch (err) {
      return { ok: false, error: `Invalid JSON: ${err.message}` };
    }
  };

  const stripBodyFileConflictingKeys = (topic, dataObj) => {
    if (!dataObj || typeof dataObj !== "object" || Array.isArray(dataObj)) return null;
    const t = String(topic || "").toLowerCase();
    const cleaned = { ...dataObj };
    if (t === "text" || t === "callout" || t === "link") {
      delete cleaned.text;
    } else if (t === "table" || t === "diff") {
      delete cleaned.headers;
      delete cleaned.rows;
      delete cleaned.alignments;
    }
    return Object.keys(cleaned).length > 0 ? cleaned : null;
  };

  const applyImagePathToJsonEditor = (newImgPath) => {
    const { spec } = getContext();
    if (String(spec?.topic || "").toLowerCase() === "flashcard") return;
    const parsed = parseJsonEditorData();
    const base = (parsed.ok && parsed.data) ? parsed.data : {};
    const next = { ...base };
    if (newImgPath) next.imagePath = newImgPath;
    else delete next.imagePath;
    const ta = modal.querySelector("#specContentRawInput");
    if (ta) ta.value = JSON.stringify(next, null, 2);
    if (editorView === "form") mountGuidedFormIfAvailable();
    scheduleValidation();
  };

  const runLiveValidation = async () => {
    if (closed) return { valid: true };
    const { spec } = getContext();
    if (!spec) return { valid: true };
    const bodyFile = currentMode === "bodyFile" ? (modal.querySelector("#specContentFilePath")?.value.trim() || "") : "";
    const parsed = parseJsonEditorData();
    if (!parsed.ok) {
      setValidationBanner(false, parsed.error, "Fix JSON syntax before saving.");
      return { valid: false, error: parsed.error };
    }
    if (currentMode === "bodyFile" && !bodyFile) {
      clearValidationBanner();
      return { valid: true };
    }
    if (currentMode === "data" && parsed.empty) {
      clearValidationBanner();
      return { valid: true };
    }

    const effectiveData = currentMode === "bodyFile"
      ? stripBodyFileConflictingKeys(spec.topic, parsed.data)
      : parsed.data;

    const reqId = ++validateReqId;
    try {
      const res = await rpc.call("session.spec.validate", {
        topic: spec.topic,
        data: effectiveData || undefined,
        bodyFile: bodyFile || undefined,
        workspacePath: appState.activeWorkspaceDir || undefined
      });
      if (closed || reqId !== validateReqId) return { valid: true };
      if (res && res.valid === false) {
        setValidationBanner(false, res.error, res.hint);
        return { valid: false, error: res.error };
      }
      clearValidationBanner();
      return { valid: true };
    } catch {
      return { valid: true };
    }
  };

  const scheduleValidation = () => {
    clearTimeout(validateTimer);
    validateTimer = setTimeout(() => {
      void runLiveValidation();
    }, 420);
  };

  const mountGuidedFormIfAvailable = () => {
    const { spec } = getContext();
    const formPane = modal.querySelector("#specContentFormPane");
    const viewTabs = modal.querySelector("#specEditorViewTabs");
    if (!spec || !formPane || !viewTabs) return;

    const topicLower = String(spec.topic || "").toLowerCase();
    const rawVal = modal.querySelector("#specContentRawInput")?.value || "";
    if (supportsGuidedForm(topicLower) && currentMode === "data") {
      const parsed = parseSpecToForm(topicLower, rawVal, spec.subtype || "");
      formAvailable = parsed.ok;
      viewTabs.classList.toggle("hidden", !formAvailable);
      if (formAvailable && editorView === "form") {
        renderSpecGuidedForm(formPane, topicLower, parsed.data, (dataObj) => {
          const ta = modal.querySelector("#specContentRawInput");
          if (ta) ta.value = JSON.stringify(dataObj, null, 2);
          const def = getTopicDefinition(topicLower);
          const syncsTopLevelImage = topicLower !== "flashcard" && (topicLower === "image" || Boolean(def?.supportsImage));
          if (syncsTopLevelImage) {
            const imgInput = modal.querySelector("#specContentImagePath");
            if (imgInput) imgInput.value = dataObj.imagePath || "";
            void syncImagePreview();
          }
          if (topicLower === "callout") {
            const vSel = formPane.querySelector("#sf-callout-tone");
            if (vSel?.value) {
              const bar = modal.querySelector("#specModalSubtypeBar");
              if (bar) {
                for (const chip of bar.querySelectorAll("[data-modal-mode-key]")) {
                  const k = chip.dataset.modalModeKey;
                  if (["pearl", "clinical", "warning"].includes(String(k || "").toLowerCase())) {
                    selectedModes.delete(k);
                  }
                }
                selectedModes.add(vSel.value);
                for (const chip of bar.querySelectorAll("[data-modal-mode-key]")) {
                  chip.classList.toggle("active", selectedModes.has(chip.dataset.modalModeKey));
                }
              }
            }
          }
          scheduleValidation();
        });
      }
    } else {
      formAvailable = false;
      viewTabs.classList.add("hidden");
    }
  };

  const syncModePanes = () => {
    const { spec } = getContext();
    const def = getTopicDefinition(spec?.topic);
    const topicLower = String(spec?.topic || "").toLowerCase();
    const supportsTopLevelImg = topicLower !== "flashcard" && (topicLower === "image" || Boolean(def?.supportsImage));
    const supportsBodyFile = Boolean(def?.supportsBodyFile);

    if (!supportsBodyFile && currentMode === "bodyFile") {
      currentMode = "data";
    }

    for (const btn of modal.querySelectorAll("#specContentModeTabs .seg-btn")) {
      const m = btn.dataset.specContentMode;
      if (m === "bodyFile") {
        btn.classList.toggle("hidden", !supportsBodyFile);
      }
      btn.classList.toggle("active", m === currentMode);
    }

    mountGuidedFormIfAvailable();

    const showForm = formAvailable && currentMode === "data" && editorView === "form";
    const showMetadataJsonInBodyFile = currentMode === "bodyFile" && ["callout", "table", "link", "diff"].includes(topicLower);

    for (const btn of modal.querySelectorAll("#specEditorViewTabs .seg-btn")) {
      btn.classList.toggle("active", btn.dataset.specEditorView === editorView);
    }

    const supportsPdfPicker = supportsTopLevelImg || topicLower === "flashcard" || topicLower === "table";
    modal.querySelector("#specContentFormPane")?.classList.toggle("hidden", !showForm);
    modal.querySelector("#specContentRawPane").classList.toggle("hidden", !showMetadataJsonInBodyFile && (showForm || currentMode !== "data"));
    modal.querySelector("#specContentFilePane").classList.toggle("hidden", currentMode !== "bodyFile");
    modal.querySelector("#specContentImagePane").classList.toggle("hidden", !supportsTopLevelImg || currentMode !== "data");
    modal.querySelector("#specContentImageMetaFields")?.classList.add("hidden");

    const pdfBanner = modal.querySelector("#specPdfWorkbenchBanner");
    if (pdfBanner) {
      pdfBanner.classList.toggle("hidden", !supportsPdfPicker || currentMode !== "data");
      const browseLocalBtn = modal.querySelector("#btnSpecPdfBrowseLocalImg");
      if (browseLocalBtn) browseLocalBtn.classList.toggle("hidden", !supportsTopLevelImg);
    }
  };

  const renderSubtypeControls = (def) => {
    const bar = modal.querySelector("#specModalSubtypeBar");
    if (!bar) return;
    const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];
    if (!modeGroups.length) {
      bar.classList.add("hidden");
      bar.innerHTML = "";
      return;
    }

    bar.classList.remove("hidden");
    bar.innerHTML = modeGroups.map((grp, gIdx) => `
      <div class="row gap-6 wrap" style="align-items:center;">
        <span class="mode-group-label">${esc(grp.label || grp.fieldName || "Options")}:</span>
        ${(grp.options || []).map((opt) => `
          <button type="button" class="mode-chip ${selectedModes.has(opt.key) ? "active" : ""}" data-modal-mode-key="${esc(opt.key)}" data-modal-group-idx="${gIdx}">
            <span class="spec-icon-wrap">${getTopicIconSvg(opt.iconKey || def.topic)}</span>
            <span>${esc(opt.label || opt.key)}</span>
          </button>
        `).join("")}
      </div>
    `).join("");

    for (const chip of bar.querySelectorAll("[data-modal-mode-key]")) {
      chip.addEventListener("click", () => {
        const key = chip.dataset.modalModeKey;
        const gIdx = Number(chip.dataset.modalGroupIdx);
        const grp = modeGroups[gIdx];
        if (grp?.multiSelect) {
          if (selectedModes.has(key)) selectedModes.delete(key);
          else selectedModes.add(key);
        } else {
          for (const o of grp?.options || []) selectedModes.delete(o.key);
          selectedModes.add(key);
        }
        for (const sib of bar.querySelectorAll(`[data-modal-group-idx="${gIdx}"]`)) {
          sib.classList.toggle("active", selectedModes.has(sib.dataset.modalModeKey));
        }
        if (String(def?.topic || "").toLowerCase() === "callout") {
          const vSel = modal.querySelector("#sf-callout-tone");
          if (vSel && ["pearl", "clinical", "warning"].includes(String(key || "").toLowerCase())) {
            vSel.value = key.toLowerCase();
            vSel.dispatchEvent(new Event("change"));
          }
        }
      });
    }
  };

  const hydrate = () => {
    const { comp, specs, idx, spec } = getContext();
    if (!comp || !spec) {
      close();
      return;
    }
    const def = getTopicDefinition(spec.topic);
    const rawMode = String(spec?.content?.mode || "");
    currentMode = rawMode === "bodyFile" && def?.supportsBodyFile ? "bodyFile" : "data";

    const dataInit = spec?.content?.data && typeof spec.content.data === "object" ? spec.content.data : null;
    editorView = (currentMode === "data" && supportsGuidedForm(spec.topic))
      ? "form"
      : "source";
    clearValidationBanner();

    modal.querySelector("#specModalCounter").textContent = `${idx + 1}/${specs.length}`;
    modal.querySelector("#btnSpecModalPrev").disabled = idx <= 0;
    modal.querySelector("#btnSpecModalNext").disabled = idx >= specs.length - 1;
    modal.querySelector("#specContentModalTitle").textContent = `${def?.displayName || spec.topic} #${spec.instanceNumber ?? 1}`;
    modal.querySelector("#specContentTopicBadge").textContent = spec.topic;

    selectedModes = new Set();
    const specTokens = spec.subtype
      ? String(spec.subtype).split(/[\s,]+/).filter(Boolean)
      : [];
    const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];

    if (modeGroups.length > 0) {
      const assignedKeys = new Set();
      for (const grp of modeGroups) {
        const optionKeys = new Set((grp?.options || []).map((o) => String(o?.key || "").toLowerCase()));
        if (grp?.multiSelect) {
          for (const tok of specTokens) {
            if (optionKeys.has(tok.toLowerCase())) {
              selectedModes.add(tok);
              assignedKeys.add(tok.toLowerCase());
            }
          }
        } else {
          const chosen = specTokens.find((tok) => optionKeys.has(tok.toLowerCase()));
          if (chosen) {
            selectedModes.add(chosen);
            assignedKeys.add(chosen.toLowerCase());
          }
        }
      }
      for (const tok of specTokens) {
        if (!assignedKeys.has(tok.toLowerCase())) selectedModes.add(tok);
      }
    } else {
      for (const tok of specTokens) selectedModes.add(tok);
    }
    initialModesKey = Array.from(selectedModes).sort().join("|");
    renderSubtypeControls(def);

    const badgesEl = modal.querySelector("#specModalMetaBadges");
    if (badgesEl) {
      if (!def?.modeGroups?.length && selectedModes.size > 0) {
        badgesEl.classList.remove("hidden");
        badgesEl.innerHTML = Array.from(selectedModes).map((b) => `<span class="pill">${esc(b)}</span>`).join("");
      } else {
        badgesEl.classList.add("hidden");
        badgesEl.innerHTML = "";
      }
    }

    initialNotes = String(spec?.notes || "");
    const notesInput = modal.querySelector("#specContentNotesInput");
    const notesDetails = modal.querySelector("#specModalNotesDetails");
    const notesSummary = modal.querySelector("#specModalNotesSummary");
    if (notesInput) notesInput.value = initialNotes;
    if (notesDetails) notesDetails.open = Boolean(initialNotes.trim());
    if (notesSummary) notesSummary.textContent = initialNotes.trim() ? "Authoring Notes (set)" : "Authoring Notes (optional)";

    const hintBtn = modal.querySelector("#btnToggleSpecSyntax");
    const hintPre = modal.querySelector("#specContentSyntaxHint");
    if (def?.authoringHint) {
      hintBtn.classList.remove("hidden");
      hintBtn.setAttribute("aria-expanded", String(syntaxOpen));
      hintPre.textContent = def.authoringHint;
      hintPre.classList.toggle("hidden", !syntaxOpen);
    } else {
      hintBtn.classList.add("hidden");
      hintBtn.setAttribute("aria-expanded", "false");
      hintPre.classList.add("hidden");
    }

    modal.querySelector("#specContentRawInput").value = dataInit ? JSON.stringify(dataInit, null, 2) : "";
    modal.querySelector("#specContentFilePath").value = spec?.content?.bodyFile || "";
    modal.querySelector("#specContentImagePath").value = String(spec.topic || "").toLowerCase() === "flashcard"
      ? ""
      : (dataInit?.imagePath || "");

    const preset = getSpecPdfPreset(spec.topic);
    const hasExistingImg = Boolean(dataInit?.imagePath || dataInit?.front?.imagePath || dataInit?.back?.imagePath);
    const pillEl = modal.querySelector("#specPdfCtaPresetPill");
    if (pillEl) pillEl.textContent = preset.label;
    const descEl = modal.querySelector("#specPdfCtaDesc");
    if (descEl) descEl.textContent = preset.summary;
    const ctaLbl = modal.querySelector("#btnOpenSpecPdfWorkbenchLabel");
    if (ctaLbl) ctaLbl.textContent = hasExistingImg ? "Re-edit in PDF Workbench" : "Extract from PDF (Recommended)";

    syncModePanes();
    void syncImagePreview();
    void runLiveValidation();
  };

  const setSavingState = (isSaving) => {
    saving = isSaving;
    for (const id of ["#btnSaveSpecContent", "#btnClearSpecContent", "#btnSpecModalPrev", "#btnSpecModalNext"]) {
      const el = modal.querySelector(id);
      if (el) el.disabled = isSaving;
    }
    if (!isSaving) {
      const { specs, idx } = getContext();
      const prevBtn = modal.querySelector("#btnSpecModalPrev");
      const nextBtn = modal.querySelector("#btnSpecModalNext");
      if (prevBtn) prevBtn.disabled = idx <= 0;
      if (nextBtn) nextBtn.disabled = idx >= specs.length - 1;
    }
  };

  const saveCurrent = async () => {
    if (saving || closed) return false;
    const { spec } = getContext();
    if (!spec) {
      toast("This spec was removed externally.", "warn");
      close();
      return false;
    }

    setSavingState(true);
    try {
      const bodyFile = modal.querySelector("#specContentFilePath").value.trim();
      const nextNotes = modal.querySelector("#specContentNotesInput")?.value.trim() || "";
      const nextModesArr = Array.from(selectedModes);
      const nextModesKey = [...nextModesArr].sort().join("|");

      if (nextModesKey !== initialModesKey || nextNotes !== initialNotes.trim()) {
        const def = getTopicDefinition(spec.topic);
        const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];
        let resolvedSubtype = nextModesArr.length === 1 ? nextModesArr[0] : "";
        if (!resolvedSubtype && modeGroups.length > 0) {
          for (const grp of modeGroups) {
            if (grp?.multiSelect) continue;
            const optionKeys = new Set((grp?.options || []).map((o) => String(o?.key || "").toLowerCase()));
            const match = nextModesArr.find((m) => optionKeys.has(m.toLowerCase()));
            if (match) {
              resolvedSubtype = match;
              break;
            }
          }
        }
        const metaOk = await mutate({
          op: "update-spec",
          componentId: activeCompId,
          specId: activeSpecId,
          subtype: resolvedSubtype,
          modes: nextModesArr,
          notes: nextNotes
        });
        if (!metaOk) return false;
        initialModesKey = nextModesKey;
        initialNotes = nextNotes;
      }

      if (currentMode === "none") {
        return await mutate({
          op: "set-content",
          componentId: activeCompId,
          specId: activeSpecId,
          contentMode: "none"
        });
      }

      const parsed = parseJsonEditorData();
      if (!parsed.ok) {
        setValidationBanner(false, parsed.error, "Fix JSON syntax before saving.");
        toast("Fix the JSON syntax issue before saving.", "warn");
        return false;
      }

      let effectiveMode = currentMode;
      if (effectiveMode === "bodyFile" && !bodyFile) {
        effectiveMode = parsed.data ? "data" : "none";
      } else if (effectiveMode === "data" && !parsed.data) {
        effectiveMode = "none";
      }

      if (effectiveMode !== "none") {
        const check = await runLiveValidation();
        if (!check.valid) {
          toast("Fix the validation issue highlighted above before saving.", "warn");
          return false;
        }
      }

      const effectiveData = effectiveMode === "bodyFile"
        ? stripBodyFileConflictingKeys(spec.topic, parsed.data)
        : parsed.data;

      return await mutate({
        op: "set-content",
        componentId: activeCompId,
        specId: activeSpecId,
        contentMode: effectiveMode,
        data: effectiveData || undefined,
        bodyFile: effectiveMode === "bodyFile" ? bodyFile : undefined
      });
    } finally {
      if (!closed) setSavingState(false);
      else saving = false;
    }
  };

  const onKeyDown = async (e) => {
    if (isHigherModalOpen()) return;
    if (e.key === "Escape") {
      close();
    } else if (e.ctrlKey && e.key === "Enter") {
      e.preventDefault();
      if (saving) return;
      const ok = await saveCurrent();
      if (!ok || closed) return;
      const { specs, idx } = getContext();
      if (idx + 1 < specs.length) {
        activeSpecId = specs[idx + 1].id;
        hydrate();
      } else {
        close();
      }
    }
  };

  const close = () => {
    if (closed) return;
    closed = true;
    clearTimeout(validateTimer);
    validateReqId++;
    window.removeEventListener("keydown", onKeyDown);
    imagePreviewReqId++;
    if (modal._closeModal === close) modal._closeModal = null;
    modal.classList.add("hidden");
    onClosed?.();
  };

  if (typeof modal._closeModal === "function") {
    modal._closeModal();
  }
  modal._closeModal = close;
  window.addEventListener("keydown", onKeyDown);

  for (const tab of modal.querySelectorAll("#specContentModeTabs .seg-btn")) {
    tab.onclick = () => {
      currentMode = tab.dataset.specContentMode;
      syncModePanes();
      void runLiveValidation();
    };
  }

  for (const vtab of modal.querySelectorAll("#specEditorViewTabs .seg-btn")) {
    vtab.onclick = () => {
      const nextView = vtab.dataset.specEditorView === "form" ? "form" : "source";
      if (nextView === editorView) return;
      if (nextView === "form") {
        const { spec } = getContext();
        const rawVal = modal.querySelector("#specContentRawInput")?.value || "";
        if (!spec || !parseSpecToForm(spec.topic, rawVal, spec.subtype || "").ok) {
          toast("Current syntax cannot be represented in Form view. Stay in Source view to edit.", "info");
          return;
        }
      }
      editorView = nextView;
      syncModePanes();
    };
  }

  modal.querySelector("#specContentRawInput").oninput = () => {
    scheduleValidation();
  };

  modal.querySelector("#btnToggleSpecSyntax").onclick = () => {
    syntaxOpen = !syntaxOpen;
    modal.querySelector("#btnToggleSpecSyntax")?.setAttribute("aria-expanded", String(syntaxOpen));
    modal.querySelector("#specContentSyntaxHint").classList.toggle("hidden", !syntaxOpen);
  };

  modal.querySelector("#btnInsertSpecStarter").onclick = () => {
    const { spec } = getContext();
    const def = getTopicDefinition(spec?.topic);
    if (def?.starterData && typeof def.starterData === "object") {
      currentMode = "data";
      modal.querySelector("#specContentRawInput").value = JSON.stringify(def.starterData, null, 2);
      modal.querySelector("#specContentImagePath").value = def.starterData.imagePath || "";
      editorView = supportsGuidedForm(spec?.topic) ? "form" : "source";
      syncModePanes();
      void syncImagePreview();
      void runLiveValidation();
    } else {
      toast("No starter template available for this topic.", "info");
    }
  };

  modal.querySelector("#btnSpecModalPrev").onclick = async () => {
    const ok = await saveCurrent();
    if (!ok || closed) return;
    const { specs, idx } = getContext();
    if (idx > 0) {
      activeSpecId = specs[idx - 1].id;
      hydrate();
    }
  };

  modal.querySelector("#btnSpecModalNext").onclick = async () => {
    const ok = await saveCurrent();
    if (!ok || closed) return;
    const { specs, idx } = getContext();
    if (idx + 1 < specs.length) {
      activeSpecId = specs[idx + 1].id;
      hydrate();
    }
  };

  modal.querySelector("#btnPickSpecMdFile").onclick = async () => {
    const targetSpecId = activeSpecId;
    try {
      const res = await rpc.call("shell.dialog.openFile", {
        title: "Select Markdown File",
        filter: "Markdown (*.md)|*.md|All Files (*.*)|*.*"
      });
      if (closed || activeSpecId !== targetSpecId || !res?.path) return;
      const finalPath = await importOrRelativizeWorkspaceFile(res.path, "markdown");
      if (closed || activeSpecId !== targetSpecId) return;
      modal.querySelector("#specContentFilePath").value = finalPath;
    } catch (err) {
      toast(err.message, "error");
    }
  };

  modal.querySelector("#specContentImagePath").oninput = () => {
    applyImagePathToJsonEditor(modal.querySelector("#specContentImagePath").value.trim());
    void syncImagePreview();
  };

  modal.querySelector("#btnPickSpecImageFile").onclick = async () => {
    const targetSpecId = activeSpecId;
    try {
      const res = await rpc.call("shell.dialog.openFile", {
        title: "Select Image",
        filter: "Images (*.png;*.jpg;*.jpeg;*.webp;*.svg)|*.png;*.jpg;*.jpeg;*.webp;*.svg|All Files (*.*)|*.*"
      });
      if (closed || activeSpecId !== targetSpecId || !res?.path) return;
      const finalPath = await importOrRelativizeWorkspaceFile(res.path, "image");
      if (closed || activeSpecId !== targetSpecId) return;
      modal.querySelector("#specContentImagePath").value = finalPath;
      applyImagePathToJsonEditor(finalPath);
      void syncImagePreview();
    } catch (err) {
      toast(err.message, "error");
    }
  };

  modal.querySelector("#btnClearSpecImageFile").onclick = () => {
    modal.querySelector("#specContentImagePath").value = "";
    applyImagePathToJsonEditor("");
    void syncImagePreview();
  };

  const btnOpenWb = modal.querySelector("#btnOpenSpecPdfWorkbench");
  if (btnOpenWb) {
    btnOpenWb.onclick = () => {
      const { spec } = getContext();
      if (!spec || typeof appState.openPdfWorkbench !== "function") return;
      const def = getTopicDefinition(spec.topic);
      const parsed = parseJsonEditorData();
      const stashedData = (parsed.ok && parsed.data && typeof parsed.data === "object") ? parsed.data : null;
      const targetCompId = activeCompId;
      const targetSpecId = activeSpecId;
      const returnView = appState.activeView || "create";
      close();
      appState.openPdfWorkbench({
        returnView,
        componentId: targetCompId,
        specId: targetSpecId,
        specTopic: spec.topic,
        specLabel: `${def?.displayName || spec.topic} #${spec.instanceNumber ?? 1}`,
        existingData: stashedData,
        onApplied: () => {
          onClosed?.();
        },
        onCancel: () => {
          appState.openSpecEditor?.(targetCompId, targetSpecId);
        }
      });
    };
  }

  const btnBrowseLocal = modal.querySelector("#btnSpecPdfBrowseLocalImg");
  if (btnBrowseLocal) {
    btnBrowseLocal.onclick = () => {
      modal.querySelector("#btnPickSpecImageFile")?.click();
    };
  }

  modal.querySelector("#btnClearSpecContent").onclick = async () => {
    if (saving) return;
    const prevMode = currentMode;
    currentMode = "none";
    const ok = await saveCurrent();
    if (ok) {
      close();
    } else if (!closed) {
      currentMode = prevMode;
      syncModePanes();
    }
  };

  modal.querySelector("#btnSaveSpecContent").onclick = async () => {
    if (saving) return;
    const ok = await saveCurrent();
    if (ok) close();
  };

  modal.querySelector("#btnCloseSpecContentModal").onclick = close;
  modal.onclick = (e) => {
    if (e.target === modal) close();
  };

  hydrate();
  if (!closed) modal.classList.remove("hidden");
  return close;
}
