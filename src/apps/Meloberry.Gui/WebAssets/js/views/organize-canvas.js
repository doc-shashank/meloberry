import { rpc, toast, esc } from "../rpc.js";
import { appState, subscribe, getTopicDefinition } from "../state.js";
import { hydrateIcons } from "../icons.js";
import { supportsGuidedForm, parseSpecToForm, renderSpecGuidedForm } from "./spec-form-editor.js";

export function createOrganizeCanvasController(hostEl, {
  getDraft,
  mutate,
  onOpenFullEditor,
  onInsertStarter,
  onAddComponent,
  onOpenAddSpec,
  onRenameComponent,
  onRemoveComponent
}) {
  let disposed = false;
  let activeComponentId = "";
  let activeQuestionSpecId = "";
  let canvasMode = "edit"; // "edit" | "interact"
  let selectedSpec = null; // { compId, specId }
  let addSlideMenuOpen = false;
  let renameCompId = "";
  let hoverActionsTimer = null;
  let loadSeq = 0;

  const getActiveComponents = () => {
    const draft = getDraft();
    const comps = draft?.components || [];
    if (draft?.container === "session") return comps;
    return comps.slice(0, 1);
  };

  const resolveActive = () => {
    const comps = getActiveComponents();
    let comp = comps.find((c) => c.id === activeComponentId) || comps[0] || null;
    activeComponentId = comp?.id || "";
    if (comp?.kind === "quiz") {
      const specs = comp.orderedItems || comp.specs || [];
      const q = specs.find((s) => s.id === activeQuestionSpecId) || specs[0] || null;
      activeQuestionSpecId = q?.id || "";
    } else {
      activeQuestionSpecId = "";
    }
    return { comps, comp };
  };

  const getTopicSelection = (comp, topic) => {
    const t = String(topic || "").toLowerCase();
    return (comp?.selections || []).find((s) => String(s?.topic || "").toLowerCase() === t) || null;
  };

  const postToFrame = (msg) => {
    const frame = hostEl.querySelector("#orgCanvasFrame");
    try {
      frame?.contentWindow?.postMessage(msg, "*");
    } catch {
      // Ignore if iframe is not ready
    }
  };

  const hideHoverActions = () => {
    clearTimeout(hoverActionsTimer);
    hoverActionsTimer = null;
    hostEl.querySelector("#orgCanvasRailActions")?.classList.add("hidden");
  };

  const scheduleHideHoverActions = () => {
    clearTimeout(hoverActionsTimer);
    hoverActionsTimer = setTimeout(() => {
      hostEl.querySelector("#orgCanvasRailActions")?.classList.add("hidden");
    }, 140);
  };

  const showHoverActionsForActive = (btnEl, comp, isSession) => {
    const bar = hostEl.querySelector("#orgCanvasRailActions");
    if (!bar || !btnEl || !comp) return;
    clearTimeout(hoverActionsTimer);
    hoverActionsTimer = null;

    const addSpecLabel = comp.kind === "quiz" ? "Add Question" : "Add Block";
    bar.innerHTML = `
      <button type="button" class="cv-rail-action-icon" data-cv-add-spec="${esc(comp.id)}" title="${esc(addSpecLabel)}" aria-label="${esc(addSpecLabel)}">
        <span class="icon-slot" data-icon="ui/add-block"></span>
      </button>
      <button type="button" class="cv-rail-action-icon" data-cv-rename="${esc(comp.id)}" title="Rename" aria-label="Rename ${esc(comp.title || "")}">
        <span class="icon-slot" data-icon="ui/pencil"></span>
      </button>
      ${isSession ? `
        <button type="button" class="cv-rail-action-icon danger" data-cv-delete="${esc(comp.id)}" title="Delete" aria-label="Delete ${esc(comp.title || "")}">
          <span class="icon-slot" data-icon="ui/trash"></span>
        </button>
      ` : ""}
    `;
    hydrateIcons(bar);
    bar.classList.remove("hidden");

    const r = btnEl.getBoundingClientRect();
    const bw = bar.offsetWidth || 104;
    const bh = bar.offsetHeight || 38;
    const left = Math.max(12, r.left - bw - 8);
    const top = Math.max(52, Math.min(r.top + (r.height - bh) / 2, window.innerHeight - bh - 12));
    bar.style.left = `${Math.round(left)}px`;
    bar.style.top = `${Math.round(top)}px`;

    bar.querySelector("[data-cv-add-spec]")?.addEventListener("click", (e) => {
      e.stopPropagation();
      hideHoverActions();
      closePopover();
      closeRenamePopover();
      closeAddSlideMenu();
      onOpenAddSpec?.(btnEl, comp.id, comp.kind);
    });
    bar.querySelector("[data-cv-rename]")?.addEventListener("click", (e) => {
      e.stopPropagation();
      hideHoverActions();
      openRenamePopover(comp, btnEl);
    });
    bar.querySelector("[data-cv-delete]")?.addEventListener("click", (e) => {
      e.stopPropagation();
      hideHoverActions();
      closePopover();
      closeRenamePopover();
      onRemoveComponent?.(comp.id);
    });
  };

  const closeAddSlideMenu = () => {
    if (!addSlideMenuOpen) return false;
    addSlideMenuOpen = false;
    hostEl.querySelector("#cvAddSlideMenu")?.classList.add("hidden");
    return true;
  };

  const closePopover = () => {
    const wasOpen = Boolean(selectedSpec);
    selectedSpec = null;
    const pop = hostEl.querySelector("#orgCanvasPopover");
    if (pop) pop.classList.add("hidden");
    postToFrame({ type: "mby-canvas-highlight", specId: null });
    return wasOpen;
  };

  const closeRenamePopover = () => {
    if (!renameCompId) return false;
    renameCompId = "";
    hostEl.querySelector("#orgCanvasRenamePopover")?.classList.add("hidden");
    return true;
  };

  const positionPopoverNearCursor = (pop, frame, clientX, clientY, iframeRect) => {
    const fRect = frame.getBoundingClientRect();
    const margin = 12;
    const topSafe = 54;
    const pw = Math.min(pop.offsetWidth || 380, window.innerWidth - margin * 2);
    const ph = Math.min(pop.offsetHeight || 260, window.innerHeight - topSafe - margin);

    const hasCursor = typeof clientX === "number" && typeof clientY === "number";
    const vx = hasCursor ? fRect.left + clientX : fRect.left + (iframeRect?.right ?? 260);
    const vy = hasCursor ? fRect.top + clientY : fRect.top + (iframeRect?.top ?? 80);

    // Prefer right of cursor; flip left if it would overflow right edge; otherwise center & clamp.
    let left = vx + 16;
    if (left + pw > window.innerWidth - margin) {
      left = vx - pw - 16;
    }
    left = Math.max(margin, Math.min(left, window.innerWidth - pw - margin));

    // Prefer slightly above/aligned with cursor; clamp cleanly within viewport height.
    let top = vy - 28;
    if (top + ph > window.innerHeight - margin) {
      top = window.innerHeight - ph - margin;
    }
    top = Math.max(topSafe, top);

    pop.style.left = `${Math.round(left)}px`;
    pop.style.top = `${Math.round(top)}px`;
  };

  const openPopover = (compId, specId, iframeRect, clientX, clientY) => {
    const draft = getDraft();
    const comp = (draft?.components || []).find((c) => c.id === compId);
    const items = comp?.orderedItems || comp?.specs || [];
    const spec = items.find((s) => s.id === specId);
    if (!comp || !spec) return;

    closeAddSlideMenu();
    closeRenamePopover();
    selectedSpec = { compId, specId };
    postToFrame({ type: "mby-canvas-highlight", specId });

    const pop = hostEl.querySelector("#orgCanvasPopover");
    const frame = hostEl.querySelector("#orgCanvasFrame");
    if (!pop || !frame) return;

    const def = getTopicDefinition(spec.topic);
    const topicLower = String(spec.topic || "").toLowerCase();
    const mode = String(spec.content?.mode || "none").toLowerCase();
    const isLinkedMd = mode === "markdownfile";
    const isImageTopic = topicLower === "image";
    const supportsImg = isImageTopic || Boolean(def?.supportsImage);
    const isImageFile = mode === "imagefile";
    let rawText = (mode === "rawtext" || isImageFile) ? (spec.content?.rawText || "") : "";
    let imagePath = isImageFile ? (spec.content?.imagePath || "") : "";
    let caption = isImageFile ? (spec.content?.caption || "") : "";
    let altText = isImageFile ? (spec.content?.altText || "") : "";
    const linkedMdPath = isLinkedMd ? (spec.content?.markdownFilePath || "") : "";

    const specIdx = items.findIndex((s) => s.id === specId);
    const totalSpecs = items.length;
    const sel = getTopicSelection(comp, spec.topic);
    const modeGroups = Array.isArray(def?.modeGroups) ? def.modeGroups : [];
    const selectedModes = new Set();
    if (spec.subtype) {
      for (const tok of String(spec.subtype).split(/[\s,]+/).filter(Boolean)) selectedModes.add(tok);
    }
    for (const m of sel?.modes || []) {
      if (m) selectedModes.add(m);
    }
    const initialModesKey = Array.from(selectedModes).sort().join("|");

    const parsedForm = (!isLinkedMd && !isImageTopic && supportsGuidedForm(topicLower))
      ? parseSpecToForm(topicLower, rawText, spec.subtype || "")
      : { ok: false };
    let quickView = parsedForm.ok ? "form" : "source";

    const renderPopBody = () => {
      pop.innerHTML = `
        <div class="org-canvas-pop-head">
          <div class="row gap-6 wrap">
            <strong>${esc(def?.displayName || spec.topic)}</strong>
            <span class="pill">${esc(mode === "none" ? "empty" : mode)}</span>
          </div>
          <div class="row gap-4">
            ${parsedForm.ok && !isLinkedMd && !isImageTopic ? `
              <button type="button" class="btn btn-xs btn-ghost" id="cvPopToggleView">${quickView === "form" ? "Source" : "Form"}</button>
            ` : ""}
            ${!isLinkedMd && !isImageTopic ? '<button type="button" class="btn btn-xs btn-ghost" id="cvPopStarter" title="Insert starter template">+ Starter</button>' : ""}
            <button type="button" class="btn btn-xs btn-ghost" id="cvPopFullEditor">Full Editor</button>
            <button type="button" class="btn btn-xs btn-ghost" id="cvPopClose" aria-label="Close">&times;</button>
          </div>
        </div>
        <div class="org-canvas-pop-body">
          ${modeGroups.length > 0 ? `
            <div class="row gap-6 wrap">
              ${modeGroups.map((grp, gIdx) => (grp.options || []).map((opt) => `
                <button type="button" class="mode-chip ${selectedModes.has(opt.key) ? "active" : ""}" data-cv-mode-key="${esc(opt.key)}" data-cv-group-idx="${gIdx}">
                  ${esc(opt.label || opt.key)}
                </button>
              `).join("")).join("")}
            </div>
          ` : ""}

          ${isLinkedMd ? `
            <div class="muted" style="font-size:12px;line-height:1.45;">
              <div><strong>Linked Markdown File</strong></div>
              <div class="mono" style="word-break:break-all;margin-top:4px;">${esc(linkedMdPath || "(attached file)")}</div>
              <div style="margin-top:6px;">Use Full Editor to change the linked file or switch to inline authoring.</div>
            </div>
          ` : isImageTopic ? `
            <div class="row gap-6">
              <input id="cvPopImagePath" type="text" class="input input-sm" style="flex:1 1 auto;" value="${esc(imagePath)}" placeholder="assets/diagram.png" />
              <button type="button" class="btn btn-xs btn-ghost" id="cvPopBrowseImg">Browse</button>
            </div>
            <div class="form-grid">
              <label class="field"><span>Caption</span><input id="cvPopCaption" type="text" class="input input-sm" value="${esc(caption)}" placeholder="Figure caption..." /></label>
              <label class="field"><span>Alt Text</span><input id="cvPopAlt" type="text" class="input input-sm" value="${esc(altText)}" placeholder="Short description..." /></label>
            </div>
          ` : `
            ${supportsImg ? `
              <div class="row gap-6">
                <input id="cvPopImagePath" type="text" class="input input-sm" style="flex:1 1 auto;" value="${esc(imagePath)}" placeholder="Optional image path (assets/diagram.png)..." />
                <button type="button" class="btn btn-xs btn-ghost" id="cvPopBrowseImg">Browse</button>
              </div>
            ` : ""}
            ${quickView === "form" && parsedForm.ok
              ? `<div id="cvPopFormHost"></div>`
              : `<textarea id="cvPopTextarea" class="textarea" rows="5" placeholder="Write Markdown or content for this ${esc(spec.topic)}...">${esc(rawText)}</textarea>`}
          `}
          ${sel?.notes ? `<div class="muted" style="font-size:11px;">Note: ${esc(sel.notes)}</div>` : ""}
        </div>
        <div class="org-canvas-pop-foot">
          <div class="row gap-4">
            <button type="button" class="btn btn-xs btn-ghost" id="cvPopUp" ${specIdx <= 0 ? "disabled" : ""} title="Move Up">&uarr;</button>
            <button type="button" class="btn btn-xs btn-ghost" id="cvPopDown" ${specIdx < 0 || specIdx >= totalSpecs - 1 ? "disabled" : ""} title="Move Down">&darr;</button>
            <button type="button" class="btn btn-xs btn-ghost" id="cvPopClone" title="Clone">Clone</button>
            <button type="button" class="btn btn-xs btn-danger-ghost" id="cvPopDelete" title="Delete">Delete</button>
          </div>
          ${isLinkedMd
            ? '<button type="button" class="btn btn-xs btn-primary" id="cvPopFullEditorFoot">Open Full Editor</button>'
            : '<button type="button" class="btn btn-xs btn-primary" id="cvPopSave">Save</button>'}
        </div>
      `;

      const formHost = pop.querySelector("#cvPopFormHost");
      if (formHost && parsedForm.ok) {
        renderSpecGuidedForm(formHost, topicLower, parsedForm.data, (serialized) => {
          rawText = serialized;
        });
      }

      for (const chip of pop.querySelectorAll("[data-cv-mode-key]")) {
        chip.addEventListener("click", () => {
          const key = chip.dataset.cvModeKey;
          const gIdx = Number(chip.dataset.cvGroupIdx);
          const grp = modeGroups[gIdx];
          if (grp?.multiSelect) {
            if (selectedModes.has(key)) selectedModes.delete(key);
            else selectedModes.add(key);
          } else {
            for (const o of grp?.options || []) selectedModes.delete(o.key);
            selectedModes.add(key);
          }
          for (const sib of pop.querySelectorAll(`[data-cv-group-idx="${gIdx}"]`)) {
            sib.classList.toggle("active", selectedModes.has(sib.dataset.cvModeKey));
          }
        });
      }

      pop.querySelector("#cvPopToggleView")?.addEventListener("click", () => {
        const ta = pop.querySelector("#cvPopTextarea");
        if (ta) rawText = ta.value;
        if (quickView === "form") {
          quickView = "source";
        } else {
          const reparsed = parseSpecToForm(topicLower, rawText, spec.subtype || "");
          if (reparsed.ok) {
            parsedForm.data = reparsed.data;
            quickView = "form";
          } else {
            toast("Could not parse custom syntax into Form view.", "info");
            return;
          }
        }
        renderPopBody();
        positionPopoverNearCursor(pop, frame, clientX, clientY, iframeRect);
      });

      pop.querySelector("#cvPopBrowseImg")?.addEventListener("click", async () => {
        try {
          const res = await rpc.call("shell.dialog.openFile", {
            title: "Select Image",
            filter: "Images (*.png;*.jpg;*.jpeg;*.webp;*.svg)|*.png;*.jpg;*.jpeg;*.webp;*.svg|All Files (*.*)|*.*"
          });
          if (!res?.path) return;
          let finalPath = res.path;
          if (appState.activeWorkspaceDir) {
            const added = await rpc.call("workspace.assets.add", {
              sourceFilePath: res.path,
              targetDirectory: appState.activeWorkspaceDir,
              kind: "image"
            });
            if (added?.relativeAssetPath) finalPath = added.relativeAssetPath;
          }
          imagePath = finalPath;
          const imgEl = pop.querySelector("#cvPopImagePath");
          if (imgEl) imgEl.value = finalPath;
        } catch (err) {
          toast(err.message, "error");
        }
      });

      const textarea = pop.querySelector("#cvPopTextarea");
      const doSave = async () => {
        if (textarea) rawText = textarea.value;
        const imgInput = pop.querySelector("#cvPopImagePath");
        if (imgInput) imagePath = imgInput.value.trim();
        const capInput = pop.querySelector("#cvPopCaption");
        if (capInput) caption = capInput.value.trim();
        const altInput = pop.querySelector("#cvPopAlt");
        if (altInput) altText = altInput.value.trim();

        const nextModesArr = Array.from(selectedModes);
        const nextModesKey = [...nextModesArr].sort().join("|");
        if (nextModesKey !== initialModesKey) {
          await mutate({
            op: "update-spec",
            componentId: comp.id,
            specId: spec.id,
            subtype: nextModesArr.length === 1 ? nextModesArr[0] : "",
            modes: nextModesArr,
            notes: sel?.notes || ""
          });
        }

        if (isImageTopic || (supportsImg && imagePath)) {
          await mutate({
            op: "set-content",
            componentId: comp.id,
            specId: spec.id,
            contentMode: imagePath ? "imageFile" : (rawText.trim() ? "rawText" : "none"),
            imagePath: imagePath || undefined,
            caption: caption || undefined,
            altText: altText || undefined,
            rawText: rawText.trim() ? rawText : undefined
          });
        } else {
          await mutate({
            op: "set-content",
            componentId: comp.id,
            specId: spec.id,
            contentMode: rawText.trim() ? "rawText" : "none",
            rawText
          });
        }
        closePopover();
      };

      pop.querySelector("#cvPopClose")?.addEventListener("click", closePopover);
      pop.querySelector("#cvPopSave")?.addEventListener("click", doSave);
      pop.querySelector("#cvPopStarter")?.addEventListener("click", async () => {
        closePopover();
        await onInsertStarter?.(comp, spec);
      });
      textarea?.addEventListener("keydown", (ev) => {
        if ((ev.ctrlKey || ev.metaKey) && ev.key === "Enter") {
          ev.preventDefault();
          void doSave();
        } else if (ev.key === "Escape") {
          ev.preventDefault();
          closePopover();
        }
      });
      const openFull = () => {
        closePopover();
        onOpenFullEditor?.(comp, spec);
      };
      pop.querySelector("#cvPopFullEditor")?.addEventListener("click", openFull);
      pop.querySelector("#cvPopFullEditorFoot")?.addEventListener("click", openFull);
      pop.querySelector("#cvPopUp")?.addEventListener("click", async () => {
        if (specIdx <= 0) return;
        await mutate({ op: "move-spec", componentId: comp.id, specId: spec.id, targetComponentId: comp.id, targetIndex: specIdx - 1 });
        closePopover();
      });
      pop.querySelector("#cvPopDown")?.addEventListener("click", async () => {
        if (specIdx < 0 || specIdx >= totalSpecs - 1) return;
        await mutate({ op: "move-spec", componentId: comp.id, specId: spec.id, targetComponentId: comp.id, targetIndex: specIdx + 1 });
        closePopover();
      });
      pop.querySelector("#cvPopClone")?.addEventListener("click", async () => {
        await mutate({ op: "clone-spec", componentId: comp.id, specId: spec.id });
        closePopover();
      });
      pop.querySelector("#cvPopDelete")?.addEventListener("click", async () => {
        await mutate({ op: "rm-spec", componentId: comp.id, specId: spec.id });
        closePopover();
      });
    };

    pop.classList.remove("hidden");
    renderPopBody();
    positionPopoverNearCursor(pop, frame, clientX, clientY, iframeRect);
    setTimeout(() => pop.querySelector("textarea, input")?.focus(), 20);
  };

  const openRenamePopover = (comp, anchorEl) => {
    const pop = hostEl.querySelector("#orgCanvasRenamePopover");
    if (!pop || !comp || !anchorEl) return;
    closePopover();
    closeAddSlideMenu();
    renameCompId = comp.id;

    pop.innerHTML = `
      <div class="row-between gap-6">
        <strong style="font-size:12px;">Rename ${comp.kind === "quiz" ? "Quiz" : "Article"}</strong>
        <button type="button" class="btn btn-xs btn-ghost" id="cvRenameClose" aria-label="Close">&times;</button>
      </div>
      <div class="row gap-6">
        <input type="text" id="cvRenameInput" class="input input-sm" style="flex:1 1 auto;" value="${esc(comp.title || "")}" placeholder="Component name..." />
        <button type="button" class="btn btn-xs btn-primary" id="cvRenameSave">Save</button>
      </div>
    `;
    pop.classList.remove("hidden");

    const r = anchorEl.getBoundingClientRect();
    const pw = pop.offsetWidth || 240;
    const ph = pop.offsetHeight || 86;
    const left = Math.max(12, r.left - pw - 10);
    const top = Math.max(56, Math.min(r.top + (r.height - ph) / 2, window.innerHeight - ph - 12));
    pop.style.left = `${Math.round(left)}px`;
    pop.style.top = `${Math.round(top)}px`;

    const inputEl = pop.querySelector("#cvRenameInput");
    const doSave = () => {
      const nextTitle = (inputEl?.value || "").trim();
      closeRenamePopover();
      if (nextTitle && nextTitle !== comp.title) {
        onRenameComponent?.(comp.id, nextTitle);
      }
    };
    pop.querySelector("#cvRenameClose")?.addEventListener("click", closeRenamePopover);
    pop.querySelector("#cvRenameSave")?.addEventListener("click", doSave);
    inputEl?.addEventListener("keydown", (ev) => {
      if (ev.key === "Enter") {
        ev.preventDefault();
        doSave();
      } else if (ev.key === "Escape") {
        ev.preventDefault();
        closeRenamePopover();
      }
    });
    setTimeout(() => {
      inputEl?.focus();
      inputEl?.select();
    }, 15);
  };

  const flipRailChildren = (card, beforeRects) => {
    for (const el of Array.from(card.children)) {
      const first = beforeRects.get(el);
      if (!first) continue;
      const last = el.getBoundingClientRect();
      const dy = first.top - last.top;
      if (Math.abs(dy) < 0.5) continue;
      el.style.transition = "none";
      el.style.transform = `translate3d(0, ${dy}px, 0)`;
      void el.offsetHeight;
      el.style.transition = "transform 170ms cubic-bezier(0.22, 1, 0.36, 1)";
      el.style.transform = "translate3d(0, 0, 0)";
      setTimeout(() => {
        el.style.transition = "";
        el.style.transform = "";
      }, 190);
    }
  };

  const attachRailDrag = (card) => {
    if (!card || card.children.length < 2) return;
    let suppressClick = false;

    card.addEventListener("click", (e) => {
      if (suppressClick) {
        e.preventDefault();
        e.stopPropagation();
      }
    }, true);

    card.addEventListener("pointerdown", (ev) => {
      if (ev.button !== 0) return;
      const wrap = ev.target.closest(".cv-rail-comp-wrap[data-rail-comp-id]");
      if (!wrap) return;
      const compId = wrap.dataset.railCompId;
      const startIndex = Array.from(card.children).indexOf(wrap);
      if (startIndex < 0 || !compId) return;

      const startX = ev.clientX;
      const startY = ev.clientY;
      let dragging = false;
      let ghost = null;
      let grabOffX = 0;
      let grabOffY = 0;

      const onMove = (mv) => {
        if (!dragging) {
          if (Math.hypot(mv.clientX - startX, mv.clientY - startY) < 6) return;
          dragging = true;
          hideHoverActions();
          const r = wrap.getBoundingClientRect();
          grabOffX = mv.clientX - r.left;
          grabOffY = mv.clientY - r.top;
          ghost = wrap.cloneNode(true);
          ghost.className = "cv-rail-drag-ghost";
          ghost.style.width = `${r.width}px`;
          ghost.style.height = `${r.height}px`;
          ghost.style.left = `${r.left}px`;
          ghost.style.top = `${r.top}px`;
          document.body.appendChild(ghost);
          wrap.classList.add("dragging");
        }
        if (ghost) {
          ghost.style.left = `${mv.clientX - grabOffX}px`;
          ghost.style.top = `${mv.clientY - grabOffY}px`;
        }

        const siblings = Array.from(card.children).filter((el) => el !== wrap);
        let insertBeforeEl = null;
        for (const sib of siblings) {
          const sr = sib.getBoundingClientRect();
          if (mv.clientY < sr.top + sr.height / 2) {
            insertBeforeEl = sib;
            break;
          }
        }
        if (insertBeforeEl !== wrap.nextElementSibling) {
          const before = new Map(Array.from(card.children).map((el) => [el, el.getBoundingClientRect()]));
          card.insertBefore(wrap, insertBeforeEl);
          flipRailChildren(card, before);
        }
      };

      const finish = () => {
        window.removeEventListener("pointermove", onMove);
        window.removeEventListener("pointerup", finish);
        window.removeEventListener("pointercancel", finish);
        if (!dragging) return;
        suppressClick = true;
        setTimeout(() => { suppressClick = false; }, 60);
        ghost?.remove();
        wrap.classList.remove("dragging");
        const finalIndex = Array.from(card.children).indexOf(wrap);
        if (finalIndex >= 0 && finalIndex !== startIndex) {
          void mutate({ op: "move-comp", componentId: compId, targetIndex: finalIndex });
        }
      };

      window.addEventListener("pointermove", onMove);
      window.addEventListener("pointerup", finish);
      window.addEventListener("pointercancel", finish);
    });
  };

  const renderRail = () => {
    const rail = hostEl.querySelector("#orgCanvasRail");
    if (!rail) return;
    hideHoverActions();
    const draft = getDraft();
    const isSession = draft?.container === "session";
    const { comps, comp } = resolveActive();

    rail.innerHTML = `
      ${comps.length > 0 ? `
        <div class="cv-rail-card" id="cvRailCard" role="tablist" aria-label="Components">
          ${comps.map((c, idx) => {
            const kind = String(c.kind || "article").toLowerCase() === "quiz" ? "quiz" : "article";
            const isActive = c.id === activeComponentId;
            const label = c.title || (kind === "quiz" ? "Quiz" : "Article");
            return `
              <div class="cv-rail-comp-wrap ${isActive ? "is-active" : ""}" data-rail-comp-id="${esc(c.id)}">
                <button
                  type="button"
                  role="tab"
                  aria-selected="${isActive ? "true" : "false"}"
                  class="cv-rail-comp-btn kind-${kind} ${isActive ? "active" : ""}"
                  data-cv-comp="${esc(c.id)}"
                  title="${idx + 1}. ${esc(label)} (${kind === "quiz" ? "Quiz" : "Article"}) — drag to reorder">
                  <span class="icon-slot" data-icon="ui/${kind}"></span>
                  <span class="cv-rail-index">${idx + 1}</span>
                </button>
              </div>
            `;
          }).join("")}
        </div>
      ` : ""}

      ${isSession ? `
        <div class="cv-rail-util-stack">
          <div class="menu-wrap" id="cvAddSlideWrap">
            <button type="button" class="cv-rail-util-btn primary" id="cvAddCompBtn" title="Add Article or Quiz" aria-label="Add Article or Quiz">
              <span class="icon-slot" data-icon="ui/plus"></span>
            </button>
            <div id="cvAddSlideMenu" class="dropdown-menu cv-rail-add-menu ${addSlideMenuOpen ? "" : "hidden"}">
              <button type="button" class="dropdown-item dropdown-item-row" id="cvOptAddArticle">
                <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/article"></span><span>Article</span></span>
                <small>Teaching blocks</small>
              </button>
              <button type="button" class="dropdown-item dropdown-item-row" id="cvOptAddQuiz">
                <span class="row gap-8"><span class="spec-icon-wrap" data-icon="ui/quiz"></span><span>Quiz</span></span>
                <small>Practice questions</small>
              </button>
            </div>
          </div>
        </div>
      ` : ""}
    `;

    hydrateIcons(rail);
    const cardEl = rail.querySelector("#cvRailCard");
    if (isSession && cardEl) attachRailDrag(cardEl);
    cardEl?.addEventListener("scroll", hideHoverActions, { passive: true });

    for (const btn of rail.querySelectorAll("[data-cv-comp]")) {
      const compId = btn.dataset.cvComp;
      btn.addEventListener("click", () => {
        if (compId === activeComponentId) return;
        activeComponentId = compId;
        activeQuestionSpecId = "";
        closePopover();
        closeRenamePopover();
        renderRail();
        void loadCanvasHtml();
      });
      if (compId === activeComponentId && comp) {
        btn.addEventListener("mouseenter", () => showHoverActionsForActive(btn, comp, isSession));
        btn.addEventListener("mouseleave", scheduleHideHoverActions);
        btn.addEventListener("focus", () => showHoverActionsForActive(btn, comp, isSession));
      }
    }

    rail.querySelector("#cvAddCompBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      closeRenamePopover();
      hideHoverActions();
      addSlideMenuOpen = !addSlideMenuOpen;
      rail.querySelector("#cvAddSlideMenu")?.classList.toggle("hidden", !addSlideMenuOpen);
    });
    rail.querySelector("#cvOptAddArticle")?.addEventListener("click", () => {
      closeAddSlideMenu();
      onAddComponent?.("article");
    });
    rail.querySelector("#cvOptAddQuiz")?.addEventListener("click", () => {
      closeAddSlideMenu();
      onAddComponent?.("quiz");
    });
  };

  const loadCanvasHtml = async () => {
    if (disposed) return;
    const mySeq = ++loadSeq;
    resolveActive();
    try {
      const res = await rpc.call("draft.canvas.html", {
        workspacePath: appState.activeWorkspaceDir || undefined,
        componentId: activeComponentId || undefined,
        questionSpecId: activeQuestionSpecId || undefined,
        appTheme: appState.theme || "berry"
      });
      if (disposed || mySeq !== loadSeq) return;
      if (res?.activeComponentId) activeComponentId = res.activeComponentId;
      if (res?.activeQuestionSpecId) activeQuestionSpecId = res.activeQuestionSpecId;
      const frame = hostEl.querySelector("#orgCanvasFrame");
      if (frame && res?.html) {
        frame.srcdoc = res.html;
      }
      renderRail();
    } catch (err) {
      if (!disposed) toast(`Canvas preview failed: ${err.message}`, "err");
    }
  };

  const onWindowMessage = async (ev) => {
    if (disposed) return;
    const frame = hostEl.querySelector("#orgCanvasFrame");
    if (!frame || ev.source !== frame.contentWindow) return;
    const msg = ev.data;
    if (!msg || typeof msg !== "object") return;

    if (msg.type === "mby-canvas-select") {
      openPopover(msg.compId, msg.specId, msg.rect, msg.clientX, msg.clientY);
    } else if (msg.type === "mby-canvas-select-question" && msg.specId) {
      activeQuestionSpecId = msg.specId;
      closePopover();
      closeRenamePopover();
      void loadCanvasHtml();
    } else if (msg.type === "mby-canvas-add-spec" && msg.compId) {
      closePopover();
      closeRenamePopover();
      const fRect = frame.getBoundingClientRect();
      const r = msg.rect || { left: fRect.width / 2, top: fRect.height - 40, width: 120, height: 28 };
      const virtualAnchor = {
        isConnected: true,
        getBoundingClientRect: () => ({
          left: fRect.left + r.left,
          right: fRect.left + r.left + r.width,
          top: fRect.top + r.top,
          bottom: fRect.top + r.top + r.height,
          width: r.width,
          height: r.height
        })
      };
      onOpenAddSpec?.(virtualAnchor, msg.compId, msg.compKind || "article");
    } else if (msg.type === "mby-canvas-move-spec" && msg.compId && msg.specId && typeof msg.targetIndex === "number") {
      closePopover();
      await mutate({
        op: "move-spec",
        componentId: msg.compId,
        specId: msg.specId,
        targetComponentId: msg.compId,
        targetIndex: msg.targetIndex
      });
    } else if (msg.type === "mby-canvas-dismiss") {
      closePopover();
      closeRenamePopover();
    } else if (msg.type === "mby-canvas-starter") {
      const draft = getDraft();
      const comp = (draft?.components || []).find((c) => c.id === msg.compId);
      const spec = (comp?.orderedItems || comp?.specs || []).find((s) => s.id === msg.specId);
      if (comp && spec) {
        await onInsertStarter?.(comp, spec);
      }
    }
  };

  const onDocClick = (e) => {
    if (!e.target.closest("#cvAddSlideWrap")) {
      closeAddSlideMenu();
    }
    if (!e.target.closest("#orgCanvasRenamePopover") && !e.target.closest("[data-cv-rename]")) {
      closeRenamePopover();
    }
  };

  const onWindowBlur = () => {
    closeAddSlideMenu();
    hideHoverActions();
  };

  const unsubTheme = subscribe((state, reason) => {
    if (disposed || reason !== "theme") return;
    postToFrame({ type: "mby-host-theme", theme: state.theme || "berry" });
  });

  window.addEventListener("message", onWindowMessage);
  window.addEventListener("blur", onWindowBlur);
  document.addEventListener("click", onDocClick);

  hostEl.innerHTML = `
    <div class="org-canvas-shell">
      <div class="cv-mode-pill" id="cvModePill" role="group" aria-label="Canvas interaction mode">
        <button type="button" class="active" data-cv-mode="edit" title="Click specs to edit or drag to reorder">Edit</button>
        <button type="button" data-cv-mode="interact" title="Interact with widgets normally">Interact</button>
      </div>
      <iframe id="orgCanvasFrame" class="org-canvas-frame" title="Organization Canvas Preview"></iframe>
      <div id="orgCanvasRail" class="cv-floating-rail" aria-label="Canvas component controls"></div>
      <div id="orgCanvasRailActions" class="cv-rail-hover-actions hidden" role="group" aria-label="Active component actions"></div>
      <div id="orgCanvasRenamePopover" class="cv-rename-popover hidden" role="dialog" aria-label="Rename component"></div>
      <div id="orgCanvasPopover" class="org-canvas-popover hidden" role="dialog" aria-label="Quick spec editor"></div>
    </div>
  `;

  const actionsBar = hostEl.querySelector("#orgCanvasRailActions");
  actionsBar?.addEventListener("mouseenter", () => {
    clearTimeout(hoverActionsTimer);
    hoverActionsTimer = null;
  });
  actionsBar?.addEventListener("mouseleave", scheduleHideHoverActions);

  const frameEl = hostEl.querySelector("#orgCanvasFrame");
  frameEl?.addEventListener("load", () => {
    postToFrame({ type: "mby-canvas-mode", mode: canvasMode });
  });

  for (const btn of hostEl.querySelectorAll("[data-cv-mode]")) {
    btn.addEventListener("click", () => {
      const nextMode = btn.dataset.cvMode === "interact" ? "interact" : "edit";
      if (nextMode === canvasMode) return;
      canvasMode = nextMode;
      for (const b of hostEl.querySelectorAll("[data-cv-mode]")) {
        b.classList.toggle("active", b.dataset.cvMode === canvasMode);
      }
      if (canvasMode === "interact") {
        closePopover();
        closeRenamePopover();
      }
      postToFrame({ type: "mby-canvas-mode", mode: canvasMode });
    });
  }

  renderRail();
  void loadCanvasHtml();

  return {
    refresh() {
      if (disposed) return;
      closePopover();
      closeRenamePopover();
      closeAddSlideMenu();
      renderRail();
      void loadCanvasHtml();
    },
    onEscape() {
      if (closeRenamePopover()) return true;
      if (closePopover()) return true;
      if (closeAddSlideMenu()) return true;
      return false;
    },
    dispose() {
      disposed = true;
      clearTimeout(hoverActionsTimer);
      window.removeEventListener("message", onWindowMessage);
      window.removeEventListener("blur", onWindowBlur);
      document.removeEventListener("click", onDocClick);
      unsubTheme?.();
    }
  };
}
