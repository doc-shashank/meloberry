const FLIP_EASING = "180ms cubic-bezier(0.2, 0.8, 0.2, 1)";

function snapshotRects(elements) {
  const map = new Map();
  for (const el of elements) {
    map.set(el, el.getBoundingClientRect());
  }
  return map;
}

function playFlip(elements, beforeRects) {
  const moved = [];
  for (const el of elements) {
    const first = beforeRects.get(el);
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
  void document.body.offsetHeight;
  for (const el of moved) {
    el.style.transition = `transform ${FLIP_EASING}`;
    el.style.transform = "translate3d(0, 0, 0)";
  }
  setTimeout(() => {
    for (const el of moved) {
      el.style.transition = "";
      el.style.transform = "";
    }
  }, 210);
}

/**
 * Pointer-driven FLIP drag-and-drop engine for horizontal component cards
 * and vertical spec tiles (both intra-card and same-kind cross-card).
 */
export function attachDragBoard(boardEl, callbacks = {}) {
  if (!boardEl) return () => {};

  let drag = null;

  const onPointerDown = (e) => {
    if (e.button !== 0) return;
    if (e.target.closest("button, input, select, textarea, a")) return;

    const specTile = e.target.closest(".org-spec-tile");
    const compHeader = !specTile ? e.target.closest(".org-comp-header") : null;
    if (!specTile && !compHeader) return;

    const isSpec = Boolean(specTile);
    const itemEl = isSpec ? specTile : compHeader.closest(".org-comp-card");
    if (!itemEl || itemEl.classList.contains("org-add-comp-slot")) return;

    const startX = e.clientX;
    const startY = e.clientY;
    let activated = false;

    const beginDrag = () => {
      activated = true;
      const rect = itemEl.getBoundingClientRect();
      const ghost = itemEl.cloneNode(true);
      ghost.classList.add("org-drag-ghost");
      ghost.style.width = `${rect.width}px`;
      ghost.style.height = `${rect.height}px`;
      ghost.style.left = `${rect.left}px`;
      ghost.style.top = `${rect.top}px`;
      document.body.appendChild(ghost);

      itemEl.classList.add("dragging");
      callbacks.onDragStart?.();

      const sourceCard = itemEl.closest(".org-comp-card");
      drag = {
        type: isSpec ? "spec" : "comp",
        itemEl,
        ghost,
        offsetX: startX - rect.left,
        offsetY: startY - rect.top,
        compId: sourceCard?.dataset.compId || "",
        compKind: sourceCard?.dataset.compKind || "",
        specId: itemEl.dataset.specId || "",
        startIndex: getIndexInParent(itemEl)
      };
    };

    const onMove = (ev) => {
      if (!activated) {
        const dist = Math.hypot(ev.clientX - startX, ev.clientY - startY);
        if (dist < 5) return;
        beginDrag();
      }
      if (!drag) return;
      drag.ghost.style.left = `${ev.clientX - drag.offsetX}px`;
      drag.ghost.style.top = `${ev.clientY - drag.offsetY}px`;

      if (drag.type === "comp") {
        handleCardHover(ev.clientX);
      } else {
        handleSpecHover(ev.clientX, ev.clientY);
      }
    };

    const onUp = async () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      window.removeEventListener("pointercancel", onUp);
      if (!drag) return;

      const active = drag;
      drag = null;

      active.ghost.remove();
      active.itemEl.classList.remove("dragging");
      for (const body of boardEl.querySelectorAll(".org-comp-body")) {
        body.classList.remove("spec-drop-target");
      }

      const finalIndex = getIndexInParent(active.itemEl);
      if (active.type === "comp") {
        if (finalIndex !== active.startIndex) {
          await callbacks.onMoveComponent?.(active.compId, finalIndex);
        }
      } else {
        const targetCard = active.itemEl.closest(".org-comp-card");
        const targetCompId = targetCard?.dataset.compId || active.compId;
        if (targetCompId !== active.compId) {
          await callbacks.onMoveSpecToComponent?.(active.compId, active.specId, targetCompId, finalIndex);
        } else if (finalIndex !== active.startIndex) {
          await callbacks.onMoveSpec?.(active.compId, active.specId, finalIndex);
        }
      }

      callbacks.onDragEnd?.();
    };

    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onUp);
  };

  const handleCardHover = (clientX) => {
    const cards = Array.from(boardEl.querySelectorAll(":scope > .org-comp-card"));
    const siblings = cards.filter((c) => c !== drag.itemEl);
    let insertBeforeEl = boardEl.querySelector(":scope > .org-add-comp-slot") || null;
    for (const card of siblings) {
      const box = card.getBoundingClientRect();
      if (clientX < box.left + box.width / 2) {
        insertBeforeEl = card;
        break;
      }
    }

    const currentNext = drag.itemEl.nextElementSibling;
    if (insertBeforeEl === currentNext) return;

    const before = snapshotRects(siblings);
    boardEl.insertBefore(drag.itemEl, insertBeforeEl);
    playFlip(siblings, before);
  };

  const handleSpecHover = (clientX, clientY) => {
    const cards = Array.from(boardEl.querySelectorAll(":scope > .org-comp-card"));
    let hoveredCard = null;
    for (const card of cards) {
      card.querySelector(".org-comp-body")?.classList.remove("spec-drop-target");
      const r = card.getBoundingClientRect();
      if (clientX >= r.left && clientX <= r.right && clientY >= r.top && clientY <= r.bottom) {
        hoveredCard = card;
      }
    }

    if (!hoveredCard || hoveredCard.dataset.compKind !== drag.compKind) return;

    hoveredCard.querySelector(".org-comp-body")?.classList.add("spec-drop-target");
    const targetList = hoveredCard.querySelector(".org-spec-list");
    if (!targetList) return;

    const existingTiles = Array.from(targetList.querySelectorAll(":scope > .org-spec-tile")).filter(
      (b) => b !== drag.itemEl
    );

    let insertBeforeEl = null;
    for (const tileEl of existingTiles) {
      const rect = tileEl.getBoundingClientRect();
      if (clientY < rect.top + rect.height / 2) {
        insertBeforeEl = tileEl;
        break;
      }
    }

    const alreadySameList = drag.itemEl.parentElement === targetList;
    if (alreadySameList && drag.itemEl.nextElementSibling === insertBeforeEl) return;

    const allAnimated = Array.from(boardEl.querySelectorAll(".org-spec-tile")).filter(
      (b) => b !== drag.itemEl
    );
    const before = snapshotRects(allAnimated);
    targetList.insertBefore(drag.itemEl, insertBeforeEl);
    playFlip(allAnimated, before);
  };

  boardEl.addEventListener("pointerdown", onPointerDown);
  return () => {
    boardEl.removeEventListener("pointerdown", onPointerDown);
  };
}

function getIndexInParent(el) {
  if (!el?.parentElement) return 0;
  const cls = el.classList.contains("org-comp-card") ? "org-comp-card" : "org-spec-tile";
  return Array.from(el.parentElement.children)
    .filter((child) => child.classList.contains(cls))
    .indexOf(el);
}
