(function (MBY) {
  function buildMcqCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), mcq = slide.mcq;
    const card = mk('div', 'mby-card', null, [createUpperTab(mcq.isMultiCorrect ? 'MCQ (MULTI-CORRECT)' : 'MCQ')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq'));
    const prompt = mk('div', 'mby-prompt'); prompt.innerHTML = mcq.promptHtml; ctx.renderMathIn(prompt);
    const promptMedia = mcq.imagePath ? mk('div', 'mby-prompt-media', null, [ctx.makeZoomImg(mcq.imagePath)]) : null;
    const grid = mk('div', 'mby-options-grid');
    if (!ctx.mcqStateMap.has(slide.id)) {
      const order = MBY.helpers.shuffleArray
        ? MBY.helpers.shuffleArray(mcq.options, !!mcq.shuffleOptions, o => String(o.index)).map(o => o.index)
        : mcq.options.map(o => o.index);
      ctx.mcqStateMap.set(slide.id, { selected: new Set(), checked: false, isCorrect: null, order });
    }
    const st = ctx.mcqStateMap.get(slide.id);
    if (!Array.isArray(st.order) || st.order.length === 0) {
      st.order = MBY.helpers.shuffleArray
        ? MBY.helpers.shuffleArray(mcq.options, !!mcq.shuffleOptions, o => String(o.index)).map(o => o.index)
        : mcq.options.map(o => o.index);
    }
    const optByIdx = new Map(mcq.options.map(o => [o.index, o]));
    const orderedOpts = st.order.map(i => optByIdx.get(i)).filter(Boolean);

    const optExpWraps = [];
    const optionBtns = orderedOpts.map(opt => {
      const btn = mk('button', 'mby-option-btn'); btn.type = 'button';
      if (st.selected.has(opt.index)) btn.classList.add('selected');
      if (st.checked) btn.classList.add(opt.isCorrect ? 'correct' : (st.selected.has(opt.index) ? 'wrong' : 'x'));
      btn.classList.remove('x');
      if (opt.imagePath) btn.appendChild(mk('div', 'mby-option-media', null, [ctx.makeZoomImg(opt.imagePath)]));
      if (opt.textHtml) { const t = mk('div', 'mby-option-text'); t.innerHTML = opt.textHtml; ctx.renderMathIn(t); btn.appendChild(t); }
      if (opt.explanationHtml) {
        const inner = mk('div', 'mby-option-exp-inner');
        inner.innerHTML = opt.explanationHtml;
        ctx.renderMathIn(inner);
        const expWrap = mk('div', 'mby-option-exp-wrap' + (st.checked ? ' is-open' : ''), null, [inner]);
        optExpWraps.push(expWrap);
        btn.appendChild(expWrap);
      }
      btn.addEventListener('click', () => {
        const wasSelected = st.selected.has(opt.index);
        if (!mcq.isMultiCorrect) {
          st.selected.clear();
          optionBtns.forEach(b => b.classList.remove('selected'));
          if (!wasSelected) { st.selected.add(opt.index); btn.classList.add('selected'); }
        } else {
          if (wasSelected) { st.selected.delete(opt.index); btn.classList.remove('selected'); }
          else { st.selected.add(opt.index); btn.classList.add('selected'); }
        }
        ctx.refreshBottomQuestionStrip?.();
      });
      grid.appendChild(btn); return btn;
    });

    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const explanationBox = MBY.helpers.createExplanationBox(mcq.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.selected.clear();
      st.checked = false;
      st.isCorrect = null;
      optionBtns.forEach(b => b.classList.remove('selected', 'correct', 'wrong'));
      optExpWraps.forEach(w => w.classList.remove('is-open'));
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) { m.isCorrect = null; m.selectedDistractors = []; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && st.checked) return;
      if (deferredAuto && st.selected.size === 0) return;
      let allCorrect = true;
      optionBtns.forEach((btn, i) => {
        const opt = orderedOpts[i], picked = st.selected.has(opt.index);
        btn.classList.remove('correct', 'wrong');
        if (opt.isCorrect) btn.classList.add('correct'); else if (picked) btn.classList.add('wrong');
        if (picked !== opt.isCorrect) allCorrect = false;
      });
      st.checked = true; st.isCorrect = allCorrect;
      optExpWraps.forEach(w => w.classList.add('is-open'));
      if (m) {
        m.selectedOptionIndices = Array.from(st.selected).sort((a, b) => a - b);
        m.selectedDistractors = mcq.options
          .filter(opt => st.selected.has(opt.index) && !opt.isCorrect)
          .map(opt => ctx.htmlToPlainText(opt.textHtml) || `Option ${opt.index}`);
      }
      MBY.helpers.recordGradeAttempt(m, allCorrect);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    };

    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);
    MBY.helpers.mountCardTopActions?.(card, { checkBtn, retryBtn }, ctx, slide.id);

    card.appendChild(mk('div', 'mby-card-body', null, [prompt, promptMedia, grid, explanationBox]));
    return card;
  }

  MBY.gradedKinds['mcq'] = true;
  MBY.kindLabels['mcq'] = 'MCQ';
  MBY.questions['mcq'] = buildMcqCard;
  MBY.search['mcq'] = (q, parts, ctx) => {
    if (!q.mcq) return;
    parts.push(ctx.htmlToPlainText(q.mcq.promptHtml));
    q.mcq.options.forEach(o => {
      if (o.textHtml) parts.push(ctx.htmlToPlainText(o.textHtml));
      if (o.explanationHtml) parts.push(ctx.htmlToPlainText(o.explanationHtml));
    });
    if (q.mcq.explanationHtml) parts.push(ctx.htmlToPlainText(q.mcq.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
