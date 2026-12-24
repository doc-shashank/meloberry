import { rpc, toast, esc } from "../rpc.js";
import {
  appState,
  setState,
  notify,
  ensureSchemaCatalog,
  getTopicsForComponentKind,
  getTopicDefinition,
  getTopicIconSvg,
  resolveSpecIconSvg,
  addNotification,
  isSpecFilled,
  isDraftReadyForFinalize
} from "../state.js";
import { hydrateIcons } from "../icons.js";
import { attachDragBoard } from "../drag-board.js";
import { positionPopover, copyToClipboard } from "../utils.js";
import { createOrganizeCanvasController } from "./organize-canvas.js";
import { supportsGuidedForm, parseSpecToForm, renderSpecGuidedForm } from "./spec-form-editor.js";

const STORAGE_ORG_MODE_KEY = "meloberry.gui.organizeMode";
function loadOrganizeMode() {
  try {
    return localStorage.getItem(STORAGE_ORG_MODE_KEY) === "canvas" ? "canvas" : "board";
  } catch {
    return "board";
  }
}

function getSpecModeBadges(spec) {
  return spec?.subtype
    ? String(spec.subtype).split(/[\s,]+/).filter(Boolean)
    : [];
}

function getSpecSnippet(spec) {
  const mode = String(spec?.content?.mode || "none").toLowerCase();
  if (mode === "bodyfile") return spec?.content?.bodyFile || "";
  if (mode === "data") {
    const d = spec?.content?.data;
    if (!d || typeof d !== "object") return "";
    const text = d.text || d.prompt || d.title || d.stem || d.assertion || d.imagePath || d.front?.text || "";
    const line = String(text).trim().split(/\r?\n/)[0] || "";
    return line.slice(0, 54);
  }
  return "";
}

let activeInputPromptCleanup = null;

export function openInputPromptModal({ title, message, placeholder = "", initialValue = "" }) {
  activeInputPromptCleanup?.(null);
  return new Promise((resolve) => {
    const modal = document.getElementById("inputPromptModal");
    const titleEl = document.getElementById("inputModalTitle");
    const msgEl = document.getElementById("inputModalMessage");
    const field = document.getElementById("inputModalField");
    const btnOk = document.getElementById("btnInputModalOk");
    const btnCancel = document.getElementById("btnInputModalCancel");
    if (!modal || !field) {
      resolve(null);
      return;
    }

    titleEl.textContent = title || "Input";
    msgEl.textContent = message || "";
    field.placeholder = placeholder;
    field.value = initialValue;

    let settled = false;
    const onWindowKeyDown = (e) => {
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopImmediatePropagation();
        cleanup(null);
      }
    };

    const cleanup = (val) => {
      if (settled) return;
      settled = true;
      if (activeInputPromptCleanup === cleanup) {
        activeInputPromptCleanup = null;
      }
      window.removeEventListener("keydown", onWindowKeyDown, true);
      modal.classList.add("hidden");
      btnOk.onclick = null;
      btnCancel.onclick = null;
      modal.onclick = null;
      field.onkeydown = null;
      resolve(val);
    };
    activeInputPromptCleanup = cleanup;

    btnOk.onclick = () => cleanup(field.value.trim() || null);
    btnCancel.onclick = () => cleanup(null);
    modal.onclick = (e) => {
      if (e.target === modal) cleanup(null);
    };
    field.onkeydown = (e) => {
      if (e.key === "Enter") {
        e.preventDefault();
        cleanup(field.value.trim() || null);
      }
    };
    window.addEventListener("keydown", onWindowKeyDown, true);

    modal.classList.remove("hidden");
    setTimeout(() => field.focus(), 30);
  });
}

