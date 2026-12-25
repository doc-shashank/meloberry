(function (MBY) {
  function buildMcqCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), mcq = slide.mcq;
    const card = mk('div', 'mby-card', null, [createUpperTab(mcq.isMultiCorrect ? 'MCQ (MULTI-CORRECT)' : 'MCQ')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq'));
    const prompt = mk('div', 'mby-prompt'); prompt.innerHTML = mcq.promptHtml; ctx.renderMathIn(prompt);
    const promptMedia = mcq.imagePath ? mk('div', 'mby-prompt-media', null, [ctx.makeZoomImg(mcq.imagePath)]) : null;
    const grid = mk('div', 'mby-options-grid');
    if (!ctx.mcqStateMap.has(slide.id)) ctx.mcqStateMap.set(slide.id, { selected: new Set(), checked: false, isCorrect: null });
    const st = ctx.mcqStateMap.get(slide.id);

    const optionBtns = mcq.options.map(opt => {
      const btn = mk('button', 'mby-option-btn'); btn.type = 'button';
      if (st.selected.has(opt.index)) btn.classList.add('selected');
      if (st.checked) btn.classList.add(opt.isCorrect ? 'correct' : (st.selected.has(opt.index) ? 'wrong' : 'x'));
      btn.classList.remove('x');
      if (opt.imagePath) btn.appendChild(mk('div', 'mby-option-media', null, [ctx.makeZoomImg(opt.imagePath)]));
      if (opt.textHtml) { const t = mk('div', 'mby-option-text'); t.innerHTML = opt.textHtml; ctx.renderMathIn(t); btn.appendChild(t); }
      btn.addEventListener('click', () => {
        if (!mcq.isMultiCorrect) { st.selected.clear(); optionBtns.forEach(b => b.classList.remove('selected')); }
        if (st.selected.has(opt.index)) { st.selected.delete(opt.index); btn.classList.remove('selected'); }
        else { st.selected.add(opt.index); btn.classList.add('selected'); }
      });
      grid.appendChild(btn); return btn;
    });

    const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
    const feedback = mk('span'); if (st.checked) MBY.helpers.renderMcqFeedback(feedback, st.isCorrect);
    const explanationBox = MBY.helpers.createExplanationBox(mcq.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.selected.clear();
      st.checked = false;
      st.isCorrect = null;
      optionBtns.forEach(b => b.classList.remove('selected', 'correct', 'wrong'));
      feedback.textContent = '';
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) { m.isCorrect = null; m.selectedDistractors = []; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    checkBtn.addEventListener('click', () => {
      let allCorrect = true;
      optionBtns.forEach((btn, i) => {
        const opt = mcq.options[i], picked = st.selected.has(opt.index);
        btn.classList.remove('correct', 'wrong');
        if (opt.isCorrect) btn.classList.add('correct'); else if (picked) btn.classList.add('wrong');
        if (picked !== opt.isCorrect) allCorrect = false;
      });
      st.checked = true; st.isCorrect = allCorrect;
      if (m) {
        m.selectedOptionIndices = Array.from(st.selected).sort((a, b) => a - b);
        m.selectedDistractors = mcq.options
          .filter(opt => st.selected.has(opt.index) && !opt.isCorrect)
          .map(opt => ctx.htmlToPlainText(opt.textHtml) || `Option ${opt.index}`);
      }
      MBY.helpers.recordGradeAttempt(m, allCorrect);
      MBY.helpers.renderMcqFeedback(feedback, allCorrect);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    });

    card.appendChild(mk('div', 'mby-card-body', null, [prompt, promptMedia, grid, mk('div', 'mby-action-row', null, [checkBtn, retryBtn, feedback]), explanationBox]));
    return card;
  }

  MBY.gradedKinds['mcq'] = true;
  MBY.kindLabels['mcq'] = 'MCQ';
  MBY.questions['mcq'] = buildMcqCard;
  MBY.search['mcq'] = (q, parts, ctx) => {
    if (!q.mcq) return;
    parts.push(ctx.htmlToPlainText(q.mcq.promptHtml));
    q.mcq.options.forEach(o => { if (o.textHtml) parts.push(ctx.htmlToPlainText(o.textHtml)); });
    if (q.mcq.explanationHtml) parts.push(ctx.htmlToPlainText(q.mcq.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
