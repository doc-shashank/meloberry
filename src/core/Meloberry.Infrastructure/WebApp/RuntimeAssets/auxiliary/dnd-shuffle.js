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

  MBY.helpers.bindDropTarget = bindDropTarget;
  MBY.helpers.deterministicShuffle = deterministicShuffle;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