export function renderOrganizeView(hostEl, options = {}) {
  const { onContinueToFinalize, onBack } = options;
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
  let presets = [];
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

  const loadPresets = async () => {
    try {
      const res = await rpc.call("preset.list");
      if (disposed) return;
      presets = Array.isArray(res?.presets) ? res.presets : [];
      renderPresetDropdown();
    } catch {
      if (disposed) return;
      presets = [];
    }
  };

  const saveCurrentPreset = async () => {
    const currentDraft = appState.draft;
    if (!currentDraft) return;
    const name = await openInputPromptModal({
      title: "Save Workflow Preset",
      message: "Save the current card & spec structure as a reusable preset:",
      placeholder: "e.g. Clinical Case + Quiz",
      initialValue: currentDraft.title || "Custom Study Preset"
    });
    if (!name) return;

    const sanitizedComponents = (currentDraft.components || []).map((comp) => ({
      ...comp,
      orderedItems: Array.isArray(comp.orderedItems)
        ? comp.orderedItems.map(({ content, ...rest }) => rest)
        : comp.orderedItems
    }));
    const presetObj = {
      formatVersion: 0,
      scope: "workflow",
      name,
      description: currentDraft.description || `${sanitizedComponents.length} component(s)`,
      workflowPreset: {
        id: "",
        name,
        description: currentDraft.description || `${sanitizedComponents.length} component(s)`,
        components: sanitizedComponents
      }
    };

    try {
      await rpc.call("preset.save", { preset: presetObj });
      toast(`Saved preset '${name}'.`, "ok");
      notify("presets-changed");
      await loadPresets();
    } catch (err) {
      toast(err.message, "error");
    }
  };

  const renderPresetDropdown = () => {
    const menu = stripRightEl?.querySelector("#presetDropdownMenu");
    if (!menu) return;
    const presetRows = presets.length
      ? presets
          .map(
            (p) => `
          <div class="dropdown-item dropdown-item-row" data-preset-row="${esc(p.id)}">
            <button type="button" style="border:none;background:transparent;color:inherit;font:inherit;text-align:left;flex:1 1 auto;cursor:pointer;padding:0;" data-apply-preset="${esc(p.id)}">
              <span>${esc(p.name)}</span>
            </button>
            ${!p.isBuiltIn ? `<button type="button" class="preset-del-btn" data-del-preset="${esc(p.id)}" title="Delete preset">&times;</button>` : ""}
          </div>
        `
          )
          .join("")
      : `<div class="muted" style="padding:8px 10px;">No saved presets yet.</div>`;

    menu.innerHTML = `
      ${presetRows}
      <div class="menu-divider"></div>
      <button type="button" class="dropdown-item dropdown-item-row" id="btnSavePresetMenu">
        <span class="dropdown-item-head">
          <span class="icon-slot" data-icon="ui/save"></span>
          <span>Save Preset</span>
        </span>
      </button>
    `;
    hydrateIcons(menu);

    menu.querySelector("#btnSavePresetMenu")?.addEventListener("click", () => {
      closePopovers();
      void saveCurrentPreset();
    });

    for (const btn of menu.querySelectorAll("[data-apply-preset]")) {
      btn.addEventListener("click", async () => {
        closePopovers();
        try {
          const res = await rpc.call("preset.apply", {
            presetId: btn.dataset.applyPreset,
            workspacePath: appState.activeWorkspaceDir || undefined
          });
          if (res?.draft) setState({ draft: res.draft, lastPulseIds: new Map() }, "preset-applied");
          toast("Preset applied.", "ok");
          if (!disposed) paint();
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }

    for (const btn of menu.querySelectorAll("[data-del-preset]")) {
      btn.addEventListener("click", async (e) => {
        e.stopPropagation();
        try {
          await rpc.call("preset.delete", { presetId: btn.dataset.delPreset });
          toast("Preset deleted.", "ok");
          notify("presets-changed");
          if (!disposed) await loadPresets();
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }
  };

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
      const res = await rpc.call("draft.mutate", {
        workspacePath: appState.activeWorkspaceDir || undefined,
        ...params
      });
      if (res?.draft) {
        if (params.op === "add-comp" || params.op === "add-spec" || params.op === "clone-spec") {
          diffNewIds(prevDraft, res.draft);
        }
        appState.pendingExternalDraft = null;
        setState({ draft: res.draft, lastPulseIds: new Map() }, "draft-mutated");
      }
      if (!disposed) {
        const canFinalize = isDraftReadyForFinalize(appState.draft);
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
        const canFinalize = isDraftReadyForFinalize(appState.draft);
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

  const openAddSpecPopover = async (anchorBtn, compId, kind) => {
    await ensureSchemaCatalog();
    if (disposed || !anchorBtn?.isConnected) return;
    const pop = document.getElementById("addSpecPopover");
    if (!pop) return;
    document.getElementById("specInspectorPopover")?.classList.add("hidden");

    const topics = getTopicsForComponentKind(kind);
    const kindLabel = kind === "quiz" ? "Question" : "Block";
    pop.className = `add-spec-popover ${kind === "quiz" ? "kind-quiz" : ""}`;

    const renderTopicList = () => {
      pop.innerHTML = `
        <div class="popover-head">
          <strong>+ Add ${kindLabel}</strong>
          <button type="button" class="btn btn-xs btn-ghost" id="addSpecPopClose">&times;</button>
        </div>
        <div class="add-spec-qty-row">
          <span>Quantity</span>
          <div class="qty-pill-group">
            ${[1, 2, 3, 5]
              .map(
                (q) => `<button type="button" class="qty-pill-btn ${addSpecQuantity === q ? "active" : ""}" data-qty="${q}">${q}</button>`
              )
              .join("")}
          </div>
        </div>
        <div class="add-spec-list">
          ${topics
            .map((t) => {
              const hasSubtypes = Array.isArray(t.modeGroups) && t.modeGroups.length > 0;
              return `
                <button type="button" class="add-spec-item" data-pick-topic="${esc(t.topic)}">
                  <span class="row gap-8 add-spec-item-left">
                    <span class="spec-icon-wrap">${getTopicIconSvg(t.topic)}</span>
                    <span>${esc(t.displayName || t.topic)}</span>
                  </span>
                  <span class="row gap-6 add-spec-item-right">
                    <code>${esc(t.topic)}</code>
                    ${hasSubtypes ? `<span class="muted" aria-hidden="true">&#8250;</span>` : ""}
                  </span>
                </button>
              `;
            })
            .join("")}
        </div>
      `;

      pop.querySelector("#addSpecPopClose")?.addEventListener("click", () => pop.classList.add("hidden"));
      for (const qBtn of pop.querySelectorAll("[data-qty]")) {
        qBtn.addEventListener("click", () => {
          addSpecQuantity = Number(qBtn.dataset.qty) || 1;
          for (const b of pop.querySelectorAll("[data-qty]")) {
            b.classList.toggle("active", Number(b.dataset.qty) === addSpecQuantity);
          }
        });
      }
      for (const item of pop.querySelectorAll("[data-pick-topic]")) {
        item.addEventListener("click", (e) => {
          e.stopPropagation();
          const def = getTopicDefinition(item.dataset.pickTopic);
          const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];
          if (modeGroups.length > 0) {
            renderSubtypeMenu(def);
          } else {
            pop.classList.add("hidden");
            mutate({
              op: "add-spec",
              componentId: compId,
              topic: item.dataset.pickTopic,
              quantity: addSpecQuantity
            });
          }
        });
      }
    };

    const renderSubtypeMenu = (def) => {
      const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];
      const selectedModes = new Set();
      for (const grp of modeGroups) {
        if (!grp?.multiSelect && Array.isArray(grp?.options) && grp.options[0]?.key) {
          selectedModes.add(grp.options[0].key);
        }
      }

      pop.innerHTML = `
        <div class="popover-head">
          <div class="row gap-6">
            <button type="button" class="btn btn-xs btn-ghost" id="addSpecSubBack" title="Back">&larr;</button>
            <span class="spec-icon-wrap">${getTopicIconSvg(def.topic)}</span>
            <strong>${esc(def.displayName || def.topic)}</strong>
          </div>
          <button type="button" class="btn btn-xs btn-ghost" id="addSpecPopClose">&times;</button>
        </div>
        <div class="add-spec-qty-row">
          <span>Quantity</span>
          <div class="qty-pill-group">
            ${[1, 2, 3, 5]
              .map(
                (q) => `<button type="button" class="qty-pill-btn ${addSpecQuantity === q ? "active" : ""}" data-qty="${q}">${q}</button>`
              )
              .join("")}
          </div>
        </div>
        <div class="add-spec-subview">
          ${modeGroups
            .map(
              (grp, gIdx) => `
              <div class="add-spec-subview-group" data-sub-group="${gIdx}">
                <span class="mode-group-label">${esc(grp.label || grp.fieldName || "Type")}</span>
                <div class="add-spec-subview-chips">
                  ${(grp.options || [])
                    .map(
                      (opt) => `
                      <button type="button" class="mode-chip ${selectedModes.has(opt.key) ? "active" : ""}" data-sub-mode-key="${esc(opt.key)}" data-group-idx="${gIdx}">
                        <span class="spec-icon-wrap">${getTopicIconSvg(opt.iconKey || def.topic)}</span>
                        <span>${esc(opt.label || opt.key)}</span>
                      </button>
                    `
                    )
                    .join("")}
                </div>
              </div>
            `
            )
            .join("")}
          <button type="button" class="btn btn-h30 btn-primary full-width" id="addSpecConfirmSubtype">
            Add ${addSpecQuantity > 1 ? `${addSpecQuantity}x ` : ""}${esc(def.displayName || def.topic)}
          </button>
        </div>
      `;

      pop.querySelector("#addSpecPopClose")?.addEventListener("click", () => pop.classList.add("hidden"));
      pop.querySelector("#addSpecSubBack")?.addEventListener("click", (e) => {
        e.stopPropagation();
        renderTopicList();
      });
      for (const qBtn of pop.querySelectorAll("[data-qty]")) {
        qBtn.addEventListener("click", () => {
          addSpecQuantity = Number(qBtn.dataset.qty) || 1;
          for (const b of pop.querySelectorAll("[data-qty]")) {
            b.classList.toggle("active", Number(b.dataset.qty) === addSpecQuantity);
          }
          const confirmBtn = pop.querySelector("#addSpecConfirmSubtype");
          if (confirmBtn) {
            confirmBtn.textContent = `Add ${addSpecQuantity > 1 ? `${addSpecQuantity}x ` : ""}${def.displayName || def.topic}`;
          }
        });
      }
      for (const chip of pop.querySelectorAll("[data-sub-mode-key]")) {
        chip.addEventListener("click", () => {
          const key = chip.dataset.subModeKey;
          const gIdx = Number(chip.dataset.groupIdx);
          const grp = modeGroups[gIdx];
          if (grp?.multiSelect) {
            if (selectedModes.has(key)) selectedModes.delete(key);
            else selectedModes.add(key);
          } else {
            for (const o of grp?.options || []) selectedModes.delete(o.key);
            selectedModes.add(key);
          }
          for (const sib of pop.querySelectorAll(`[data-group-idx="${gIdx}"]`)) {
            sib.classList.toggle("active", selectedModes.has(sib.dataset.subModeKey));
          }
        });
      }
      pop.querySelector("#addSpecConfirmSubtype")?.addEventListener("click", () => {
        const modesArr = Array.from(selectedModes);
        pop.classList.add("hidden");
        mutate({
          op: "add-spec",
          componentId: compId,
          topic: def.topic,
          quantity: addSpecQuantity,
          subtype: modesArr.length === 1 ? modesArr[0] : undefined,
          modes: modesArr
        });
      });
    };

    renderTopicList();
    pop.classList.remove("hidden");
    positionPopover(pop, anchorBtn);
  };

  const openSpecInspectorPopover = (anchorEl, compId, specId) => {
    const pop = document.getElementById("specInspectorPopover");
    if (!pop) return;
    document.getElementById("addSpecPopover")?.classList.add("hidden");

    const comp = (appState.draft?.components || []).find((c) => c.id === compId);
    const spec = (comp?.orderedItems || []).find((s) => s.id === specId);
    if (!comp || !spec) return;

    const kind = String(comp.kind || "article").toLowerCase();
    const def = getTopicDefinition(spec.topic);
    const filled = isSpecFilled(spec);
    const snippet = getSpecSnippet(spec);
    const modeBadges = getSpecModeBadges(spec);

    pop.className = `spec-inspector-popover ${kind === "quiz" ? "kind-quiz" : ""}`;
    pop.innerHTML = `
      <div class="popover-head">
        <span class="row gap-8">
          <span class="spec-icon-wrap">${getTopicIconSvg(spec.topic)}</span>
          <strong>${esc(def?.displayName || spec.topic)} #${spec.instanceNumber ?? 1}</strong>
        </span>
        <button type="button" class="btn btn-xs btn-ghost" id="inspPopClose">&times;</button>
      </div>
      <div class="row gap-6 wrap">
        <code>${esc(spec.topic)}</code>
        <span class="pill ${filled ? "pill-ok" : "pill-warn"}">${filled ? "Filled" : "Empty"}</span>
        ${modeBadges.map((b) => `<span class="pill">${esc(b)}</span>`).join("")}
      </div>
      ${spec.notes ? `<div class="muted" style="font-size:11.5px;border-left:2px solid var(--accent);padding-left:7px;">${esc(spec.notes)}</div>` : ""}
      ${snippet ? `<div class="muted" style="font-size:12px;word-break:break-word;">${esc(snippet)}</div>` : `<div class="muted">No content yet. Click Edit Content to author or attach an image.</div>`}
      <div class="row-between gap-6" style="padding-top:6px;border-top:1px solid var(--border);">
        <div class="row gap-6">
          <button type="button" class="btn btn-xs btn-ghost" id="inspClone">Duplicate</button>
          <button type="button" class="btn btn-xs btn-danger-ghost" id="inspDelete">Delete</button>
        </div>
        <button type="button" class="btn btn-xs btn-primary" id="inspEdit">Edit Content</button>
      </div>
    `;

    pop.classList.remove("hidden");
    positionPopover(pop, anchorEl);

    pop.querySelector("#inspPopClose")?.addEventListener("click", () => pop.classList.add("hidden"));
    pop.querySelector("#inspEdit")?.addEventListener("click", () => {
      pop.classList.add("hidden");
      openModalTracked(compId, specId);
    });
    pop.querySelector("#inspClone")?.addEventListener("click", () => {
      pop.classList.add("hidden");
      mutate({ op: "clone-spec", componentId: compId, specId });
    });
    pop.querySelector("#inspDelete")?.addEventListener("click", () => {
      pop.classList.add("hidden");
      void animateAndRemoveSpec(compId, specId);
    });
  };

  const renderComponentCard = (comp, pulseIds) => {
    const kind = String(comp.kind || "article").toLowerCase();
    const specs = Array.isArray(comp.orderedItems) ? comp.orderedItems : [];
    const addLabel = kind === "quiz" ? "Add Question" : "Add Block";
    const pulseIdx = pulseIds instanceof Map ? pulseIds.get(comp.id) : (pulseIds.has(comp.id) ? 0 : undefined);
    const touched = pulseIdx !== undefined ? " agent-touched" : "";
    const pulseStyle = pulseIdx !== undefined ? ` style="--pulse-delay:${Math.min(pulseIdx * 75, 1200)}ms"` : "";
    const animAdd = lastAddedCompId === comp.id ? " animate-add" : "";

    return `
      <article class="org-comp-card kind-${esc(kind)}${touched}${animAdd}"${pulseStyle} data-comp-id="${esc(comp.id)}" data-comp-kind="${esc(kind)}">
        <div class="org-comp-header" title="Drag header to reorder card">
          <div class="org-comp-header-left">
            <span class="org-comp-icon" data-icon="ui/${kind === "quiz" ? "quiz" : "article"}"></span>
            <div class="org-comp-meta">
              <span class="org-comp-kind">${kind === "quiz" ? "Quiz" : "Article"}</span>
              <input class="org-comp-title-input" type="text" value="${esc(comp.title || "")}" data-comp-title="${esc(comp.id)}" aria-label="Card title" />
            </div>
          </div>
          <div class="org-comp-header-right">
            <button class="org-remove-btn" type="button" data-rm-comp="${esc(comp.id)}" title="Remove card">&times;</button>
          </div>
        </div>

        <div class="org-comp-body">
          <div class="org-spec-list" data-spec-list="${esc(comp.id)}">
            ${specs.length === 0 ? `<div class="org-empty-hint">No elements yet. Click <strong>+ ${addLabel}</strong> below or let an AI agent populate via <code>mby draft</code>.</div>` : ""}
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
          </div>
        </div>
      ` : ""}

      <button class="strip-expand-btn btn-primary" type="button" id="org-next-finalize" ${canFinalize ? "" : "disabled"} title="${canFinalize ? "Proceed to Finalize" : "Fill all elements (with at least one Article or Quiz) before finalizing"}" aria-label="Finalize">
        <span class="icon-slot" data-icon="ui/arrow-right"></span>
        <span class="strip-expand-label"><span>Finalize</span></span>
      </button>
    `;

    hydrateIcons(stripRightEl);
    renderPresetDropdown();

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

    stripRightEl.querySelector("#org-next-finalize")?.addEventListener("click", () => {
      if (!isDraftReadyForFinalize(appState.draft)) return;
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
      if (presetMenuOpen) await loadPresets();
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

    // Keep .organize-stage & .step-hero-row mounted across Board <-> Canvas switches for smooth slide transitions.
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
              <strong>+ Add Article or Quiz</strong>
              <span class="org-add-comp-hint">Click to choose Article or Quiz.</span>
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
            const targetKind = String(kind || "article").toLowerCase() === "quiz" ? "quiz" : "article";
            const count = (appState.draft?.components || []).filter((c) => String(c.kind).toLowerCase() === targetKind).length;
            const title = `${targetKind === "quiz" ? "Quiz" : "Article"} ${count + 1}`;
            await mutate({ op: "add-comp", componentKind: targetKind, title });
          },
          onOpenAddSpec: (anchorBtn, compId, kind) => {
            void openAddSpecPopover(anchorBtn, compId, kind);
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
        openAddSpecPopover(btn, btn.dataset.openAddSpec, btn.dataset.compKind);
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
        openSpecInspectorPopover(tile, tile.dataset.compId, tile.dataset.specId);
      });
    }
  };

  loadPresets();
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
      // Avoid tearing down the board behind an open Spec Content modal; repaint once closed.
      pendingPaintAfterModal = true;
      return;
    }
    const canFinalize = isDraftReadyForFinalize(appState.draft);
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
  return cleanup;
}

let lastSpecMelomgWorkspace = "";

function openSpecContentModal(compId, specId, mutate, onClosed) {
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
  let melomgReqId = 0;
  let validateReqId = 0;
  let validateTimer = null;
  let activeProgressHandler = null;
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

  const clearMelomgPreview = () => {
    modal.querySelector("#specMelomgPreviewWrap")?.classList.add("hidden");
    const img = modal.querySelector("#specMelomgPreviewImg");
    if (img) img.removeAttribute("src");
    const pEl = modal.querySelector("#specMelomgPreviewPath");
    if (pEl) pEl.textContent = "";
    const mEl = modal.querySelector("#specMelomgPreviewMeta");
    if (mEl) mEl.textContent = "";
    const figList = modal.querySelector("#specMelomgFigureList");
    if (figList) {
      figList.innerHTML = "";
      figList.classList.add("hidden");
    }
    const panelList = modal.querySelector("#specMelomgPanelList");
    if (panelList) {
      panelList.innerHTML = "";
      panelList.classList.add("hidden");
    }
  };

  const parseMarkdownPipeTable = (mdText) => {
    const lines = String(mdText || "")
      .replace(/\r\n/g, "\n")
      .split("\n")
      .map((l) => l.trim())
      .filter((l) => l.startsWith("|") && l.endsWith("|"));
    if (lines.length < 2) return null;
    const splitRow = (line) => line.slice(1, -1).split("|").map((c) => c.trim());
    const headers = splitRow(lines[0]);
    if (!headers.length) return null;
    const rows = lines.slice(1).filter((l) => !/^\|[\s:|-]+\|$/.test(l)).map(splitRow).filter((r) => r.length > 0);
    return { headers, rows };
  };

  const applyExtractedFigureToSpec = async (figItem, targetSpecId, reqId) => {
    const { spec } = getContext();
    const topicLower = String(spec?.topic || "").toLowerCase();

    if (topicLower === "table" && figItem?.outputMarkdownPath) {
      try {
        const readRes = await rpc.call("media.file.readText", { filePath: figItem.outputMarkdownPath });
        if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
        const parsedTable = parseMarkdownPipeTable(readRes?.content || "");
        if (parsedTable && parsedTable.headers.length > 0) {
          const parsed = parseJsonEditorData();
          const base = (parsed.ok && parsed.data) ? parsed.data : {};
          const next = {
            ...base,
            title: base.title || figItem.caption || figItem.figureNumber || "Extracted Table",
            headers: parsedTable.headers,
            rows: parsedTable.rows
          };
          const ta = modal.querySelector("#specContentRawInput");
          if (ta) ta.value = JSON.stringify(next, null, 2);
          if (editorView === "form") mountGuidedFormIfAvailable();
          scheduleValidation();
          toast("Extracted Markdown table loaded into spec.", "ok");
          return;
        }
      } catch {
        // Fall through to image attachment if Markdown table read fails
      }
    }

    if (!figItem?.imagePath) return;
    const attachedPath = await importOrRelativizeWorkspaceFile(figItem.imagePath, "image");
    if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;

    modal.querySelector("#specContentImagePath").value = attachedPath;

    const parsed = parseJsonEditorData();
    const base = (parsed.ok && parsed.data) ? parsed.data : {};
    const next = { ...base, imagePath: attachedPath };

    const emitCoordsChecked = Boolean(modal.querySelector("#specMelomgEmitCoords")?.checked);
    let loadedMasks = Array.isArray(figItem.masks) ? figItem.masks : [];
    if (emitCoordsChecked && loadedMasks.length === 0 && figItem.coordsJsonPath) {
      try {
        const readRes = await rpc.call("media.file.readText", { filePath: figItem.coordsJsonPath });
        if (readRes?.content) {
          const coordsDoc = JSON.parse(readRes.content);
          const rawLabels = Array.isArray(coordsDoc?.labels) ? coordsDoc.labels : (Array.isArray(coordsDoc?.boxes) ? coordsDoc.boxes : []);
          loadedMasks = rawLabels.map((lbl, idx) => ({
            index: idx,
            labelText: lbl.text || lbl.label || `Label ${idx + 1}`,
            x: Array.isArray(lbl.rect) ? lbl.rect[0] : (lbl.normX ?? lbl.x ?? 0),
            y: Array.isArray(lbl.rect) ? lbl.rect[1] : (lbl.normY ?? lbl.y ?? 0),
            width: Array.isArray(lbl.rect) ? lbl.rect[2] : (lbl.normWidth ?? lbl.width ?? 0.1),
            height: Array.isArray(lbl.rect) ? lbl.rect[3] : (lbl.normHeight ?? lbl.height ?? 0.05)
          }));
        }
      } catch {
        // Non-fatal: continue with image attachment
      }
    }

    let preloadedCount = 0;
    if (emitCoordsChecked && loadedMasks.length > 0) {
      const toRect = (m) => [
        Number((Number(m.x) || 0).toFixed(4)),
        Number((Number(m.y) || 0).toFixed(4)),
        Number((Number(m.width) || 0.1).toFixed(4)),
        Number((Number(m.height) || 0.05).toFixed(4))
      ];
      if (topicLower === "relabel") {
        next.boxes = loadedMasks.map((m, i) => ({
          label: String(m.labelText || `Label ${i + 1}`).trim(),
          rect: toRect(m)
        }));
        preloadedCount = next.boxes.length;
      } else if (topicLower === "diagram-explore") {
        next.hotspots = loadedMasks.map((m, i) => ({
          label: String(m.labelText || `Part ${i + 1}`).trim(),
          rect: toRect(m),
          note: `Explain ${String(m.labelText || `Part ${i + 1}`).trim()}.`
        }));
        preloadedCount = next.hotspots.length;
      }
    }

    const ta = modal.querySelector("#specContentRawInput");
    if (ta) ta.value = JSON.stringify(next, null, 2);
    if (editorView === "form") mountGuidedFormIfAvailable();
    scheduleValidation();
    void syncImagePreview();

    const mapped = await rpc.call("shell.assets.map", { filePath: resolvePreviewFilePath(attachedPath) });
    if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
    if (mapped?.url) {
      modal.querySelector("#specMelomgPreviewWrap").classList.remove("hidden");
      modal.querySelector("#specMelomgPreviewImg").src = mapped.url;
      modal.querySelector("#specMelomgPreviewPath").textContent = attachedPath;
      const metaBits = [
        figItem.panelLabel ? `${figItem.figureNumber || figItem.figureId || "Figure"} (Panel ${figItem.panelLabel})` : (figItem.figureNumber || figItem.figureId || "Figure"),
        preloadedCount > 0 ? `${preloadedCount} coord(s) pre-loaded` : ""
      ].filter(Boolean);
      modal.querySelector("#specMelomgPreviewMeta").textContent = metaBits.join(" · ");
    }

    toast(
      preloadedCount > 0
        ? `Figure attached with ${preloadedCount} pre-loaded label coordinate(s).`
        : "Figure extracted and attached.",
      "ok"
    );
  };

  const populateSpecMelomgPdfs = async () => {
    const row = modal.querySelector("#specMelomgVaultRow");
    const select = modal.querySelector("#specMelomgPdfSelect");
    if (!row || !select || !appState.melomgAvailable || !appState.activeWorkspaceDir) {
      row?.classList.add("hidden");
      return;
    }
    try {
      const pdfs = await rpc.call("workspace.discoverPdfs", { directory: appState.activeWorkspaceDir });
      if (closed) return;
      const list = Array.isArray(pdfs) ? pdfs : [];
      if (list.length === 0) {
        row.classList.add("hidden");
        return;
      }
      const currentPath = modal.querySelector("#specMelomgPdfPath")?.value.trim() || "";
      select.innerHTML = `<option value="">Session &amp; Workspace PDFs (${list.length})...</option>` +
        list.map((p) => {
          const full = p.fullPath || "";
          const tag = p.source === "vault" ? "[Vault] " : "";
          const idxTag = p.melomgCacheKey ? " [Indexed]" : "";
          const selected = currentPath && full.toLowerCase() === currentPath.toLowerCase() ? "selected" : "";
          return `<option value="${esc(full)}" ${selected}>${esc(tag + (p.fileName || p.relativePath || full))}${esc(idxTag)}</option>`;
        }).join("");
      row.classList.remove("hidden");
      if (!currentPath && list[0]?.fullPath) {
        const pdfEl = modal.querySelector("#specMelomgPdfPath");
        if (pdfEl) pdfEl.value = list[0].fullPath;
        select.value = list[0].fullPath;
      }
    } catch {
      row.classList.add("hidden");
    }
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

  const applyImagePathToJsonEditor = (newImgPath) => {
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

    const reqId = ++validateReqId;
    try {
      const res = await rpc.call("draft.spec.validate", {
        topic: spec.topic,
        data: parsed.data || undefined,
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
          if (topicLower === "image") {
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
    const supportsImg = topicLower === "image" || Boolean(def?.supportsImage);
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

    for (const btn of modal.querySelectorAll("#specEditorViewTabs .seg-btn")) {
      btn.classList.toggle("active", btn.dataset.specEditorView === editorView);
    }

    const topicLower = String(spec?.topic || "").toLowerCase();
    const supportsPdfPicker = supportsImg || topicLower === "table";
    modal.querySelector("#specContentFormPane")?.classList.toggle("hidden", !showForm);
    modal.querySelector("#specContentRawPane").classList.toggle("hidden", showForm || currentMode !== "data");
    modal.querySelector("#specContentFilePane").classList.toggle("hidden", currentMode !== "bodyFile");
    modal.querySelector("#specContentImagePane").classList.toggle("hidden", !supportsImg || currentMode !== "data");
    modal.querySelector("#specContentImageMetaFields")?.classList.add("hidden");
    modal.querySelector("#specMelomgDetails").classList.toggle("hidden", !supportsPdfPicker || currentMode !== "data");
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
        // Keep Callout guided form tone dropdown in sync with subtype chips.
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
    melomgReqId++;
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
    modal.querySelector("#specContentImagePath").value = dataInit?.imagePath || "";

    modal.querySelector("#specMelomgMissing").classList.toggle("hidden", appState.melomgAvailable);
    modal.querySelector("#specMelomgControls").classList.toggle("hidden", !appState.melomgAvailable);
    modal.querySelector("#specMelomgStatus").textContent = appState.melomgAvailable ? "Ready" : "Not detected";

    const melomgDetails = modal.querySelector("#specMelomgDetails");
    if (melomgDetails) melomgDetails.open = false;
    const currentWs = String(appState.activeWorkspaceDir || "").toLowerCase();
    if (currentWs !== lastSpecMelomgWorkspace) {
      lastSpecMelomgWorkspace = currentWs;
      const melomgPdfEl = modal.querySelector("#specMelomgPdfPath");
      if (melomgPdfEl) melomgPdfEl.value = "";
    }
    const melomgQueryEl = modal.querySelector("#specMelomgQuery");
    if (melomgQueryEl) melomgQueryEl.value = "";
    const melomgDpiEl = modal.querySelector("#specMelomgDpi");
    if (melomgDpiEl) melomgDpiEl.value = "220";
    const melomgMaskEl = modal.querySelector("#specMelomgMaskAll");
    if (melomgMaskEl) melomgMaskEl.checked = false;
    const melomgSplitEl = modal.querySelector("#specMelomgSplitPanels");
    if (melomgSplitEl) melomgSplitEl.checked = false;
    const melomgCoordsEl = modal.querySelector("#specMelomgEmitCoords");
    const specTopicLower = String(spec?.topic || "").toLowerCase();
    if (melomgCoordsEl) melomgCoordsEl.checked = specTopicLower === "relabel" || specTopicLower === "diagram-explore";
    const melomgBtn = modal.querySelector("#btnSpecMelomgExtract");
    if (melomgBtn) {
      melomgBtn.disabled = false;
      melomgBtn.textContent = "Extract";
    }

    clearMelomgPreview();
    syncModePanes();
    void populateSpecMelomgPdfs();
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

      return await mutate({
        op: "set-content",
        componentId: activeCompId,
        specId: activeSpecId,
        contentMode: effectiveMode,
        data: parsed.data || undefined,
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
    melomgReqId++;
    if (activeProgressHandler && appState.inlineMelomgProgressHandler === activeProgressHandler) {
      appState.inlineMelomgProgressHandler = null;
    }
    activeProgressHandler = null;
    clearMelomgPreview();
    modal.classList.add("hidden");
    onClosed?.();
  };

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

  const specPdfSelect = modal.querySelector("#specMelomgPdfSelect");
  if (specPdfSelect) {
    specPdfSelect.onchange = () => {
      if (specPdfSelect.value) {
        modal.querySelector("#specMelomgPdfPath").value = specPdfSelect.value;
      }
    };
  }

  const runSpecMelomgScan = async () => {
    const pdfPath = modal.querySelector("#specMelomgPdfPath").value.trim();
    if (!pdfPath) {
      toast("Choose a PDF file first.", "warn");
      return;
    }
    const reqId = ++melomgReqId;
    const targetSpecId = activeSpecId;
    const statusEl = modal.querySelector("#specMelomgStatus");
    const listEl = modal.querySelector("#specMelomgFigureList");
    if (statusEl) statusEl.textContent = "Scanning PDF...";
    try {
      const summary = await rpc.call("melomg.pdf.ingest", {
        pdfPath,
        workspaceDirectory: appState.activeWorkspaceDir || undefined
      });
      if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
      const figs = Array.isArray(summary?.figures) ? summary.figures : [];
      if (!listEl) return;
      if (figs.length === 0) {
        listEl.innerHTML = `<div class="muted" style="font-size:11.5px;">No figures or tables detected in this PDF.</div>`;
        listEl.classList.remove("hidden");
        return;
      }
      listEl.innerHTML = figs.map((f) => {
        const title = f.figureNumber ? `${f.label || `Figure ${f.figureNumber}`}` : (f.label || f.figureId || `Figure #${f.index}`);
        const cap = String(f.caption || "").trim();
        return `
          <button type="button" class="spec-melomg-pick-item" data-pick-fig-id="${esc(f.figureId || f.figureNumber || `#f${f.index}`)}">
            <div class="row-between gap-6">
              <strong>${esc(title)}</strong>
              <span class="pill">p.${esc(String(f.pageNumber ?? "?"))} · ${esc(f.category || "figure")}</span>
            </div>
            ${cap ? `<span class="muted" style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(cap)}</span>` : ""}
          </button>
        `;
      }).join("");
      listEl.classList.remove("hidden");
      for (const itemBtn of listEl.querySelectorAll("[data-pick-fig-id]")) {
        itemBtn.onclick = () => {
          const q = itemBtn.dataset.pickFigId || "";
          if (!q) return;
          modal.querySelector("#specMelomgQuery").value = q;
          modal.querySelector("#btnSpecMelomgExtract")?.click();
        };
      }
      if (statusEl) statusEl.textContent = `${figs.length} item(s) found`;
    } catch (err) {
      if (!closed && reqId === melomgReqId) {
        toast(err.message || "Failed to scan PDF.", "error");
        if (statusEl) statusEl.textContent = appState.melomgAvailable ? "Ready" : "Not detected";
      }
    }
  };

  const btnScanVault = modal.querySelector("#btnSpecMelomgScan");
  if (btnScanVault) btnScanVault.onclick = () => void runSpecMelomgScan();
  const btnScanInline = modal.querySelector("#btnSpecMelomgScanInline");
  if (btnScanInline) btnScanInline.onclick = () => void runSpecMelomgScan();

  modal.querySelector("#btnSpecMelomgBrowsePdf").onclick = async () => {
    try {
      const res = await rpc.call("shell.dialog.openFile", {
        title: "Select Source PDF",
        filter: "PDF Documents (*.pdf)|*.pdf"
      });
      if (res?.path) modal.querySelector("#specMelomgPdfPath").value = res.path;
    } catch (err) {
      toast(err.message, "error");
    }
  };

  modal.querySelector("#btnSpecMelomgExtract").onclick = async () => {
    const pdfPath = modal.querySelector("#specMelomgPdfPath").value.trim();
    const query = modal.querySelector("#specMelomgQuery").value.trim();
    const dpi = parseInt(modal.querySelector("#specMelomgDpi").value, 10) || 220;
    const maskAll = modal.querySelector("#specMelomgMaskAll").checked;
    const splitPanelsChecked = Boolean(modal.querySelector("#specMelomgSplitPanels")?.checked);
    const emitCoordsChecked = Boolean(modal.querySelector("#specMelomgEmitCoords")?.checked);
    const { spec } = getContext();
    const isTableSpec = String(spec?.topic || "").toLowerCase() === "table";
    if (!pdfPath) {
      toast("Choose a PDF file first.", "warn");
      return;
    }
    if (!query) {
      toast("Enter a figure query (e.g. Figure 1.1 or f1) or click Scan first.", "warn");
      return;
    }
    const reqId = ++melomgReqId;
    const targetSpecId = activeSpecId;
    const btn = modal.querySelector("#btnSpecMelomgExtract");
    const statusEl = modal.querySelector("#specMelomgStatus");
    const panelStrip = modal.querySelector("#specMelomgPanelList");
    if (panelStrip) {
      panelStrip.innerHTML = "";
      panelStrip.classList.add("hidden");
    }
    btn.disabled = true;
    btn.textContent = "Extracting...";
    const progressHandler = (payload) => {
      if (closed || reqId !== melomgReqId || !statusEl) return;
      const msg = typeof payload === "object" ? (payload?.message || payload?.stage || "") : String(payload || "");
      if (msg) statusEl.textContent = msg;
    };
    activeProgressHandler = progressHandler;
    appState.inlineMelomgProgressHandler = progressHandler;
    try {
      const extracted = await rpc.call("melomg.pdf.extract", {
        target: pdfPath,
        sourcePdfPath: pdfPath,
        selectors: [query],
        useTempOutput: true,
        format: "png",
        dpi,
        obfuscateAllLabels: maskAll,
        ignoreSavedMasks: !maskAll,
        emitCoords: emitCoordsChecked,
        splitPanels: splitPanelsChecked,
        includeMetadata: emitCoordsChecked || maskAll,
        tableFormat: isTableSpec ? "both" : "image"
      });
      if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
      const items = Array.isArray(extracted) ? extracted.filter((x) => x?.imagePath || x?.outputMarkdownPath) : [];
      if (items.length > 0) {
        if (items.length > 1 && panelStrip) {
          panelStrip.innerHTML = items.map((it, idx) => `
            <button type="button" class="btn btn-xs btn-ghost" data-pick-panel-idx="${idx}">
              ${esc(it.panelLabel ? `Panel ${it.panelLabel}` : (it.figureNumber || `Item ${idx + 1}`))}
            </button>
          `).join("");
          panelStrip.classList.remove("hidden");
          for (const pBtn of panelStrip.querySelectorAll("[data-pick-panel-idx]")) {
            pBtn.onclick = () => {
              const idx = parseInt(pBtn.dataset.pickPanelIdx, 10);
              if (!Number.isNaN(idx) && items[idx]) {
                void applyExtractedFigureToSpec(items[idx], targetSpecId, reqId);
              }
            };
          }
        }
        await applyExtractedFigureToSpec(items[0], targetSpecId, reqId);
      } else {
        toast("No figures matched the query.", "warn");
      }
    } catch (err) {
      if (!closed && reqId === melomgReqId && activeSpecId === targetSpecId) {
        toast(err.message, "error");
      }
    } finally {
      if (appState.inlineMelomgProgressHandler === progressHandler) {
        appState.inlineMelomgProgressHandler = null;
      }
      if (activeProgressHandler === progressHandler) {
        activeProgressHandler = null;
      }
      if (!closed && reqId === melomgReqId) {
        btn.disabled = false;
        btn.textContent = "Extract";
        if (statusEl) statusEl.textContent = appState.melomgAvailable ? "Ready" : "Not detected";
      }
    }
  };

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

function deriveEditedPackageFileName(originalPackagePath) {
  if (!originalPackagePath) return "study.mbypkg";
  const fileName = String(originalPackagePath).split(/[\\/]/).pop() || "";
  if (!fileName) return "study.mbypkg";
  const stem = fileName.replace(/\.mbypkg$/i, "");
  if (!stem) return "study-edited.mbypkg";
  return stem.toLowerCase().endsWith("-edited") ? `${stem}.mbypkg` : `${stem}-edited.mbypkg`;
}

function isSamePath(a, b) {
  if (!a || !b) return false;
  const norm = (p) => String(p).trim().replace(/\//g, "\\").toLowerCase();
  return norm(a) === norm(b);
}

let activeAgentPromptReqId = 0;

export async function openAgentPromptModal({ workspacePath, sourcePkgPath = "", onOpenOrganize } = {}) {
  const modal = document.getElementById("agentPromptModal");
  const codeEl = document.getElementById("agentPromptCode");
  const btnCopy = document.getElementById("btnCopyAgentPrompt");
  const btnOpenOrg = document.getElementById("btnOpenOrganizeFromPrompt");
  const btnDone = document.getElementById("btnDoneAgentPromptModal");
  const btnClose = document.getElementById("btnCloseAgentPromptModal");
  if (!modal || !codeEl) return;

  const reqId = ++activeAgentPromptReqId;
  const closeModal = () => {
    activeAgentPromptReqId++;
    modal.classList.add("hidden");
  };
  codeEl.textContent = "Generating AI agent handoff prompt...";
  modal.classList.remove("hidden");

  btnClose.onclick = closeModal;
  btnDone.onclick = closeModal;
  modal.onclick = (e) => {
    if (e.target === modal) closeModal();
  };
  btnOpenOrg.onclick = () => {
    closeModal();
    onOpenOrganize?.();
  };
  btnCopy.onclick = async () => {
    if (await copyToClipboard(codeEl.textContent || "")) {
      toast("Copied AI handoff prompt.", "ok");
    } else {
      toast("Clipboard unavailable.", "warn");
    }
  };

  try {
    const res = await rpc.call("prime.generate", {
      format: "prompt",
      mode: "liveAgent",
      workspacePath: workspacePath || undefined,
      plainText: false
    });
    if (reqId !== activeAgentPromptReqId || modal.classList.contains("hidden")) return;
    const basePrompt = res?.guide || "No prompt content returned.";
    const pkgNote = sourcePkgPath
      ? `\n\n## Editing Existing .mbypkg Package\n- Source package: \`${sourcePkgPath}\`\n- Re-export & overwrite original package when done:\n  \`mby draft finalize --workspace . --export-target mbypkg --package-out "${sourcePkgPath}" --include-layout --json\`\n`
      : "";
    codeEl.textContent = basePrompt + pkgNote;
  } catch (err) {
    if (reqId !== activeAgentPromptReqId || modal.classList.contains("hidden")) return;
    codeEl.textContent = `Error generating prompt: ${err.message}`;
  }
}

export function renderFinalizeView(hostEl, options = {}) {
  const { defaultTarget = "webApp", originalPackagePath = "", onOpenInViewer } = options;
  let disposed = false;
  let exportTarget = defaultTarget;
  let lastResult = null;
  let busy = false;
  let outDir = "";
  let defaultTheme = appState.theme || "berry";
  let includeAllThemes = true;
  let singleFile = false;
  let verifyWeb = false;
  let pkgPath = "";
  let targetPlatform = "desktop";
  let includeLayout = true;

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
          defaultFileName: deriveEditedPackageFileName(originalPackagePath)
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
        const result = await rpc.call("draft.finalize", {
          workspacePath: appState.activeWorkspaceDir || undefined,
          allowPlaceholders: false,
          exportTarget,
          outputDirectory: exportTarget !== "mbypkg" ? (outDir.trim() || undefined) : undefined,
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
    // Prefer already-built WebApp directory when opening in Viewer (avoids temp unpack+rebuild for 'both').
    const viewerTarget = lastResult?.webAppDirectory || lastResult?.packagePath || lastResult?.workspacePath || "";
    const folderTarget = lastResult?.packagePath || lastResult?.webAppDirectory || lastResult?.workspacePath || "";

    hostEl.innerHTML = `
      <div class="step-centered-grid review-grid">
        <div class="step-hero-row">
          <header class="step-hero">
            <h1 class="step-hero-title">Finalize &amp; Export</h1>
            <p class="step-hero-sub">Configure export options and build your offline WebApp or <code>.mbypkg</code> archive.</p>
          </header>
        </div>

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
                    <input class="input" type="text" id="fin-out-dir" value="${esc(outDir)}" placeholder="Defaults inside active project folder" style="flex:1 1 auto" />
                    <button class="btn btn-h30 btn-ghost" type="button" id="fin-pick-out-dir">Browse</button>
                  </div>
                </label>
              ` : ""}
              ${exportTarget !== "webApp" ? `
                <label class="field field-span2">
                  <span>.mbypkg Save Path (optional)</span>
                  <div class="row gap-6">
                    <input class="input" type="text" id="fin-pkg-path" value="${esc(pkgPath)}" placeholder="Defaults inside active project folder" style="flex:1 1 auto" />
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
              <button class="btn btn-h32 btn-primary btn-finalize" type="button" id="fin-run" ${busy ? "disabled" : ""}>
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
                ${viewerTarget && onOpenInViewer ? `<button class="btn btn-h30 btn-primary" type="button" id="fin-open-viewer">Open in Viewer</button>` : ""}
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

  paint();
  const cleanup = () => {
    disposed = true;
  };
  cleanup.onExternalDraftUpdate = () => {};
  cleanup.onAssetsExternalUpdate = () => {};
  return cleanup;
}
