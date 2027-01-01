(function (MBY) {
  function buildSpotErrorCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), se = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab('SPOT THE ERROR')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'spot-error'));
    if (!ctx.gradedStateMap.has(slide.id)) ctx.gradedStateMap.set(slide.id, { selectedSpans: new Set(), pickedNoError: false, fixes: {}, checked: false, isCorrect: null });
    const st = ctx.gradedStateMap.get(slide.id);

    const promptMedia = se.imagePath ? mk('div', 'mby-prompt-media', null, [ctx.makeZoomImg(se.imagePath)]) : null;
    const stmtEl = mk('div', 'mby-spot-statement');
    const chipByIdx = new Map();
    const fixPanel = mk('div', 'mby-fix-input-panel');
    const fixRow = mk('div', 'mby-fix-input-row mby-collapse hidden', null, [mk('div', 'mby-collapse-inner', null, [fixPanel])]);
    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';

    function rebuildFixInputs(animate = true) {
      if (!se.requireFix) return;
      if (st.pickedNoError || st.selectedSpans.size === 0) {
        fixRow.classList.add('hidden');
        return;
      }
      const wasHidden = fixRow.classList.contains('hidden');
      const doBuild = () => {
        fixPanel.innerHTML = '';
        Array.from(st.selectedSpans).sort((a, b) => a - b).forEach(spanIdx => {
          const seg = se.segments.find(s => s.spanIndex === spanIdx);
          const group = mk('div', 'mby-fix-input-group');
          const label = mk('label', 'mby-fix-input-label', `Correction for "${ctx.htmlToPlainText(seg?.html || '')}":`);
          const inp = mk('input', 'mby-fix-input');
          inp.type = 'text'; inp.autocomplete = 'off'; inp.placeholder = 'Type the corrected wording...';
          if (st.fixes[spanIdx]) inp.value = st.fixes[spanIdx];
          inp.addEventListener('input', () => { st.fixes[spanIdx] = inp.value; ctx.refreshBottomQuestionStrip?.(); });
          inp.addEventListener('keydown', e => { if (e.key === 'Enter' && ctx.getGradingMode?.() !== 'deferred') { e.preventDefault(); checkBtn.click(); } });
          group.appendChild(label); group.appendChild(inp);
          fixPanel.appendChild(group);
        });
      };
      if (animate && !wasHidden && typeof animateLayoutHeights === 'function') {
        animateLayoutHeights(fixPanel, doBuild, { durationMs: 210 });
      } else {
        doBuild();
      }
      fixRow.classList.remove('hidden');
    }

    let noErrorBtn = null;
    (se.segments || []).forEach(seg => {
      if (!seg.isCandidate) {
        const sp = mk('span'); sp.innerHTML = seg.html; ctx.renderMathIn(sp);
        stmtEl.appendChild(sp);
        return;
      }
      const chipWrap = mk('span', 'mby-error-chip-wrap');
      const chip = mk('button', 'mby-error-chip'); chip.type = 'button';
      chip.innerHTML = seg.html; ctx.renderMathIn(chip);
      if (st.selectedSpans.has(seg.spanIndex)) chip.classList.add('selected');
      chip.addEventListener('click', () => {
        st.pickedNoError = false;
        if (noErrorBtn) noErrorBtn.classList.remove('selected');
        if (st.selectedSpans.has(seg.spanIndex)) { st.selectedSpans.delete(seg.spanIndex); chip.classList.remove('selected'); }
        else { st.selectedSpans.add(seg.spanIndex); chip.classList.add('selected'); }
        rebuildFixInputs();
        ctx.refreshBottomQuestionStrip?.();
      });
      chipWrap.appendChild(chip);
      chipByIdx.set(seg.spanIndex, { chip, seg });
      stmtEl.appendChild(chipWrap);
    });

    if (se.allowNoError) {
      noErrorBtn = mk('button', 'mby-no-error-btn' + (st.pickedNoError ? ' selected' : ''), 'No Error');
      noErrorBtn.type = 'button';
      noErrorBtn.addEventListener('click', () => {
        st.pickedNoError = !st.pickedNoError;
        noErrorBtn.classList.toggle('selected', st.pickedNoError);
        if (st.pickedNoError) {
          st.selectedSpans.clear();
          chipByIdx.forEach(({ chip }) => chip.classList.remove('selected'));
        }
        rebuildFixInputs();
        ctx.refreshBottomQuestionStrip?.();
      });
    }

    rebuildFixInputs(false);
    const feedback = mk('span');
    const explanationBox = MBY.helpers.createExplanationBox(se.explanationHtml, st.checked, ctx);
    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.selectedSpans.clear();
      st.pickedNoError = false;
      st.fixes = {};
      st.checked = false;
      st.isCorrect = null;
      const chipWraps = Array.from(stmtEl.querySelectorAll('.mby-error-chip-wrap'));
      const beforeRects = chipWraps.map(w => w.getBoundingClientRect());
      const clearBadges = () => {
        stmtEl.querySelectorAll('.mby-error-fix-badge').forEach(el => el.remove());
      };
      if (typeof animateLayoutHeights === 'function') animateLayoutHeights(stmtEl, clearBadges, { durationMs: 210 });
      else clearBadges();
      if (typeof flipElementFromRect === 'function') {
        requestAnimationFrame(() => {
          chipWraps.forEach((w, i) => flipElementFromRect(w, beforeRects[i], 210));
        });
      }
      chipByIdx.forEach(({ chip }) => chip.classList.remove('selected', 'correct', 'wrong', 'missed-error'));
      if (noErrorBtn) noErrorBtn.classList.remove('selected', 'correct', 'wrong');
      rebuildFixInputs(true);
      feedback.textContent = '';
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && (st.checked || (!st.pickedNoError && st.selectedSpans.size === 0))) return;
      let allOk = true;
      const applyBadges = () => {
        stmtEl.querySelectorAll('.mby-error-fix-badge').forEach(el => el.remove());

        if (se.noError) {
          allOk = st.pickedNoError && st.selectedSpans.size === 0;
          if (noErrorBtn) { noErrorBtn.classList.remove('correct', 'wrong'); noErrorBtn.classList.add('correct'); }
          chipByIdx.forEach(({ chip, seg }) => {
            chip.classList.remove('correct', 'wrong', 'missed-error');
            if (st.selectedSpans.has(seg.spanIndex)) chip.classList.add('wrong');
          });
        } else {
          if (st.pickedNoError) { allOk = false; noErrorBtn?.classList.add('wrong'); }
          else { noErrorBtn?.classList.remove('wrong', 'correct'); }

          chipByIdx.forEach(({ chip, seg }) => {
            const picked = st.selectedSpans.has(seg.spanIndex);
            chip.classList.remove('correct', 'wrong', 'missed-error');
            if (seg.isError) {
              if (picked) {
                const fixOk = !se.requireFix || MBY.helpers.evaluateRecallMatch(st.fixes[seg.spanIndex] || '', seg.corrections || [], true, false) !== 'wrong';
                chip.classList.add(fixOk ? 'correct' : 'wrong');
                if (!fixOk) allOk = false;
              } else {
                chip.classList.add('missed-error');
                allOk = false;
              }
              if (seg.corrections?.length) {
                const badge = mk('span', 'mby-error-fix-badge');
                badge.innerHTML = '→ ' + (seg.primaryCorrectionHtml || '');
                ctx.renderMathIn(badge);
                chip.insertAdjacentElement('beforebegin', badge);
              }
            } else if (picked) {
              chip.classList.add('wrong');
              allOk = false;
            }
          });
        }
      };
      const chipWraps = Array.from(stmtEl.querySelectorAll('.mby-error-chip-wrap'));
      const beforeRects = chipWraps.map(w => w.getBoundingClientRect());
      if (typeof animateLayoutHeights === 'function') animateLayoutHeights(stmtEl, applyBadges, { durationMs: 220 });
      else applyBadges();
      if (typeof flipElementFromRect === 'function') {
        requestAnimationFrame(() => {
          chipWraps.forEach((w, i) => flipElementFromRect(w, beforeRects[i], 220));
        });
      }

      st.checked = true; st.isCorrect = allOk;
      MBY.helpers.recordGradeAttempt(m, allOk);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    };

    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);
    MBY.helpers.mountCardTopActions?.(card, { checkBtn, retryBtn }, ctx, slide.id);
    const noErrorRow = noErrorBtn ? mk('div', 'mby-no-error-row', null, [noErrorBtn]) : null;
    card.appendChild(mk('div', 'mby-card-body', null, [promptMedia, stmtEl, noErrorRow, fixRow, explanationBox]));
    return card;
  }

  MBY.registerQuestion('spot-error', {
    label: 'Spot the Error',
    graded: true,
    render: buildSpotErrorCard,
    search: (q, parts, ctx) => {
      const se = q.specData;
      if (!se) return;
      (se.segments || []).forEach(s => { parts.push(ctx.htmlToPlainText(s.html)); if (s.corrections) parts.push(s.corrections.join(' ')); });
      if (se.explanationHtml) parts.push(ctx.htmlToPlainText(se.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? (q.specData.segments || []).map(s => ctx.htmlToPlainText(s.html)).join(' ') : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || st.pickedNoError || st.selectedSpans?.size > 0));
    },
    summarizeAnswer: (q, ctx) => {
      const se = q.specData;
      if (!se) return { answer: '', explanationHtml: '' };
      if (se.noError) return { answer: 'No error', explanationHtml: se.explanationHtml || '' };
      const fixes = (se.segments || []).filter(s => s.isError).map(s => `${ctx.htmlToPlainText(s.html)} → ${(s.corrections || []).join(' / ')}`);
      return { answer: fixes.join('; '), explanationHtml: se.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
