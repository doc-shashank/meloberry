(function (MBY) {
  function buildNumericCard(slide, ctx, onAnswered) {
    const num = slide.numeric;
    const card = mk('div', 'mby-card', null, [createUpperTab('NUMERIC')]); applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'numeric'));
    const st = ctx.gradedStateMap.get(slide.id) || { value: '', checked: false, isCorrect: null };
    ctx.gradedStateMap.set(slide.id, st);

    const body = mk('div', 'mby-card-body');
    if (num.imagePath) body.appendChild(ctx.makeZoomImg(num.imagePath, 'Question diagram'));
    const promptEl = mk('div', 'mby-prompt');
    promptEl.innerHTML = num.promptHtml || '';
    ctx.renderMathIn(promptEl);
    body.appendChild(promptEl);

    const input = mk('input', 'mby-numeric-input');
    input.type = 'text';
    input.inputMode = 'decimal';
    input.placeholder = num.placeholder || 'Enter numeric value...';
    input.value = st.value || '';

    const rowChildren = [input];
    if (num.unit) rowChildren.push(mk('span', 'mby-numeric-unit', num.unit));
    const rangeEl = mk('span', 'mby-numeric-range');
    rowChildren.push(rangeEl);
    body.appendChild(mk('div', 'mby-numeric-row', null, rowChildren));

    const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
    const feedback = mk('span');
    const explanationBox = MBY.helpers.createExplanationBox(num.explanationHtml, st.checked, ctx);

    const tolRadius = num.toleranceMode === 'percent' ? Math.abs(num.answer * (num.tolerance / 100)) : Math.abs(num.tolerance);
    const fmtNum = v => {
      if (!Number.isFinite(v)) return String(v);
      const rounded = Number(v.toPrecision(6));
      return Math.abs(rounded) < 1e-12 ? '0' : String(rounded);
    };

    function syncVisual() {
      input.classList.remove('correct', 'wrong');
      rangeEl.textContent = '';
      if (st.checked) {
        input.classList.add(st.isCorrect ? 'correct' : 'wrong');
        const unitTxt = num.unit ? ` ${num.unit}` : '';
        if (tolRadius > 0) rangeEl.textContent = `Accepted: ${fmtNum(num.answer - tolRadius)} .. ${fmtNum(num.answer + tolRadius)}${unitTxt}`;
        else rangeEl.textContent = `Exact answer: ${fmtNum(num.answer)}${unitTxt}`;
        let msg = st.isCorrect ? 'Correct!' : 'Out of accepted range.';
        if (!st.isCorrect && Number.isFinite(st.parsedValue) && num.answer !== 0) {
          const pctOff = Math.abs((st.parsedValue - num.answer) / num.answer) * 100;
          msg = `Out of accepted range (off by ${pctOff.toFixed(1)}%).`;
        }
        MBY.helpers.setFeedbackMessage(feedback, msg, st.isCorrect);
        if (explanationBox) explanationBox.classList.remove('hidden');
      } else {
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
      }
      retryBtn.classList.toggle('hidden', !st.checked);
    }

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.value = ''; st.parsedValue = NaN; st.checked = false; st.isCorrect = null;
      input.value = '';
      syncVisual();
      const m = ctx.metricById.get(slide.id); if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
    }, st.checked);

    input.addEventListener('input', () => {
      st.value = input.value;
      if (st.checked) { st.checked = false; st.isCorrect = null; syncVisual(); }
    });
    function gradeNumeric() {
      let cleaned = (st.value || '').trim().replace(/,/g, '');
      if (num.unit) {
        const escUnit = num.unit.trim().replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        cleaned = cleaned.replace(new RegExp('\\s*' + escUnit + '$', 'i'), '').trim();
      }
      const parsed = cleaned === '' ? NaN : Number(cleaned);
      const ok = Number.isFinite(parsed) && Math.abs(parsed - num.answer) <= tolRadius + 1e-9;
      st.checked = true;
      st.isCorrect = ok;
      st.parsedValue = parsed;
      MBY.helpers.recordGradeAttempt(ctx.metricById.get(slide.id), ok);
      syncVisual();
      if (onAnswered) onAnswered();
    }
    input.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); gradeNumeric(); } });
    checkBtn.addEventListener('click', gradeNumeric);

    syncVisual();
    body.appendChild(mk('div', 'mby-action-row', null, [checkBtn, retryBtn, feedback]));
    if (explanationBox) body.appendChild(explanationBox);
    card.appendChild(body);
    return card;
  }

  MBY.gradedKinds['numeric'] = true;
  MBY.kindLabels['numeric'] = 'Numeric';
  MBY.questions['numeric'] = buildNumericCard;
  MBY.search['numeric'] = (q, parts, ctx) => {
    if (!q.numeric) return;
    parts.push(ctx.htmlToPlainText(q.numeric.promptHtml));
    if (q.numeric.unit) parts.push(q.numeric.unit);
    if (q.numeric.explanationHtml) parts.push(ctx.htmlToPlainText(q.numeric.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
