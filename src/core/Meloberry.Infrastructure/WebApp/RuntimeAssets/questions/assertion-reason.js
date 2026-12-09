(function (MBY) {
  const AR_OPTIONS_4 = [
    { code: 'both-explain', label: 'Both Assertion (A) and Reason (R) are true, and R is the correct explanation of A.' },
    { code: 'both-no-explain', label: 'Both Assertion (A) and Reason (R) are true, but R is NOT the correct explanation of A.' },
    { code: 'a-true-r-false', label: 'Assertion (A) is true, but Reason (R) is false.' },
    { code: 'a-false-r-true', label: 'Assertion (A) is false, but Reason (R) is true.' }
  ];
  const AR_OPTIONS_5 = [...AR_OPTIONS_4, { code: 'both-false', label: 'Both Assertion (A) and Reason (R) are false.' }];

  function buildAssertionReasonCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), ar = slide.assertionReason;
    const options = String(ar.scheme || '').toLowerCase() === '5opt' ? AR_OPTIONS_5 : AR_OPTIONS_4;
    const card = mk('div', 'mby-card', null, [createUpperTab('ASSERTION — REASON')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'assertion-reason'));
    if (!ctx.gradedStateMap.has(slide.id)) ctx.gradedStateMap.set(slide.id, { selectedCode: null, checked: false, isCorrect: null });
    const st = ctx.gradedStateMap.get(slide.id);

    const aText = mk('div', 'mby-ar-text'); aText.innerHTML = ar.assertionHtml; ctx.renderMathIn(aText);
    const rText = mk('div', 'mby-ar-text'); rText.innerHTML = ar.reasonHtml; ctx.renderMathIn(rText);
    const stack = mk('div', 'mby-ar-stack', null, [
      mk('div', 'mby-ar-box', null, [mk('div', 'mby-ar-label', 'Assertion (A)'), aText]),
      mk('div', 'mby-ar-box', null, [mk('div', 'mby-ar-label', 'Reason (R)'), rText])
    ]);

    const grid = mk('div', 'mby-options-grid');
    const optBtns = options.map(opt => {
      const btn = mk('button', 'mby-option-btn', opt.label); btn.type = 'button';
      if (st.selectedCode === opt.code) btn.classList.add('selected');
      btn.addEventListener('click', () => {
        st.selectedCode = opt.code;
        optBtns.forEach(b => b.classList.remove('selected'));
        btn.classList.add('selected');
      });
      grid.appendChild(btn);
      return btn;
    });

    const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
    const feedback = mk('span');
    const explanationBox = MBY.helpers.createExplanationBox(ar.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.selectedCode = null;
      st.checked = false;
      st.isCorrect = null;
      optBtns.forEach(b => b.classList.remove('selected', 'correct', 'wrong'));
      feedback.textContent = '';
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    checkBtn.addEventListener('click', () => {
      const isCorrect = st.selectedCode === ar.answer;
      optBtns.forEach((btn, idx) => {
        const code = options[idx].code;
        btn.classList.remove('correct', 'wrong');
        if (code === ar.answer) btn.classList.add('correct');
        else if (code === st.selectedCode) btn.classList.add('wrong');
      });
      st.checked = true; st.isCorrect = isCorrect;
      MBY.helpers.recordGradeAttempt(m, isCorrect);
      MBY.helpers.renderMcqFeedback(feedback, isCorrect);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    });

    card.appendChild(mk('div', 'mby-card-body', null, [stack, grid, mk('div', 'mby-action-row', null, [checkBtn, retryBtn, feedback]), explanationBox]));
    return card;
  }

  MBY.gradedKinds['assertion-reason'] = true;
  MBY.kindLabels['assertion-reason'] = 'Assertion–Reason';
  MBY.questions['assertion-reason'] = buildAssertionReasonCard;
  MBY.search['assertion-reason'] = (q, parts, ctx) => {
    if (!q.assertionReason) return;
    parts.push(ctx.htmlToPlainText(q.assertionReason.assertionHtml));
    parts.push(ctx.htmlToPlainText(q.assertionReason.reasonHtml));
    if (q.assertionReason.explanationHtml) parts.push(ctx.htmlToPlainText(q.assertionReason.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
