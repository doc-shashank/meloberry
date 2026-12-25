import { esc } from "../../core/rpc.js";
import {
  appState,
  ensureSchemaCatalog,
  getTopicsForComponentKind,
  getTopicDefinition,
  getTopicIconSvg,
  isSpecFilled
} from "../../core/state.js";
import { positionPopover } from "../../core/utils.js";

export function getSpecModeBadges(spec) {
  return spec?.subtype
    ? String(spec.subtype).split(/[\s,]+/).filter(Boolean)
    : [];
}

export function getSpecSnippet(spec) {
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

export async function openAddSpecPopover(anchorBtn, compId, kind, { getQuantity, setQuantity, isDisposed, mutate }) {
  await ensureSchemaCatalog();
  if (isDisposed() || !anchorBtn?.isConnected) return;
  const pop = document.getElementById("addSpecPopover");
  if (!pop) return;
  document.getElementById("specInspectorPopover")?.classList.add("hidden");

  const topics = getTopicsForComponentKind(kind);
  const kindLabel = kind === "quiz" ? "Question" : "Block";
  pop.className = `add-spec-popover ${kind === "quiz" ? "kind-quiz" : ""}`;

  const renderTopicList = () => {
    const qty = getQuantity();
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
              (q) => `<button type="button" class="qty-pill-btn ${qty === q ? "active" : ""}" data-qty="${q}">${q}</button>`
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
        const nextQty = Number(qBtn.dataset.qty) || 1;
        setQuantity(nextQty);
        for (const b of pop.querySelectorAll("[data-qty]")) {
          b.classList.toggle("active", Number(b.dataset.qty) === nextQty);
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
            quantity: getQuantity()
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
    const qty = getQuantity();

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
              (q) => `<button type="button" class="qty-pill-btn ${qty === q ? "active" : ""}" data-qty="${q}">${q}</button>`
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
          Add ${qty > 1 ? `${qty}x ` : ""}${esc(def.displayName || def.topic)}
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
        const nextQty = Number(qBtn.dataset.qty) || 1;
        setQuantity(nextQty);
        for (const b of pop.querySelectorAll("[data-qty]")) {
          b.classList.toggle("active", Number(b.dataset.qty) === nextQty);
        }
        const confirmBtn = pop.querySelector("#addSpecConfirmSubtype");
        if (confirmBtn) {
          confirmBtn.textContent = `Add ${nextQty > 1 ? `${nextQty}x ` : ""}${def.displayName || def.topic}`;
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
        quantity: getQuantity(),
        subtype: modesArr.length === 1 ? modesArr[0] : undefined,
        modes: modesArr
      });
    });
  };

  renderTopicList();
  pop.classList.remove("hidden");
  positionPopover(pop, anchorBtn);
}

export function openSpecInspectorPopover(anchorEl, compId, specId, { openModalTracked, mutate, animateAndRemoveSpec }) {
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
}
