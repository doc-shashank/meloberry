import { rpc, toast, esc } from "../rpc.js";
import {
  appState,
  setState,
  ensureSchemaCatalog,
  getTopicsForComponentKind,
  getTopicDefinition,
  getTopicIconSvg,
  addNotification
} from "../state.js";
import { hydrateIcons } from "../icons.js";
import { attachDragBoard } from "../drag-board.js";

function isSpecFilled(spec) {
  const mode = String(spec?.content?.mode || "none").toLowerCase();
  if (mode === "rawtext") return Boolean(spec?.content?.rawText?.trim());
  if (mode === "markdownfile") return Boolean(spec?.content?.markdownFilePath?.trim());
  if (mode === "imagefile") return Boolean(spec?.content?.imagePath?.trim());
  return false;
}

function getSpecSnippet(spec) {
  const mode = String(spec?.content?.mode || "none").toLowerCase();
  if (mode === "rawtext") {
    const line = String(spec?.content?.rawText || "").trim().split(/\r?\n/)[0] || "";
    return line.slice(0, 54);
  }
  if (mode === "markdownfile") return spec?.content?.markdownFilePath || "";
  if (mode === "imagefile") return spec?.content?.imagePath || "";
  return "";
}

function positionPopover(popEl, anchorEl) {
  const r = anchorEl.getBoundingClientRect();
  const pw = popEl.offsetWidth || 320;
  const ph = popEl.offsetHeight || 360;
  let left = Math.min(window.innerWidth - pw - 12, Math.max(12, r.left));
  let top = r.bottom + 6;
  if (top + ph > window.innerHeight - 12) {
    top = Math.max(12, r.top - ph - 6);
  }
  popEl.style.left = `${left}px`;
  popEl.style.top = `${top}px`;
}

