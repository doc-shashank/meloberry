import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ASSETS_ROOT = path.resolve(
  __dirname,
  "../../../src/core/Meloberry.Infrastructure/WebApp/RuntimeAssets"
);

function readAsset(subDir, fileName) {
  return fs.readFileSync(path.join(ASSETS_ROOT, subDir, fileName), "utf8");
}

// ---------------------------------------------------------------------------
// Lightweight DOM implementation sufficient to execute actual RuntimeAssets
// ---------------------------------------------------------------------------
function camelToKebab(str) {
  return str.replace(/[A-Z]/g, (m) => `-${m.toLowerCase()}`);
}
function kebabToCamel(str) {
  return str.replace(/-([a-z])/g, (_, c) => c.toUpperCase());
}

class MockClassList {
  constructor(el) {
    this._el = el;
    this._set = new Set();
  }
  _syncFromString(str) {
    this._set.clear();
    for (const part of String(str || "").split(/\s+/)) {
      if (part) this._set.add(part);
    }
  }
  add(...tokens) {
    for (const t of tokens) if (t) this._set.add(t);
  }
  remove(...tokens) {
    for (const t of tokens) this._set.delete(t);
  }
  contains(token) {
    return this._set.has(token);
  }
  toggle(token, force) {
    if (force === undefined) {
      if (this._set.has(token)) {
        this._set.delete(token);
        return false;
      }
      this._set.add(token);
      return true;
    }
    if (force) {
      this._set.add(token);
      return true;
    }
    this._set.delete(token);
    return false;
  }
  toString() {
    return Array.from(this._set).join(" ");
  }
}

class MockStyle {
  constructor() {
    this._props = new Map();
  }
  setProperty(name, value) {
    this._props.set(name, String(value));
  }
  removeProperty(name) {
    this._props.delete(name);
  }
  getPropertyValue(name) {
    return this._props.get(name) || "";
  }
}

function parseSimpleHtmlInto(parent, htmlStr, doc) {
  parent.childNodes.length = 0;
  const src = String(htmlStr || "");
  if (!src) return;
  const tagRe = /<\/?([a-zA-Z0-9:-]+)([^>]*)>|([^<]+)/g;
  const stack = [parent];
  let match;
  while ((match = tagRe.exec(src)) !== null) {
    const current = stack[stack.length - 1];
    if (match[3] !== undefined) {
      const txt = match[3]
        .replace(/&lt;/g, "<")
        .replace(/&gt;/g, ">")
        .replace(/&quot;/g, '"')
        .replace(/&#39;/g, "'")
        .replace(/&amp;/g, "&");
      current._appendRawNode({ nodeType: 3, textContent: txt, parentElement: current });
      continue;
    }
    const full = match[0];
    const tagName = match[1];
    const attrStr = match[2] || "";
    const isClosing = full.startsWith("</");
    const isSelfClosing = full.endsWith("/>") || /^(input|img|br|hr)$/i.test(tagName);
    if (isClosing) {
      if (stack.length > 1) stack.pop();
      continue;
    }
    const el = doc.createElement(tagName);
    const attrRe = /([a-zA-Z0-9_:-]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+)))?/g;
    let am;
    while ((am = attrRe.exec(attrStr)) !== null) {
      const key = am[1];
      const val = am[2] ?? am[3] ?? am[4] ?? "";
      el.setAttribute(key, val);
    }
    current.appendChild(el);
    if (!isSelfClosing) stack.push(el);
  }
}

function matchesSingleSelector(el, sel) {
  if (!el || el.nodeType !== 1) return false;
  let rest = sel.trim();
  if (!rest) return false;
  const notMatch = rest.match(/:not\(([^)]+)\)/);
  if (notMatch) {
    if (matchesSingleSelector(el, notMatch[1])) return false;
    rest = rest.replace(notMatch[0], "");
  }
  const attrMatches = [];
  rest = rest.replace(/\[([^\]=]+)(?:="([^"]*)"|='([^']*)'|=([^\]]*))?\]/g, (_, name, v1, v2, v3) => {
    attrMatches.push({ name: name.trim(), value: v1 ?? v2 ?? v3 });
    return "";
  });
  const tagMatch = rest.match(/^[a-zA-Z0-9_-]+/);
  if (tagMatch) {
    if (el.tagName.toLowerCase() !== tagMatch[0].toLowerCase()) return false;
    rest = rest.slice(tagMatch[0].length);
  }
  const idMatch = rest.match(/#([a-zA-Z0-9_-]+)/);
  if (idMatch) {
    if (el.id !== idMatch[1]) return false;
    rest = rest.replace(idMatch[0], "");
  }
  const classMatches = rest.match(/\.([a-zA-Z0-9_-]+)/g) || [];
  for (const cm of classMatches) {
    if (!el.classList.contains(cm.slice(1))) return false;
  }
  for (const a of attrMatches) {
    const actual = el.getAttribute(a.name);
    if (actual === null || actual === undefined) return false;
    if (a.value !== undefined && String(actual) !== String(a.value)) return false;
  }
  return true;
}

function queryMatches(root, selector, firstOnly) {
  const results = [];
  const selectors = selector.split(",").map((s) => s.trim()).filter(Boolean);
  const visited = new Set();

  function walk(node, cb) {
    for (const child of node.children) {
      if (cb(child) && firstOnly) return true;
      if (walk(child, cb) && firstOnly) return true;
    }
    return false;
  }

  for (const rawSel of selectors) {
    if (rawSel.startsWith(":scope >")) {
      const sub = rawSel.slice(":scope >".length).trim();
      for (const child of root.children) {
        if (matchesSingleSelector(child, sub) && !visited.has(child)) {
          visited.add(child);
          results.push(child);
          if (firstOnly) return results;
        }
      }
      continue;
    }
    const parts = rawSel.split(/\s+/).filter(Boolean);
    if (parts.length === 1) {
      walk(root, (el) => {
        if (matchesSingleSelector(el, parts[0]) && !visited.has(el)) {
          visited.add(el);
          results.push(el);
          return firstOnly;
        }
        return false;
      });
    } else if (parts.length === 2 && parts[1] !== ">") {
      walk(root, (el) => {
        if (!matchesSingleSelector(el, parts[1])) return false;
        let p = el.parentElement;
        while (p && p !== root) {
          if (matchesSingleSelector(p, parts[0])) {
            if (!visited.has(el)) {
              visited.add(el);
              results.push(el);
            }
            return firstOnly;
          }
          p = p.parentElement;
        }
        return false;
      });
    } else {
      const last = parts[parts.length - 1];
      walk(root, (el) => {
        if (matchesSingleSelector(el, last) && !visited.has(el)) {
          visited.add(el);
          results.push(el);
          return firstOnly;
        }
        return false;
      });
    }
    if (firstOnly && results.length > 0) return results;
  }
  return results;
}

