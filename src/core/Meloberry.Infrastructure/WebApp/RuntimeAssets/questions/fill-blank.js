(function (MBY) {
  function buildFillBlankCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), fb = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab('FILL IN THE BLANK')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'fill-blank'));
    if (!ctx.gradedStateMap.has(slide.id)) ctx.gradedStateMap.set(slide.id, { values: [], checked: false, isCorrect: null, overridden: false });
    const st = ctx.gradedStateMap.get(slide.id);

    const promptMedia = fb.imagePath ? mk('div', 'mby-prompt-media', null, [ctx.makeZoomImg(fb.imagePath)]) : null;

    let html = fb.promptHtml || '';
    const placeholderAttr = fb.placeholder ? ` placeholder="${escapeHtml(fb.placeholder)}"` : '';
    (fb.blanks || []).forEach((b, idx) => {
      html = html.replace('MBYBLANKSLOT' + idx + 'END', `<span class="mby-blank-wrap" data-slot="${idx}"><input type="text" class="mby-blank-input" data-slot="${idx}" autocomplete="off" spellcheck="false"${placeholderAttr} /><span class="mby-blank-expected mby-blank-expected-anim" data-expected="${idx}"><span></span></span></span>`);
    });

    const promptEl = mk('div', 'mby-blank-prompt');
    promptEl.innerHTML = html;
    ctx.renderMathIn(promptEl);

    const inputs = Array.from(promptEl.querySelectorAll('.mby-blank-input'));
    const expectedEls = Array.from(promptEl.querySelectorAll('.mby-blank-expected'));
    inputs.forEach((inp, idx) => {
      if (st.values[idx]) inp.value = st.values[idx];
      inp.addEventListener('input', () => { st.values[idx] = inp.value; ctx.refreshBottomQuestionStrip?.(); });
      inp.addEventListener('keydown', e => { if (e.key === 'Enter' && ctx.getGradingMode?.() !== 'deferred') { e.preventDefault(); checkBtn.click(); } });
    });

    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const overrideBtn = mk('button', 'mby-override-btn hidden', 'Override'); overrideBtn.type = 'button';
    const explanationBox = MBY.helpers.createExplanationBox(fb.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.values = [];
      st.checked = false;
      st.isCorrect = null;
      st.overridden = false;
      const blankWraps = Array.from(promptEl.querySelectorAll('.mby-blank-wrap'));
      const beforeRects = blankWraps.map(w => w.getBoundingClientRect());
      const doClear = () => {
        inputs.forEach((inp, idx) => {
          inp.value = '';
          inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
          if (expectedEls[idx]) { expectedEls[idx].classList.remove('is-open'); }
        });
      };
      if (typeof animateLayoutHeights === 'function') animateLayoutHeights(promptEl, doClear, { durationMs: 220, clip: false });
      else doClear();
      if (typeof flipElementFromRect === 'function') {
        requestAnimationFrame(() => {
          blankWraps.forEach((w, i) => flipElementFromRect(w, beforeRects[i], 220));
        });
      }
      overrideBtn.classList.add('hidden');
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) { m.isCorrect = null; m.subItemResults = null; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && st.checked) return;
      if (deferredAuto && inputs.every(inp => !(inp.value || '').trim())) return;
      let allOk = true;
      const subResults = [];
      const blankWraps = Array.from(promptEl.querySelectorAll('.mby-blank-wrap'));
      const beforeRects = blankWraps.map(w => w.getBoundingClientRect());
      const doGrade = () => {
        inputs.forEach((inp, idx) => {
          st.values[idx] = inp.value;
          const slot = fb.blanks[idx];
          const verdict = MBY.helpers.evaluateRecallMatch(inp.value, slot?.answers || [], fb.fuzzy, fb.caseSensitive);
          inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
          const inner = expectedEls[idx]?.firstElementChild;
          if (verdict === 'exact') {
            inp.classList.add('correct');
            expectedEls[idx]?.classList.remove('is-open');
          } else if (verdict === 'fuzzy') {
            inp.classList.add('fuzzy-ok');
            if (inner) { inner.innerHTML = 'Accepted: ' + (slot?.primaryAnswerHtml || ''); ctx.renderMathIn(inner); expectedEls[idx].classList.add('is-open'); }
          } else {
            inp.classList.add('wrong');
            allOk = false;
            if (inner) { inner.innerHTML = 'Answer: ' + (slot?.primaryAnswerHtml || ''); ctx.renderMathIn(inner); expectedEls[idx].classList.add('is-open'); }
          }
          subResults.push({ subItemId: `blank-${idx + 1}`, label: slot?.answers?.[0] ? `Blank ${idx + 1} (${slot.answers[0]})` : `Blank ${idx + 1}`, passed: verdict !== 'wrong', selectedValue: inp.value || '' });
        });
      };
      if (typeof animateLayoutHeights === 'function') animateLayoutHeights(promptEl, doGrade, { durationMs: 220, clip: false });
      else doGrade();
      if (typeof flipElementFromRect === 'function') {
        requestAnimationFrame(() => {
          blankWraps.forEach((w, i) => flipElementFromRect(w, beforeRects[i], 220));
        });
      }
      st.checked = true; st.isCorrect = allOk; st.overridden = false;
      if (m) m.subItemResults = subResults;
      MBY.helpers.recordGradeAttempt(m, allOk);
      overrideBtn.classList.toggle('hidden', allOk);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    };

    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);

    overrideBtn.addEventListener('click', () => {
      st.isCorrect = true; st.overridden = true;
      inputs.forEach(inp => { inp.classList.remove('wrong'); inp.classList.add('correct'); });
      if (m) { m.isCorrect = true; if (Array.isArray(m.subItemResults)) m.subItemResults = m.subItemResults.map(r => ({ ...r, passed: true })); }
      overrideBtn.classList.add('hidden');
      retryBtn.classList.remove('hidden');
      if (onAnswered) onAnswered();
    });

    MBY.helpers.mountCardTopActions?.(card, { checkBtn, retryBtn, overrideBtn }, ctx, slide.id);
    card.appendChild(mk('div', 'mby-card-body', null, [promptMedia, promptEl, explanationBox]));
    return card;
  }

  MBY.registerQuestion('fill-blank', {
    label: 'Fill in the Blank',
    graded: true,
    render: buildFillBlankCard,
    search: (q, parts, ctx) => {
      const fb = q.specData;
      if (!fb) return;
      parts.push(ctx.htmlToPlainText(fb.promptHtml).replace(/MBYBLANKSLOT\d+END/g, ' ___ '));
      (fb.blanks || []).forEach(b => parts.push((b.answers || []).join(' ')));
      if (fb.explanationHtml) parts.push(ctx.htmlToPlainText(fb.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? ctx.htmlToPlainText(q.specData.promptHtml).replace(/MBYBLANKSLOT\d+END/g, '____') : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || (Array.isArray(st.values) && st.values.some(v => String(v || '').trim().length > 0))));
    },
    summarizeAnswer: q => {
      const fb = q.specData;
      if (!fb) return { answer: '', explanationHtml: '' };
      const ans = (fb.blanks || []).map((b, i) => `Blank ${i + 1}: ${(b.answers || []).join(' / ')}`);
      return { answer: ans.join('; '), explanationHtml: fb.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
