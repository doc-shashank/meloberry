(function (MBY) {
  function bindDropTarget(el, mimeTypes, onDrop, checkContains = false) {
    const accepted = Array.isArray(mimeTypes) ? mimeTypes : [mimeTypes];
    el.addEventListener('dragover', e => {
      if (e.dataTransfer && accepted.some(t => e.dataTransfer.types.includes(t))) {
        e.preventDefault();
        el.classList.add('mby-drop-over');
      }
    });
    el.addEventListener('dragleave', e => {
      if (!checkContains || !el.contains(e.relatedTarget)) el.classList.remove('mby-drop-over');
    });
    el.addEventListener('drop', e => {
      e.preventDefault();
      el.classList.remove('mby-drop-over');
      onDrop(e);
    });
  }

  function deterministicShuffle(arr, seedStr, keyFn) {
    const out = arr.slice();
    if (out.length < 2) return out;
    let h = 2166136261 >>> 0;
    for (let i = 0; i < seedStr.length; i++) { h ^= seedStr.charCodeAt(i); h = Math.imul(h, 16777619) >>> 0; }
    const nextRand = () => { h = (Math.imul(1664525, h) + 1013904223) >>> 0; return h / 4294967296; };
    for (let i = out.length - 1; i > 0; i--) {
      const j = Math.floor(nextRand() * (i + 1));
      const tmp = out[i]; out[i] = out[j]; out[j] = tmp;
    }
    if (keyFn && new Set(out.map(keyFn)).size >= 2) {
      let same = true;
      for (let i = 0; i < out.length; i++) { if (keyFn(out[i]) !== keyFn(arr[i])) { same = false; break; } }
      if (same) { const tmp = out[0]; out[0] = out[1]; out[1] = tmp; }
    }
    return out;
  }

  function shuffleArray(arr, enabled = true, keyFn = null) {
    const out = arr.slice();
    if (!enabled || out.length < 2) return out;
    for (let i = out.length - 1; i > 0; i--) {
      const j = Math.floor(Math.random() * (i + 1));
      const tmp = out[i]; out[i] = out[j]; out[j] = tmp;
    }
    if (keyFn && new Set(out.map(keyFn)).size >= 2) {
      let same = true;
      for (let i = 0; i < out.length; i++) { if (keyFn(out[i]) !== keyFn(arr[i])) { same = false; break; } }
      if (same) { const tmp = out[0]; out[0] = out[1]; out[1] = tmp; }
    }
    return out;
  }

  const _flipTimers = new WeakMap();

  function flipAnimate(container, selector, keyFn, mutateFn, durationMs = 220, opts = null) {
    if (!container || typeof mutateFn !== 'function') return;
    const effDuration = typeof getComputedStyle === 'function' ? parseFloat(getComputedStyle(container).transitionDuration) : 0;
    if ((typeof prefersReducedMotion === 'function' && prefersReducedMotion()) || (effDuration > 0 && effDuration <= 0.001)) {
      mutateFn();
      return;
    }
    const firstRects = new Map();
    container.querySelectorAll(selector).forEach(el => {
      const k = keyFn(el);
      if (k !== null && k !== undefined) firstRects.set(String(k), el.getBoundingClientRect());
    });
    if (opts?.resizeEls && typeof animateLayoutHeights === 'function') {
      animateLayoutHeights(opts.resizeEls, mutateFn, { durationMs, clip: opts.clip ?? false });
    } else {
      mutateFn();
    }
    const moved = [];
    container.querySelectorAll(selector).forEach(el => {
      const k = keyFn(el);
      const first = k !== null && k !== undefined ? firstRects.get(String(k)) : null;
      if (!first) return;
      const last = el.getBoundingClientRect();
      const dx = first.left - last.left;
      const dy = first.top - last.top;
      if (Math.abs(dx) < 1 && Math.abs(dy) < 1) return;
      const prevTimer = _flipTimers.get(el);
      if (prevTimer) clearTimeout(prevTimer);
      el.style.transition = 'none';
      el.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
      moved.push(el);
    });
    if (moved.length === 0) return;
    void container.offsetHeight;
    moved.forEach(el => {
      el.style.transition = `transform ${durationMs}ms cubic-bezier(0.22, 1, 0.36, 1)`;
      el.style.transform = 'translate3d(0, 0, 0)';
      const t = setTimeout(() => {
        el.style.transition = '';
        el.style.transform = '';
        _flipTimers.delete(el);
      }, durationMs + 30);
      _flipTimers.set(el, t);
    });
  }

  MBY.helpers.bindDropTarget = bindDropTarget;
  MBY.helpers.deterministicShuffle = deterministicShuffle;
  MBY.helpers.shuffleArray = shuffleArray;
  MBY.helpers.flipAnimate = flipAnimate;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
