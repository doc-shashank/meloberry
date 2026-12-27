import { rpc, toast, esc } from "../../core/rpc.js";
import {
  appState,
  setState,
  ensureSchemaCatalog,
  getTopicDefinition,
  resolveSpecIconSvg,
  isSpecFilled,
  isDraftReadyForFinalize
} from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { attachDragBoard } from "./drag-board.js";
import { createOrganizeCanvasController } from "./organize-canvas.js";
import { createPresetsMenuController } from "./presets-menu.js";
import {
  getSpecModeBadges,
  getSpecSnippet,
  openAddSpecPopover,
  openSpecInspectorPopover
} from "./spec-popovers.js";
import { openSpecContentModal } from "./spec-modal.js";

const STORAGE_ORG_MODE_KEY = "meloberry.gui.organizeMode";
function loadOrganizeMode() {
  try {
    return localStorage.getItem(STORAGE_ORG_MODE_KEY) === "canvas" ? "canvas" : "board";
  } catch {
    return "board";
  }
}

export function renderOrganizeView(hostEl, options = {}) {
  const { onContinueToFinalize, onCheckoutAiWorkbench } = options;
  const draft = appState.draft;
  if (!draft) {
    hostEl.innerHTML = `<div class="step-centered-grid"><div class="card"><p class="muted">Activate a project or open a <code>.mbypkg</code> package first.</p></div></div>`;
    const noop = () => {};
    noop.onExternalDraftUpdate = () => {};
    return noop;
  }

  let disposed = false;
  let organizeMode = loadOrganizeMode();
  let canvasController = null;
  let presetMenuOpen = false;
  let addNewMenuOpen = false;
  let addSlotMenuOpen = false;
  let addSpecQuantity = 1;
  let detachDrag = null;
  let closeActiveModal = null;
  let pendingPaintAfterModal = false;
  let lastAddedCompId = "";
  let lastAddedSpecIds = new Set();
  let pendingFlipRects = null;
  let readinessState = null;
  let readinessReqSeq = 0;
  let autoSaveBadgeTimer = null;
  let autoSavedVisible = false;

  const flashAutoSaved = () => {
    autoSavedVisible = true;
    const badge = stripRightEl?.querySelector("#orgAutoSavePill");
    if (badge) {
      badge.textContent = "Saved";
      badge.classList.remove("hidden");
    }
    if (autoSaveBadgeTimer) clearTimeout(autoSaveBadgeTimer);
    autoSaveBadgeTimer = setTimeout(() => {
      autoSavedVisible = false;
      stripRightEl?.querySelector("#orgAutoSavePill")?.classList.add("hidden");
    }, 2200);
  };

  const refreshReadinessBadge = async () => {
    if ((!appState.activeSessionId && !appState.activeWorkspaceDir) || !rpc.isAvailable) return;
    const seq = ++readinessReqSeq;
    try {
      const res = await rpc.call("session.editor.get", {
        sessionId: appState.activeSessionId || undefined,
        workspacePath: appState.activeWorkspaceDir || undefined
      });
      if (disposed || seq !== readinessReqSeq) return;
      if (res?.readiness) {
        readinessState = res.readiness;
        updateReadinessPill();
      }
    } catch {
      // Ignore transient readiness errors
    }
  };

  const getFirstReadinessIssue = () => {
    for (const comp of readinessState?.components || []) {
      for (const spec of comp.specs || []) {
        if (!spec.isFilled || spec.isValid === false) return spec;
      }
    }
    return null;
  };

  const updateReadinessPill = () => {
    const pill = stripRightEl?.querySelector("#orgReadinessPill");
    if (!pill || !readinessState) return;
    const issueCount = Number(readinessState.missingSpecs || 0) + Number(readinessState.invalidSpecs || 0);
    if (readinessState.isReady && issueCount === 0) {
      pill.textContent = "Ready";
      pill.className = "pill pill-ok";
      pill.title = `All ${readinessState.totalSpecs} spec(s) are filled and valid.`;
    } else {
      pill.textContent = `${issueCount || 1} issue${issueCount === 1 ? "" : "s"}`;
      pill.className = "pill pill-warn";
      pill.title = "Click to open the first incomplete or invalid spec.";
    }
  };

  const stripRightEl = document.getElementById("wsStripRight");
  const stripCanvasTitleEl = document.getElementById("wsStripCanvasTitle");

  const closePopovers = () => {
    let closedAny = false;
    const addPop = document.getElementById("addSpecPopover");
    if (addPop && !addPop.classList.contains("hidden")) {
      addPop.classList.add("hidden");
      closedAny = true;
    }
    const inspPop = document.getElementById("specInspectorPopover");
    if (inspPop && !inspPop.classList.contains("hidden")) {
      inspPop.classList.add("hidden");
      closedAny = true;
    }
    if (presetMenuOpen || addNewMenuOpen || addSlotMenuOpen) closedAny = true;
    presetMenuOpen = false;
    addNewMenuOpen = false;
    addSlotMenuOpen = false;
    stripRightEl?.querySelector("#presetDropdownMenu")?.classList.add("hidden");
    stripRightEl?.querySelector("#btnPresetDropdown")?.setAttribute("aria-expanded", "false");
    stripRightEl?.querySelector("#orgAddNewMenu")?.classList.add("hidden");
    stripRightEl?.querySelector("#btnOrgAddNew")?.setAttribute("aria-expanded", "false");
    hostEl.querySelector("#orgAddSlotMenu")?.classList.add("hidden");
    return closedAny;
  };

  const onDocClick = (e) => {
    if (
      !e.target.closest("#addSpecPopover") &&
      !e.target.closest("[data-open-add-spec]") &&
      !e.target.closest("#specInspectorPopover") &&
      !e.target.closest(".org-spec-tile") &&
      !e.target.closest("#presetMenuWrap") &&
      !e.target.closest("#orgAddNewWrap") &&
      !e.target.closest("#orgAddSlotWrap")
    ) {
      closePopovers();
    }
  };
  document.addEventListener("click", onDocClick);
  window.addEventListener("blur", closePopovers);

  const presetsMenu = createPresetsMenuController({
    getMenuEl: () => stripRightEl?.querySelector("#presetDropdownMenu"),
    isDisposed: () => disposed,
    closePopovers,
    onApplied: () => paint()
  });

  const snapshotBoardRects = () => {
    const map = new Map();
    for (const el of hostEl.querySelectorAll(".org-comp-card[data-comp-id]")) {
      map.set(`comp:${el.dataset.compId}`, el.getBoundingClientRect());
    }
    for (const el of hostEl.querySelectorAll(".org-spec-tile[data-spec-id]")) {
      map.set(`spec:${el.dataset.specId}`, el.getBoundingClientRect());
    }
    return map;
  };

  const diffNewIds = (prevDraft, nextDraft) => {
    if (!prevDraft || !nextDraft) return;
    const prevComps = new Map((prevDraft.components || []).map((c) => [c.id, c]));
    for (const comp of nextDraft.components || []) {
      const prevComp = prevComps.get(comp.id);
      if (!prevComp) {
        lastAddedCompId = comp.id;
        for (const s of comp.orderedItems || []) lastAddedSpecIds.add(s.id);
      } else {
        const prevSpecs = new Set((prevComp.orderedItems || []).map((s) => s.id));
        for (const s of comp.orderedItems || []) {
          if (!prevSpecs.has(s.id)) lastAddedSpecIds.add(s.id);
        }
      }
    }
  };

  const mutate = async (params) => {
    const prevDraft = appState.draft;
    if (!pendingFlipRects && (params.op === "add-comp" || params.op === "add-spec" || params.op === "clone-spec")) {
      pendingFlipRects = snapshotBoardRects();
    }
    try {
      const res = await rpc.call("session.mutate", {
        sessionId: appState.activeSessionId || undefined,
        workspacePath: appState.activeWorkspaceDir || undefined,
        ...params
      });
      const updatedSession = res?.session || res?.draft || null;
      if (updatedSession) {
        if (params.op === "add-comp" || params.op === "add-spec" || params.op === "clone-spec") {
          diffNewIds(prevDraft, updatedSession);
        }
        appState.pendingExternalDraft = null;
        if (res?.readiness) readinessState = res.readiness;
        setState({ draft: updatedSession, lastPulseIds: new Map() }, "draft-mutated");
        flashAutoSaved();
      }
      if (!disposed) {
        const canFinalize = (appState.draft?.components || []).length > 0;
        if (closeActiveModal) {
          pendingPaintAfterModal = true;
        } else if (organizeMode === "canvas" && canvasController?.refresh) {
          renderStripToolbar(canFinalize);
          void canvasController.refresh();
        } else {
          paint();
        }
      }
      return true;
    } catch (err) {
      pendingFlipRects = null;
      toast(err.message, "error");
      if (!disposed) {
        const canFinalize = (appState.draft?.components || []).length > 0;
        if (closeActiveModal) {
          pendingPaintAfterModal = true;
        } else if (organizeMode === "canvas" && canvasController?.refresh) {
          renderStripToolbar(canFinalize);
          void canvasController.refresh();
        } else {
          paint();
        }
      }
      return false;
    }
  };

  const animateAndRemoveComp = async (compId) => {
    const cardEl = hostEl.querySelector(`.org-comp-card[data-comp-id="${CSS.escape(compId)}"]`);
    if (cardEl) {
      cardEl.classList.add("animate-remove");
      await new Promise((r) => setTimeout(r, 175));
      if (disposed) return;
    }
    pendingFlipRects = snapshotBoardRects();
    await mutate({ op: "rm-comp", componentId: compId });
  };

  const animateAndRemoveSpec = async (compId, specId) => {
    const tileEl = hostEl.querySelector(`.org-spec-tile[data-spec-id="${CSS.escape(specId)}"]`);
    if (tileEl) {
      tileEl.classList.add("animate-remove");
      await new Promise((r) => setTimeout(r, 155));
      if (disposed) return;
    }
    pendingFlipRects = snapshotBoardRects();
    await mutate({ op: "rm-spec", componentId: compId, specId });
  };

  const openModalTracked = (compId, specId) => {
    closeActiveModal?.();
    const closeFn = openSpecContentModal(compId, specId, mutate, () => {
      if (closeActiveModal === closeFn) {
        closeActiveModal = null;
      }
      if (!disposed && pendingPaintAfterModal) {
        pendingPaintAfterModal = false;
        if (organizeMode === "canvas" && canvasController?.refresh) {
          void canvasController.refresh();
        } else {
          paint();
        }
      }
    });
    closeActiveModal = closeFn || null;
  };

  const triggerAddSpecPopover = (anchorBtn, compId, kind) =>
    openAddSpecPopover(anchorBtn, compId, kind, {
      getQuantity: () => addSpecQuantity,
      setQuantity: (q) => { addSpecQuantity = q; },
      isDisposed: () => disposed,
      mutate
    });

  const renderComponentCard = (comp, pulseIds) => {
    const rawKind = String(comp.kind || "article").toLowerCase();
    const isCaseStudy = rawKind === "casestudy" || rawKind === "case-study";
    const kind = isCaseStudy ? "casestudy" : rawKind;
    const specs = Array.isArray(comp.orderedItems) ? comp.orderedItems : [];
    const addLabel = kind === "quiz" ? "Add Question" : "Add Block";
    const kindDisplay = isCaseStudy ? "Case Study" : (kind === "quiz" ? "Quiz" : "Article");
    const iconKey = isCaseStudy ? "viewer" : (kind === "quiz" ? "quiz" : "article");
    const pulseIdx = pulseIds instanceof Map ? pulseIds.get(comp.id) : (pulseIds.has(comp.id) ? 0 : undefined);
    const touched = pulseIdx !== undefined ? " agent-touched" : "";
    const pulseStyle = pulseIdx !== undefined ? ` style="--pulse-delay:${Math.min(pulseIdx * 75, 1200)}ms"` : "";
    const animAdd = lastAddedCompId === comp.id ? " animate-add" : "";

    if (isCaseStudy) {
      const vignetteSpecs = specs.filter((s) => String(getTopicDefinition(s.topic)?.category || "").toLowerCase() !== "question");
      const questionSpecs = specs.filter((s) => String(getTopicDefinition(s.topic)?.category || "").toLowerCase() === "question");
      return `
        <article class="org-comp-card kind-casestudy${touched}${animAdd}"${pulseStyle} data-comp-id="${esc(comp.id)}" data-comp-kind="casestudy">
          <div class="org-comp-header" title="Drag header to reorder card">
            <div class="org-comp-header-left">
              <span class="org-comp-icon" data-icon="ui/${iconKey}"></span>
              <div class="org-comp-meta">
                <span class="org-comp-kind">${kindDisplay}</span>
                <input class="org-comp-title-input" type="text" value="${esc(comp.title || "")}" data-comp-title="${esc(comp.id)}" aria-label="Card title" />
              </div>
            </div>
            <div class="org-comp-header-right">
              <button class="org-remove-btn" type="button" data-rm-comp="${esc(comp.id)}" title="Remove card">&times;</button>
            </div>
          </div>

          <div class="org-comp-body">
            <div class="org-case-section">
              <div class="org-case-section-head">
                <span class="org-case-section-label">Case Vignette</span>
                <button class="org-add-spec-btn org-case-add-btn" type="button" data-open-add-spec="${esc(comp.id)}" data-comp-kind="article">+ Add Block</button>
              </div>
              <div class="org-spec-list" data-spec-list="${esc(comp.id)}">
                ${vignetteSpecs.length === 0 ? `<div class="org-empty-hint">Add vignette text, vitals table, callout, or imaging blocks.</div>` : ""}
                ${vignetteSpecs.map((spec) => renderSpecTile(comp, spec, pulseIds)).join("")}
              </div>
            </div>

            <div class="org-case-section org-case-section-questions">
              <div class="org-case-section-head">
                <span class="org-case-section-label">Case Questions</span>
                <button class="org-add-spec-btn org-case-add-btn" type="button" data-open-add-spec="${esc(comp.id)}" data-comp-kind="quiz">+ Add Question</button>
              </div>
              <div class="org-spec-list" data-spec-list="${esc(comp.id)}:questions">
                ${questionSpecs.length === 0 ? `<div class="org-empty-hint">Add 1 or more questions tied to this vignette.</div>` : ""}
                ${questionSpecs.map((spec) => renderSpecTile(comp, spec, pulseIds)).join("")}
              </div>
            </div>

            <div class="org-card-footer">
              <span class="muted">${vignetteSpecs.length} block${vignetteSpecs.length === 1 ? "" : "s"} &middot; ${questionSpecs.length} question${questionSpecs.length === 1 ? "" : "s"}</span>
            </div>
          </div>
        </article>
      `;
    }

    return `
      <article class="org-comp-card kind-${esc(kind)}${touched}${animAdd}"${pulseStyle} data-comp-id="${esc(comp.id)}" data-comp-kind="${esc(kind)}">
        <div class="org-comp-header" title="Drag header to reorder card">
          <div class="org-comp-header-left">
            <span class="org-comp-icon" data-icon="ui/${iconKey}"></span>
            <div class="org-comp-meta">
              <span class="org-comp-kind">${kindDisplay}</span>
              <input class="org-comp-title-input" type="text" value="${esc(comp.title || "")}" data-comp-title="${esc(comp.id)}" aria-label="Card title" />
            </div>
          </div>
          <div class="org-comp-header-right">
            <button class="org-remove-btn" type="button" data-rm-comp="${esc(comp.id)}" title="Remove card">&times;</button>
          </div>
        </div>

        <div class="org-comp-body">
          <div class="org-spec-list" data-spec-list="${esc(comp.id)}">
            ${specs.length === 0 ? `<div class="org-empty-hint">No elements yet. Click <strong>+ ${addLabel}</strong> below or let an AI agent populate via <code>mby session save</code>.</div>` : ""}
            ${specs.map((spec) => renderSpecTile(comp, spec, pulseIds)).join("")}
          </div>

          <div class="org-card-footer">
            <button class="org-add-spec-btn" type="button" data-open-add-spec="${esc(comp.id)}" data-comp-kind="${esc(kind)}">+ ${addLabel}</button>
            <span class="muted">${specs.length} item${specs.length === 1 ? "" : "s"}</span>
          </div>
        </div>
      </article>
    `;
  };

  const renderSpecTile = (comp, spec, pulseIds) => {
    const compId = comp.id;
    const def = getTopicDefinition(spec.topic);
    const label = def?.displayName || spec.topic;
    const filled = isSpecFilled(spec);
    const snippet = getSpecSnippet(spec);
    const modeBadges = getSpecModeBadges(spec);
    const hasNotes = Boolean(spec.notes && String(spec.notes).trim());
    const pulseIdx = pulseIds instanceof Map ? pulseIds.get(spec.id) : (pulseIds.has(spec.id) ? 0 : undefined);
    const touched = pulseIdx !== undefined ? " agent-touched" : "";
    const pulseStyle = pulseIdx !== undefined ? ` style="--pulse-delay:${Math.min(pulseIdx * 75, 1200)}ms"` : "";
    const animAdd = lastAddedSpecIds.has(spec.id) ? " animate-add" : "";

    return `
      <div class="org-spec-tile${touched}${animAdd}"${pulseStyle} data-spec-id="${esc(spec.id)}" data-comp-id="${esc(compId)}">
        <div class="org-spec-tile-left">
          <span class="org-spec-tile-icon">${resolveSpecIconSvg(spec.topic, spec.subtype)}</span>
          <div class="org-spec-tile-meta">
            <div class="org-spec-tile-head-row">
              <span class="org-spec-tile-label">${esc(label)} #${spec.instanceNumber ?? 1}</span>
              ${modeBadges.slice(0, 2).map((b) => `<span class="org-spec-tile-sub">${esc(b)}</span>`).join("")}
              ${hasNotes ? `<span class="has-note-dot" title="${esc(spec.notes)}"></span>` : ""}
            </div>
            ${snippet ? `<div class="org-spec-tile-snippet">${esc(snippet)}</div>` : ""}
          </div>
        </div>
        <div class="org-spec-tile-actions">
          <button type="button" class="spec-content-badge ${filled ? "" : "is-incomplete"}" data-open-modal-spec="${esc(spec.id)}" data-comp-id="${esc(compId)}" title="Edit spec content">
            ${filled ? "Ready" : "Empty"}
          </button>
          <button type="button" class="org-spec-edit" data-open-modal-spec="${esc(spec.id)}" data-comp-id="${esc(compId)}" title="Edit">
            <span data-icon="ui/pencil"></span>
          </button>
          <button type="button" class="org-spec-remove" data-rm-spec="${esc(spec.id)}" data-comp-id="${esc(compId)}" title="Remove">&times;</button>
        </div>
      </div>
    `;
  };

  const runBoardFlip = (beforeRects) => {
    if (!beforeRects || !beforeRects.size) return;
    const moved = [];
    const targets = [
      ...Array.from(hostEl.querySelectorAll(".org-comp-card[data-comp-id]")).map((el) => ({ el, key: `comp:${el.dataset.compId}` })),
      ...Array.from(hostEl.querySelectorAll(".org-spec-tile[data-spec-id]")).map((el) => ({ el, key: `spec:${el.dataset.specId}` }))
    ];
    for (const { el, key } of targets) {
      const first = beforeRects.get(key);
      if (!first) continue;
      const last = el.getBoundingClientRect();
      const dx = first.left - last.left;
      const dy = first.top - last.top;
      if (Math.abs(dx) < 0.5 && Math.abs(dy) < 0.5) continue;
      el.style.transition = "none";
      el.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
      moved.push(el);
    }
    if (!moved.length) return;
    void hostEl.offsetHeight;
    for (const el of moved) {
      el.style.transition = "transform 190ms cubic-bezier(0.2, 0.8, 0.2, 1)";
      el.style.transform = "translate3d(0, 0, 0)";
      setTimeout(() => {
        el.style.transition = "";
        el.style.transform = "";
      }, 210);
    }
  };

  const addArticle = () => {
    const count = (appState.draft?.components || []).filter((c) => String(c.kind).toLowerCase() === "article").length;
    mutate({ op: "add-comp", componentKind: "article", title: `Article ${count + 1}` });
  };
  const addQuiz = () => {
    const count = (appState.draft?.components || []).filter((c) => String(c.kind).toLowerCase() === "quiz").length;
    mutate({ op: "add-comp", componentKind: "quiz", title: `Quiz ${count + 1}` });
  };
  const addCaseStudy = () => {
    const count = (appState.draft?.components || []).filter((c) => String(c.kind).toLowerCase().replace("-", "") === "casestudy").length;
    mutate({ op: "add-comp", componentKind: "case-study", title: `Case Study ${count + 1}` });
  };

  const renderStripToolbar = (canFinalize) => {
    if (!stripRightEl) return;
    stripRightEl.innerHTML = `
      <div class="org-mode-seg" role="group" aria-label="Organization view mode">
        <button class="strip-expand-btn ${organizeMode === "board" ? "active" : ""}" type="button" data-org-mode="board" aria-label="Board View">
          <span class="icon-slot" data-icon="ui/board"></span>
          <span class="strip-expand-label"><span>Board</span></span>
        </button>
        <button class="strip-expand-btn ${organizeMode === "canvas" ? "active" : ""}" type="button" data-org-mode="canvas" aria-label="Canvas View">
          <span class="icon-slot" data-icon="ui/canvas"></span>
          <span class="strip-expand-label"><span>Canvas</span></span>
        </button>
      </div>

      <button class="strip-expand-btn" type="button" id="btnOrgImportPdf" aria-label="Import from PDF" title="Open PDF Workbench to unpack chapters or batch-extract figures, tables &amp; equations">
        <span class="icon-slot" data-icon="ui/wand"></span>
        <span class="strip-expand-label"><span>Import from PDF</span></span>
      </button>

      ${onCheckoutAiWorkbench && appState.activeSessionId ? `
        <button class="strip-expand-btn" type="button" id="btnOrgCheckoutAi" aria-label="Checkout AI Workbench" title="Export disposable AGENTS.md AI Workbench folder for this session">
          <span class="icon-slot" data-icon="ui/workspace-menu"></span>
          <span class="strip-expand-label"><span>AI Workbench</span></span>
        </button>
      ` : ""}

      <div class="menu-wrap" id="presetMenuWrap">
        <button class="strip-expand-btn" type="button" id="btnPresetDropdown" aria-label="Presets" aria-expanded="${presetMenuOpen ? "true" : "false"}">
          <span class="icon-slot" data-icon="ui/preset"></span>
          <span class="strip-expand-label"><span>Preset</span></span>
        </button>
        <div id="presetDropdownMenu" class="dropdown-menu ${presetMenuOpen ? "" : "hidden"}"></div>
      </div>

      ${organizeMode === "board" ? `
        <div class="menu-wrap" id="orgAddNewWrap">
          <button class="strip-expand-btn btn-primary" type="button" id="btnOrgAddNew" aria-label="Add New Component" aria-expanded="${addNewMenuOpen ? "true" : "false"}">
            <span class="icon-slot" data-icon="ui/plus"></span>
            <span class="strip-expand-label"><span>Add New</span></span>
          </button>
          <div id="orgAddNewMenu" class="dropdown-menu ${addNewMenuOpen ? "" : "hidden"}">
            <button id="optOrgAddArticle" class="dropdown-item dropdown-item-row" type="button">
              <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/article"></span><span>Article</span></span>
              <small>Teaching blocks</small>
            </button>
            <button id="optOrgAddQuiz" class="dropdown-item dropdown-item-row" type="button">
              <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/quiz"></span><span>Quiz</span></span>
              <small>Practice questions</small>
            </button>
            <button id="optOrgAddCaseStudy" class="dropdown-item dropdown-item-row" type="button">
              <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/viewer"></span><span>Case Study</span></span>
              <small>Vignette + questions</small>
            </button>
          </div>
        </div>
      ` : ""}

      <span id="orgAutoSavePill" class="pill pill-ok ${autoSavedVisible ? "" : "hidden"}" style="pointer-events:none;">Saved</span>

      <button type="button" id="orgReadinessPill" class="pill" style="cursor:pointer;border:none;" title="Session readiness check">Checking...</button>

      <button class="strip-expand-btn btn-primary" type="button" id="org-next-finalize" ${(appState.draft?.components || []).length > 0 ? "" : "disabled"} title="${(appState.draft?.components || []).length > 0 ? "Proceed to Export" : "Add at least one component before exporting"}" aria-label="Export">
        <span class="icon-slot" data-icon="ui/arrow-right"></span>
        <span class="strip-expand-label"><span>Export</span></span>
      </button>
    `;

    hydrateIcons(stripRightEl);
    presetsMenu.render();
    updateReadinessPill();

    stripRightEl.querySelector("#orgReadinessPill")?.addEventListener("click", () => {
      const firstIssue = getFirstReadinessIssue();
      if (firstIssue?.componentId && firstIssue?.specId) {
        openModalTracked(firstIssue.componentId, firstIssue.specId);
      } else if (readinessState?.isReady) {
        toast("All specs pass readiness validation.", "ok");
      } else {
        void refreshReadinessBadge();
      }
    });

    for (const modeBtn of stripRightEl.querySelectorAll("[data-org-mode]")) {
      modeBtn.addEventListener("click", () => {
        const next = modeBtn.dataset.orgMode === "canvas" ? "canvas" : "board";
        if (next === organizeMode) return;
        organizeMode = next;
        try { localStorage.setItem(STORAGE_ORG_MODE_KEY, next); } catch { /* ignore */ }
        closePopovers();
        paint();
      });
    }

    stripRightEl.querySelector("#btnOrgImportPdf")?.addEventListener("click", () => {
      closePopovers();
      if (typeof appState.openPdfWorkbench === "function") {
        appState.openPdfWorkbench({ returnView: "create" });
      }
    });

    stripRightEl.querySelector("#btnOrgCheckoutAi")?.addEventListener("click", () => {
      closePopovers();
      onCheckoutAiWorkbench?.();
    });

    stripRightEl.querySelector("#org-next-finalize")?.addEventListener("click", () => {
      if ((appState.draft?.components || []).length === 0) return;
      onContinueToFinalize?.();
    });

    stripRightEl.querySelector("#btnPresetDropdown")?.addEventListener("click", async (e) => {
      e.stopPropagation();
      presetMenuOpen = !presetMenuOpen;
      addNewMenuOpen = false;
      addSlotMenuOpen = false;
      stripRightEl.querySelector("#orgAddNewMenu")?.classList.add("hidden");
      stripRightEl.querySelector("#btnOrgAddNew")?.setAttribute("aria-expanded", "false");
      hostEl.querySelector("#orgAddSlotMenu")?.classList.add("hidden");
      stripRightEl.querySelector("#presetDropdownMenu")?.classList.toggle("hidden", !presetMenuOpen);
      stripRightEl.querySelector("#btnPresetDropdown")?.setAttribute("aria-expanded", String(presetMenuOpen));
      if (presetMenuOpen) await presetsMenu.loadPresets();
    });

    stripRightEl.querySelector("#btnOrgAddNew")?.addEventListener("click", (e) => {
      e.stopPropagation();
      addNewMenuOpen = !addNewMenuOpen;
      presetMenuOpen = false;
      addSlotMenuOpen = false;
      stripRightEl.querySelector("#presetDropdownMenu")?.classList.add("hidden");
      stripRightEl.querySelector("#btnPresetDropdown")?.setAttribute("aria-expanded", "false");
      hostEl.querySelector("#orgAddSlotMenu")?.classList.add("hidden");
      stripRightEl.querySelector("#orgAddNewMenu")?.classList.toggle("hidden", !addNewMenuOpen);
      stripRightEl.querySelector("#btnOrgAddNew")?.setAttribute("aria-expanded", String(addNewMenuOpen));
    });

    stripRightEl.querySelector("#optOrgAddArticle")?.addEventListener("click", () => {
      closePopovers();
      addArticle();
    });
    stripRightEl.querySelector("#optOrgAddQuiz")?.addEventListener("click", () => {
      closePopovers();
      addQuiz();
    });
    stripRightEl.querySelector("#optOrgAddCaseStudy")?.addEventListener("click", () => {
      closePopovers();
      addCaseStudy();
    });
  };

  const paint = () => {
    if (disposed) return;
    const currentDraft = appState.draft;
    const comps = Array.isArray(currentDraft?.components) ? currentDraft.components : [];
    const canFinalize = isDraftReadyForFinalize(currentDraft);
    const pulseIds = appState.lastPulseIds || new Map();
    const flipBefore = pendingFlipRects;
    pendingFlipRects = null;

    const prevBoard = hostEl.querySelector("#org-board");
    const savedBoardScrollLeft = prevBoard ? prevBoard.scrollLeft : 0;
    const savedSpecScrolls = new Map();
    for (const listEl of hostEl.querySelectorAll(".org-spec-list[data-spec-list]")) {
      savedSpecScrolls.set(listEl.dataset.specList, listEl.scrollTop);
    }

    let stageEl = hostEl.querySelector(".organize-stage");
    if (!stageEl) {
      hostEl.innerHTML = `
        <div class="organize-stage ${organizeMode === "canvas" ? "is-canvas-mode" : ""}">
          <div class="step-hero-row">
            <header class="step-hero">
              <h1 class="step-hero-title">Decide the organization</h1>
              <p class="step-hero-sub">Arrange Articles and Quizzes however you want, or just use a preset.</p>
            </header>
          </div>
          <div class="org-mode-body" id="org-mode-body"></div>
        </div>
      `;
      stageEl = hostEl.querySelector(".organize-stage");
    } else {
      stageEl.classList.toggle("is-canvas-mode", organizeMode === "canvas");
    }

    if (stripCanvasTitleEl) {
      stripCanvasTitleEl.classList.toggle("visible", organizeMode === "canvas");
      stripCanvasTitleEl.setAttribute("aria-hidden", organizeMode === "canvas" ? "false" : "true");
    }
    renderStripToolbar(canFinalize);

    const modeBody = hostEl.querySelector("#org-mode-body");
    if (!modeBody) return;

    canvasController?.dispose?.();
    canvasController = null;

    modeBody.innerHTML = organizeMode === "canvas" ? `
      <div class="org-canvas-host" id="org-canvas-host"></div>
    ` : `
      <div class="org-canvas-track ${comps.length <= 2 ? "org-track-centered" : ""}" id="org-board">
        ${comps.map((comp) => renderComponentCard(comp, pulseIds)).join("")}
        ${comps.length === 0 ? `
          <div class="org-add-comp-slot-wrap" id="orgAddSlotWrap">
            <div class="org-add-comp-slot" id="org-add-slot" role="button" tabindex="0">
              <span class="spec-icon-wrap" data-icon="ui/article"></span>
              <strong>+ Add Article, Quiz, or Case Study</strong>
              <span class="org-add-comp-hint">Click to choose a component type.</span>
            </div>
            <div id="orgAddSlotMenu" class="dropdown-menu org-add-slot-menu ${addSlotMenuOpen ? "" : "hidden"}">
              <button id="optSlotAddArticle" class="dropdown-item dropdown-item-row" type="button">
                <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/article"></span><span>Article</span></span>
                <small>Teaching blocks</small>
              </button>
              <button id="optSlotAddQuiz" class="dropdown-item dropdown-item-row" type="button">
                <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/quiz"></span><span>Quiz</span></span>
                <small>Practice questions</small>
              </button>
              <button id="optSlotAddCaseStudy" class="dropdown-item dropdown-item-row" type="button">
                <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/viewer"></span><span>Case Study</span></span>
                <small>Vignette + questions</small>
              </button>
            </div>
          </div>
        ` : ""}
      </div>
    `;

    hydrateIcons(modeBody);
    bindEvents();

    if (organizeMode === "canvas") {
      const canvasHost = hostEl.querySelector("#org-canvas-host");
      if (canvasHost) {
        canvasController = createOrganizeCanvasController(canvasHost, {
          getDraft: () => appState.draft,
          mutate,
          onOpenFullEditor: (comp, spec) => {
            openModalTracked(comp.id, spec.id);
          },
          onInsertStarter: async (comp, spec) => {
            await ensureSchemaCatalog();
            const def = getTopicDefinition(spec.topic);
            const starterObj = def?.starterData && typeof def.starterData === "object"
              ? def.starterData
              : { text: `## ${spec.topic}\n\nWrite content here.` };
            await mutate({
              op: "set-content",
              componentId: comp.id,
              specId: spec.id,
              contentMode: "data",
              data: starterObj
            });
          },
          onAddComponent: async (kind) => {
            const rawKind = String(kind || "article").toLowerCase();
            const isCaseStudy = rawKind === "case-study" || rawKind === "casestudy";
            const targetKind = isCaseStudy ? "case-study" : (rawKind === "quiz" ? "quiz" : "article");
            const count = (appState.draft?.components || []).filter((c) => {
              const ck = String(c.kind || "").toLowerCase();
              return isCaseStudy ? (ck === "casestudy" || ck === "case-study") : ck === targetKind;
            }).length;
            const title = `${isCaseStudy ? "Case Study" : (targetKind === "quiz" ? "Quiz" : "Article")} ${count + 1}`;
            await mutate({ op: "add-comp", componentKind: targetKind, title });
          },
          onOpenAddSpec: (anchorBtn, compId, kind) => {
            void triggerAddSpecPopover(anchorBtn, compId, kind);
          },
          onRenameComponent: async (compId, title) => {
            await mutate({ op: "rename-comp", componentId: compId, title });
          },
          onRemoveComponent: async (compId) => {
            await mutate({ op: "rm-comp", componentId: compId });
          }
        });
      }
    }

    const nextBoard = hostEl.querySelector("#org-board");
    if (nextBoard) {
      const prevBehavior = nextBoard.style.scrollBehavior;
      nextBoard.style.scrollBehavior = "auto";
      nextBoard.scrollLeft = savedBoardScrollLeft;
      nextBoard.style.scrollBehavior = prevBehavior;
    }
    for (const listEl of hostEl.querySelectorAll(".org-spec-list[data-spec-list]")) {
      const savedTop = savedSpecScrolls.get(listEl.dataset.specList);
      if (typeof savedTop === "number") listEl.scrollTop = savedTop;
    }

    runBoardFlip(flipBefore);

    if (lastAddedCompId) {
      const addedCompEl = hostEl.querySelector(`.org-comp-card[data-comp-id="${CSS.escape(lastAddedCompId)}"]`);
      addedCompEl?.scrollIntoView({ behavior: "smooth", inline: "nearest", block: "nearest" });
    } else if (lastAddedSpecIds.size > 0) {
      const firstAddedId = Array.from(lastAddedSpecIds)[0];
      const addedSpecEl = hostEl.querySelector(`.org-spec-tile[data-spec-id="${CSS.escape(firstAddedId)}"]`);
      addedSpecEl?.scrollIntoView({ behavior: "smooth", inline: "nearest", block: "nearest" });
    }

    lastAddedCompId = "";
    lastAddedSpecIds = new Set();
    void refreshReadinessBadge();
  };

  const bindEvents = () => {
    detachDrag?.();
    const board = hostEl.querySelector("#org-board");
    detachDrag = board ? attachDragBoard(board, {
      onDragStart: () => {
        closePopovers();
        appState.isDragging = true;
      },
      onMoveComponent: async (compId, targetIndex) => {
        await mutate({ op: "move-comp", componentId: compId, targetIndex });
      },
      onMoveSpec: async (compId, specId, targetIndex) => {
        await mutate({ op: "move-spec", componentId: compId, specId, targetIndex });
      },
      onMoveSpecToComponent: async (sourceCompId, specId, targetCompId, targetIndex) => {
        await mutate({
          op: "move-spec-to",
          componentId: sourceCompId,
          specId,
          targetComponentId: targetCompId,
          targetIndex
        });
      },
      onDragEnd: () => {
        appState.isDragging = false;
        if (appState.pendingExternalDraft) {
          const next = appState.pendingExternalDraft;
          appState.pendingExternalDraft = null;
          setState({ draft: next }, "draft-external");
          if (!disposed) paint();
        }
      }
    }) : null;

    const toggleSlotMenu = (e) => {
      e.stopPropagation();
      addSlotMenuOpen = !addSlotMenuOpen;
      presetMenuOpen = false;
      addNewMenuOpen = false;
      stripRightEl?.querySelector("#presetDropdownMenu")?.classList.add("hidden");
      stripRightEl?.querySelector("#orgAddNewMenu")?.classList.add("hidden");
      hostEl.querySelector("#orgAddSlotMenu")?.classList.toggle("hidden", !addSlotMenuOpen);
    };
    hostEl.querySelector("#org-add-slot")?.addEventListener("click", toggleSlotMenu);
    hostEl.querySelector("#org-add-slot")?.addEventListener("keydown", (e) => {
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        toggleSlotMenu(e);
      }
    });
    hostEl.querySelector("#optSlotAddArticle")?.addEventListener("click", () => {
      addSlotMenuOpen = false;
      addArticle();
    });
    hostEl.querySelector("#optSlotAddQuiz")?.addEventListener("click", () => {
      addSlotMenuOpen = false;
      addQuiz();
    });
    hostEl.querySelector("#optSlotAddCaseStudy")?.addEventListener("click", () => {
      addSlotMenuOpen = false;
      addCaseStudy();
    });

    for (const input of hostEl.querySelectorAll("[data-comp-title]")) {
      input.addEventListener("change", () => {
        const compId = input.dataset.compTitle;
        const nextTitle = input.value.trim();
        if (nextTitle) {
          mutate({ op: "rename-comp", componentId: compId, title: nextTitle });
        } else {
          const comp = (appState.draft?.components || []).find((c) => c.id === compId);
          input.value = comp?.title || "";
        }
      });
    }

    for (const btn of hostEl.querySelectorAll("[data-rm-comp]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        void animateAndRemoveComp(btn.dataset.rmComp);
      });
    }

    for (const btn of hostEl.querySelectorAll("[data-open-add-spec]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        void triggerAddSpecPopover(btn, btn.dataset.openAddSpec, btn.dataset.compKind);
      });
    }

    for (const btn of hostEl.querySelectorAll("[data-open-modal-spec]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        closePopovers();
        openModalTracked(btn.dataset.compId, btn.dataset.openModalSpec);
      });
    }

    for (const btn of hostEl.querySelectorAll("[data-rm-spec]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        void animateAndRemoveSpec(btn.dataset.compId, btn.dataset.rmSpec);
      });
    }

    for (const tile of hostEl.querySelectorAll(".org-spec-tile")) {
      tile.addEventListener("click", (e) => {
        if (e.target.closest("button")) return;
        e.stopPropagation();
        openSpecInspectorPopover(tile, tile.dataset.compId, tile.dataset.specId, {
          openModalTracked,
          mutate,
          animateAndRemoveSpec
        });
      });
    }
  };

  presetsMenu.loadPresets();
  paint();
  const cleanup = () => {
    disposed = true;
    detachDrag?.();
    canvasController?.dispose?.();
    canvasController = null;
    document.removeEventListener("click", onDocClick);
    window.removeEventListener("blur", closePopovers);
    closePopovers();
    closeActiveModal?.();
    closeActiveModal = null;
    if (stripRightEl) stripRightEl.innerHTML = "";
    if (stripCanvasTitleEl) {
      stripCanvasTitleEl.classList.remove("visible");
      stripCanvasTitleEl.setAttribute("aria-hidden", "true");
    }
  };
  cleanup.onExternalDraftUpdate = () => {
    if (disposed) return;
    if (closeActiveModal) {
      pendingPaintAfterModal = true;
      return;
    }
    const canFinalize = (appState.draft?.components || []).length > 0;
    if (organizeMode === "canvas" && canvasController?.refresh) {
      renderStripToolbar(canFinalize);
      void canvasController.refresh();
      return;
    }
    paint();
  };
  cleanup.onAssetsExternalUpdate = () => {
    if (disposed) return;
    if (closeActiveModal) {
      pendingPaintAfterModal = true;
      return;
    }
    if (organizeMode === "canvas" && canvasController?.refresh) {
      void canvasController.refresh();
      return;
    }
    paint();
  };
  cleanup.onEscape = () => Boolean(canvasController?.onEscape?.()) || closePopovers();
  cleanup.openSpec = (compId, specId) => {
    if (!disposed) openModalTracked(compId, specId);
  };
  return cleanup;
}
