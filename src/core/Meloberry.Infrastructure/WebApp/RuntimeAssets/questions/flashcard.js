(function (MBY) {
/*!__FLASHCARD_FLIP_JS__*/
  function renderFlashcardSide(side, faceLabel, slideMetric, fcState, ctx, onRated) {
    const body = mk('div', 'mby-flashcard-body');
    const txt = side.textHtml ? (() => { const d = mk('div'); d.innerHTML = side.textHtml; ctx.renderMathIn(d); return d; })() : null;
    const img = side.imagePath ? ctx.makeZoomImg(side.imagePath) : null;
    if (side.position === 'aboveImage') { if (txt) body.appendChild(txt); if (img) body.appendChild(img); }
    else { if (img) body.appendChild(img); if (txt) body.appendChild(txt); }

    if (faceLabel === 'Back') {
      const knownBtn = mk('button', 'mby-rate-btn' + (fcState.rating === 'known' ? ' active-known' : ''), 'Got It'); knownBtn.type = 'button';
      const reviewBtn = mk('button', 'mby-rate-btn' + (fcState.rating === 'needsReview' ? ' active-review' : ''), 'Needs Review'); reviewBtn.type = 'button';
      const createRetry = MBY.helpers.createRetryBtn || ((onRetry, visible, label = 'Reset', compact = true) => {
        const b = mk('button', 'mby-retry-btn' + (compact ? ' is-compact' : '') + (visible ? '' : ' hidden'), label);
        b.type = 'button';
        b.addEventListener('click', () => { if (onRetry) onRetry(); });
        return b;
      });
      const resetBtn = createRetry(() => {
        fcState.rating = null;
        if (slideMetric) slideMetric.flashcardRating = null;
        knownBtn.classList.remove('active-known');
        reviewBtn.classList.remove('active-review');
        resetBtn.classList.add('hidden');
        if (onRated) onRated();
        ctx.notifyProgressChanged?.();
      }, !!fcState.rating, 'Reset', true);
      const rate = r => {
        fcState.rating = r; if (slideMetric) slideMetric.flashcardRating = r;
        knownBtn.classList.toggle('active-known', r === 'known');
        reviewBtn.classList.toggle('active-review', r === 'needsReview');
        resetBtn.classList.remove('hidden');
        if (onRated) onRated();
        ctx.notifyProgressChanged?.();
      };
      knownBtn.addEventListener('click', e => { e.stopPropagation(); rate('known'); });
      reviewBtn.addEventListener('click', e => { e.stopPropagation(); rate('needsReview'); });
      resetBtn.addEventListener('click', e => e.stopPropagation());
      body.appendChild(mk('div', 'mby-rating-row', null, [knownBtn, reviewBtn, resetBtn]));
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
