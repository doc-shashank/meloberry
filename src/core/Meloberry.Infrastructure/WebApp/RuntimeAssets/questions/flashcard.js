(function (MBY) {
/*!__FLASHCARD_FLIP_JS__*/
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
    if (!ctx.flashcardStateMap.has(slide.id)) ctx.flashcardStateMap.set(slide.id, { flipped: false, rating: null });
    const fcState = ctx.flashcardStateMap.get(slide.id);
    const resolvedLayout = resolveSlideLayout(slide, 'flashcard');
    const scene = mk('div', 'mby-flashcard-scene'); applySlideLayoutVars(scene, resolvedLayout);
    const flipMs = Math.max(50, parseInt(resolvedLayout?.flipDurationMs || '450', 10) || 450);
    const frontFace = renderFlashcardSide(slide.flashcard.front, 'Front', slideMetric, fcState, ctx, onRated);
    const backFace = renderFlashcardSide(slide.flashcard.back, 'Back', slideMetric, fcState, ctx, onRated);
    frontFace.classList.toggle('is-active', !fcState.flipped); backFace.classList.toggle('is-active', fcState.flipped);
    const inner = mk('div', 'mby-flashcard-inner', null, [frontFace, backFace]);
    const triggerFlip = attachFlashcardFlip(scene, inner, frontFace, backFace, flipMs, () => fcState.flipped, v => {
      fcState.flipped = v; if (slideMetric) slideMetric.flipCount = (slideMetric.flipCount || 0) + 1;
    }, onFlipStart, () => { if (onFlipEnd) onFlipEnd(); requestAnimationFrame(ctx.updateScrollDownHint); });
    scene.addEventListener('click', triggerFlip);
    scene.appendChild(inner);
    return scene;
  }

  MBY.kindLabels['flashcard'] = 'Flashcard';
  MBY.questions['flashcard'] = buildFlashcardPanel;
  MBY.search['flashcard'] = (q, parts, ctx) => {
    if (!q.flashcard) return;
    parts.push(ctx.htmlToPlainText(q.flashcard.front.textHtml));
    parts.push(ctx.htmlToPlainText(q.flashcard.back.textHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