class MockElement {
  constructor(tagName, doc) {
    this.nodeType = 1;
    this.tagName = String(tagName || "div").toUpperCase();
    this._doc = doc;
    this.childNodes = [];
    this.parentElement = null;
    this.classList = new MockClassList(this);
    this.style = new MockStyle();
    this._attrs = new Map();
    this._listeners = new Map();
    this.value = "";
    this.type = "";
    this.disabled = false;
    this.draggable = false;
    this.scrollTop = 0;
    this.scrollHeight = 400;
    this.clientHeight = 200;
    this.clientWidth = 600;
    this.offsetLeft = 0;
    this.offsetTop = 0;
    this.offsetWidth = 600;
    this.complete = true;
    this.naturalWidth = 600;
    this.naturalHeight = 400;
    this.dataset = new Proxy(
      {},
      {
        get: (_, prop) => {
          if (typeof prop !== "string") return undefined;
          return this._attrs.get(`data-${camelToKebab(prop)}`);
        },
        set: (_, prop, val) => {
          if (typeof prop === "string") {
            this._attrs.set(`data-${camelToKebab(prop)}`, String(val));
          }
          return true;
        },
        deleteProperty: (_, prop) => {
          if (typeof prop === "string") {
            this._attrs.delete(`data-${camelToKebab(prop)}`);
          }
          return true;
        },
        has: (_, prop) =>
          typeof prop === "string" && this._attrs.has(`data-${camelToKebab(prop)}`)
      }
    );
  }
  get id() {
    return this._attrs.get("id") || "";
  }
  set id(v) {
    this._attrs.set("id", String(v));
  }
  get className() {
    return this.classList.toString();
  }
  set className(v) {
    this.classList._syncFromString(v);
  }
  get children() {
    return this.childNodes.filter((n) => n && n.nodeType === 1);
  }
  get childElementCount() {
    return this.children.length;
  }
  get firstChild() {
    return this.childNodes[0] || null;
  }
  get firstElementChild() {
    return this.children[0] || null;
  }
  get textContent() {
    return this.childNodes
      .map((n) => (n.nodeType === 3 ? n.textContent : n.textContent))
      .join("");
  }
  set textContent(v) {
    this.childNodes.length = 0;
    const s = String(v ?? "");
    if (s.length > 0) this.childNodes.push({ nodeType: 3, textContent: s, parentElement: this });
  }
  get innerHTML() {
    return this.textContent;
  }
  set innerHTML(v) {
    parseSimpleHtmlInto(this, v, this._doc);
  }
  _appendRawNode(node) {
    this.childNodes.push(node);
    return node;
  }
  appendChild(node) {
    if (!node) return node;
    if (node.parentElement) node.parentElement.removeChild(node);
    node.parentElement = this;
    this.childNodes.push(node);
    return node;
  }
  prepend(...nodes) {
    for (let i = nodes.length - 1; i >= 0; i--) {
      const node = nodes[i];
      if (!node) continue;
      if (node.parentElement) node.parentElement.removeChild(node);
      node.parentElement = this;
      this.childNodes.unshift(node);
    }
  }
  removeChild(node) {
    const idx = this.childNodes.indexOf(node);
    if (idx >= 0) {
      this.childNodes.splice(idx, 1);
      node.parentElement = null;
    }
    return node;
  }
  remove() {
    this.parentElement?.removeChild(this);
  }
  replaceWith(newNode) {
    if (!this.parentElement) return;
    const parent = this.parentElement;
    const idx = parent.childNodes.indexOf(this);
    if (idx >= 0) {
      if (newNode.parentElement) newNode.parentElement.removeChild(newNode);
      newNode.parentElement = parent;
      parent.childNodes[idx] = newNode;
      this.parentElement = null;
    }
  }
  replaceChildren(...nodes) {
    for (const c of this.childNodes) {
      if (c) c.parentElement = null;
    }
    this.childNodes.length = 0;
    for (const n of nodes) {
      if (n) this.appendChild(n);
    }
  }
  insertAdjacentElement(position, el) {
    if (!this.parentElement || !el) return el;
    const parent = this.parentElement;
    const idx = parent.childNodes.indexOf(this);
    if (idx < 0) return el;
    if (el.parentElement) el.parentElement.removeChild(el);
    el.parentElement = parent;
    if (position === "beforebegin") parent.childNodes.splice(idx, 0, el);
    else if (position === "afterend") parent.childNodes.splice(idx + 1, 0, el);
    return el;
  }
  setAttribute(name, value) {
    const k = String(name);
    const v = String(value);
    if (k === "class") {
      this.className = v;
      return;
    }
    if (k === "value") this.value = v;
    if (k === "type") this.type = v;
    this._attrs.set(k, v);
  }
  getAttribute(name) {
    if (name === "class") return this.className;
    return this._attrs.has(name) ? this._attrs.get(name) : null;
  }
  addEventListener(type, fn) {
    if (!this._listeners.has(type)) this._listeners.set(type, []);
    this._listeners.get(type).push(fn);
  }
  removeEventListener(type, fn) {
    const list = this._listeners.get(type);
    if (!list) return;
    const idx = list.indexOf(fn);
    if (idx >= 0) list.splice(idx, 1);
  }
  listenerCount(type) {
    return (this._listeners.get(type) || []).length;
  }
  dispatchEvent(ev) {
    const event = {
      type: ev?.type || "",
      key: ev?.key || "",
      target: ev?.target || this,
      defaultPrevented: false,
      preventDefault() {
        this.defaultPrevented = true;
      },
      stopPropagation() {}
    };
    const list = (this._listeners.get(event.type) || []).slice();
    for (const fn of list) fn(event);
    return !event.defaultPrevented;
  }
  click() {
    this.dispatchEvent({ type: "click", target: this });
  }
  focus() {}
  select() {}
  scrollIntoView() {}
  scrollBy() {}
  contains(other) {
    let cur = other;
    while (cur) {
      if (cur === this) return true;
      cur = cur.parentElement;
    }
    return false;
  }
  closest(sel) {
    let cur = this;
    while (cur) {
      if (matchesSingleSelector(cur, sel)) return cur;
      cur = cur.parentElement;
    }
    return null;
  }
  cloneNode() {
    const copy = this._doc.createElement(this.tagName);
    copy.className = this.className;
    return copy;
  }
  getBoundingClientRect() {
    return { left: 10, top: 20, right: 110, bottom: 60, width: 100, height: 40 };
  }
  querySelector(sel) {
    return queryMatches(this, sel, true)[0] || null;
  }
  querySelectorAll(sel) {
    return queryMatches(this, sel, false);
  }
}

function createDomSandbox() {
  const byId = new Map();
  const docListeners = new Map();
  const winListeners = new Map();

  const document = {
    hidden: false,
    documentElement: null,
    body: null,
    createElement(tag) {
      return new MockElement(tag, document);
    },
    createElementNS(_, tag) {
      return new MockElement(tag, document);
    },
    getElementById(id) {
      return byId.get(id) || null;
    },
    querySelector(sel) {
      return document.body.querySelector(sel);
    },
    querySelectorAll(sel) {
      return document.body.querySelectorAll(sel);
    },
    addEventListener(type, fn) {
      if (!docListeners.has(type)) docListeners.set(type, []);
      docListeners.get(type).push(fn);
    },
    removeEventListener(type, fn) {
      const list = docListeners.get(type);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    },
    listenerCount(type) {
      return (docListeners.get(type) || []).length;
    },
    dispatchEvent(evt) {
      const list = docListeners.get(evt?.type) || [];
      for (const fn of [...list]) fn(evt);
    },
    registerId(id, tag = "div") {
      const el = new MockElement(tag, document);
      el.id = id;
      byId.set(id, el);
      document.body.appendChild(el);
      return el;
    }
  };
  document.documentElement = new MockElement("html", document);
  document.body = new MockElement("body", document);

  const storage = new Map();
  const localStorage = {
    getItem: (k) => (storage.has(k) ? storage.get(k) : null),
    setItem: (k, v) => storage.set(k, String(v)),
    removeItem: (k) => storage.delete(k)
  };

  const windowObj = {
    document,
    localStorage,
    location: { protocol: "file:", hash: "" },
    addEventListener(type, fn) {
      if (!winListeners.has(type)) winListeners.set(type, []);
      winListeners.get(type).push(fn);
    },
    removeEventListener() {},
    requestAnimationFrame: (fn) => {
      fn(0);
      return 1;
    },
    cancelAnimationFrame: () => {},
    setTimeout: (fn) => {
      // Do not auto-fire idle / hide timers in unit tests
      return 1;
    },
    clearTimeout: () => {},
    print: () => {}
  };
  windowObj.window = windowObj;

  const sandbox = {
    window: windowObj,
    document,
    localStorage,
    console,
    Math,
    Number,
    String,
    Boolean,
    Array,
    Object,
    Set,
    Map,
    WeakMap,
    Date,
    JSON,
    RegExp,
    Error,
    TypeError,
    Float32Array,
    Int32Array,
    Uint8Array,
    parseInt,
    parseFloat,
    isNaN,
    isFinite,
    requestAnimationFrame: windowObj.requestAnimationFrame,
    cancelAnimationFrame: windowObj.cancelAnimationFrame,
    setTimeout: windowObj.setTimeout,
    clearTimeout: windowObj.clearTimeout,
    performance: { now: () => 0 },
    CSS: { escape: (s) => String(s) },
    URL: { createObjectURL: () => "blob:mock", revokeObjectURL: () => {} },
    Blob: class MockBlob {},
    ResizeObserver: class MockResizeObserver {
      observe() {}
      disconnect() {}
    },
    DATA: { slides: [], profiles: {} }
  };
  const context = vm.createContext(sandbox);

  function loadScript(code, filename) {
    vm.runInContext(code, context, { filename });
  }

  return { sandbox, context, document, window: windowObj, storage, loadScript };
}

function loadWidgetRuntime() {
  const env = createDomSandbox();
  env.loadScript(readAsset("core", "mby-registry.js"), "mby-registry.js");
  env.loadScript(readAsset("core", "shared-vars.js"), "shared-vars.js");
  env.loadScript(readAsset("core", "render-math.js"), "render-math.js");
  const gradedCore = readAsset("auxiliary", "graded-core.js").replace(
    "/*!__EDITOR_GRADED_FEEDBACK_JS__*/",
    readAsset("auxiliary", "editor-graded-feedback.js") + "\n"
  );
  env.loadScript(gradedCore, "graded-core.js");
  env.loadScript(readAsset("auxiliary", "dnd-shuffle.js"), "dnd-shuffle.js");
  env.loadScript(readAsset("questions", "recall-utils.js"), "recall-utils.js");
  env.loadScript(readAsset("auxiliary", "callout-badges.js"), "callout-badges.js");

  for (const qFile of [
    "mcq.js",
    "assertion-reason.js",
    "fill-blank.js",
    "spot-error.js",
    "numeric.js",
    "classify.js",
    "match.js",
    "mechanism.js",
    "diff.js",
    "relabel.js",
    "case.js"
  ]) {
    env.loadScript(readAsset("questions", qFile), qFile);
  }
  return env;
}

function makeWidgetCtx(env, slideMetrics, opts = {}) {
  let gradingMode = opts.gradingMode || "immediate";
  let submitted = Boolean(opts.submitted);
  const calls = {
    notifyProgressChanged: 0,
    refreshBottomQuestionStrip: 0,
    updateScrollDownHint: 0
  };
  const metricById = new Map(slideMetrics.map((m) => [m.id, m]));
  const ctx = {
    DATA: env.sandbox.DATA,
    getGradingMode: () => gradingMode,
    setGradingMode: (m) => {
      gradingMode = m;
    },
    isSessionSubmitted: () => submitted,
    setSubmitted: (v) => {
      submitted = v;
    },
    questionGraders: new Map(),
    activeQuizQuestionIdx: new Map(),
    quizControllers: new Map(),
    mcqStateMap: new Map(),
    flashcardStateMap: new Map(),
    gradedStateMap: new Map(),
    revealStateMap: new Map(),
    metricById,
    isGradedKind: (k) => !!env.window.MBY.gradedKinds[k],
    renderMathIn: () => {},
    htmlToPlainText: (html) => String(html || "").replace(/<[^>]+>/g, "").trim(),
    notifyProgressChanged: () => {
      calls.notifyProgressChanged += 1;
    },
    makeZoomImg: (src) => {
      const img = env.document.createElement("img");
      img.src = src;
      return img;
    },
    openZoomLightbox: () => {},
    updateScrollDownHint: () => {
      calls.updateScrollDownHint += 1;
    },
    refreshBottomQuestionStrip: () => {
      calls.refreshBottomQuestionStrip += 1;
    },
    renderSingleQuestionWidget: (q, onChanged) => {
      const builder = env.window.MBY.questions[q.kind];
      return builder(q, ctx, onChanged);
    },
    renderArticleBlock: () => env.document.createElement("div"),
    flushActiveLeafTime: () => {},
    enterActiveLeaf: () => {},
    updateNavButtonsUi: () => {},
    calls
  };
  return ctx;
}

