(function (MBY) {
  function buildFillBlankCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), fb = slide.fillBlank;
    const card = mk('div', 'mby-card', null, [createUpperTab('FILL IN THE BLANK')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'fill-blank'));
    if (!ctx.gradedStateMap.has(slide.id)) ctx.gradedStateMap.set(slide.id, { values: [], checked: false, isCorrect: null, overridden: false });
    const st = ctx.gradedStateMap.get(slide.id);

    let html = fb.promptHtml || '';
    const placeholderAttr = fb.placeholder ? ` placeholder="${escapeHtml(fb.placeholder)}"` : '';
    (fb.blanks || []).forEach((b, idx) => {
      html = html.replace('MBYBLANKSLOT' + idx + 'END', `<span class="mby-blank-wrap" data-slot="${idx}"><input type="text" class="mby-blank-input" data-slot="${idx}" autocomplete="off" spellcheck="false"${placeholderAttr} /><span class="mby-blank-expected hidden" data-expected="${idx}"></span></span>`);
    });

    const promptEl = mk('div', 'mby-blank-prompt');
    promptEl.innerHTML = html;
    ctx.renderMathIn(promptEl);

    const inputs = Array.from(promptEl.querySelectorAll('.mby-blank-input'));
    const expectedEls = Array.from(promptEl.querySelectorAll('.mby-blank-expected'));
    inputs.forEach((inp, idx) => {
      if (st.values[idx]) inp.value = st.values[idx];
      inp.addEventListener('input', () => { st.values[idx] = inp.value; });
      inp.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); checkBtn.click(); } });
    });

    const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
    const overrideBtn = mk('button', 'mby-override-btn hidden', 'Override: Mark Correct'); overrideBtn.type = 'button';
    const feedback = mk('span');
    const explanationBox = MBY.helpers.createExplanationBox(fb.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.values = [];
      st.checked = false;
      st.isCorrect = null;
      st.overridden = false;
      inputs.forEach((inp, idx) => {
        inp.value = '';
        inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
        if (expectedEls[idx]) { expectedEls[idx].innerHTML = ''; expectedEls[idx].classList.add('hidden'); }
      });
      feedback.textContent = '';
      overrideBtn.classList.add('hidden');
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) { m.isCorrect = null; m.subItemResults = null; }
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    function applyGradeUi(allOk, anyFuzzy) {
      MBY.helpers.setFeedbackMessage(feedback, allOk ? (anyFuzzy ? 'Almost Correct!' : 'Correct!') : 'Review highlighted blanks.', allOk);
      overrideBtn.classList.toggle('hidden', allOk);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
    }

    checkBtn.addEventListener('click', () => {
      let allOk = true, anyFuzzy = false;
      const subResults = [];
      inputs.forEach((inp, idx) => {
        st.values[idx] = inp.value;
        const slot = fb.blanks[idx];
        const verdict = MBY.helpers.evaluateRecallMatch(inp.value, slot?.answers || [], fb.fuzzy, fb.caseSensitive);
        inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
        if (verdict === 'exact') { inp.classList.add('correct'); expectedEls[idx]?.classList.add('hidden'); }
        else if (verdict === 'fuzzy') { inp.classList.add('fuzzy-ok'); anyFuzzy = true; if (expectedEls[idx]) { expectedEls[idx].innerHTML = 'Accepted: ' + (slot?.primaryAnswerHtml || ''); ctx.renderMathIn(expectedEls[idx]); expectedEls[idx].classList.remove('hidden'); } }
        else { inp.classList.add('wrong'); allOk = false; if (expectedEls[idx]) { expectedEls[idx].innerHTML = 'Answer: ' + (slot?.primaryAnswerHtml || ''); ctx.renderMathIn(expectedEls[idx]); expectedEls[idx].classList.remove('hidden'); } }
        subResults.push({ subItemId: `blank-${idx + 1}`, label: slot?.answers?.[0] ? `Blank ${idx + 1} (${slot.answers[0]})` : `Blank ${idx + 1}`, passed: verdict !== 'wrong', selectedValue: inp.value || '' });
      });
      st.checked = true; st.isCorrect = allOk; st.overridden = false;
      if (m) m.subItemResults = subResults;
      MBY.helpers.recordGradeAttempt(m, allOk);
      applyGradeUi(allOk, anyFuzzy);
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    });

    overrideBtn.addEventListener('click', () => {
      st.isCorrect = true; st.overridden = true;
      inputs.forEach(inp => { inp.classList.remove('wrong'); inp.classList.add('correct'); });
      if (m) { m.isCorrect = true; if (Array.isArray(m.subItemResults)) m.subItemResults = m.subItemResults.map(r => ({ ...r, passed: true })); }
      MBY.helpers.setFeedbackMessage(feedback, 'Marked correct (self-override).', true);
      overrideBtn.classList.add('hidden');
      retryBtn.classList.remove('hidden');
      if (onAnswered) onAnswered();
    });

    card.appendChild(mk('div', 'mby-card-body', null, [promptEl, mk('div', 'mby-action-row', null, [checkBtn, overrideBtn, retryBtn, feedback]), explanationBox]));
    return card;
  }

  MBY.gradedKinds['fill-blank'] = true;
  MBY.kindLabels['fill-blank'] = 'Fill in the Blank';
  MBY.questions['fill-blank'] = buildFillBlankCard;
  MBY.search['fill-blank'] = (q, parts, ctx) => {
    if (!q.fillBlank) return;
    parts.push(ctx.htmlToPlainText(q.fillBlank.promptHtml).replace(/MBYBLANKSLOT\d+END/g, ' ___ '));
    (q.fillBlank.blanks || []).forEach(b => parts.push((b.answers || []).join(' ')));
    if (q.fillBlank.explanationHtml) parts.push(ctx.htmlToPlainText(q.fillBlank.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
