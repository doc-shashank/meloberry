(function (MBY) {
  const AR_OPTIONS_4 = [
    { code: 'both-explain', label: 'Both Assertion (A) and Reason (R) are true, and R is the correct explanation of A.' },
    { code: 'both-no-explain', label: 'Both Assertion (A) and Reason (R) are true, but R is NOT the correct explanation of A.' },
    { code: 'a-true-r-false', label: 'Assertion (A) is true, but Reason (R) is false.' },
    { code: 'a-false-r-true', label: 'Assertion (A) is false, but Reason (R) is true.' }
  ];
  const AR_OPTIONS_5 = [...AR_OPTIONS_4, { code: 'both-false', label: 'Both Assertion (A) and Reason (R) are false.' }];

  function buildAssertionReasonCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), ar = slide.specData;
    const options = Array.isArray(ar.customOptions) && ar.customOptions.length >= 2
      ? ar.customOptions.map(o => ({ code: o.code, labelHtml: o.labelHtml }))
      : (String(ar.scheme || '').toLowerCase() === '5opt' ? AR_OPTIONS_5 : AR_OPTIONS_4).map(o => ({ code: o.code, label: o.label }));
    const card = mk('div', 'mby-card', null, [createUpperTab('ASSERTION — REASON')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'assertion-reason'));
    if (!ctx.gradedStateMap.has(slide.id)) ctx.gradedStateMap.set(slide.id, { selectedCode: null, checked: false, isCorrect: null });
    const st = ctx.gradedStateMap.get(slide.id);

    const promptMedia = ar.imagePath ? mk('div', 'mby-prompt-media', null, [ctx.makeZoomImg(ar.imagePath)]) : null;
    const aText = mk('div', 'mby-ar-text'); aText.innerHTML = ar.assertionHtml; ctx.renderMathIn(aText);
    const rText = mk('div', 'mby-ar-text'); rText.innerHTML = ar.reasonHtml; ctx.renderMathIn(rText);
    const stack = mk('div', 'mby-ar-stack', null, [
      mk('div', 'mby-ar-box', null, [mk('div', 'mby-ar-label', 'Assertion (A)'), aText]),
      mk('div', 'mby-ar-box', null, [mk('div', 'mby-ar-label', 'Reason (R)'), rText])
    ]);

    const grid = mk('div', 'mby-options-grid');
    const optBtns = options.map(opt => {
      const btn = mk('button', 'mby-option-btn'); btn.type = 'button';
      if (opt.labelHtml) { btn.innerHTML = opt.labelHtml; ctx.renderMathIn(btn); }
      else btn.textContent = opt.label;
      if (st.selectedCode === opt.code) btn.classList.add('selected');
      btn.addEventListener('click', () => {
        const wasSelected = st.selectedCode === opt.code;
        st.selectedCode = wasSelected ? null : opt.code;
        optBtns.forEach(b => b.classList.remove('selected'));
        if (!wasSelected) btn.classList.add('selected');
        ctx.refreshBottomQuestionStrip?.();
      });
      grid.appendChild(btn);
      return btn;
    });

    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const explanationBox = MBY.helpers.createExplanationBox(ar.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.selectedCode = null;
      st.checked = false;
      st.isCorrect = null;
      optBtns.forEach(b => b.classList.remove('selected', 'correct', 'wrong'));
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && (st.checked || !st.selectedCode)) return;
      const isCorrect = st.selectedCode === ar.answer;
      optBtns.forEach((btn, idx) => {
        const code = options[idx].code;
        btn.classList.remove('correct', 'wrong');
        if (code === ar.answer) btn.classList.add('correct');
        else if (code === st.selectedCode) btn.classList.add('wrong');
      });
      st.checked = true; st.isCorrect = isCorrect;
      MBY.helpers.recordGradeAttempt(m, isCorrect);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    };

    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);
    MBY.helpers.mountCardTopActions?.(card, { checkBtn, retryBtn }, ctx, slide.id);

    card.appendChild(mk('div', 'mby-card-body', null, [promptMedia, stack, grid, explanationBox]));
    return card;
  }

  MBY.registerQuestion('assertion-reason', {
    label: 'Assertion–Reason',
    graded: true,
    render: buildAssertionReasonCard,
    search: (q, parts, ctx) => {
      const ar = q.specData;
      if (!ar) return;
      parts.push(ctx.htmlToPlainText(ar.assertionHtml));
      parts.push(ctx.htmlToPlainText(ar.reasonHtml));
      if (ar.explanationHtml) parts.push(ctx.htmlToPlainText(ar.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? 'A: ' + ctx.htmlToPlainText(q.specData.assertionHtml) : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || st.selectedCode));
    },
    summarizeAnswer: q => (q.specData
      ? { answer: q.specData.answer || '', explanationHtml: q.specData.explanationHtml || '' }
      : { answer: '', explanationHtml: '' })
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