// ===========================================================================
// 1. classify.js — flipAnimate signature, deferred grader, Retry hygiene
// ===========================================================================
test("classify.js: clicking chip + bucket actually assigns item (4-arg flipAnimate), registers deferred grader, and Retry clears subItemResults & notifies progress", () => {
  const env = loadWidgetRuntime();
  const metric = { id: "cls_1", kind: "classify", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const ctx = makeWidgetCtx(env, [metric]);
  const slide = {
    id: "cls_1",
    kind: "classify",
    specData: {
      titleHtml: "Sort organelles",
      shuffleBank: false,
      buckets: [
        { bucketId: 1, nameHtml: "Single Membrane" },
        { bucketId: 2, nameHtml: "Double Membrane" }
      ],
      items: [
        { itemId: 10, bucketId: 2, html: "Mitochondria", isDistractor: false },
        { itemId: 11, bucketId: null, html: "Ribosome", isDistractor: true }
      ]
    }
  };

  const card = env.window.MBY.questions["classify"](slide, ctx);
  const chip = card.querySelector(".mby-classify-chip");
  const buckets = card.querySelectorAll(".mby-classify-bucket");
  assert.ok(chip, "classify chip should render");
  assert.equal(buckets.length, 2);

  // Select chip 10 and click bucket 2 ("Double Membrane")
  chip.click();
  buckets[1].click();

  const st = ctx.gradedStateMap.get("cls_1");
  assert.equal(st.placements[10], 2, "flipAnimate must execute doMutate and place item 10 into bucket 2");
  assert.ok(ctx.calls.refreshBottomQuestionStrip > 0, "assigning a classify item should refresh bottom question strip");
  assert.equal(typeof ctx.questionGraders.get("cls_1"), "function", "classify must register deferred grader in ctx.questionGraders");

  // Grade, then Retry must clear subItemResults and notify progress
  card.querySelector(".mby-check-btn").click();
  assert.ok(Array.isArray(metric.subItemResults) && metric.subItemResults.length === 2);
  const notifyBefore = ctx.calls.notifyProgressChanged;
  card.querySelector(".mby-retry-btn").click();
  assert.equal(metric.subItemResults, null, "Retry must clear stale subItemResults");
  assert.ok(ctx.calls.notifyProgressChanged > notifyBefore, "Retry must call ctx.notifyProgressChanged");
});

// ===========================================================================
// 2. match.js — flipAnimate signature, deferred grader, Retry hygiene
// ===========================================================================
test("match.js: clicking bank chip + slot actually assigns option (4-arg flipAnimate), registers deferred grader, and Retry clears subItemResults & notifies progress", () => {
  const env = loadWidgetRuntime();
  const metric = { id: "mat_1", kind: "match", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const ctx = makeWidgetCtx(env, [metric]);
  const slide = {
    id: "mat_1",
    kind: "match",
    specData: {
      titleHtml: "Match enzymes",
      shuffleBank: false,
      pairs: [
        { pairId: 1, leftHtml: "Hexokinase", rightHtml: "Glycolysis" },
        { pairId: 2, leftHtml: "Citrate synthase", rightHtml: "TCA cycle" }
      ],
      rightPool: [
        { optionId: 0, html: "Glycolysis", correctPairId: 1 },
        { optionId: 1, html: "TCA cycle", correctPairId: 2 }
      ]
    }
  };

  const card = env.window.MBY.questions["match"](slide, ctx);
  const chips = card.querySelectorAll(".mby-match-chip");
  const slots = card.querySelectorAll(".mby-match-slot");
  assert.equal(chips.length, 2);
  assert.equal(slots.length, 2);

  chips[0].click();
  slots[0].click();

  const st = ctx.gradedStateMap.get("mat_1");
  assert.equal(st.assignments[1], 0, "flipAnimate must execute doMutate and assign option 0 to pair 1");
  assert.ok(ctx.calls.refreshBottomQuestionStrip > 0, "assigning a match option should refresh bottom question strip");
  assert.equal(typeof ctx.questionGraders.get("mat_1"), "function", "match must register deferred grader in ctx.questionGraders");

  card.querySelector(".mby-check-btn").click();
  assert.ok(Array.isArray(metric.subItemResults) && metric.subItemResults.length === 2);
  const notifyBefore = ctx.calls.notifyProgressChanged;
  card.querySelector(".mby-retry-btn").click();
  assert.equal(metric.subItemResults, null, "Retry must clear stale subItemResults");
  assert.ok(ctx.calls.notifyProgressChanged > notifyBefore, "Retry must call ctx.notifyProgressChanged");
});

// ===========================================================================
// 3. relabel.js (reveal mode) — mounts ratingRow.row, needsReview=false, Retry safe, Reset works
// ===========================================================================
test("relabel.js (reveal mode): mounts ratingRow.row, grades needsReview as false, Retry calls sync(null) without throwing, and internal Reset clears state", () => {
  const env = loadWidgetRuntime();
  const metric = { id: "rel_rev", kind: "relabel", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, flashcardRating: null };
  const ctx = makeWidgetCtx(env, [metric]);
  const slide = {
    id: "rel_rev",
    kind: "relabel",
    specData: {
      imagePath: "assets/heart.png",
      promptHtml: "Reveal structures",
      mode: "reveal",
      style: "solid",
      boxes: [{ index: 1, label: "Aorta", aliases: [], x: 0.1, y: 0.1, w: 0.2, h: 0.1 }]
    }
  };

  const card = env.window.MBY.questions["relabel"](slide, ctx);
  const ratingRow = card.querySelector(".mby-rating-row");
  assert.ok(ratingRow, "reveal mode must mount ratingRow.row (not undefined ratingRow.el) into DOM");

  // Click 'Needs Review' in 2-state controls -> must grade isCorrect === false
  const twoStateBtns = ratingRow.querySelectorAll(".mby-rating-2state .mby-rate-btn");
  assert.equal(twoStateBtns.length, 2);
  twoStateBtns[1].click(); // 'Needs Review'
  const st = ctx.gradedStateMap.get("rel_rev");
  assert.equal(st.rating, "needsReview");
  assert.equal(st.isCorrect, false, "'needsReview' must grade as false, not true");
  assert.equal(metric.isCorrect, false);

  // Clicking card-top Retry must not throw TypeError (ratingRow.clearSelection)
  const topRetry = card.querySelector(".mby-card-edge-actions .mby-retry-btn");
  assert.ok(topRetry);
  assert.doesNotThrow(() => topRetry.click(), "Retry in relabel reveal mode must not throw");
  assert.equal(st.rating, null);
  assert.equal(metric.isCorrect, null);

  // Rate again, then click the internal Reset button inside ratingRow -> must also clear st & metric
  twoStateBtns[0].click(); // 'Got It'
  assert.equal(st.rating, "known");
  const innerReset = ratingRow.querySelector(".mby-retry-btn");
  assert.ok(innerReset);
  innerReset.click();
  assert.equal(st.rating, null, "internal Reset in createSelfRatingRow must clear relabel state");
  assert.equal(metric.isCorrect, null, "internal Reset must clear metric.isCorrect");
});

// ===========================================================================
// 4. relabel.js (bank & recall modes) — deferred graders, Enter guard, Override visibility
// ===========================================================================
test("relabel.js (bank & recall): registers deferred graders, blocks Enter in deferred mode, and unhides feedback on Override", () => {
  const env = loadWidgetRuntime();
  const mBank = { id: "rel_bank", kind: "relabel", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const mRec = { id: "rel_rec", kind: "relabel", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const ctx = makeWidgetCtx(env, [mBank, mRec], { gradingMode: "deferred" });

  env.window.MBY.questions["relabel"](
    {
      id: "rel_bank",
      kind: "relabel",
      specData: {
        imagePath: "assets/heart.png",
        mode: "bank",
        style: "solid",
        boxes: [{ index: 1, label: "Aorta", aliases: [], x: 0.1, y: 0.1, w: 0.2, h: 0.1 }]
      }
    },
    ctx
  );
  assert.equal(typeof ctx.questionGraders.get("rel_bank"), "function", "relabel bank mode must register deferred grader");

  const recCard = env.window.MBY.questions["relabel"](
    {
      id: "rel_rec",
      kind: "relabel",
      specData: {
        imagePath: "assets/heart.png",
        mode: "recall",
        style: "solid",
        fuzzy: true,
        caseSensitive: false,
        boxes: [{ index: 1, label: "Aorta", aliases: [], x: 0.1, y: 0.1, w: 0.2, h: 0.1 }]
      }
    },
    ctx
  );
  assert.equal(typeof ctx.questionGraders.get("rel_rec"), "function", "relabel recall mode must register deferred grader");

  // Pressing Enter while in deferred mode must NOT grade immediately
  const inp = recCard.querySelector(".mby-relabel-recall-input");
  inp.value = "wrong";
  inp.dispatchEvent({ type: "input" });
  inp.dispatchEvent({ type: "keydown", key: "Enter" });
  assert.equal(ctx.gradedStateMap.get("rel_rec").checked, false, "Enter in relabel recall must not grade during deferred mode");

  // Switch to immediate, grade wrong, then click Override -> feedback must be visible (not .hidden)
  ctx.setGradingMode("immediate");
  recCard.querySelector(".mby-check-btn").click();
  const overrideBtn = recCard.querySelector(".mby-override-btn");
  overrideBtn.click();
  const fb = recCard.querySelector(".mby-feedback-inline");
  assert.equal(fb.classList.contains("hidden"), false, "Override confirmation feedback must not stay hidden");
});

// ===========================================================================
// 5. numeric.js, spot-error.js, diff.js, mechanism.js — deferred graders + Enter guard + post-check edits
// ===========================================================================
test("numeric.js & spot-error.js: register deferred graders and block Enter grading in deferred mode", () => {
  const env = loadWidgetRuntime();
  const mNum = { id: "num_1", kind: "numeric", checkAttempts: 0, firstTryCorrect: null, isCorrect: null };
  const mSe = { id: "se_1", kind: "spot-error", checkAttempts: 0, firstTryCorrect: null, isCorrect: null };
  const ctx = makeWidgetCtx(env, [mNum, mSe], { gradingMode: "deferred" });

  const numCard = env.window.MBY.questions["numeric"](
    {
      id: "num_1",
      kind: "numeric",
      specData: { promptHtml: "Serum Na+", answer: 140, tolerance: 5, toleranceMode: "absolute", unit: "mEq/L" }
    },
    ctx
  );
  assert.equal(typeof ctx.questionGraders.get("num_1"), "function", "numeric must register deferred grader");
  const numInp = numCard.querySelector(".mby-numeric-input");
  numInp.value = "140";
  numInp.dispatchEvent({ type: "input" });
  numInp.dispatchEvent({ type: "keydown", key: "Enter" });
  assert.equal(ctx.gradedStateMap.get("num_1").checked, false, "Enter in numeric must not grade during deferred mode");

  const seCard = env.window.MBY.questions["spot-error"](
    {
      id: "se_1",
      kind: "spot-error",
      specData: {
        requireFix: true,
        allowNoError: false,
        noError: false,
        segments: [
          { spanIndex: 1, html: "tricuspid", isCandidate: true, isError: true, corrections: ["mitral"], primaryCorrectionHtml: "mitral" }
        ]
      }
    },
    ctx
  );
  seCard.querySelector(".mby-error-chip").click();
  const fixInp = seCard.querySelector(".mby-fix-input");
  fixInp.value = "mitral";
  fixInp.dispatchEvent({ type: "input" });
  fixInp.dispatchEvent({ type: "keydown", key: "Enter" });
  assert.equal(ctx.gradedStateMap.get("se_1").checked, false, "Enter in spot-error fix input must not grade during deferred mode");
});

test("mechanism.js: registers deferred grader and resets checked/canonical state on post-check edit", () => {
  const env = loadWidgetRuntime();
  const metric = { id: "mech_1", kind: "mechanism", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const ctx = makeWidgetCtx(env, [metric]);
  const slide = {
    id: "mech_1",
    kind: "mechanism",
    specData: {
      titleHtml: "RAAS",
      shuffleBank: false,
      steps: [
        { stepId: 1, orderGroup: 1, html: "Renin", isDistractor: false },
        { stepId: 2, orderGroup: 2, html: "Angiotensin II", isDistractor: false }
      ]
    }
  };

  const card = env.window.MBY.questions["mechanism"](slide, ctx);
  assert.equal(typeof ctx.questionGraders.get("mech_1"), "function", "mechanism must register deferred grader");

  // Place in wrong order and check
  const chips = card.querySelectorAll(".mby-mech-chip");
  chips[1].click();
  chips[0].click();
  card.querySelector(".mby-check-btn").click();
  const st = ctx.gradedStateMap.get("mech_1");
  assert.equal(st.checked, true);
  assert.equal(card.querySelector(".mby-mech-canonical").classList.contains("hidden"), false);

  // Move step after check -> must clear checked state, grading classes, and hide canonicalBox
  const moveUpBtns = card.querySelectorAll(".mby-mech-ctrl-btn");
  // Second slot's up button
  const slots = card.querySelectorAll(".mby-mech-slot");
  slots[1].querySelector(".mby-mech-ctrl-btn").click();
  assert.equal(st.checked, false, "Editing mechanism sequence after Check must reset st.checked");
  assert.equal(
    card.querySelector(".mby-mech-canonical").classList.contains("hidden"),
    true,
    "Editing mechanism sequence after Check must hide canonicalBox"
  );
  assert.equal(slots[0].classList.contains("wrong"), false, "Editing mechanism sequence after Check must clear grading classes");
});

test("diff.js: registers deferred grader, blocks Enter in deferred mode, and unhides feedback on Override", () => {
  const env = loadWidgetRuntime();
  const metric = { id: "diff_1", kind: "diff", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const ctx = makeWidgetCtx(env, [metric], { gradingMode: "deferred" });
  const slide = {
    id: "diff_1",
    kind: "diff",
    specData: {
      mode: "fill",
      titleHtml: "T1 vs T2",
      bank: false,
      fuzzy: true,
      caseSensitive: false,
      headersHtml: ["Feature", "T1DM"],
      rowsHtml: [["Onset", "MBYDIFFSLOT0END"]],
      specialCells: [{ rowIndex: 0, colIndex: 1, slotIndex: 0, isBlank: true, answers: ["Young"], primaryAnswerHtml: "Young", isError: false }]
    }
  };

  const card = env.window.MBY.questions["diff"](slide, ctx);
  assert.equal(typeof ctx.questionGraders.get("diff_1"), "function", "diff must register deferred grader");

  const inp = card.querySelector(".mby-blank-input");
  assert.ok(inp);
  inp.value = "Old";
  inp.dispatchEvent({ type: "input" });
  inp.dispatchEvent({ type: "keydown", key: "Enter" });
  assert.equal(ctx.gradedStateMap.get("diff_1").checked, false, "Enter in diff fill must not grade during deferred mode");

  ctx.setGradingMode("immediate");
  card.querySelector(".mby-check-btn").click();
  card.querySelector(".mby-override-btn").click();
  const fb = card.querySelector(".mby-feedback-inline");
  assert.equal(fb.classList.contains("hidden"), false, "diff Override confirmation feedback must not stay hidden");
});

// ===========================================================================
// 6. case.js — scroll listener & deferred score badge after submission
// ===========================================================================
test("case.js: attaches scroll listener on .mby-quiz-q-slide and reveals deferred score badge once submitted", () => {
  const env = loadWidgetRuntime();
  const m1 = { id: "cq_1", kind: "mcq", checkAttempts: 0, firstTryCorrect: null, isCorrect: null };
  const ctx = makeWidgetCtx(env, [m1], { gradingMode: "deferred", submitted: false });
  const slide = {
    id: "case_1",
    kind: "case-study",
    title: "Chest Pain",
    articleBlocks: [{ id: "b1", kind: "text", textHtml: "Patient with chest pain." }],
    questions: [
      {
        id: "cq_1",
        kind: "mcq",
        specData: {
          promptHtml: "Diagnosis?",
          isMultiCorrect: false,
          options: [{ index: 1, textHtml: "MI", isCorrect: true }]
        }
      }
    ]
  };

  const shell = env.window.MBY.helpers.buildCaseStudySlide(slide, ctx);
  const qSlide = shell.querySelector(".mby-quiz-q-slide");
  assert.ok(qSlide);
  const scrollCallsBefore = ctx.calls.updateScrollDownHint;
  qSlide.dispatchEvent({ type: "scroll" });
  assert.ok(
    ctx.calls.updateScrollDownHint > scrollCallsBefore,
    "Case Study .mby-quiz-q-slide must bind a scroll listener calling ctx.updateScrollDownHint()"
  );

  // While deferred & unsubmitted, badge hides score count
  const badge = shell.querySelector(".mby-step-counter");
  assert.equal(badge.textContent, "Q1/1");

  // Once session is submitted and graded, badge must display score count
  ctx.setSubmitted(true);
  shell.querySelector(".mby-option-btn").click();
  ctx.questionGraders.get("cq_1")(true);
  assert.match(badge.textContent, /1\/1 correct/, "Case Study score badge must appear after deferred session submission");
});

// ===========================================================================
// 7. player.js — isSessionSubmitted, resetProgress clears questionGraders,
//    summary click listener leak, timer resumed label, classify distractor print key,
//    restored MCQ shuffle order, deferred bottom strip answered status
// ===========================================================================
function createFullPlayerEnv(payloadData, preSavedProgress = null) {
  const env = createDomSandbox();
  const requiredIds = [
    ["slidesTrack", "div"],
    ["scrollDownBtn", "button"],
    ["greetingScreen", "div"],
    ["greetingMeta", "div"],
    ["greetingGeneratorFooter", "div"],
    ["startSessionBtn", "button"],
    ["playerTopbar", "header"],
    ["playerViewport", "main"],
    ["playerControls", "footer"],
    ["finishScreen", "main"],
    ["backToSummaryBtn", "button"],
    ["topbarTitleBtn", "button"],
    ["compSwitcherBtn", "button"],
    ["compSwitcherLabel", "span"],
    ["compSwitcherMenu", "div"],
    ["topbarQuestionActions", "div"],
    ["qStripHoverEdge", "div"],
    ["qStripTrack", "div"],
    ["qStripLeftBtn", "button"],
    ["qStripRightBtn", "button"],
    ["idlePauseCue", "span"],
    ["prevBtn", "button"],
    ["prevCompMenu", "div"],
    ["prevCompMenuItem", "button"],
    ["nextBtn", "button"],
    ["finishBtn", "button"],
    ["continueSessionBtn", "button"],
    ["earlyFinishModal", "div"],
    ["resetProgressModal", "div"],
    ["resetProgressCancelBtn", "button"],
    ["resetProgressConfirmBtn", "button"],
    ["dotsNav", "div"],
    ["searchModal", "div"],
    ["searchInput", "input"],
    ["searchClearBtn", "button"],
    ["searchFilters", "div"],
    ["searchResults", "div"],
    ["searchMeta", "div"],
    ["topbarSearchBtn", "button"],
    ["searchCloseBtn", "button"],
    ["readerControlsBtn", "button"],
    ["readerControlsPopover", "div"],
    ["resetProgressBtn", "button"],
    ["printSheetBtn", "button"],
    ["printModal", "div"],
    ["printConfirmBtn", "button"],
    ["printCancelBtn", "button"],
    ["printAnswerKey", "section"],
    ["resumeBanner", "div"],
    ["resumeBannerText", "span"],
    ["resumeBannerDismiss", "button"]
  ];
  for (const [id, tag] of requiredIds) {
    const el = env.document.registerId(id, tag);
    if (
      ["playerTopbar", "playerViewport", "playerControls", "finishScreen", "earlyFinishModal", "resetProgressModal", "searchModal", "prevCompMenu", "readerControlsPopover", "printModal", "compSwitcherMenu", "topbarQuestionActions", "idlePauseCue", "resumeBanner"].includes(
        id
      )
    ) {
      el.classList.add("hidden");
    }
  }

  // Load runtime modules before player.js (same order as WebApp generator)
  env.loadScript(readAsset("core", "mby-registry.js"), "mby-registry.js");
  const gradedCore = readAsset("auxiliary", "graded-core.js").replace(
    "/*!__EDITOR_GRADED_FEEDBACK_JS__*/",
    readAsset("auxiliary", "editor-graded-feedback.js") + "\n"
  );
  env.loadScript(gradedCore, "graded-core.js");
  env.loadScript(readAsset("auxiliary", "dnd-shuffle.js"), "dnd-shuffle.js");
  env.loadScript(readAsset("auxiliary", "quiz-bundle.js"), "quiz-bundle.js");
  env.loadScript(readAsset("features", "search.js"), "search.js");
  env.loadScript(readAsset("features", "print-sheet.js"), "print-sheet.js");
  env.loadScript(readAsset("features", "reader-controls.js"), "reader-controls.js");
  env.loadScript(readAsset("features", "progress-persistence.js"), "progress-persistence.js");
  env.loadScript(readAsset("questions", "recall-utils.js"), "recall-utils.js");
  env.loadScript(readAsset("questions", "mcq.js"), "mcq.js");
  env.loadScript(readAsset("questions", "numeric.js"), "numeric.js");
  env.loadScript(readAsset("questions", "classify.js"), "classify.js");
  env.loadScript(readAsset("questions", "case.js"), "case.js");

  if (preSavedProgress) {
    const str = JSON.stringify(payloadData.slides || []);
    let hash = 0x811c9dc5;
    for (let i = 0; i < str.length; i++) {
      hash ^= str.charCodeAt(i);
      hash = Math.imul(hash, 0x01000193);
    }
    const key = `mby_progress_v1:${payloadData.id || "session"}:${(hash >>> 0).toString(16).padStart(8, "0")}`;
    env.window.localStorage.setItem(key, JSON.stringify(preSavedProgress));
  }

  const playerCode = readAsset("core", "player.js")
    .replace("__PAYLOAD_JSON__", JSON.stringify(payloadData))
    .replace("/*!__BASE_CORE_JS__*/", readAsset("core", "shared-vars.js"))
    .replace("/*!__RENDER_MATH_BLOCK__*/", readAsset("core", "render-math.js"))
    .replace("/*!__THEME_BRIDGE_JS__*/", "");
  env.loadScript(playerCode, "player.js");
  return env;
}

test("player.js: exposes ctx.isSessionSubmitted, clears questionGraders on resetProgress, avoids summary click listener leak, fixes resumeActiveTimer text, and formats Classify distractor answer key", () => {
  const payload = {
    id: "sess_player_bugs",
    title: "Player Audit",
    slides: [
      {
        id: "quiz_1",
        kind: "quiz",
        title: "Mixed Quiz",
        questions: [
          {
            id: "q_mcq",
            kind: "mcq",
            specData: {
              promptHtml: "Pick A",
              isMultiCorrect: false,
              shuffleOptions: true,
              options: [
                { index: 1, textHtml: "A", isCorrect: true },
                { index: 2, textHtml: "B", isCorrect: false }
              ]
            }
          },
          {
            id: "q_num",
            kind: "numeric",
            specData: { promptHtml: "Value?", answer: 10, tolerance: 1, toleranceMode: "absolute" }
          },
          {
            id: "q_cls",
            kind: "classify",
            specData: {
              titleHtml: "Classify",
              shuffleBank: false,
              buckets: [{ bucketId: 1, nameHtml: "Organelles" }],
              items: [
                { itemId: 1, bucketId: 1, html: "Golgi", isDistractor: false },
                { itemId: 2, bucketId: null, html: "Prion", isDistractor: true }
              ]
            }
          }
        ]
      }
    ]
  };

  const env = createFullPlayerEnv(payload);
  env.document.getElementById("startSessionBtn").click();

  // 1. ctx.isSessionSubmitted must exist
  assert.equal(
    vm.runInContext("typeof ctx.isSessionSubmitted", env.context),
    "function",
    "player.js must define ctx.isSessionSubmitted"
  );

  // 2. resetProgress() must clear questionGraders
  assert.ok(vm.runInContext("questionGraders.size > 0", env.context));
  vm.runInContext("questionGraders.set('stale_detached_id', () => {}); MBY.helpers.resetProgress();", env.context);
  assert.equal(
    vm.runInContext("questionGraders.has('stale_detached_id')", env.context),
    false,
    "resetProgress() must call questionGraders.clear() to drop detached closures"
  );

  // 3. openFinishScreen() must not leak duplicate document click listeners across invocations
  const listenersBefore = env.document.listenerCount("click");
  vm.runInContext("openFinishScreen(false); returnToSlides(); openFinishScreen(false); returnToSlides(); openFinishScreen(false);", env.context);
  const listenersAfter = env.document.listenerCount("click");
  assert.ok(
    listenersAfter - listenersBefore <= 1,
    `openFinishScreen leaked document click listeners: before=${listenersBefore}, after=${listenersAfter}`
  );

  // 4. resumeActiveTimer() must display 'Timer resumed', not 'Timer paused'
  vm.runInContext("returnToSlides(); pauseActiveTimer(); resumeActiveTimer();", env.context);
  assert.equal(
    env.document.getElementById("idlePauseCue").textContent,
    "Timer resumed",
    "resumeActiveTimer() should show 'Timer resumed', not 'Timer paused'"
  );

  // 5. summarizeAnswer() for Classify distractors must include 'Distractor' (not empty arrow)
  const clsSummary = vm.runInContext("MBY.questionSpecs.classify.summarizeAnswer(DATA.slides[0].questions[2], ctx).answer", env.context);
  assert.match(clsSummary, /Prion\s*→\s*Distractor/i, `Classify distractor answer key was malformed: '${clsSummary}'`);

  // 6. Deferred mode bottom strip should show .answered for non-MCQ questions with pending input
  vm.runInContext("MBY.helpers.applyReaderPrefs({ gradingMode: 'deferred' }, false); quizControllers.get('quiz_1').selectQuestion(1);", env.context);
  vm.runInContext("const st = gradedStateMap.get('q_num'); if (st) st.value = '10'; quizControllers.get('quiz_1').selectQuestion(0);", env.context);
  const stripBoxes = env.document.getElementById("qStripTrack").children;
  assert.equal(
    stripBoxes[1].classList.contains("answered"),
    true,
    "Bottom question strip should mark non-MCQ question with pending input as .answered in deferred mode"
  );
});

test("player.js: tryRestoreSavedProgress preserves MCQ shuffled order instead of resetting to unshuffled order", () => {
  const payload = {
    id: "sess_mcq_order",
    title: "MCQ Order Restore",
    slides: [
      {
        id: "mcq_only",
        kind: "mcq",
        specData: {
          promptHtml: "Pick correct",
          isMultiCorrect: false,
          shuffleOptions: true,
          options: [
            { index: 1, textHtml: "Opt 1", isCorrect: true },
            { index: 2, textHtml: "Opt 2", isCorrect: false },
            { index: 3, textHtml: "Opt 3", isCorrect: false },
            { index: 4, textHtml: "Opt 4", isCorrect: false }
          ]
        }
      }
    ]
  };

  // First session saves progress with shuffled order
  const saved = {
    hasStarted: true,
    currentSlideIndex: 0,
    activeQuizQuestions: {},
    answersBySlideId: {
      mcq_only: { kind: "mcq", selected: [1], checked: false, isCorrect: null, order: [4, 2, 1, 3] }
    },
    revealedStepsByBlockId: {},
    flashcardRatingsById: {}
  };
  const env = createFullPlayerEnv(payload, saved);
  const restoredOrder = vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_only?.order", env.context);
  assert.deepEqual(restoredOrder, [4, 2, 1, 3], "tryRestoreSavedProgress must restore saved MCQ option order");
});

test("card edge actions: single-row flush top-right tabs, inline No Error in spot-error/diff, CSS cascade/print/sticky contracts, and Ctrl+Enter / Enter check shortcuts", () => {
  const env = createDomSandbox();
  env.loadScript(readAsset("core", "mby-registry.js"), "mby-registry.js");
  env.loadScript(readAsset("core", "shared-vars.js"), "shared-vars.js");
  const gradedCore = readAsset("auxiliary", "graded-core.js").replace(
    "/*!__EDITOR_GRADED_FEEDBACK_JS__*/",
    readAsset("auxiliary", "editor-graded-feedback.js") + "\n"
  );
  env.loadScript(gradedCore, "graded-core.js");
  env.loadScript(readAsset("auxiliary", "dnd-shuffle.js"), "dnd-shuffle.js");
  env.loadScript(readAsset("questions", "recall-utils.js"), "recall-utils.js");
  env.loadScript(readAsset("questions", "fill-blank.js"), "fill-blank.js");
  env.loadScript(readAsset("questions", "spot-error.js"), "spot-error.js");
  env.loadScript(readAsset("questions", "diff.js"), "diff.js");

  const ctx = {
    metricById: new Map(),
    gradedStateMap: new Map(),
    questionGraders: new Map(),
    renderMathIn: () => {},
    makeZoomImg: () => env.document.createElement("img"),
    htmlToPlainText: (h) => String(h || "").replace(/<[^>]+>/g, ""),
    getGradingMode: () => "immediate",
    notifyProgressChanged: () => {},
    refreshBottomQuestionStrip: () => {},
    updateScrollDownHint: () => {}
  };

  // 1. Fill-in-the-blank: Override, Retry, and Check live on ONE row in .mby-card-edge-actions
  const fbSlide = {
    id: "q_fb_edge",
    kind: "fill-blank",
    specData: {
      promptHtml: "The MBYBLANKSLOT0END pumps blood.",
      blanks: [{ answers: ["heart"], primaryAnswerHtml: "heart" }],
      fuzzy: true,
      caseSensitive: false
    }
  };
  const fbCard = env.window.MBY.questions["fill-blank"](fbSlide, ctx);
  const edgeBar = fbCard.querySelector(":scope > .mby-card-edge-bar");
  assert.ok(edgeBar, "fill-blank card must mount a .mby-card-edge-bar");
  assert.equal(edgeBar.querySelector(".mby-card-edge-sub"), null, "edge actions must not stack a second .mby-card-edge-sub row");
  const actions = edgeBar.querySelector(".mby-card-edge-actions");
  assert.ok(actions, "edge bar must contain .mby-card-edge-actions");
  assert.equal(actions.children.length, 3, "Override, Retry, and Check should all be direct children of .mby-card-edge-actions");
  assert.ok(actions.children[0].classList.contains("mby-edge-override-btn"));
  assert.ok(actions.children[1].classList.contains("mby-edge-retry-btn"));
  assert.ok(actions.children[2].classList.contains("mby-edge-check-btn"));
  for (const btn of actions.children) {
    assert.ok(btn.classList.contains("mby-edge-badge-btn"), `button ${btn.className} must carry .mby-edge-badge-btn`);
  }
  assert.equal(actions.children[2].textContent, "Check");
  assert.equal(actions.children[2].title, "Check answer (Ctrl+Enter)");

  // 2. Spot-error: No Error sits inline inside .mby-card-body (.mby-no-error-row), NOT in .mby-card-edge-actions
  const seSlide = {
    id: "q_se_edge",
    kind: "spot-error",
    specData: {
      allowNoError: true,
      noError: true,
      requireFix: false,
      segments: [
        { isCandidate: false, html: "Hemoglobin " },
        { isCandidate: true, spanIndex: 0, html: "binds oxygen", isError: false }
      ]
    }
  };
  const seCard = env.window.MBY.questions["spot-error"](seSlide, ctx);
  const seEdgeActions = seCard.querySelector(".mby-card-edge-actions");
  const seBody = seCard.querySelector(".mby-card-body");
  assert.equal(seEdgeActions.querySelector(".mby-no-error-btn"), null, "No Error must not be mounted in top-right edge bar");
  assert.ok(seBody.querySelector(".mby-no-error-row .mby-no-error-btn"), "No Error must sit inline in .mby-no-error-row inside .mby-card-body");
  assert.equal(seEdgeActions.querySelector(".mby-check-btn")?.textContent, "Check");

  // 3. Diff (spot-wrong with allowNoError): No Error sits inline inside .mby-card-body, NOT in edge bar
  const diffSlide = {
    id: "q_diff_edge",
    kind: "diff",
    specData: {
      mode: "spot-wrong",
      allowNoError: true,
      noError: true,
      titleHtml: "Compare",
      headersHtml: ["Feature", "A"],
      rowsHtml: [["Tone", "Normal"]],
      rowsRaw: [["Tone", "Normal"]],
      specialCells: []
    }
  };
  const diffCard = env.window.MBY.questions["diff"](diffSlide, ctx);
  assert.equal(diffCard.querySelector(".mby-card-edge-actions .mby-no-error-btn"), null, "Diff No Error must not be in top-right edge bar");
  assert.ok(diffCard.querySelector(".mby-card-body .mby-no-error-row .mby-no-error-btn"), "Diff No Error must sit inside .mby-no-error-row in card body");

  // 4. CSS contracts: specificity order, non-sticky card edge bar, topbar question actions, data-show-type-tab, and @media print
  const baseCss = readAsset("core", "base.css");
  const gradedCss = readAsset("auxiliary", "graded-core.css");
  const playerCss = readAsset("core", "player.css");
  assert.match(baseCss, /\.mby-card\s*\{[^}]*overflow:\s*clip;/, "base.css must use overflow: clip on .mby-card");
  assert.match(baseCss, /\[data-show-type-tab="false"\]\s*>\s*\.mby-card-edge-bar\s*>\s*\.mby-type-tab/, "base.css must hide .mby-type-tab inside .mby-card-edge-bar when data-show-type-tab=false");
  assert.match(gradedCss, /\.mby-card-edge-bar\s*\{[^}]*position:\s*static;/, "graded-core.css must keep .mby-card-edge-bar non-sticky so it never floats over images");
  assert.match(gradedCss, /\.mby-topbar-q-actions\s*\{/, "graded-core.css must style .mby-topbar-q-actions");
  assert.ok(
    gradedCss.indexOf(".mby-check-btn {") < gradedCss.indexOf(".mby-card-edge-bar .mby-edge-badge-btn {"),
    "graded-core.css must declare .mby-card-edge-bar .mby-edge-badge-btn after .mby-check-btn"
  );
  assert.match(gradedCss, /\.mby-card-edge-bar\s+\.mby-edge-badge-btn\s*\{[^}]*border-top:\s*none;/, "edge badge buttons must sit flush with border-top: none");
  assert.match(playerCss, /@media print\s*\{[\s\S]*\.mby-topbar-q-actions[\s\S]*\.mby-card-edge-actions[\s\S]*\.mby-no-error-row[\s\S]*display:\s*none\s*!important/, "@media print must hide .mby-topbar-q-actions, .mby-card-edge-actions and .mby-no-error-row");
  assert.match(playerCss, /@media print\s*\{[\s\S]*\.mby-card-edge-bar\s*\{\s*position:\s*static\s*!important;\s*\}/, "@media print must keep .mby-card-edge-bar static");

  // 5. player.js Ctrl+Enter and bare Enter keyboard check shortcuts
  const playerPayload = {
    id: "sess_kbd_check",
    title: "Keyboard Check",
    slides: [
      {
        id: "mcq_kbd",
        kind: "mcq",
        specData: {
          promptHtml: "Pick A",
          isMultiCorrect: false,
          shuffleOptions: false,
          options: [
            { index: 1, textHtml: "A", isCorrect: true },
            { index: 2, textHtml: "B", isCorrect: false }
          ]
        }
      }
    ]
  };
  const pEnv = createFullPlayerEnv(playerPayload);
  pEnv.document.getElementById("startSessionBtn").click();
  // Select option 1
  pEnv.document.querySelector(".mby-option-btn").click();
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), false);

  // Bare Enter on a focused <button> should NOT hijack the button click to grade
  let prevented = false;
  pEnv.document.dispatchEvent({
    type: "keydown",
    key: "Enter",
    ctrlKey: false,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    target: { tagName: "BUTTON" },
    preventDefault: () => { prevented = true; }
  });
  assert.equal(prevented, false, "bare Enter on a focused <button> must not trigger card Check");
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), false);

  // Ctrl+Enter works even when focus is inside an <input>
  pEnv.document.dispatchEvent({
    type: "keydown",
    key: "Enter",
    ctrlKey: true,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    target: { tagName: "INPUT" },
    preventDefault: () => { prevented = true; }
  });
  assert.equal(prevented, true, "Ctrl+Enter must preventDefault and grade active question");
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), true);

  // Retry, then bare Enter on document.body grades immediately
  pEnv.document.querySelector(".mby-retry-btn").click();
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), false);
  pEnv.document.querySelector(".mby-option-btn").click();
  prevented = false;
  pEnv.document.dispatchEvent({
    type: "keydown",
    key: "Enter",
    ctrlKey: false,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    target: { tagName: "BODY" },
    preventDefault: () => { prevented = true; }
  });
  assert.equal(prevented, true, "bare Enter on non-interactive target must grade active question");
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), true);

  // Already-handled (defaultPrevented) Ctrl+Enter from an input must not double-grade
  pEnv.document.querySelector(".mby-retry-btn").click();
  pEnv.document.querySelector(".mby-option-btn").click();
  pEnv.document.dispatchEvent({
    type: "keydown",
    key: "Enter",
    ctrlKey: true,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    defaultPrevented: true,
    target: { tagName: "INPUT" },
    preventDefault: () => {}
  });
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), false, "defaultPrevented Ctrl+Enter must not double-grade");

  // Deferred mode suppresses Ctrl+Enter grading
  vm.runInContext("MBY.helpers.applyReaderPrefs({ gradingMode: 'deferred' }, false);", pEnv.context);
  prevented = false;
  pEnv.document.dispatchEvent({
    type: "keydown",
    key: "Enter",
    ctrlKey: true,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    target: { tagName: "BODY" },
    preventDefault: () => { prevented = true; }
  });
  assert.equal(prevented, false, "Ctrl+Enter must not grade in deferred mode");
  assert.equal(vm.runInContext("MBY.questionSpecs.mcq.serializeProgress().mcq_kbd?.checked", pEnv.context), false);
});

