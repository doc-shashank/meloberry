const FLIP_EASING = "180ms cubic-bezier(0.2, 0.8, 0.2, 1)";
const flipTimers = new WeakMap();

function getUntransformedRect(el) {
  const rect = el.getBoundingClientRect();
  const transform = window.getComputedStyle(el).transform;
  if (!transform || transform === "none") return rect;

  try {
    const matrix = new DOMMatrixReadOnly(transform);
    const tx = matrix.m41 || 0;
    const ty = matrix.m42 || 0;
    if (Math.abs(tx) < 0.01 && Math.abs(ty) < 0.01) return rect;
    return {
      left: rect.left - tx,
      right: rect.right - tx,
      top: rect.top - ty,
      bottom: rect.bottom - ty,
      width: rect.width,
      height: rect.height
    };
  } catch {
    return rect;
  }
}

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
    const prevTimer = flipTimers.get(el);
    if (prevTimer) {
      clearTimeout(prevTimer);
      flipTimers.delete(el);
    }
    el.style.transition = "none";
    el.style.transform = "";
    const last = el.getBoundingClientRect();
    const dx = first.left - last.left;
    const dy = first.top - last.top;
    if (Math.abs(dx) < 0.5 && Math.abs(dy) < 0.5) continue;
    el.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
    moved.push(el);
  }
  if (!moved.length) return;
  void document.body.offsetHeight;
  for (const el of moved) {
    el.style.transition = `transform ${FLIP_EASING}`;
    el.style.transform = "translate3d(0, 0, 0)";
    const timer = setTimeout(() => {
      el.style.transition = "";
      el.style.transform = "";
      flipTimers.delete(el);
    }, 210);
    flipTimers.set(el, timer);
  }
}

/**
 * Pointer-driven FLIP drag-and-drop engine for horizontal component cards
 * and vertical spec tiles (both intra-card and same-kind cross-card).
 */
