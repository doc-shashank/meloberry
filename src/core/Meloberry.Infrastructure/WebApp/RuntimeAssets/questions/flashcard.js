(function (MBY) {
/*!__FLASHCARD_FLIP_JS__*/
  const flashcardStateMap = new Map();
  const FOUR_TIER_DEFS = [
    { key: 'again', label: 'Again', shortcut: '1', hint: '6h', activeCls: 'active-again' },
    { key: 'hard', label: 'Hard', shortcut: '2', hint: '12h', activeCls: 'active-hard' },
    { key: 'good', label: 'Good', shortcut: '3', hint: '1d', activeCls: 'active-good' },
    { key: 'easy', label: 'Easy', shortcut: '4', hint: '3d', activeCls: 'active-easy' }
  ];

  function renderFlashcardSide(side, faceLabel, slideMetric, fcState, ctx, onRated) {
    const body = mk('div', 'mby-flashcard-body');
    const txt = side.textHtml ? (() => { const d = mk('div'); d.innerHTML = side.textHtml; ctx.renderMathIn(d); return d; })() : null;
    const img = side.imagePath ? ctx.makeZoomImg(side.imagePath) : null;
    if (side.position === 'aboveImage') { if (txt) body.appendChild(txt); if (img) body.appendChild(img); }
    else { if (img) body.appendChild(img); if (txt) body.appendChild(txt); }

    if (faceLabel === 'Back') {
      const tier4Btns = FOUR_TIER_DEFS.map(def => {
        const b = mk('button', 'mby-rate-btn', null, [
          mk('span', 'mby-rate-head', null, [mk('span', null, def.label), mk('kbd', 'mby-rate-key', def.shortcut)]),
          mk('span', 'mby-rate-hint', def.hint)
        ]);
        b.type = 'button';
        b.dataset.fcRating = def.key;
        return { def, btn: b };
      });
      const knownBtn = mk('button', 'mby-rate-btn', 'Got It'); knownBtn.type = 'button';
      const reviewBtn = mk('button', 'mby-rate-btn', 'Needs Review'); reviewBtn.type = 'button';

      const createRetry = MBY.helpers.createRetryBtn || ((onRetry, visible, label = 'Reset', compact = true) => {
        const b = mk('button', 'mby-retry-btn' + (compact ? ' is-compact' : '') + (visible ? '' : ' hidden'), label);
        b.type = 'button';
        b.addEventListener('click', () => { if (onRetry) onRetry(); });
        return b;
      });

      function syncRatingButtons(r) {
        tier4Btns.forEach(({ def, btn }) => {
          btn.classList.toggle(def.activeCls, r === def.key || (def.key === 'again' && r === 'needsReview') || (def.key === 'good' && r === 'known'));
        });
        knownBtn.classList.toggle('active-known', r === 'known' || r === 'good' || r === 'easy' || r === 'hard');
        reviewBtn.classList.toggle('active-review', r === 'needsReview' || r === 'again');
      }

      const resetBtn = createRetry(() => {
        fcState.rating = null;
        if (slideMetric) slideMetric.flashcardRating = null;
        syncRatingButtons(null);
        resetBtn.classList.add('hidden');
        if (onRated) onRated();
        ctx.notifyProgressChanged?.();
      }, !!fcState.rating, 'Reset', true);

      const rate = r => {
        fcState.rating = r;
        if (slideMetric) slideMetric.flashcardRating = r;
        syncRatingButtons(r);
        resetBtn.classList.remove('hidden');
        if (onRated) onRated();
        ctx.notifyProgressChanged?.();
      };

      fcState.rateFn = rate;
      syncRatingButtons(fcState.rating);

      tier4Btns.forEach(({ def, btn }) => {
        btn.addEventListener('click', e => { e.stopPropagation(); rate(def.key); });
      });
      knownBtn.addEventListener('click', e => { e.stopPropagation(); rate('known'); });
      reviewBtn.addEventListener('click', e => { e.stopPropagation(); rate('needsReview'); });
      resetBtn.addEventListener('click', e => e.stopPropagation());

      const tier4Wrap = mk('div', 'mby-rating-4tier', null, tier4Btns.map(x => x.btn));
      const tier2Wrap = mk('div', 'mby-rating-2state', null, [knownBtn, reviewBtn]);
      body.appendChild(mk('div', 'mby-rating-row', null, [tier4Wrap, tier2Wrap, resetBtn]));
    }

    return mk('div', 'mby-flashcard-face ' + (faceLabel === 'Back' ? 'mby-flashcard-back' : ''), null,
      [createUpperTab('FLASHCARD'), body, mk('div', 'mby-flashcard-side-label', faceLabel)]);
  }

  function buildFlashcardPanel(slide, ctx, onRated, onFlipStart, onFlipEnd) {
    const slideMetric = ctx.metricById.get(slide.id);
    if (!flashcardStateMap.has(slide.id)) flashcardStateMap.set(slide.id, { flipped: false, rating: null });
    const fcState = flashcardStateMap.get(slide.id);
    const resolvedLayout = resolveSlideLayout(slide, 'flashcard');
    const scene = mk('div', 'mby-flashcard-scene'); applySlideLayoutVars(scene, resolvedLayout);
    const flipMs = Math.max(50, parseInt(resolvedLayout?.flipDurationMs || '450', 10) || 450);
    const fc = slide.specData;
    const frontFace = renderFlashcardSide(fc.front, 'Front', slideMetric, fcState, ctx, onRated);
    const backFace = renderFlashcardSide(fc.back, 'Back', slideMetric, fcState, ctx, onRated);
    frontFace.classList.toggle('is-active', !fcState.flipped); backFace.classList.toggle('is-active', fcState.flipped);
    const inner = mk('div', 'mby-flashcard-inner', null, [frontFace, backFace]);
    const triggerFlip = attachFlashcardFlip(scene, inner, frontFace, backFace, flipMs, () => fcState.flipped, v => {
      fcState.flipped = v; if (slideMetric) slideMetric.flipCount = (slideMetric.flipCount || 0) + 1;
    }, onFlipStart, () => { if (onFlipEnd) onFlipEnd(); requestAnimationFrame(ctx.updateScrollDownHint); });
    scene.addEventListener('click', triggerFlip);
    scene.appendChild(inner);
    return scene;
  }

  function classifyFlashcardTier(c) {
    const r = String(c.flashcardRating || '').toLowerCase();
    if (r === 'again' || r === 'needsreview') return 'again';
    if (r === 'hard') return 'hard';
    if (r === 'good') return 'good';
    if (r === 'easy') return 'easy';
    if (r === 'known') {
      const flips = c.flipCount || 0;
      if (flips <= 1 && c.activeTimeSpentMs > 0 && c.activeTimeSpentMs <= 12000) return 'easy';
      if (flips >= 3 || c.activeTimeSpentMs >= 45000) return 'hard';
      return 'good';
    }
    return null;
  }

  MBY.registerQuestion('flashcard', {
    label: 'Flashcard',
    graded: false,
    render: buildFlashcardPanel,
    search: (q, parts, ctx) => {
      const fc = q.specData;
      if (!fc) return;
      parts.push(ctx.htmlToPlainText(fc.front.textHtml));
      parts.push(ctx.htmlToPlainText(fc.back.textHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? (ctx.htmlToPlainText(q.specData.front?.textHtml) || 'Image Flashcard') : ''),
    hasPendingAnswer: q => !!flashcardStateMap.get(q.id)?.rating,
    summarizeAnswer: (q, ctx) => ({
      answer: q.specData ? (ctx.htmlToPlainText(q.specData.back?.textHtml) || 'See back of card') : '',
      explanationHtml: ''
    }),
    classifyTier: classifyFlashcardTier,
    initTelemetry: (_slide, metric) => {
      metric.flipCount = 0;
      metric.flashcardRating = null;
    },
    resetTelemetry: metric => {
      metric.flipCount = 0;
      metric.flashcardRating = null;
    },
    isWeak: metric => classifyFlashcardTier(metric) === 'again',
    formatReportDetails: metric => 'Flips: ' + (metric.flipCount || 0) + ', Rating: ' + (metric.flashcardRating || 'unrated'),
    getSummaryStatus: metric => {
      const r = String(metric.flashcardRating || '').toLowerCase();
      if (r === 'easy') return { text: 'Easy', cls: 'accent', boxCls: 'correct' };
      if (r === 'good' || r === 'known') return { text: r === 'known' ? 'Known' : 'Good', cls: 'ok', boxCls: 'correct' };
      if (r === 'hard') return { text: 'Hard', cls: 'warn', boxCls: 'answered' };
      if (r === 'again' || r === 'needsreview') return { text: r === 'again' ? 'Again' : 'Missed', cls: 'bad', boxCls: 'wrong' };
      return { text: 'Unrated', cls: 'muted', boxCls: '' };
    },
    getSearchStatus: metric => {
      const r = String(metric.flashcardRating || '').toLowerCase();
      if (r === 'known' || r === 'good' || r === 'easy') return { key: 'correct', text: r === 'easy' ? 'Easy' : (r === 'good' ? 'Good' : 'Known'), cls: 'ok' };
      if (r === 'hard') return { key: 'correct', text: 'Hard', cls: '' };
      if (r === 'needsreview' || r === 'again') return { key: 'weak', text: r === 'again' ? 'Again' : 'Needs Review', cls: 'bad' };
      return { key: 'unanswered', text: 'Unrated', cls: '' };
    },
    onKeyDown: (e, leafId) => {
      if (e.ctrlKey || e.metaKey || e.altKey || !['1', '2', '3', '4'].includes(e.key)) return false;
      const fcState = leafId ? flashcardStateMap.get(leafId) : null;
      if (fcState && fcState.flipped && typeof fcState.rateFn === 'function') {
        e.preventDefault();
        const isTwoState = document.documentElement.dataset.fcMode === '2-state';
        const keyMap = isTwoState
          ? { '1': 'needsReview', '2': 'known', '3': 'known', '4': 'known' }
          : { '1': 'again', '2': 'hard', '3': 'good', '4': 'easy' };
        fcState.rateFn(keyMap[e.key]);
        return true;
      }
      return false;
    },
    progressKey: 'flashcardRatingsById',
    serializeProgress: () => {
      const out = {};
      flashcardStateMap.forEach((st, id) => {
        if (st.rating || st.flipped) out[id] = { flipped: Boolean(st.flipped), rating: st.rating || null };
      });
      return out;
    },
    restoreProgress: (saved, ctx) => {
      if (!saved || typeof saved !== 'object') return;
      Object.entries(saved).forEach(([id, entry]) => {
        if (!entry || typeof entry !== 'object') return;
        flashcardStateMap.set(id, { flipped: Boolean(entry.flipped), rating: entry.rating || null });
        const m = ctx?.metricById?.get(id);
        if (m && entry.rating) m.flashcardRating = entry.rating;
      });
    },
    resetState: () => { flashcardStateMap.clear(); }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