// ===========================================================================
// 9. Layout-change animations: collapse wrappers, persistent DOM, FLIP, CSS contracts
// ===========================================================================
test("layout animations: collapse wrappers, persistent DOM in reveal/relabel-bank, animated expected labels in diff/relabel-recall, and CSS contracts", () => {
  const env = loadWidgetRuntime();
  env.loadScript(readAsset("blocks", "reveal.js"), "reveal.js");
  env.loadScript(readAsset("blocks", "diagram-explore.js"), "diagram-explore.js");

  // 1. Explanation box mounts .mby-collapse > .mby-collapse-inner > .mby-explanation-card
  const expBox = env.window.MBY.helpers.createExplanationBox("<p>Why</p>", false, { renderMathIn: () => {} });
  assert.ok(expBox.classList.contains("mby-collapse"), "explanationBox must use .mby-collapse");
  assert.ok(expBox.classList.contains("hidden"), "initially hidden explanationBox must have .hidden");
  assert.ok(expBox.querySelector(".mby-collapse-inner > .mby-explanation-card"), "explanationBox must nest card inside .mby-collapse-inner");

  // 2. reveal.js preserves persistent step DOM nodes across Reveal Step, Reveal All, and Reset
  const revCtx = makeWidgetCtx(env, []);
  const revBlock = env.window.MBY.blocks["reveal"](
    {
      id: "rev_1",
      kind: "reveal",
      specData: {
        titleHtml: "Steps",
        showFirst: false,
        steps: [
          { headingHtml: "Step 1", bodyHtml: "Body 1" },
          { headingHtml: "Step 2", bodyHtml: "Body 2" }
        ]
      }
    },
    revCtx
  );
  const initialSteps = revBlock.querySelectorAll(".mby-reveal-step");
  assert.equal(initialSteps.length, 2);
  assert.ok(initialSteps[0].classList.contains("is-next"));
  assert.ok(initialSteps[1].classList.contains("is-locked"));
  assert.equal(revBlock.querySelectorAll(".mby-reveal-unlock-btn").length, 1, "only next step should carry .mby-reveal-unlock-btn");

  revBlock.querySelector(".mby-reveal-unlock-btn").click();
  const afterStepSteps = revBlock.querySelectorAll(".mby-reveal-step");
  assert.strictEqual(afterStepSteps[0], initialSteps[0], "reveal.js must keep persistent step DOM nodes so CSS grid-template-rows transitions run");
  assert.strictEqual(afterStepSteps[1], initialSteps[1]);
  assert.ok(initialSteps[0].classList.contains("is-unlocked"));
  assert.ok(initialSteps[1].classList.contains("is-next"));
  assert.equal(revBlock.querySelectorAll(".mby-reveal-unlock-btn").length, 1);

  // 3. diagram-explore.js mounts .mby-diagram-card-host and switches between single and show-all cleanly
  const diagBlock = env.window.MBY.blocks["diagram-explore"](
    {
      id: "diag_1",
      kind: "diagram-explore",
      specData: {
        titleHtml: "Heart",
        imagePath: "assets/heart.png",
        hotspots: [
          { label: "LA", noteHtml: "Left atrium", x: 0.1, y: 0.1, w: 0.2, h: 0.1 },
          { label: "LV", noteHtml: "Left ventricle", x: 0.3, y: 0.3, w: 0.2, h: 0.1 }
        ]
      }
    },
    revCtx
  );
  assert.ok(diagBlock.querySelector(".mby-diagram-card-host .mby-diagram-card"));
  const navBtns = diagBlock.querySelectorAll(".mby-diagram-nav button");
  navBtns[2].click(); // Show All
  assert.equal(diagBlock.querySelectorAll(".mby-diagram-card").length, 2);

  // 4. spot-error.js wraps fixRow in .mby-collapse
  const seMetric = { id: "se_anim", kind: "spot-error", checkAttempts: 0, firstTryCorrect: null, isCorrect: null };
  const animCtx = makeWidgetCtx(env, [seMetric]);
  const seCard = env.window.MBY.questions["spot-error"](
    {
      id: "se_anim",
      kind: "spot-error",
      specData: {
        requireFix: true,
        allowNoError: true,
        noError: false,
        segments: [{ spanIndex: 0, html: "vein", isCandidate: true, isError: true, corrections: ["artery"], primaryCorrectionHtml: "artery" }]
      }
    },
    animCtx
  );
  const fixRow = seCard.querySelector(".mby-fix-input-row");
  assert.ok(fixRow.classList.contains("mby-collapse"), "spot-error fixRow must use .mby-collapse");
  assert.ok(fixRow.classList.contains("hidden"));
  seCard.querySelector(".mby-error-chip").click();
  assert.equal(fixRow.classList.contains("hidden"), false);

  // 5. diff.js fill uses .mby-blank-expected-anim + .is-open, and spot-wrong uses .mby-diff-fix-wrap.mby-collapse + .mby-diff-corrections.mby-collapse
  const diffFillM = { id: "df_anim", kind: "diff", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const diffSpotM = { id: "ds_anim", kind: "diff", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const diffCtx = makeWidgetCtx(env, [diffFillM, diffSpotM]);
  const dfCard = env.window.MBY.questions["diff"](
    {
      id: "df_anim",
      kind: "diff",
      specData: {
        mode: "fill",
        bank: false,
        fuzzy: true,
        caseSensitive: false,
        headersHtml: ["Feature", "Value"],
        rowsHtml: [["A", "MBYDIFFSLOT0END"]],
        specialCells: [{ rowIndex: 0, colIndex: 1, slotIndex: 0, isBlank: true, answers: ["Yes"], primaryAnswerHtml: "Yes", isError: false }]
      }
    },
    diffCtx
  );
  const dfExp = dfCard.querySelector(".mby-blank-expected");
  assert.ok(dfExp.classList.contains("mby-blank-expected-anim"), "diff fill expected answer must use .mby-blank-expected-anim");
  dfCard.querySelector(".mby-check-btn").click();
  assert.ok(dfExp.classList.contains("is-open"), "wrong diff fill answer must open .mby-blank-expected-anim via .is-open");
  dfCard.querySelector(".mby-retry-btn").click();
  assert.equal(dfExp.classList.contains("is-open"), false, "Retry must close .mby-blank-expected-anim");

  const dsCard = env.window.MBY.questions["diff"](
    {
      id: "ds_anim",
      kind: "diff",
      specData: {
        mode: "spot-wrong",
        requireFix: true,
        allowNoError: true,
        headersHtml: ["Feature", "Value"],
        rowsHtml: [["A", "Wrong"]],
        rowsRaw: [["A", "Wrong"]],
        specialCells: [{ rowIndex: 0, colIndex: 1, isBlank: false, isError: true, corrections: ["Right"], primaryCorrectionHtml: "Right" }]
      }
    },
    diffCtx
  );
  const dsFixWrap = dsCard.querySelector(".mby-diff-fix-wrap");
  assert.ok(dsFixWrap.classList.contains("mby-collapse"), "diff spot-wrong fix input must be wrapped in .mby-collapse");
  assert.ok(dsFixWrap.classList.contains("hidden"));
  dsCard.querySelector(".mby-diff-cell-btn").click();
  assert.equal(dsFixWrap.classList.contains("hidden"), false);
  assert.ok(dsCard.querySelector(".mby-diff-corrections").classList.contains("mby-collapse"), "diff corrections box must use .mby-collapse");

  // 6. relabel.js bank preserves persistent row/chip DOM nodes and recall uses .mby-blank-expected-anim + .is-open
  const rbM = { id: "rb_anim", kind: "relabel", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const rrM = { id: "rr_anim", kind: "relabel", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const relCtx = makeWidgetCtx(env, [rbM, rrM]);
  const rbCard = env.window.MBY.questions["relabel"](
    {
      id: "rb_anim",
      kind: "relabel",
      specData: {
        imagePath: "assets/heart.png",
        mode: "bank",
        style: "solid",
        shuffleBank: false,
        boxes: [{ index: 1, label: "Aorta", aliases: [], x: 0.1, y: 0.1, w: 0.2, h: 0.1 }]
      }
    },
    relCtx
  );
  const rowBefore = rbCard.querySelector(".mby-relabel-assign-row");
  const chipBefore = rbCard.querySelector(".mby-relabel-bank-chip");
  chipBefore.click();
  assert.strictEqual(rbCard.querySelector(".mby-relabel-assign-row"), rowBefore, "relabel bank must keep persistent assign rows");
  assert.strictEqual(rbCard.querySelector(".mby-relabel-bank-chip"), chipBefore, "relabel bank must keep persistent bank chips");
  assert.ok(rbCard.querySelector(".mby-relabel-fix-wrap").classList.contains("mby-collapse"));

  const rrCard = env.window.MBY.questions["relabel"](
    {
      id: "rr_anim",
      kind: "relabel",
      specData: {
        imagePath: "assets/heart.png",
        mode: "recall",
        style: "solid",
        fuzzy: true,
        caseSensitive: false,
        boxes: [{ index: 1, label: "Aorta", aliases: [], x: 0.1, y: 0.1, w: 0.2, h: 0.1 }]
      }
    },
    relCtx
  );
  const rrExp = rrCard.querySelector(".mby-blank-expected");
  assert.ok(rrExp.classList.contains("mby-blank-expected-anim"), "relabel recall expected answer must use .mby-blank-expected-anim");
  rrCard.querySelector(".mby-check-btn").click();
  assert.ok(rrExp.classList.contains("is-open"));
  rrCard.querySelector(".mby-retry-btn").click();
  assert.equal(rrExp.classList.contains("is-open"), false);

  // 7. mechanism.js stamps data-step-id on bank chips and wraps canonicalBox in .mby-collapse
  const mechM = { id: "m_anim", kind: "mechanism", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const mechCtx = makeWidgetCtx(env, [mechM]);
  const mechCard = env.window.MBY.questions["mechanism"](
    {
      id: "m_anim",
      kind: "mechanism",
      specData: {
        shuffleBank: false,
        steps: [{ stepId: 7, orderGroup: 1, html: "Step A", isDistractor: false }]
      }
    },
    mechCtx
  );
  assert.equal(mechCard.querySelector(".mby-mech-chip").dataset.stepId, "7", "mechanism bank chip must carry data-step-id for cross-zone FLIP");
  assert.ok(mechCard.querySelector(".mby-mech-canonical").classList.contains("mby-collapse"), "mechanism canonical box must use .mby-collapse");

  // 8. match.js wraps fix badge in .mby-match-fix-wrap.mby-collapse
  const matchM = { id: "mt_anim", kind: "match", checkAttempts: 0, firstTryCorrect: null, isCorrect: null, subItemResults: null };
  const matchCtx = makeWidgetCtx(env, [matchM]);
  const matchCard = env.window.MBY.questions["match"](
    {
      id: "mt_anim",
      kind: "match",
      specData: {
        shuffleBank: false,
        pairs: [{ pairId: 1, leftHtml: "A", rightHtml: "B" }],
        rightPool: [{ optionId: 0, html: "B", correctPairId: 1 }]
      }
    },
    matchCtx
  );
  assert.ok(matchCard.querySelector(".mby-match-fix-wrap").classList.contains("mby-collapse"), "match fix badge must be wrapped in .mby-collapse");

  // 9. case.js wraps vignette body in .mby-case-vignette-collapse
  const caseCard = env.window.MBY.helpers.buildCaseStudySlide(
    {
      id: "cs_anim",
      kind: "case-study",
      articleBlocks: [{ id: "b1", kind: "text", textHtml: "Vignette" }],
      questions: []
    },
    matchCtx
  );
  assert.ok(caseCard.querySelector(".mby-case-vignette-collapse .mby-case-vignette-body"), "case vignette body must sit inside .mby-case-vignette-collapse");

  // 10. numeric.js toggles .is-visible on .mby-numeric-range
  const numM = { id: "nm_anim", kind: "numeric", checkAttempts: 0, firstTryCorrect: null, isCorrect: null };
  const numCtx = makeWidgetCtx(env, [numM]);
  const numCard = env.window.MBY.questions["numeric"](
    { id: "nm_anim", kind: "numeric", specData: { promptHtml: "P", answer: 10, tolerance: 0, toleranceMode: "absolute" } },
    numCtx
  );
  const rangeEl = numCard.querySelector(".mby-numeric-range");
  assert.equal(rangeEl.classList.contains("is-visible"), false);
  numCard.querySelector(".mby-check-btn").click();
  assert.equal(rangeEl.classList.contains("is-visible"), true);

  // 11. CSS contracts across base, player, links, media-zoom, callout-badges, draft-canvas
  const baseCss = readAsset("core", "base.css");
  const playerCss = readAsset("core", "player.css");
  const linksCss = readAsset("auxiliary", "links.css");
  const zoomCss = readAsset("auxiliary", "media-zoom.css");
  const badgesCss = readAsset("auxiliary", "callout-badges.css");
  const canvasCss = readAsset("canvas", "draft-canvas.css");
  assert.match(baseCss, /\.mby-collapse\s*\{[^}]*grid-template-rows:\s*1fr;/);
  assert.match(baseCss, /\.mby-card\s*\{[^}]*transition:\s*max-width/);
  assert.match(baseCss, /@media\s*\(prefers-reduced-motion:\s*reduce\)/);
  assert.match(playerCss, /\.mby-qstrip-dock\.hidden\s*\{[^}]*transform:\s*translateY\(100%\)/);
  assert.match(playerCss, /\.mby-modal\.hidden\s*\{[^}]*opacity:\s*0;/);
  assert.match(linksCss, /\.mby-link-popover\.hidden\s*\{[^}]*opacity:\s*0;/);
  assert.match(zoomCss, /\.mby-zoom-modal\.hidden\s*\{[^}]*opacity:\s*0;/);
  assert.match(badgesCss, /transition:\s*left\s+200ms/);
  assert.doesNotMatch(canvasCss, /body\[data-canvas-mode="interact"\]\s+\.cv-bottom-add-wrap\s*\{\s*display:\s*none/);
});

// ===========================================================================
// 10. Topbar question actions, switcher icons/summary, summary top-right Retry+Export,
//     Reset Progress modal, summary < / > guards, and horizontal table animations
// ===========================================================================
test("player.js: topbar question actions, switcher official icons & Session Summary, summary Retry+Export, Reset Progress modal, and summary nav guards", () => {
  const payload = {
    id: "sess_topbar_overhaul",
    title: "Topbar Overhaul",
    slides: [
      {
        id: "art_1",
        kind: "article",
        title: "Intro Article",
        articleBlocks: [{ id: "b1", kind: "text", textHtml: "<p>Hello</p>" }]
      },
      {
        id: "quiz_1",
        kind: "quiz",
        title: "Cardio Quiz",
        questions: [
          {
            id: "q_mcq_1",
            kind: "mcq",
            specData: {
              promptHtml: "Pick A",
              isMultiCorrect: false,
              shuffleOptions: false,
              options: [
                { index: 1, textHtml: "A", isCorrect: true },
                { index: 2, textHtml: "B", isCorrect: false }
              ]
            }
          }
        ]
      }
    ]
  };

  const env = createFullPlayerEnv(payload);
  env.document.getElementById("startSessionBtn").click();

  const topbarActions = env.document.getElementById("topbarQuestionActions");
  const compMenu = env.document.getElementById("compSwitcherMenu");
  const compLabel = env.document.getElementById("compSwitcherLabel");
  const prevBtn = env.document.getElementById("prevBtn");
  const nextBtn = env.document.getElementById("nextBtn");

  // On article slide, topbar question actions must be hidden
  assert.equal(topbarActions.classList.contains("hidden"), true, "Article slide must hide #topbarQuestionActions");
  // Component switcher uses official SVG icons (no raw emojis)
  assert.ok(compMenu.querySelector("use[href='#mby-ico-article']"), "Switcher must render official article SVG icon");
  assert.ok(compMenu.querySelector("use[href='#mby-ico-quiz']"), "Switcher must render official quiz SVG icon");
  assert.equal(compMenu.querySelector("[data-comp-summary='true']"), null, "Session Summary option must not appear before submitting");

  // Move to quiz slide: Check & Retry mount into #topbarQuestionActions, NOT inside card edge bar
  nextBtn.click();
  assert.equal(topbarActions.classList.contains("hidden"), false, "Quiz question must show #topbarQuestionActions");
  assert.ok(topbarActions.querySelector(".mby-check-btn"), "Check button must live in #topbarQuestionActions");
  assert.ok(topbarActions.querySelector(".mby-retry-btn"), "Retry button must live in #topbarQuestionActions");
  assert.equal(env.document.getElementById("slidesTrack").querySelector(".mby-card-edge-actions"), null, "Player quiz cards must not mount inline .mby-card-edge-actions");

  // Finish session -> Session Summary
  nextBtn.click();
  assert.equal(vm.runInContext("isFinished", env.context), true);
  assert.equal(compLabel.textContent, "Session Summary", "Switcher label must show 'Session Summary'");
  assert.ok(compMenu.querySelector("[data-comp-summary='true']"), "Switcher menu must include selectable 'Session Summary' item");
  assert.equal(topbarActions.classList.contains("hidden"), true, "Topbar question actions must hide on Session Summary");

  // Top-right of summary card has Retry beside Export
  const finishScreen = env.document.getElementById("finishScreen");
  const sumActions = finishScreen.querySelector(".mby-summary-header-actions");
  assert.ok(sumActions, "Summary header must render .mby-summary-header-actions");
  assert.ok(sumActions.querySelector(".mby-summary-retry-btn"), "Summary header must contain Retry button");
  assert.ok(sumActions.querySelector(".mby-summary-export-btn"), "Summary header must contain Export button");

  // On Session Summary: nextBtn is disabled & clicking it is a no-op; prevBtn ('<') returns to slides
  assert.equal(nextBtn.disabled, true, "Save/Next button must be disabled on Session Summary");
  assert.equal(prevBtn.disabled, false, "Back '<' button must be enabled on Session Summary to return to slides");
  nextBtn.click();
  assert.equal(vm.runInContext("isFinished", env.context), true, "Clicking nextBtn on Session Summary must not exit or mutate state");
  prevBtn.click();
  assert.equal(vm.runInContext("isFinished", env.context), false, "Clicking '<' on Session Summary must return to slides");
  assert.equal(compLabel.textContent, "Cardio Quiz", "Returning from Summary must restore active component label");
  assert.ok(compMenu.querySelector("[data-comp-summary='true']"), "Session Summary item remains selectable in switcher after returning to slides");

  // Reset Progress button opens warning modal instead of resetting immediately
  const resetModal = env.document.getElementById("resetProgressModal");
  assert.equal(resetModal.classList.contains("hidden"), true);
  env.document.getElementById("resetProgressBtn").click();
  assert.equal(resetModal.classList.contains("hidden"), false, "Clicking Reset Progress must open warning modal");
  env.document.getElementById("resetProgressCancelBtn").click();
  assert.equal(resetModal.classList.contains("hidden"), true, "Cancel must close reset warning modal without resetting");
  assert.equal(vm.runInContext("currentIndex", env.context), 1, "Canceling reset modal must preserve current slide");

  // Confirming reset modal resets progress and jumps to slide 0
  env.document.getElementById("resetProgressBtn").click();
  env.document.getElementById("resetProgressConfirmBtn").click();
  assert.equal(resetModal.classList.contains("hidden"), true);
  assert.equal(vm.runInContext("currentIndex", env.context), 0, "Confirming reset modal must reset to slide 0");

  // shared-vars.js exports animateTableLayout for horizontal+vertical table animations
  assert.equal(vm.runInContext("typeof animateTableLayout", env.context), "function", "animateTableLayout helper must be available globally");
});