export function attachDragBoard(boardEl, callbacks = {}) {
  if (!boardEl) return () => {};

  let drag = null;
  let activeMove = null;
  let activeUp = null;
  let activeBlur = null;
  let activeVisibility = null;
  let capturedEl = null;
  let capturedPointerId = null;

  const suppressNextClick = () => {
    const swallow = (ev) => {
      ev.preventDefault();
      ev.stopPropagation();
      ev.stopImmediatePropagation?.();
      window.removeEventListener("click", swallow, true);
    };
    window.addEventListener("click", swallow, true);
    setTimeout(() => window.removeEventListener("click", swallow, true), 0);
  };

  const releaseCapturedPointer = () => {
    if (capturedEl && capturedPointerId !== null) {
      try {
        if (capturedEl.hasPointerCapture?.(capturedPointerId)) {
          capturedEl.releasePointerCapture(capturedPointerId);
        }
      } catch {
        // Ignore if element is detached or pointer already released.
      }
    }
    capturedEl = null;
    capturedPointerId = null;
  };

  const detachWindowListeners = () => {
    if (activeMove) {
      window.removeEventListener("pointermove", activeMove);
      activeMove = null;
    }
    if (activeUp) {
      window.removeEventListener("pointerup", activeUp);
      window.removeEventListener("pointercancel", activeUp);
      activeUp = null;
    }
    if (activeBlur) {
      window.removeEventListener("blur", activeBlur);
      activeBlur = null;
    }
    if (activeVisibility) {
      document.removeEventListener("visibilitychange", activeVisibility);
      activeVisibility = null;
    }
    releaseCapturedPointer();
  };

  const syncEmptyHints = () => {
    for (const list of boardEl.querySelectorAll(".org-spec-list")) {
      const hint = list.querySelector(":scope > .org-empty-hint");
      if (!hint) continue;
      const hasTile = Boolean(list.querySelector(":scope > .org-spec-tile"));
      hint.classList.toggle("hidden", hasTile);
    }
  };

  const cleanupVisuals = (active) => {
    active.ghost.remove();
    active.itemEl.classList.remove("dragging");
    for (const body of boardEl.querySelectorAll(".org-comp-body")) {
      body.classList.remove("spec-drop-target");
    }
    syncEmptyHints();
  };

  const restoreOrigin = (active) => {
    const parent = active?.originParent;
    if (!parent || !parent.isConnected || !active.itemEl) return;
    const refNode = active.originNextSibling;
    if (refNode && refNode.parentElement === parent) {
      if (active.itemEl.parentElement !== parent || active.itemEl.nextSibling !== refNode) {
        parent.insertBefore(active.itemEl, refNode);
      }
    } else {
      const cls = active.type === "comp" ? "org-comp-card" : "org-spec-tile";
      const siblings = Array.from(parent.children).filter(
        (child) => child.classList.contains(cls) && child !== active.itemEl
      );
      const targetRef = siblings[active.startIndex] || (active.type === "comp" ? parent.querySelector(":scope > .org-add-comp-slot-wrap, :scope > .org-add-comp-slot") : null);
      parent.insertBefore(active.itemEl, targetRef || null);
    }
    syncEmptyHints();
  };

  const cancelActiveDrag = () => {
    detachWindowListeners();
    if (!drag) return;
    const active = drag;
    drag = null;
    restoreOrigin(active);
    cleanupVisuals(active);
    callbacks.onDragEnd?.();
  };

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
    const pointerId = e.pointerId;
    let activated = false;

    const beginDrag = () => {
      activated = true;
      try {
        itemEl.setPointerCapture?.(pointerId);
        capturedEl = itemEl;
        capturedPointerId = pointerId;
      } catch {
        capturedEl = null;
        capturedPointerId = null;
      }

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
        width: rect.width,
        offsetX: startX - rect.left,
        offsetY: startY - rect.top,
        compId: sourceCard?.dataset.compId || "",
        compKind: sourceCard?.dataset.compKind || "",
        specId: itemEl.dataset.specId || "",
        startIndex: getIndexInParent(itemEl),
        originParent: itemEl.parentElement,
        originNextSibling: itemEl.nextSibling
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

    const onUp = async (ev) => {
      detachWindowListeners();
      if (activated) {
        suppressNextClick();
      }
      if (!drag) return;

      const active = drag;
      drag = null;

      if (ev?.type === "pointercancel") {
        restoreOrigin(active);
        cleanupVisuals(active);
        callbacks.onDragEnd?.();
        return;
      }

      cleanupVisuals(active);

      try {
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
      } finally {
        callbacks.onDragEnd?.();
      }
    };

    const onBlur = () => {
      cancelActiveDrag();
    };

    const onVisibility = () => {
      if (document.hidden) cancelActiveDrag();
    };

    detachWindowListeners();
    activeMove = onMove;
    activeUp = onUp;
    activeBlur = onBlur;
    activeVisibility = onVisibility;
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onUp);
    window.addEventListener("blur", onBlur);
    document.addEventListener("visibilitychange", onVisibility);
  };

  const handleCardHover = (clientX) => {
    const cards = Array.from(boardEl.querySelectorAll(":scope > .org-comp-card"));
    const dragIdx = cards.indexOf(drag.itemEl);
    if (dragIdx < 0) return;

    const ghostLeft = clientX - drag.offsetX;
    const ghostWidth = drag.width || drag.itemEl.getBoundingClientRect().width || 300;
    const ghostCenter = ghostLeft + ghostWidth * 0.5;
    const addSlot = boardEl.querySelector(":scope > .org-add-comp-slot-wrap, :scope > .org-add-comp-slot") || null;

    let insertBeforeEl = drag.itemEl.nextElementSibling;
    for (let i = 0; i < cards.length; i++) {
      const card = cards[i];
      if (card === drag.itemEl) continue;
      const box = getUntransformedRect(card);
      const targetMidX = box.left + box.width * 0.5;
      if (i > dragIdx && ghostCenter > targetMidX) {
        insertBeforeEl = card.nextElementSibling;
      } else if (i < dragIdx && ghostCenter < targetMidX) {
        insertBeforeEl = card;
        break;
      }
    }

    if (addSlot && insertBeforeEl === addSlot.nextElementSibling) {
      insertBeforeEl = addSlot;
    }

    const currentNext = drag.itemEl.nextElementSibling;
    if (insertBeforeEl === currentNext) return;

    const siblings = cards.filter((c) => c !== drag.itemEl);
    const before = snapshotRects(siblings);
    boardEl.insertBefore(drag.itemEl, insertBeforeEl);
    playFlip(siblings, before);
  };

  const handleSpecHover = (clientX, clientY) => {
    const cards = Array.from(boardEl.querySelectorAll(":scope > .org-comp-card"));
    let hoveredCard = null;
    for (const card of cards) {
      card.querySelector(".org-comp-body")?.classList.remove("spec-drop-target");
      const r = getUntransformedRect(card);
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
      const rect = getUntransformedRect(tileEl);
      if (clientY < rect.top + rect.height / 2) {
        insertBeforeEl = tileEl;
        break;
      }
    }

    const alreadySameList = drag.itemEl.parentElement === targetList;
    const nextTile = findNextSpecTile(drag.itemEl);
    if (alreadySameList && nextTile === insertBeforeEl) return;

    const allAnimated = Array.from(boardEl.querySelectorAll(".org-spec-tile")).filter(
      (b) => b !== drag.itemEl
    );
    const before = snapshotRects(allAnimated);
    targetList.insertBefore(drag.itemEl, insertBeforeEl);
    syncEmptyHints();
    playFlip(allAnimated, before);
  };

  boardEl.addEventListener("pointerdown", onPointerDown);
  return () => {
    boardEl.removeEventListener("pointerdown", onPointerDown);
    cancelActiveDrag();
  };
}

function findNextSpecTile(el) {
  let cur = el?.nextElementSibling || null;
  while (cur && !cur.classList.contains("org-spec-tile")) {
    cur = cur.nextElementSibling;
  }
  return cur;
}

function getIndexInParent(el) {
  if (!el?.parentElement) return 0;
  const cls = el.classList.contains("org-comp-card") ? "org-comp-card" : "org-spec-tile";
  return Array.from(el.parentElement.children)
    .filter((child) => child.classList.contains(cls))
    .indexOf(el);
}