export function openInputPromptModal({ title, message, placeholder = "", initialValue = "" }) {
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

    const onWindowKeyDown = (e) => {
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopImmediatePropagation();
        cleanup(null);
      }
    };

    const cleanup = (val) => {
      window.removeEventListener("keydown", onWindowKeyDown, true);
      modal.classList.add("hidden");
      btnOk.onclick = null;
      btnCancel.onclick = null;
      modal.onclick = null;
      field.onkeydown = null;
      resolve(val);
    };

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
  let presets = [];
  let presetMenuOpen = false;
  let addNewMenuOpen = false;
  let addSpecQuantity = 1;
  let detachDrag = null;
  let closeActiveModal = null;
  let pendingPaintAfterModal = false;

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
    if (presetMenuOpen || addNewMenuOpen) closedAny = true;
    presetMenuOpen = false;
    addNewMenuOpen = false;
    hostEl.querySelector("#presetDropdownMenu")?.classList.add("hidden");
    hostEl.querySelector("#orgAddNewMenu")?.classList.add("hidden");
    return closedAny;
  };

  const onDocClick = (e) => {
    if (
      !e.target.closest("#addSpecPopover") &&
      !e.target.closest("[data-open-add-spec]") &&
      !e.target.closest("#specInspectorPopover") &&
      !e.target.closest(".org-spec-tile") &&
      !e.target.closest("#presetMenuWrap") &&
      !e.target.closest("#orgAddNewWrap")
    ) {
      closePopovers();
    }
  };
  document.addEventListener("click", onDocClick);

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

  const renderPresetDropdown = () => {
    const menu = hostEl.querySelector("#presetDropdownMenu");
    if (!menu) return;
    if (!presets.length) {
      menu.innerHTML = `<div class="muted" style="padding:8px 10px;">No saved presets yet.</div>`;
      return;
    }
    menu.innerHTML = presets
      .map(
        (p) => `
      <div class="dropdown-item dropdown-item-row" data-preset-row="${esc(p.id)}">
        <button type="button" style="border:none;background:transparent;color:inherit;font:inherit;text-align:left;flex:1 1 auto;cursor:pointer;padding:0;" data-apply-preset="${esc(p.id)}">
          <span>${esc(p.name)}</span>
          ${p.description ? `<small style="display:block">${esc(p.description)}</small>` : ""}
        </button>
        ${!p.isBuiltIn ? `<button type="button" class="preset-del-btn" data-del-preset="${esc(p.id)}" title="Delete preset">&times;</button>` : ""}
      </div>
    `
      )
      .join("");

    for (const btn of menu.querySelectorAll("[data-apply-preset]")) {
      btn.addEventListener("click", async () => {
        closePopovers();
        try {
          const res = await rpc.call("preset.apply", {
            presetIdOrFilePath: btn.dataset.applyPreset,
            workspacePath: appState.activeWorkspaceDir || undefined
          });
          if (res?.draft) setState({ draft: res.draft, lastPulseIds: new Set() }, "preset-applied");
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
          if (!disposed) await loadPresets();
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }
  };

  const mutate = async (params) => {
    try {
      const res = await rpc.call("draft.mutate", {
        workspacePath: appState.activeWorkspaceDir || undefined,
        ...params
      });
      if (res?.draft) {
        setState({ draft: res.draft, lastPulseIds: new Set() }, "draft-mutated");
      }
      if (!disposed) {
        if (closeActiveModal) {
          pendingPaintAfterModal = true;
        } else {
          paint();
        }
      }
      return true;
    } catch (err) {
      toast(err.message, "error");
      if (!disposed) {
        if (closeActiveModal) {
          pendingPaintAfterModal = true;
        } else {
          paint();
        }
      }
      return false;
    }
  };

  const openModalTracked = (compId, specId) => {
    closeActiveModal?.();
    const closeFn = openSpecContentModal(compId, specId, mutate, () => {
      if (closeActiveModal === closeFn) {
        closeActiveModal = null;
      }
      if (!disposed && pendingPaintAfterModal) {
        pendingPaintAfterModal = false;
        paint();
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
    pop.className = `add-spec-popover ${kind === "quiz" ? "kind-quiz" : ""}`;
    pop.innerHTML = `
      <div class="popover-head">
        <strong>+ Add ${kind === "quiz" ? "Question" : "Block"}</strong>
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
          .map(
            (t) => `
          <button type="button" class="add-spec-item" data-pick-topic="${esc(t.topic)}">
            <span class="row gap-8 add-spec-item-left">
              <span class="spec-icon-wrap">${getTopicIconSvg(t.topic)}</span>
              <span>${esc(t.displayName || t.topic)}</span>
            </span>
            <code>${esc(t.topic)}</code>
          </button>
        `
          )
          .join("")}
      </div>
    `;

    pop.classList.remove("hidden");
    positionPopover(pop, anchorBtn);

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
      item.addEventListener("click", () => {
        pop.classList.add("hidden");
        mutate({
          op: "add-spec",
          componentId: compId,
          topic: item.dataset.pickTopic,
          quantity: addSpecQuantity
        });
      });
    }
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
        ${spec.subtype ? `<span class="pill">${esc(spec.subtype)}</span>` : ""}
      </div>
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
      mutate({ op: "rm-spec", componentId: compId, specId });
    });
  };

  const renderComponentCard = (comp, allowMulti, pulseIds) => {
    const kind = String(comp.kind || "article").toLowerCase();
    const specs = Array.isArray(comp.orderedItems) ? comp.orderedItems : [];
    const filledCount = specs.filter(isSpecFilled).length;
    const touched = pulseIds.has(comp.id) ? " agent-touched" : "";

    return `
      <article class="org-comp-card kind-${esc(kind)}${touched}" data-comp-id="${esc(comp.id)}" data-comp-kind="${esc(kind)}">
        <div class="org-comp-header" title="Drag header to reorder card">
          <div class="org-comp-header-left">
            <span class="org-comp-icon" data-icon="ui/${kind === "quiz" ? "quiz" : "article"}"></span>
            <div class="org-comp-meta">
              <span class="org-comp-kind">${kind === "quiz" ? "Quiz" : "Article"}</span>
              <input class="org-comp-title-input" type="text" value="${esc(comp.title || "")}" data-comp-title="${esc(comp.id)}" aria-label="Card title" />
            </div>
          </div>
          <div class="org-comp-header-right">
            <span class="pill ${specs.length > 0 && filledCount === specs.length ? "pill-ok" : ""}">${filledCount}/${specs.length}</span>
            ${allowMulti ? `<button class="org-remove-btn" type="button" data-rm-comp="${esc(comp.id)}" title="Remove card">&times;</button>` : ""}
          </div>
        </div>

        <div class="org-comp-body">
          <div class="org-spec-list" data-spec-list="${esc(comp.id)}">
            ${specs.length === 0 ? `<div class="org-empty-hint">No elements yet. Click <strong>+ Add Spec</strong> below or let an AI agent populate via <code>mby-pc.bat</code>.</div>` : ""}
            ${specs.map((spec) => renderSpecTile(comp.id, spec, pulseIds)).join("")}
          </div>

          <div class="org-card-footer">
            <button class="org-add-spec-btn" type="button" data-open-add-spec="${esc(comp.id)}" data-comp-kind="${esc(kind)}">+ Add Spec</button>
            <span class="muted">${specs.length} item${specs.length === 1 ? "" : "s"}</span>
          </div>
        </div>
      </article>
    `;
  };

  const renderSpecTile = (compId, spec, pulseIds) => {
    const def = getTopicDefinition(spec.topic);
    const label = def?.displayName || spec.topic;
    const filled = isSpecFilled(spec);
    const snippet = getSpecSnippet(spec);
    const touched = pulseIds.has(spec.id) ? " agent-touched" : "";

    return `
      <div class="org-spec-tile${touched}" data-spec-id="${esc(spec.id)}" data-comp-id="${esc(compId)}">
        <div class="org-spec-tile-left">
          <span class="org-spec-tile-icon">${getTopicIconSvg(spec.topic)}</span>
          <div class="org-spec-tile-meta">
            <div class="org-spec-tile-head-row">
              <span class="org-spec-tile-label">${esc(label)} #${spec.instanceNumber ?? 1}</span>
              ${spec.subtype ? `<span class="org-spec-tile-sub">${esc(spec.subtype)}</span>` : ""}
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

  const paint = () => {
    if (disposed) return;
    const currentDraft = appState.draft;
    const isSession = String(currentDraft?.container || "session").toLowerCase() === "session";
    const comps = Array.isArray(currentDraft?.components) ? currentDraft.components : [];
    const pulseIds = appState.lastPulseIds || new Set();

    hostEl.innerHTML = `
      <div class="organize-stage">
        <div class="step-hero-row">
          <header class="step-hero">
            <h1 class="step-hero-title">Decide the organization</h1>
            <p class="step-hero-sub">Arrange articles and quizzes horizontally, organize vertical specs inside each card, or apply reusable presets.</p>
          </header>

          <div class="org-toolbar">
            ${onBack ? `<button class="btn btn-h30 btn-ghost" type="button" id="org-back">Back</button>` : ""}
            <button class="btn btn-h30 btn-ghost" type="button" id="org-reload">Reload</button>

            <div class="menu-wrap" id="presetMenuWrap">
              <button class="btn btn-h30 btn-ghost" type="button" id="btnPresetDropdown">
                <span>Preset</span>
                <span>&#9662;</span>
              </button>
              <div id="presetDropdownMenu" class="dropdown-menu ${presetMenuOpen ? "" : "hidden"}"></div>
            </div>

            <button class="btn btn-h30 btn-ghost" type="button" id="btnSavePreset">
              <span class="icon-slot" data-icon="ui/save"></span>
              <span>Save</span>
            </button>

            ${isSession ? `
              <div class="menu-wrap" id="orgAddNewWrap">
                <button class="btn btn-h30 btn-primary" type="button" id="btnOrgAddNew">Add New &#9662;</button>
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

            <button class="btn btn-h30 btn-primary" type="button" id="org-next-finalize">Finalize &rarr;</button>
          </div>
        </div>

        <div class="org-canvas-track ${comps.length <= 2 ? "org-track-centered" : ""}" id="org-board">
          ${comps.map((comp) => renderComponentCard(comp, isSession, pulseIds)).join("")}
          ${isSession ? `
            <div class="org-add-comp-slot" id="org-add-slot" role="button" tabindex="0">
              <span class="spec-icon-wrap" data-icon="ui/article"></span>
              <strong>+ Add Article or Quiz</strong>
              <span class="org-add-comp-hint">Click to add an Article card, or use Add New above for Quiz.</span>
            </div>
          ` : ""}
        </div>
      </div>
    `;

    hydrateIcons(hostEl);
    renderPresetDropdown();
    bindEvents();
  };

  const bindEvents = () => {
    detachDrag?.();
    const board = hostEl.querySelector("#org-board");
    detachDrag = attachDragBoard(board, {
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
    });

    const addArticle = () => {
      const count = (appState.draft?.components || []).filter((c) => String(c.kind).toLowerCase() === "article").length;
      mutate({ op: "add-comp", componentKind: "article", title: `Article ${count + 1}` });
    };
    const addQuiz = () => {
      const count = (appState.draft?.components || []).filter((c) => String(c.kind).toLowerCase() === "quiz").length;
      mutate({ op: "add-comp", componentKind: "quiz", title: `Quiz ${count + 1}` });
    };

    hostEl.querySelector("#org-back")?.addEventListener("click", () => onBack?.());
    hostEl.querySelector("#org-next-finalize")?.addEventListener("click", () => onContinueToFinalize?.());
    hostEl.querySelector("#org-reload")?.addEventListener("click", async () => {
      try {
        const res = await rpc.call("draft.get", { workspacePath: appState.activeWorkspaceDir || undefined });
        const nextDraft = res?.draft || null;
        if (nextDraft) setState({ draft: nextDraft, lastPulseIds: new Set() }, "draft-reloaded");
        if (!disposed) paint();
      } catch (err) {
        toast(err.message, "error");
      }
    });

    hostEl.querySelector("#btnPresetDropdown")?.addEventListener("click", async (e) => {
      e.stopPropagation();
      presetMenuOpen = !presetMenuOpen;
      addNewMenuOpen = false;
      hostEl.querySelector("#orgAddNewMenu")?.classList.add("hidden");
      hostEl.querySelector("#presetDropdownMenu")?.classList.toggle("hidden", !presetMenuOpen);
      if (presetMenuOpen) await loadPresets();
    });

    hostEl.querySelector("#btnSavePreset")?.addEventListener("click", async () => {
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
        name,
        description: currentDraft.description || `${sanitizedComponents.length} component(s)`,
        container: currentDraft.container || "session",
        components: sanitizedComponents
      };

      try {
        await rpc.call("preset.save", { preset: presetObj });
        toast(`Saved preset '${name}'.`, "ok");
        await loadPresets();
      } catch (err) {
        toast(err.message, "error");
      }
    });

    hostEl.querySelector("#btnOrgAddNew")?.addEventListener("click", (e) => {
      e.stopPropagation();
      addNewMenuOpen = !addNewMenuOpen;
      presetMenuOpen = false;
      hostEl.querySelector("#presetDropdownMenu")?.classList.add("hidden");
      hostEl.querySelector("#orgAddNewMenu")?.classList.toggle("hidden", !addNewMenuOpen);
    });

    hostEl.querySelector("#optOrgAddArticle")?.addEventListener("click", () => {
      addNewMenuOpen = false;
      addArticle();
    });
    hostEl.querySelector("#optOrgAddQuiz")?.addEventListener("click", () => {
      addNewMenuOpen = false;
      addQuiz();
    });
    hostEl.querySelector("#org-add-slot")?.addEventListener("click", addArticle);
    hostEl.querySelector("#org-add-slot")?.addEventListener("keydown", (e) => {
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        addArticle();
      }
    });

    for (const input of hostEl.querySelectorAll("[data-comp-title]")) {
      input.addEventListener("change", () => {
        const compId = input.dataset.compTitle;
        const nextTitle = input.value.trim();
        if (nextTitle) mutate({ op: "rename-comp", componentId: compId, title: nextTitle });
      });
    }

    for (const btn of hostEl.querySelectorAll("[data-rm-comp]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        mutate({ op: "rm-comp", componentId: btn.dataset.rmComp });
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
        mutate({ op: "rm-spec", componentId: btn.dataset.compId, specId: btn.dataset.rmSpec });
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
    document.removeEventListener("click", onDocClick);
    closePopovers();
    closeActiveModal?.();
    closeActiveModal = null;
  };
  cleanup.onExternalDraftUpdate = () => {
    if (disposed) return;
    if (closeActiveModal) {
      // Avoid tearing down the board behind an open Spec Content modal; repaint once closed.
      pendingPaintAfterModal = true;
      return;
    }
    paint();
  };
  cleanup.onEscape = () => closePopovers();
  return cleanup;
}

function openSpecContentModal(compId, specId, mutate, onClosed) {
  const modal = document.getElementById("specContentModal");
  if (!modal) return null;

  let activeCompId = compId;
  let activeSpecId = specId;
  let selectedModes = new Set();
  let currentMode = "rawText";
  let syntaxOpen = false;
  let imagePreviewReqId = 0;
  let melomgReqId = 0;
  let saving = false;
  let closed = false;

  const isHigherModalOpen = () => {
    for (const id of ["inputPromptModal", "settingsModal", "inspectAgentsModal"]) {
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

  const syncModePanes = () => {
    for (const btn of modal.querySelectorAll("#specContentModeTabs .seg-btn")) {
      btn.classList.toggle("active", btn.dataset.specContentMode === currentMode);
    }
    modal.querySelector("#specContentRawPane").classList.toggle("hidden", currentMode !== "rawText");
    modal.querySelector("#specContentFilePane").classList.toggle("hidden", currentMode !== "markdownFile");
    modal.querySelector("#specContentImagePane").classList.toggle("hidden", currentMode !== "imageFile");
    modal.querySelector("#specMelomgDetails").classList.toggle("hidden", currentMode !== "imageFile");
  };

  const hydrate = () => {
    melomgReqId++;
    const { comp, specs, idx, spec } = getContext();
    if (!comp || !spec) {
      close();
      return;
    }
    const def = getTopicDefinition(spec.topic);
    const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];
    selectedModes = new Set(Array.isArray(spec.modes) ? spec.modes : []);
    const rawMode = String(spec?.content?.mode || "");
    currentMode = !rawMode || rawMode === "none"
      ? (spec.topic === "image" ? "imageFile" : "rawText")
      : rawMode;
    if (!["rawText", "markdownFile", "imageFile", "none"].includes(currentMode)) currentMode = "rawText";

    modal.querySelector("#specModalCounter").textContent = `${idx + 1}/${specs.length}`;
    modal.querySelector("#btnSpecModalPrev").disabled = idx <= 0;
    modal.querySelector("#btnSpecModalNext").disabled = idx >= specs.length - 1;
    modal.querySelector("#specContentModalTitle").textContent = `${def?.displayName || spec.topic} #${spec.instanceNumber ?? 1}`;
    modal.querySelector("#specContentTopicBadge").textContent = spec.topic;
    modal.querySelector("#specModalSubtype").value = spec.subtype || "";

    const modeGroupsEl = modal.querySelector("#specModalModeGroups");
    if (modeGroups.length) {
      modeGroupsEl.classList.remove("hidden");
      modeGroupsEl.innerHTML = modeGroups
        .map(
          (grp, gIdx) => `
        <div class="row gap-6 wrap" data-mode-group="${gIdx}">
          <span class="mode-group-label">${esc(grp.label || grp.fieldName || "Options")}:</span>
          ${(grp.options || [])
            .map(
              (opt) => `
            <button type="button" class="mode-chip ${selectedModes.has(opt.key) ? "active" : ""}" data-modal-mode-key="${esc(opt.key)}" data-group-idx="${gIdx}">
              ${esc(opt.label || opt.key)}
            </button>
          `
            )
            .join("")}
        </div>
      `
        )
        .join("");

      for (const chip of modeGroupsEl.querySelectorAll("[data-modal-mode-key]")) {
        chip.addEventListener("click", () => {
          const key = chip.dataset.modalModeKey;
          const gIdx = Number(chip.dataset.groupIdx);
          const grp = modeGroups[gIdx];
          if (grp?.multiSelect) {
            if (selectedModes.has(key)) selectedModes.delete(key);
            else selectedModes.add(key);
          } else {
            const had = selectedModes.has(key);
            for (const o of grp?.options || []) selectedModes.delete(o.key);
            if (!had) selectedModes.add(key);
          }
          for (const sib of modeGroupsEl.querySelectorAll(`[data-group-idx="${gIdx}"]`)) {
            sib.classList.toggle("active", selectedModes.has(sib.dataset.modalModeKey));
          }
        });
      }
    } else {
      modeGroupsEl.classList.add("hidden");
      modeGroupsEl.innerHTML = "";
    }

    const hintBtn = modal.querySelector("#btnToggleSpecSyntax");
    const hintPre = modal.querySelector("#specContentSyntaxHint");
    if (def?.markdownHint) {
      hintBtn.classList.remove("hidden");
      hintBtn.setAttribute("aria-expanded", String(syntaxOpen));
      hintPre.textContent = def.markdownHint;
      hintPre.classList.toggle("hidden", !syntaxOpen);
    } else {
      hintBtn.classList.add("hidden");
      hintBtn.setAttribute("aria-expanded", "false");
      hintPre.classList.add("hidden");
    }

    modal.querySelector("#specContentRawInput").value = spec?.content?.rawText || "";
    modal.querySelector("#specContentFilePath").value = spec?.content?.markdownFilePath || "";
    modal.querySelector("#specContentImagePath").value = spec?.content?.imagePath || "";
    modal.querySelector("#specContentImageCaption").value = spec?.content?.caption || "";
    modal.querySelector("#specContentImageAlt").value = spec?.content?.altText || "";

    modal.querySelector("#specMelomgMissing").classList.toggle("hidden", appState.melomgAvailable);
    modal.querySelector("#specMelomgControls").classList.toggle("hidden", !appState.melomgAvailable);
    modal.querySelector("#specMelomgStatus").textContent = appState.melomgAvailable ? "Ready" : "Not detected";

    const melomgDetails = modal.querySelector("#specMelomgDetails");
    if (melomgDetails) melomgDetails.open = false;
    const melomgQueryEl = modal.querySelector("#specMelomgQuery");
    if (melomgQueryEl) melomgQueryEl.value = "";
    const melomgDpiEl = modal.querySelector("#specMelomgDpi");
    if (melomgDpiEl) melomgDpiEl.value = "220";
    const melomgMaskEl = modal.querySelector("#specMelomgMaskAll");
    if (melomgMaskEl) melomgMaskEl.checked = false;
    const melomgBtn = modal.querySelector("#btnSpecMelomgExtract");
    if (melomgBtn) {
      melomgBtn.disabled = false;
      melomgBtn.textContent = "Extract";
    }

    clearMelomgPreview();
    syncModePanes();
    void syncImagePreview();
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
      const nextSubtype = modal.querySelector("#specModalSubtype").value.trim();
      const prevModes = Array.isArray(spec.modes) ? spec.modes : [];
      const nextModes = Array.from(selectedModes);
      const modesChanged = prevModes.length !== nextModes.length || prevModes.some((m, i) => m !== nextModes[i]);

      if (nextSubtype !== (spec.subtype || "") || modesChanged) {
        const updated = await mutate({
          op: "update-spec",
          componentId: activeCompId,
          specId: activeSpecId,
          subtype: nextSubtype,
          modes: nextModes
        });
        if (!updated) return false;
      }

      const rawText = modal.querySelector("#specContentRawInput").value;
      const mdPath = modal.querySelector("#specContentFilePath").value.trim();
      const imgPath = modal.querySelector("#specContentImagePath").value.trim();
      const caption = modal.querySelector("#specContentImageCaption").value.trim();
      const altText = modal.querySelector("#specContentImageAlt").value.trim();

      let effectiveMode = currentMode;
      if (effectiveMode === "imageFile" && !imgPath) {
        effectiveMode = "none";
      } else if (effectiveMode === "markdownFile" && !mdPath) {
        effectiveMode = "none";
      }

      return await mutate({
        op: "set-content",
        componentId: activeCompId,
        specId: activeSpecId,
        contentMode: effectiveMode,
        rawText: effectiveMode === "rawText" ? rawText : undefined,
        markdownFilePath: effectiveMode === "markdownFile" ? mdPath : undefined,
        imagePath: effectiveMode === "imageFile" ? imgPath : undefined,
        caption: effectiveMode === "imageFile" ? caption : undefined,
        altText: effectiveMode === "imageFile" ? altText : undefined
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
    window.removeEventListener("keydown", onKeyDown);
    imagePreviewReqId++;
    melomgReqId++;
    clearMelomgPreview();
    modal.classList.add("hidden");
    onClosed?.();
  };

  window.addEventListener("keydown", onKeyDown);

  for (const tab of modal.querySelectorAll("#specContentModeTabs .seg-btn")) {
    tab.onclick = () => {
      currentMode = tab.dataset.specContentMode;
      syncModePanes();
    };
  }

  modal.querySelector("#btnToggleSpecSyntax").onclick = () => {
    syntaxOpen = !syntaxOpen;
    modal.querySelector("#btnToggleSpecSyntax")?.setAttribute("aria-expanded", String(syntaxOpen));
    modal.querySelector("#specContentSyntaxHint").classList.toggle("hidden", !syntaxOpen);
  };

  modal.querySelector("#btnInsertSpecStarter").onclick = () => {
    const { spec } = getContext();
    const def = getTopicDefinition(spec?.topic);
    if (def?.markdownStarter) {
      currentMode = "rawText";
      syncModePanes();
      modal.querySelector("#specContentRawInput").value = def.markdownStarter;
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
      void syncImagePreview();
    } catch (err) {
      toast(err.message, "error");
    }
  };

  modal.querySelector("#btnClearSpecImageFile").onclick = () => {
    modal.querySelector("#specContentImagePath").value = "";
    void syncImagePreview();
  };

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
    if (!pdfPath) {
      toast("Choose a PDF file first.", "warn");
      return;
    }
    const reqId = ++melomgReqId;
    const targetSpecId = activeSpecId;
    const btn = modal.querySelector("#btnSpecMelomgExtract");
    btn.disabled = true;
    btn.textContent = "Extracting...";
    try {
      const ingest = await rpc.call("melomg.pdf.ingest", { pdfPath });
      if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
      const outDir = appState.activeWorkspaceDir ? `${appState.activeWorkspaceDir}\\assets` : undefined;
      const extracted = await rpc.call("melomg.pdf.extract", {
        target: ingest?.documentId || pdfPath,
        selectors: query ? [query] : undefined,
        outputDirectory: outDir,
        format: "png",
        dpi,
        obfuscateAllLabels: maskAll
      });
      if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
      const first = Array.isArray(extracted) ? extracted[0] : null;
      if (first?.imagePath) {
        const attachedPath = toWorkspaceRelativeIfInside(first.imagePath) || first.imagePath;
        modal.querySelector("#specContentImagePath").value = attachedPath;
        void syncImagePreview();
        const mapped = await rpc.call("shell.assets.map", { filePath: first.imagePath });
        if (closed || reqId !== melomgReqId || activeSpecId !== targetSpecId) return;
        if (mapped?.url) {
          modal.querySelector("#specMelomgPreviewWrap").classList.remove("hidden");
          modal.querySelector("#specMelomgPreviewImg").src = mapped.url;
          modal.querySelector("#specMelomgPreviewPath").textContent = attachedPath;
          modal.querySelector("#specMelomgPreviewMeta").textContent = `${first.figureNumber || first.figureId || "Figure"}`;
        }
        toast("Figure extracted and attached.", "ok");
      } else {
        toast("No figures matched the query.", "warn");
      }
    } catch (err) {
      if (!closed && reqId === melomgReqId && activeSpecId === targetSpecId) {
        toast(err.message, "error");
      }
    } finally {
      if (!closed && reqId === melomgReqId) {
        btn.disabled = false;
        btn.textContent = "Extract";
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
  modal.classList.remove("hidden");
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

export function renderFinalizeView(hostEl, options = {}) {
  const { defaultTarget = "webApp", originalPackagePath = "", onBack, onOpenInViewer } = options;
  let disposed = false;
  let activeTab = "direct";
  let exportTarget = defaultTarget;
  let readiness = null;
  let lastResult = null;
  let busy = false;
  let allowPlaceholders = null;
  let outDir = "";
  let includeAllThemes = true;
  let verifyWeb = false;
  let pkgPath = "";
  let targetPlatform = "desktop";
  let includeLayout = true;
  let aiMode = "live";
  let aiPreviewText = "";
  let aiBusy = false;
  let readinessReqId = 0;
  let aiReqId = 0;

  const captureFormValues = () => {
    const phEl = hostEl.querySelector("#fin-allow-placeholders");
    if (phEl) allowPlaceholders = phEl.checked;
    const outEl = hostEl.querySelector("#fin-out-dir");
    if (outEl) outDir = outEl.value;
    const themesEl = hostEl.querySelector("#fin-all-themes");
    if (themesEl) includeAllThemes = themesEl.checked;
    const verifyEl = hostEl.querySelector("#fin-verify");
    if (verifyEl) verifyWeb = verifyEl.checked;
    const pkgEl = hostEl.querySelector("#fin-pkg-path");
    if (pkgEl) pkgPath = pkgEl.value;
    const platEl = hostEl.querySelector("#fin-platform");
    if (platEl) targetPlatform = platEl.value;
    const layEl = hostEl.querySelector("#fin-layout");
    if (layEl) includeLayout = layEl.checked;
  };

  const loadReadiness = async () => {
    const reqId = ++readinessReqId;
    try {
      const nextReadiness = await rpc.call("draft.readiness", {
        workspacePath: appState.activeWorkspaceDir || undefined
      });
      if (disposed || reqId !== readinessReqId) return;
      readiness = nextReadiness;
      if (allowPlaceholders === null) {
        allowPlaceholders = (readiness?.missingSpecs ?? 0) > 0;
      }
    } catch (err) {
      if (disposed || reqId !== readinessReqId) return;
      toast(err.message, "error");
    }
    if (!disposed) {
      captureFormValues();
      paint();
    }
  };

  const generateAiPrime = async () => {
    const reqId = ++aiReqId;
    aiBusy = true;
    paint();
    try {
      const container = appState.draft?.container || "session";
      const res = await rpc.call("prime.generate", {
        container,
        format: "prompt",
        mode: aiMode === "live" ? "liveAgent" : "classicPrompt",
        cliPrefix: aiMode === "live" ? ".\\mby-pc.bat" : "mby",
        workspacePath: appState.activeWorkspaceDir || undefined,
        wrapperShim: aiMode === "live",
        plainText: true
      });
      if (disposed || reqId !== aiReqId) return;
      aiPreviewText = res?.plainText || res?.guide || JSON.stringify(res, null, 2);
    } catch (err) {
      if (disposed || reqId !== aiReqId) return;
      toast(err.message, "error");
    } finally {
      if (!disposed && reqId === aiReqId) {
        aiBusy = false;
        paint();
      }
    }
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

  const paint = () => {
    if (disposed) return;
    const comps = readiness?.components || [];
    const missing = readiness?.missingSpecs ?? 0;
    const placeholdersChecked = allowPlaceholders ?? (missing > 0);
    // Prefer already-built WebApp directory when opening in Viewer (avoids temp unpack+rebuild for 'both').
    const viewerTarget = lastResult?.webAppDirectory || lastResult?.packagePath || lastResult?.workspacePath || "";
    const folderTarget = lastResult?.packagePath || lastResult?.webAppDirectory || lastResult?.workspacePath || "";

    hostEl.innerHTML = `
      <div class="step-centered-grid review-grid">
        <div class="step-hero-row">
          <header class="step-hero">
            <h1 class="step-hero-title">Finalize &amp; Build</h1>
            <p class="step-hero-sub">Verify readiness and export your offline WebApp or <code>.mbypkg</code>, or hand off to an AI agent.</p>
          </header>
          <div class="row gap-8">
            ${onBack ? `<button class="btn btn-h30 btn-ghost" type="button" id="fin-back">Back</button>` : ""}
            <div class="segmented segmented-inline" role="tablist">
              <button class="seg-btn ${activeTab === "direct" ? "active" : ""}" type="button" data-fin-tab="direct">Build Directly</button>
              <button class="seg-btn ${activeTab === "ai" ? "active" : ""}" type="button" data-fin-tab="ai">Hand Off to AI</button>
            </div>
          </div>
        </div>

        ${activeTab === "direct" ? `
          <section class="card review-actions-bar">
            <div class="row gap-8 wrap">
              <div class="segmented segmented-inline">
                <button class="seg-btn ${exportTarget === "webApp" ? "active" : ""}" type="button" data-fin-target="webApp">WebApp</button>
                <button class="seg-btn ${exportTarget === "mbypkg" ? "active" : ""}" type="button" data-fin-target="mbypkg">.mbypkg</button>
                <button class="seg-btn ${exportTarget === "both" ? "active" : ""}" type="button" data-fin-target="both">Both</button>
              </div>
              <label class="check-label"><input type="checkbox" id="fin-allow-placeholders" ${placeholdersChecked ? "checked" : ""} /> Allow Placeholders</label>
            </div>
            <div class="row gap-8">
              <button class="btn btn-h30 btn-ghost" type="button" id="fin-refresh">Re-check</button>
              <button class="btn btn-h32 btn-primary btn-finalize" type="button" id="fin-run" ${busy ? "disabled" : ""}>
                ${busy ? "Finalizing..." : "Finalize & Export"}
              </button>
            </div>
          </section>

          <section class="card preview-card review-preview-card">
            <div class="card-head">
              <h3>Readiness &amp; Export Options</h3>
              <span class="pill ${readiness?.isReady ? "pill-ok" : "pill-warn"}">
                ${readiness ? `${readiness.filledSpecs}/${readiness.totalSpecs} specs filled` : "Checking..."}
              </span>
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

              ${comps.map((c) => `
                <div class="readiness-comp-group">
                  <div class="readiness-comp-head">
                    <strong>${esc(c.title)} <span class="muted">(${esc(c.kind)})</span></strong>
                    <span class="pill ${c.isReady ? "pill-ok" : "pill-warn"}">${c.filledSpecs}/${c.totalSpecs}</span>
                  </div>
                </div>
              `).join("")}

              ${lastResult ? `
                <div class="readiness-comp-group" style="padding:10px 12px;">
                  <div class="row-between wrap gap-8">
                    <div class="row gap-6 wrap">${renderResultBadges(lastResult)}</div>
                    <div class="row gap-8">
                      ${viewerTarget && onOpenInViewer ? `<button class="btn btn-h30 btn-primary" type="button" id="fin-open-viewer">Open in Viewer</button>` : ""}
                      ${folderTarget ? `<button class="btn btn-h30 btn-ghost" type="button" id="fin-open-folder">Open Folder</button>` : ""}
                    </div>
                  </div>
                  ${lastResult.webAppDirectory ? `<div class="muted mt-8">WebApp: <code>${esc(lastResult.webAppDirectory)}</code></div>` : ""}
                  ${lastResult.packagePath ? `<div class="muted mt-8">Package: <code>${esc(lastResult.packagePath)}</code></div>` : ""}
                </div>
              ` : ""}
            </div>
          </section>
        ` : `
          <section class="card review-actions-bar">
            <div class="row gap-8 wrap">
              <div class="segmented segmented-inline">
                <button class="seg-btn ${aiMode === "live" ? "active" : ""}" type="button" data-ai-mode="live">Live Agent (mby-pc.bat)</button>
                <button class="seg-btn ${aiMode === "oneshot" ? "active" : ""}" type="button" data-ai-mode="oneshot">One-Shot Prompt</button>
              </div>
              <button class="btn btn-h30 btn-ghost" type="button" id="fin-ai-refresh" ${aiBusy ? "disabled" : ""}>
                ${aiBusy ? "Generating..." : "Refresh Prompt"}
              </button>
            </div>
            <div class="row gap-8">
              <button class="btn btn-h30 btn-ghost" type="button" id="fin-ai-save">Save .md</button>
              <button class="btn btn-h32 btn-primary" type="button" id="fin-ai-copy">Copy Handoff Prompt</button>
            </div>
          </section>

          <section class="card preview-card review-preview-card">
            <div class="live-handoff-banner">
              <strong>Live Sync:</strong> AI agents running <code>.\\mby-pc.bat</code> in your workspace update the Organize board automatically in real time.
            </div>
            <pre class="prompt-preview review-preview-box">${esc(aiPreviewText || "Click Refresh Prompt to generate the AI handoff instructions.")}</pre>
          </section>
        `}
      </div>
    `;

    hostEl.querySelector("#fin-back")?.addEventListener("click", () => onBack?.());
    for (const tab of hostEl.querySelectorAll("[data-fin-tab]")) {
      tab.addEventListener("click", () => {
        captureFormValues();
        activeTab = tab.dataset.finTab;
        if (activeTab === "ai" && !aiPreviewText) {
          generateAiPrime();
        } else {
          paint();
        }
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

    hostEl.querySelector("#fin-refresh")?.addEventListener("click", loadReadiness);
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
          allowPlaceholders: Boolean(allowPlaceholders),
          exportTarget,
          outputDirectory: exportTarget !== "mbypkg" ? (outDir.trim() || undefined) : undefined,
          includeAllThemes,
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

    for (const btn of hostEl.querySelectorAll("[data-ai-mode]")) {
      btn.addEventListener("click", () => {
        aiMode = btn.dataset.aiMode;
        generateAiPrime();
      });
    }

    hostEl.querySelector("#fin-ai-refresh")?.addEventListener("click", generateAiPrime);
    hostEl.querySelector("#fin-ai-copy")?.addEventListener("click", async () => {
      if (!aiPreviewText) return;
      try {
        await navigator.clipboard.writeText(aiPreviewText);
        toast("Copied handoff prompt.", "ok");
      } catch {
        toast("Clipboard unavailable.", "warn");
      }
    });
    hostEl.querySelector("#fin-ai-save")?.addEventListener("click", async () => {
      if (!aiPreviewText) return;
      try {
        const saved = await rpc.call("prime.generate", {
          container: appState.draft?.container || "session",
          format: "prompt",
          mode: aiMode === "live" ? "liveAgent" : "classicPrompt",
          cliPrefix: aiMode === "live" ? ".\\mby-pc.bat" : "mby",
          workspacePath: appState.activeWorkspaceDir || undefined,
          outputFilePath: appState.activeWorkspaceDir ? `${appState.activeWorkspaceDir}\\HANDOFF.md` : "HANDOFF.md",
          wrapperShim: aiMode === "live",
          plainText: false
        });
        toast(`Saved ${saved?.writtenPath || "HANDOFF.md"}.`, "ok");
      } catch (err) {
        toast(err.message, "error");
      }
    });
  };

  loadReadiness();
  const cleanup = () => {
    disposed = true;
    readinessReqId++;
    aiReqId++;
  };
  cleanup.onExternalDraftUpdate = () => {
    if (!disposed) void loadReadiness();
  };
  return cleanup;
}
