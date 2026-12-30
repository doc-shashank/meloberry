import test from "node:test";
import assert from "node:assert/strict";

globalThis.window = {
  innerWidth: 400,
  innerHeight: 300,
  matchMedia: () => ({ matches: false })
};

const { normalizePath, formatBytes, positionPopover } = await import(
  "../../../src/apps/Meloberry.Gui/WebAssets/js/core/utils.js"
);
const { transitionViewPanels } = await import(
  "../../../src/apps/Meloberry.Gui/WebAssets/js/core/nav-transition.js"
);

test("normalizePath canonicalizes separators, trailing slashes, and case", () => {
  assert.equal(normalizePath("  C:/Users//Meloberry/Sessions/// "), "c:\\users\\meloberry\\sessions");
  assert.equal(normalizePath(""), "");
});

test("formatBytes formats B, KB, and MB cleanly", () => {
  assert.equal(formatBytes(512), "512 B");
  assert.equal(formatBytes(2048), "2.0 KB");
  assert.equal(formatBytes(3 * 1024 * 1024), "3.0 MB");
});

test("positionPopover clamps minimum left >= 12 even when popover exceeds narrow viewport", () => {
  const popEl = { offsetWidth: 500, offsetHeight: 120, style: {} };
  const anchorEl = { getBoundingClientRect: () => ({ left: 20, top: 40, bottom: 60 }) };

  positionPopover(popEl, anchorEl);
  assert.equal(popEl.style.left, "12px");
  assert.equal(popEl.style.top, "66px");
});

function makeMockPanel() {
  const classes = new Set();
  const listeners = new Map();
  const attrs = new Map();
  return {
    inert: false,
    offsetWidth: 100,
    style: { removeProperty() {} },
    classList: {
      add: (...cs) => cs.forEach((c) => classes.add(c)),
      remove: (...cs) => cs.forEach((c) => classes.delete(c)),
      toggle: (c, force) => (force ? classes.add(c) : classes.delete(c)),
      has: (c) => classes.has(c)
    },
    setAttribute: (k, v) => attrs.set(k, v),
    getAttribute: (k) => attrs.get(k),
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, new Set());
      listeners.get(type).add(fn);
    },
    removeEventListener(type, fn) {
      listeners.get(type)?.delete(fn);
    },
    listenerCount: (type) => listeners.get(type)?.size || 0
  };
}

test("transitionViewPanels removes prior animationend listeners on rapid re-entry", () => {
  const p1 = makeMockPanel();
  const p2 = makeMockPanel();
  const viewport = { querySelectorAll: () => [p1, p2] };

  transitionViewPanels(viewport, p1, p2, "forward");
  assert.equal(p1.listenerCount("animationend"), 1);
  assert.equal(p2.listenerCount("animationend"), 1);

  // Re-enter immediately in reverse before animationend fires
  transitionViewPanels(viewport, p2, p1, "back");
  assert.equal(p1.listenerCount("animationend"), 1);
  assert.equal(p2.listenerCount("animationend"), 1);

  // Cancel cleanly so timer doesn't linger
  transitionViewPanels(viewport, p1, p1, "none");
  assert.equal(p1.listenerCount("animationend"), 0);
  assert.equal(p2.listenerCount("animationend"), 0);
});
