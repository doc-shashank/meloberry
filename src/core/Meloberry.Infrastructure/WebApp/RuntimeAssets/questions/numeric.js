(function (MBY) {
  function buildNumericCard(slide, ctx, onAnswered) {
    const num = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab('NUMERIC')]); applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'numeric'));
    const st = ctx.gradedStateMap.get(slide.id) || { value: '', checked: false, isCorrect: null };
    ctx.gradedStateMap.set(slide.id, st);

    const body = mk('div', 'mby-card-body');
    const imgPos = (num.imagePosition || 'above').toLowerCase();
    if (num.imagePath && imgPos !== 'below') body.appendChild(ctx.makeZoomImg(num.imagePath, 'Question diagram'));
    const promptEl = mk('div', 'mby-prompt');
    promptEl.innerHTML = num.promptHtml || '';
    ctx.renderMathIn(promptEl);
    body.appendChild(promptEl);
    if (num.imagePath && imgPos === 'below') body.appendChild(ctx.makeZoomImg(num.imagePath, 'Question diagram'));

    const input = mk('input', 'mby-numeric-input');
    input.type = 'text';
    input.inputMode = 'decimal';
    input.placeholder = num.placeholder || 'Enter numeric value...';
    input.value = st.value || '';

    const rowChildren = [input];
    if (num.unit) rowChildren.push(mk('span', 'mby-numeric-unit', num.unit));
    const rangeEl = mk('span', 'mby-numeric-range');
    rowChildren.push(rangeEl);
    const numericRow = mk('div', 'mby-numeric-row', null, rowChildren);
    body.appendChild(numericRow);

    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const feedback = mk('span', 'mby-feedback-inline');
    const explanationBox = MBY.helpers.createExplanationBox(num.explanationHtml, st.checked, ctx);

    const tolRadius = num.toleranceMode === 'percent' ? Math.abs(num.answer * (num.tolerance / 100)) : Math.abs(num.tolerance);
    const fmtNum = v => {
      if (!Number.isFinite(v)) return String(v);
      const rounded = Number(v.toPrecision(6));
      return Math.abs(rounded) < 1e-12 ? '0' : String(rounded);
    };

    function syncVisual(animate = true) {
      const updateRange = () => {
        input.classList.remove('correct', 'wrong');
        if (st.checked) {
          input.classList.add(st.isCorrect ? 'correct' : 'wrong');
          const unitTxt = num.unit ? ` ${num.unit}` : '';
          if (tolRadius > 0) rangeEl.textContent = `Accepted: ${fmtNum(num.answer - tolRadius)} .. ${fmtNum(num.answer + tolRadius)}${unitTxt}`;
          else rangeEl.textContent = `Exact answer: ${fmtNum(num.answer)}${unitTxt}`;
          rangeEl.classList.add('is-visible');
          let msg = st.isCorrect ? 'Correct!' : 'Out of accepted range.';
          if (!st.isCorrect && Number.isFinite(st.parsedValue) && num.answer !== 0) {
            const pctOff = Math.abs((st.parsedValue - num.answer) / num.answer) * 100;
            msg = `Out of accepted range (off by ${pctOff.toFixed(1)}%).`;
          }
          MBY.helpers.setFeedbackMessage(feedback, msg, st.isCorrect);
          if (explanationBox) explanationBox.classList.remove('hidden');
        } else {
          rangeEl.textContent = '';
          rangeEl.classList.remove('is-visible');
          feedback.textContent = '';
          if (explanationBox) explanationBox.classList.add('hidden');
        }
        retryBtn.classList.toggle('hidden', !st.checked);
      };
      if (animate && typeof animateLayoutHeights === 'function') animateLayoutHeights(numericRow, updateRange, { durationMs: 200 });
      else updateRange();
    }

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.value = ''; st.parsedValue = NaN; st.checked = false; st.isCorrect = null;
      input.value = '';
      syncVisual();
      const m = ctx.metricById.get(slide.id); if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
    }, st.checked);

    input.addEventListener('input', () => {
      st.value = input.value;
      if (st.checked) { st.checked = false; st.isCorrect = null; syncVisual(); }
      ctx.refreshBottomQuestionStrip?.();
    });
    function runGrade(deferredAuto = false) {
      if (deferredAuto && (st.checked || !(st.value || '').trim())) return;
      let cleaned = (st.value || '').trim().replace(/,/g, '');
      const allUnits = [num.unit, ...(Array.isArray(num.unitAliases) ? num.unitAliases : [])]
        .filter(u => typeof u === 'string' && u.trim().length > 0)
        .map(u => u.trim())
        .sort((a, b) => b.length - a.length);
      for (const u of allUnits) {
        const escUnit = u.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        const re = new RegExp('\\s*' + escUnit + '$', 'i');
        if (re.test(cleaned)) {
          cleaned = cleaned.replace(re, '').trim();
          break;
        }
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
    input.addEventListener('keydown', e => { if (e.key === 'Enter' && ctx.getGradingMode?.() !== 'deferred') { e.preventDefault(); runGrade(false); } });
    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);

    syncVisual(false);
    MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn }, ctx, slide.id);
    body.appendChild(feedback);
    if (explanationBox) body.appendChild(explanationBox);
    card.appendChild(body);
    return card;
  }

  MBY.registerQuestion('numeric', {
    label: 'Numeric',
    graded: true,
    render: buildNumericCard,
    search: (q, parts, ctx) => {
      const num = q.specData;
      if (!num) return;
      parts.push(ctx.htmlToPlainText(num.promptHtml));
      if (num.unit) parts.push(num.unit);
      if (num.explanationHtml) parts.push(ctx.htmlToPlainText(num.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? ctx.htmlToPlainText(q.specData.promptHtml) : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || String(st.value || '').trim().length > 0));
    },
    summarizeAnswer: q => {
      const num = q.specData;
      if (!num) return { answer: '', explanationHtml: '' };
      const unit = num.unit ? ` ${num.unit}` : '';
      return { answer: `${num.answer}${unit} (±${num.tolerance}${num.toleranceMode === 'percent' ? '%' : ''})`, explanationHtml: num.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
