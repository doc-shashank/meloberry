(function (MBY) {
  const mcqStateMap = new Map();

  function buildMcqCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), mcq = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab(mcq.isMultiCorrect ? 'MCQ (MULTI-CORRECT)' : 'MCQ')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq'));
    const prompt = mk('div', 'mby-prompt'); prompt.innerHTML = mcq.promptHtml; ctx.renderMathIn(prompt);
    const promptMedia = mcq.imagePath ? mk('div', 'mby-prompt-media', null, [ctx.makeZoomImg(mcq.imagePath)]) : null;
    const grid = mk('div', 'mby-options-grid');
    if (!mcqStateMap.has(slide.id)) {
      const order = MBY.helpers.shuffleArray
        ? MBY.helpers.shuffleArray(mcq.options, !!mcq.shuffleOptions, o => String(o.index)).map(o => o.index)
        : mcq.options.map(o => o.index);
      mcqStateMap.set(slide.id, { selected: new Set(), checked: false, isCorrect: null, order });
    }
    const st = mcqStateMap.get(slide.id);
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

  MBY.registerQuestion('mcq', {
    label: 'MCQ',
    graded: true,
    render: buildMcqCard,
    search: (q, parts, ctx) => {
      const mcq = q.specData;
      if (!mcq) return;
      parts.push(ctx.htmlToPlainText(mcq.promptHtml));
      mcq.options.forEach(o => {
        if (o.textHtml) parts.push(ctx.htmlToPlainText(o.textHtml));
        if (o.explanationHtml) parts.push(ctx.htmlToPlainText(o.explanationHtml));
      });
      if (mcq.explanationHtml) parts.push(ctx.htmlToPlainText(mcq.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? ctx.htmlToPlainText(q.specData.promptHtml) : ''),
    hasPendingAnswer: q => {
      const st = mcqStateMap.get(q.id);
      return !!(st && (st.selected?.size > 0 || st.checked));
    },
    summarizeAnswer: (q, ctx) => {
      const mcq = q.specData;
      if (!mcq) return { answer: '', explanationHtml: '' };
      const correct = (mcq.options || []).filter(o => o.isCorrect).map(o => ctx.htmlToPlainText(o.textHtml) || `Option ${o.index}`);
      return { answer: correct.join('; ') || '—', explanationHtml: mcq.explanationHtml || '' };
    },
    initTelemetry: (slide, metric) => {
      metric.selectedOptionIndices = [];
      metric.correctOptionIndices = (slide.specData?.options || []).filter(o => o.isCorrect).map(o => o.index);
      metric.selectedDistractors = [];
    },
    resetTelemetry: metric => {
      metric.selectedOptionIndices = [];
      metric.selectedDistractors = [];
    },
    formatReportDetails: (metric, parts) => {
      parts.push('Selected: [' + (metric.selectedOptionIndices || []).join(',') + ']');
    },
    progressBucket: 'answersBySlideId',
    serializeProgress: () => {
      const out = {};
      mcqStateMap.forEach((st, id) => {
        out[id] = {
          kind: 'mcq',
          selected: Array.from(st.selected || []).sort((a, b) => a - b),
          checked: Boolean(st.checked),
          isCorrect: st.isCorrect ?? null,
          ...(Array.isArray(st.order) && st.order.length > 0 ? { order: st.order.slice() } : {})
        };
      });
      return out;
    },
    restoreProgress: (savedEntries, ctx) => {
      if (!savedEntries || typeof savedEntries !== 'object') return;
      Object.entries(savedEntries).forEach(([id, entry]) => {
        if (!entry || entry.kind !== 'mcq') return;
        const sel = new Set(Array.isArray(entry.selected) ? entry.selected : []);
        const restoredMcq = { selected: sel, checked: Boolean(entry.checked), isCorrect: entry.isCorrect ?? null };
        if (Array.isArray(entry.order) && entry.order.length > 0) restoredMcq.order = entry.order.slice();
        mcqStateMap.set(id, restoredMcq);
        const m = ctx?.metricById?.get(id);
        if (m && entry.checked) {
          m.selectedOptionIndices = Array.from(sel).sort((a, b) => a - b);
          m.isCorrect = entry.isCorrect ?? null;
          m.checkAttempts = Math.max(1, m.checkAttempts || 0);
        }
      });
    },
    resetState: () => { mcqStateMap.clear(); }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
