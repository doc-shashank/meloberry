const flipTimers = new WeakMap();
const FLIP_EASING = "190ms cubic-bezier(0.22, 1, 0.36, 1)";

export function normalizePath(p) {
  return String(p || "").trim().replace(/[\\/]+/g, "\\").replace(/\\+$/, "").toLowerCase();
}

export function formatBytes(bytes) {
  const n = Number(bytes || 0);
  if (n < 1024) return `${n} B`;
  if (n < 1048576) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / 1048576).toFixed(1)} MB`;
}

export async function copyToClipboard(text) {
  try {
    await navigator.clipboard.writeText(String(text || ""));
    return true;
  } catch {
    return false;
  }
}

export function positionPopover(popEl, anchorEl) {
  const r = anchorEl.getBoundingClientRect();
  const pw = popEl.offsetWidth || 320;
  const ph = popEl.offsetHeight || 360;
  const left = Math.max(12, Math.min(window.innerWidth - pw - 12, r.left));
  let top = r.bottom + 6;
  if (top + ph > window.innerHeight - 12) {
    top = Math.max(12, Math.min(window.innerHeight - ph - 12, r.top - ph - 6));
  }
  top = Math.max(12, top);
  popEl.style.left = `${left}px`;
  popEl.style.top = `${top}px`;
}

export function playFlip(elements, beforeRects) {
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
