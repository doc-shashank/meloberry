(function (MBY) {
  function buildRelabelCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), rel = slide.specData;
    const mode = rel.mode || 'bank', styleCls = 'mby-mask-' + (rel.style || 'solid');
    const boxes = rel.boxes || [];
    const card = mk('div', 'mby-card', null, [createUpperTab('RELABEL THE IMAGE • ' + mode.toUpperCase())]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'relabel'));

    if (!ctx.gradedStateMap.has(slide.id)) {
      const bankPool = mode === 'bank'
        ? MBY.helpers.shuffleArray([...boxes.map(b => b.label), ...(rel.distractors || [])].map((lbl, idx) => ({ chipId: idx, label: lbl })), rel.shuffleBank !== false, it => `${it.chipId}:${it.label}`)
        : [];
      ctx.gradedStateMap.set(slide.id, {
        activeBoxIdx: boxes[0]?.index ?? null,
        revealed: new Set(),
        assignedChipByBox: {},
        bankPool,
        recallValues: {},
        checked: false,
        isCorrect: null,
        rating: null
      });
    }
    const st = ctx.gradedStateMap.get(slide.id);

    const layout = mk('div', 'mby-relabel-layout');
    if (rel.promptHtml) {
      const pEl = mk('div', 'mby-relabel-prompt');
      pEl.innerHTML = rel.promptHtml; ctx.renderMathIn(pEl);
      layout.appendChild(pEl);
    }

    const toolbar = mk('div', 'mby-relabel-toolbar');
    const zoomBtn = mk('button', 'mby-relabel-tool-btn', 'Zoom Image');
    zoomBtn.type = 'button';

    const stage = mk('div', 'mby-relabel-stage mby-callout-stage');
    const frame = mk('div', 'mby-callout-frame');
    const img = mk('img', 'mby-relabel-img');
    img.decoding = 'async';
    img.loading = 'lazy';
    img.src = rel.imagePath;
    img.alt = ctx.htmlToPlainText(rel.promptHtml) || 'Diagram to relabel';
    img.draggable = false;
    img.addEventListener('load', () => requestAnimationFrame(ctx.updateScrollDownHint));
    frame.appendChild(img);
    stage.appendChild(frame);

    const recallInputMap = new Map();
    const recallExpectedMap = new Map();
    let assignListEl = null, bankEl = null;

    const explanationBox = MBY.helpers.createExplanationBox(rel.explanationHtml, st.checked, ctx);

    let callout = null;
    const syncBoxVisuals = () => {
      if (!callout) return;
      boxes.forEach(b => {
        callout.setSlotState(b.index, {
          active: mode !== 'reveal' && st.activeBoxIdx === b.index,
          revealed: mode === 'reveal' && st.revealed.has(b.index)
        });
      });
    };

    let renderBankUi = null;
    let assignChipToBox = null;
    let actionRow = null;

    const onSlotClick = b => {
      if (mode === 'reveal') {
        if (st.revealed.has(b.index)) st.revealed.delete(b.index); else st.revealed.add(b.index);
        if (st.revealed.size >= boxes.length && explanationBox) explanationBox.classList.remove('hidden');
        syncBoxVisuals();
      } else if (mode === 'bank') {
        st.activeBoxIdx = b.index;
        syncBoxVisuals();
        if (renderBankUi) renderBankUi();
      } else {
        st.activeBoxIdx = b.index;
        syncBoxVisuals();
        recallInputMap.get(b.index)?.focus();
      }
    };

    const bindSlotInteractions = (el, b) => {
      el.addEventListener('click', () => onSlotClick(b));
      el.addEventListener('mouseenter', () => callout?.setSlotState(b.index, { hover: true }));
      el.addEventListener('mouseleave', () => callout?.setSlotState(b.index, { hover: false }));
      if (mode === 'bank') {
        MBY.helpers.bindDropTarget(el, 'application/x-mby-relabel-chip', e => {
          const raw = e.dataTransfer?.getData('application/x-mby-relabel-chip');
          if (raw !== undefined && raw !== '' && assignChipToBox) {
            const cid = Number(raw);
            if (!Number.isNaN(cid)) assignChipToBox(cid, b.index);
          }
        });
      }
    };

    // Compute normalized rects (with optional uniformMaskWidth expansion)
    const rawRectsByBox = boxes.map(b => MBY.helpers.effectiveRectsOf(b));
    let maxBoxW = 0;
    if (rel.uniformMaskWidth) {
      rawRectsByBox.forEach(list => list.forEach(r => { if (r[2] > maxBoxW) maxBoxW = r[2]; }));
    }
    const SVG_NS = 'http://www.w3.org/2000/svg';
    const maskSvg = document.createElementNS(SVG_NS, 'svg');
    maskSvg.setAttribute('class', 'mby-mask-svg');
    maskSvg.setAttribute('viewBox', '0 0 1000 1000');
    maskSvg.setAttribute('preserveAspectRatio', 'none');
    frame.appendChild(maskSvg);

    const overlayItems = boxes.map((b, bIdx) => {
      const baseRects = rawRectsByBox[bIdx];
      const rects = rel.uniformMaskWidth && maxBoxW > 0
        ? baseRects.map(r => {
            const cx = r[0] + r[2] * 0.5;
            const w = Math.min(1, maxBoxW);
            const x = Math.max(0, Math.min(1 - w, cx - w * 0.5));
            return [x, r[1], w, r[3]];
          })
        : baseRects;

      const unionD = MBY.helpers.computeRectUnionSvgPath ? MBY.helpers.computeRectUnionSvgPath(rects, 1000, 1000) : '';
      const pathEl = document.createElementNS(SVG_NS, 'path');
      pathEl.setAttribute('class', 'mby-mask-path ' + styleCls);
      if (unionD) pathEl.setAttribute('d', unionD);
      pathEl.setAttribute('role', 'button');
      pathEl.setAttribute('tabindex', '0');
      pathEl.setAttribute('aria-label', 'Mask ' + b.index);
      pathEl.addEventListener('keydown', e => {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); onSlotClick(b); }
      });
      bindSlotInteractions(pathEl, b);
      maskSvg.appendChild(pathEl);

      const badgeEl = mk('button', 'mby-callout-badge', String(b.index));
      badgeEl.type = 'button';
      badgeEl.title = 'Mask #' + b.index;
      badgeEl.setAttribute('aria-label', 'Mask ' + b.index);
      bindSlotInteractions(badgeEl, b);
      stage.appendChild(badgeEl);
      return { id: b.index, rects, rectEls: [pathEl], badgeEl };
    });

    zoomBtn.addEventListener('click', () => {
      const cloneOverlay = () => {
        const clone = maskSvg.cloneNode(true);
        clone.style.pointerEvents = 'none';
        return clone;
      };
      ctx.openZoomLightbox(rel.imagePath, ctx.htmlToPlainText(rel.promptHtml) || 'Relabel diagram', cloneOverlay);
    });

    callout = MBY.helpers.createCalloutOverlay(stage, frame, img, overlayItems, { avoidRects: rel.avoidRects || [] });

    if (mode === 'reveal') {
      const revAllBtn = mk('button', 'mby-relabel-tool-btn', 'Reveal All'); revAllBtn.type = 'button';
      const hideAllBtn = mk('button', 'mby-relabel-tool-btn', 'Hide All'); hideAllBtn.type = 'button';
      revAllBtn.addEventListener('click', () => {
        boxes.forEach(b => st.revealed.add(b.index));
        if (explanationBox) explanationBox.classList.remove('hidden');
        syncBoxVisuals();
      });
      hideAllBtn.addEventListener('click', () => {
        st.revealed.clear();
        syncBoxVisuals();
      });
      toolbar.appendChild(revAllBtn);
      toolbar.appendChild(hideAllBtn);
    }
    toolbar.appendChild(zoomBtn);
    layout.appendChild(toolbar);
    layout.appendChild(mk('div', 'mby-relabel-stage-wrap', null, [stage]));

    if (mode === 'reveal') {
      const feedback = mk('span', 'mby-feedback-inline');
      let retryBtn = null;
      const clearRevealState = () => {
        st.rating = null; st.checked = false; st.isCorrect = null;
        st.revealed.clear();
        callout.clearAllStates(['revealed', 'correct', 'wrong']);
        syncBoxVisuals();
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn?.classList.add('hidden');
        if (m) { m.isCorrect = null; m.flashcardRating = null; m.subItemResults = null; }
        if (onAnswered) onAnswered();
        ctx.notifyProgressChanged?.();
        ctx.refreshBottomQuestionStrip?.();
        requestAnimationFrame(ctx.updateScrollDownHint);
      };
      const ratingRow = MBY.helpers.createSelfRatingRow(st.rating, ratingKey => {
        const ok = ratingKey !== 'again' && ratingKey !== 'needsReview';
        st.rating = ratingKey; st.checked = true; st.isCorrect = ok;
        MBY.helpers.recordGradeAttempt(m, ok);
        if (m) m.flashcardRating = ratingKey;
        if (explanationBox) explanationBox.classList.remove('hidden');
        retryBtn?.classList.remove('hidden');
        if (onAnswered) onAnswered();
        ctx.refreshBottomQuestionStrip?.();
        requestAnimationFrame(ctx.updateScrollDownHint);
      }, clearRevealState);
      retryBtn = MBY.helpers.createRetryBtn(() => {
        ratingRow.sync(null);
        clearRevealState();
      }, !!st.rating);
      MBY.helpers.mountCardTopActions(card, { retryBtn }, ctx, slide.id);
      actionRow = mk('div', 'mby-action-row', null, [ratingRow.row, feedback]);
    } else if (mode === 'bank') {
      assignListEl = mk('div', 'mby-relabel-assignments');
      bankEl = mk('div', 'mby-relabel-bank');
      const chipById = new Map(st.bankPool.map(it => [it.chipId, it]));
      const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
      const feedback = mk('span', 'mby-feedback-inline');
      const assignRowMap = new Map();
      const bankChipElMap = new Map();

      boxes.forEach(b => {
        const row = mk('div', 'mby-relabel-assign-row');
        row.appendChild(mk('span', 'mby-mech-badge', String(b.index)));
        const valSpan = mk('span', 'mby-relabel-assign-val', '(Click or drag a label below)');
        row.appendChild(valSpan);
        const fixBadge = mk('span', 'mby-diff-fix-badge', 'Answer: ' + b.label);
        const fixWrap = mk('div', 'mby-relabel-fix-wrap mby-collapse hidden', null, [
          mk('div', 'mby-collapse-inner', null, [fixBadge])
        ]);
        row.appendChild(fixWrap);
        row.addEventListener('click', () => {
          st.activeBoxIdx = b.index;
          syncBoxVisuals();
          renderBankUi();
        });
        MBY.helpers.bindDropTarget(row, 'application/x-mby-relabel-chip', e => {
          const raw = e.dataTransfer?.getData('application/x-mby-relabel-chip');
          if (raw !== undefined && raw !== '') {
            const cid = Number(raw);
            if (!Number.isNaN(cid)) assignChipToBox(cid, b.index);
          }
        });
        assignListEl.appendChild(row);
        assignRowMap.set(b.index, { box: b, row, valSpan, fixWrap });
      });

      st.bankPool.forEach(item => {
        const chip = mk('button', 'mby-relabel-bank-chip mby-draggable', item.label);
        chip.type = 'button';
        chip.draggable = true;
        chip.addEventListener('dragstart', e => {
          if (e.dataTransfer) {
            e.dataTransfer.setData('application/x-mby-relabel-chip', String(item.chipId));
            e.dataTransfer.effectAllowed = 'copyMove';
          }
          chip.classList.add('is-dragging');
        });
        chip.addEventListener('dragend', () => chip.classList.remove('is-dragging'));
        chip.addEventListener('click', () => assignChipToBox(item.chipId, null));
        bankEl.appendChild(chip);
        bankChipElMap.set(item.chipId, chip);
      });

      assignChipToBox = (chipId, targetBoxIdx) => {
        const destIdx = targetBoxIdx ?? st.activeBoxIdx ?? boxes[0]?.index ?? null;
        if (destIdx === null) return;
        let fromRect = null;
        for (const [k, v] of Object.entries(st.assignedChipByBox)) {
          if (v === chipId && Number(k) !== destIdx) {
            fromRect = assignRowMap.get(Number(k))?.valSpan.getBoundingClientRect() || null;
          }
        }
        if (!fromRect) fromRect = bankChipElMap.get(chipId)?.getBoundingClientRect() || null;
        const doAssign = () => {
          for (const [k, v] of Object.entries(st.assignedChipByBox)) {
            if (v === chipId) delete st.assignedChipByBox[k];
          }
          st.assignedChipByBox[destIdx] = chipId;
          st.checked = false;
          st.isCorrect = null;
          callout.clearAllStates(['correct', 'wrong']);
          feedback.textContent = '';
          if (explanationBox) explanationBox.classList.add('hidden');
          const nextEmpty = boxes.find(b => st.assignedChipByBox[b.index] === undefined);
          if (nextEmpty) st.activeBoxIdx = nextEmpty.index;
          syncBoxVisuals();
          renderBankUi();
          ctx.refreshBottomQuestionStrip?.();
        };
        if (typeof animateLayoutHeights === 'function') animateLayoutHeights(assignListEl, doAssign, { durationMs: 210, clip: false });
        else doAssign();
        if (fromRect && typeof flipElementFromRect === 'function') {
          const destEntry = assignRowMap.get(destIdx);
          if (destEntry) requestAnimationFrame(() => flipElementFromRect(destEntry.valSpan, fromRect, 220));
        }
      };

      const retryBtn = MBY.helpers.createRetryBtn(() => {
        const doRetry = () => {
          st.assignedChipByBox = {};
          st.activeBoxIdx = boxes[0]?.index ?? null;
          st.checked = false;
          st.isCorrect = null;
          callout.clearAllStates(['correct', 'wrong', 'revealed']);
          feedback.textContent = '';
          if (explanationBox) explanationBox.classList.add('hidden');
          retryBtn.classList.add('hidden');
          syncBoxVisuals();
          renderBankUi();
        };
        if (typeof animateLayoutHeights === 'function') animateLayoutHeights(assignListEl, doRetry, { durationMs: 220, clip: false });
        else doRetry();
        if (m) { m.isCorrect = null; m.subItemResults = null; }
        if (onAnswered) onAnswered();
        ctx.notifyProgressChanged?.();
        ctx.refreshBottomQuestionStrip?.();
        requestAnimationFrame(ctx.updateScrollDownHint);
      }, st.checked);

      renderBankUi = () => {
        assignRowMap.forEach(({ box: b, row, valSpan, fixWrap }) => {
          const assignedId = st.assignedChipByBox[b.index];
          const assignedItem = assignedId !== undefined ? chipById.get(assignedId) : null;
          row.classList.toggle('active', st.activeBoxIdx === b.index);
          row.classList.remove('correct', 'wrong');
          valSpan.textContent = assignedItem ? assignedItem.label : '(Click or drag a label below)';
          if (st.checked) {
            const ok = !!(assignedItem && MBY.helpers.evaluateRecallMatch(assignedItem.label, [b.label, ...(b.aliases || [])], false, rel.caseSensitive) !== 'wrong');
            row.classList.add(ok ? 'correct' : 'wrong');
            fixWrap.classList.toggle('hidden', ok);
          } else {
            fixWrap.classList.add('hidden');
          }
        });

        const usedIds = new Set(Object.values(st.assignedChipByBox).filter(v => v !== undefined && v !== null));
        bankChipElMap.forEach((chip, chipId) => {
          chip.classList.toggle('used', usedIds.has(chipId));
        });
      };

      const runGrade = (deferredAuto = false) => {
        if (deferredAuto && (st.checked || Object.keys(st.assignedChipByBox).length === 0)) return;
        let allOk = true;
        const subResults = [];
        boxes.forEach(b => {
          const assignedId = st.assignedChipByBox[b.index];
          const assignedItem = assignedId !== undefined ? chipById.get(assignedId) : null;
          const ok = !!assignedItem && MBY.helpers.evaluateRecallMatch(assignedItem.label, [b.label, ...(b.aliases || [])], false, rel.caseSensitive) !== 'wrong';
          callout.setSlotState(b.index, { correct: ok, wrong: !ok, revealed: false });
          if (!ok) allOk = false;
          subResults.push({ subItemId: `pin-${b.index}`, label: b.label || `Pin #${b.index}`, passed: ok, selectedValue: assignedItem?.label || '' });
        });
        st.checked = true; st.isCorrect = allOk;
        if (m) m.subItemResults = subResults;
        renderBankUi();
        MBY.helpers.recordGradeAttempt(m, allOk);
        MBY.helpers.setFeedbackMessage(feedback, allOk ? 'All labels correct!' : '', allOk);
        retryBtn.classList.remove('hidden');
        if (explanationBox) explanationBox.classList.remove('hidden');
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      };
      checkBtn.addEventListener('click', () => runGrade(false));
      ctx.questionGraders?.set(slide.id, runGrade);

      renderBankUi();
      layout.appendChild(assignListEl);
      layout.appendChild(bankEl);
      MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn }, ctx, slide.id);
      actionRow = feedback;
    } else {
      const recallPanel = mk('div', 'mby-relabel-recall-panel');
      const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
      const overrideBtn = mk('button', 'mby-override-btn hidden', 'Override'); overrideBtn.type = 'button';
      const feedback = mk('span', 'mby-feedback-inline');

      boxes.forEach(b => {
        const row = mk('div', 'mby-relabel-recall-row');
        row.appendChild(mk('span', 'mby-mech-badge', String(b.index)));
        const inp = mk('input', 'mby-relabel-recall-input');
        inp.type = 'text'; inp.autocomplete = 'off'; inp.spellcheck = false; inp.placeholder = 'Label #' + b.index;
        if (st.recallValues[b.index]) inp.value = st.recallValues[b.index];
        inp.addEventListener('focus', () => { st.activeBoxIdx = b.index; syncBoxVisuals(); });
        inp.addEventListener('input', () => { st.recallValues[b.index] = inp.value; ctx.refreshBottomQuestionStrip?.(); });
        inp.addEventListener('keydown', e => { if (e.key === 'Enter' && ctx.getGradingMode?.() !== 'deferred') { e.preventDefault(); checkBtn.click(); } });
        const expInner = mk('span');
        const expEl = mk('span', 'mby-blank-expected mby-blank-expected-anim', null, [expInner]);
        recallInputMap.set(b.index, inp);
        recallExpectedMap.set(b.index, { wrap: expEl, inner: expInner });
        row.appendChild(inp);
        row.appendChild(expEl);
        recallPanel.appendChild(row);
      });

      const retryBtn = MBY.helpers.createRetryBtn(() => {
        st.recallValues = {};
        st.activeBoxIdx = boxes[0]?.index ?? null;
        st.checked = false;
        st.isCorrect = null;
        boxes.forEach(b => {
          const inp = recallInputMap.get(b.index), exp = recallExpectedMap.get(b.index);
          if (inp) { inp.value = ''; inp.classList.remove('correct', 'fuzzy-ok', 'wrong'); }
          if (exp) { exp.wrap.classList.remove('is-open'); }
        });
        callout.clearAllStates(['correct', 'wrong', 'revealed']);
        syncBoxVisuals();
        overrideBtn.classList.add('hidden');
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn.classList.add('hidden');
        if (m) { m.isCorrect = null; m.subItemResults = null; }
        if (onAnswered) onAnswered();
        ctx.notifyProgressChanged?.();
        ctx.refreshBottomQuestionStrip?.();
        requestAnimationFrame(ctx.updateScrollDownHint);
      }, st.checked);

      const runGrade = (deferredAuto = false) => {
        if (deferredAuto && (st.checked || boxes.every(b => !(recallInputMap.get(b.index)?.value || st.recallValues[b.index] || '').trim()))) return;
        let allOk = true, anyFuzzy = false;
        const subResults = [];
        boxes.forEach(b => {
          const inp = recallInputMap.get(b.index), exp = recallExpectedMap.get(b.index);
          const val = inp?.value || '';
          st.recallValues[b.index] = val;
          const verdict = MBY.helpers.evaluateRecallMatch(val, [b.label, ...(b.aliases || [])], rel.fuzzy, rel.caseSensitive);
          inp?.classList.remove('correct', 'fuzzy-ok', 'wrong');
          if (verdict === 'exact') {
            inp?.classList.add('correct'); callout.setSlotState(b.index, { correct: true, wrong: false, revealed: false }); exp?.wrap.classList.remove('is-open');
          } else if (verdict === 'fuzzy') {
            anyFuzzy = true; inp?.classList.add('fuzzy-ok'); callout.setSlotState(b.index, { correct: true, wrong: false, revealed: false });
            if (exp) { exp.inner.textContent = 'Accepted: ' + b.label; exp.wrap.classList.add('is-open'); }
          } else {
            allOk = false; inp?.classList.add('wrong'); callout.setSlotState(b.index, { correct: false, wrong: true, revealed: false });
            if (exp) { exp.inner.textContent = 'Answer: ' + b.label; exp.wrap.classList.add('is-open'); }
          }
          subResults.push({ subItemId: `pin-${b.index}`, label: b.label || `Pin #${b.index}`, passed: verdict !== 'wrong', selectedValue: val });
        });
        st.checked = true; st.isCorrect = allOk;
        if (m) m.subItemResults = subResults;
        MBY.helpers.recordGradeAttempt(m, allOk);
        MBY.helpers.setFeedbackMessage(feedback, allOk ? (anyFuzzy ? 'Almost Correct!' : 'All labels correct!') : '', allOk);
        overrideBtn.classList.toggle('hidden', allOk);
        retryBtn.classList.remove('hidden');
        if (explanationBox) explanationBox.classList.remove('hidden');
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      };
      checkBtn.addEventListener('click', () => runGrade(false));
      ctx.questionGraders?.set(slide.id, runGrade);

      overrideBtn.addEventListener('click', () => {
        st.isCorrect = true;
        boxes.forEach(b => {
          recallInputMap.get(b.index)?.classList.remove('wrong');
          recallInputMap.get(b.index)?.classList.add('correct');
          callout.setSlotState(b.index, { correct: true, wrong: false });
        });
        if (m) {
          m.isCorrect = true;
          if (Array.isArray(m.subItemResults)) m.subItemResults = m.subItemResults.map(r => ({ ...r, passed: true }));
        }
        feedback.textContent = 'Marked correct (self-override).';
        feedback.style.color = 'var(--ok)';
        feedback.classList.remove('hidden');
        overrideBtn.classList.add('hidden');
        retryBtn.classList.remove('hidden');
        if (onAnswered) onAnswered();
        ctx.notifyProgressChanged?.();
      });

      layout.appendChild(recallPanel);
      MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn, overrideBtn }, ctx, slide.id);
      actionRow = feedback;
    }

    syncBoxVisuals();
    card.appendChild(mk('div', 'mby-card-body', null, [layout, actionRow, explanationBox]));
    return card;
  }

  MBY.registerQuestion('relabel', {
    label: 'Relabel the Image',
    graded: true,
    render: buildRelabelCard,
    search: (q, parts, ctx) => {
      const rel = q.specData;
      if (!rel) return;
      if (rel.promptHtml) parts.push(ctx.htmlToPlainText(rel.promptHtml));
      (rel.boxes || []).forEach(b => { parts.push(b.label); if (b.aliases) parts.push(b.aliases.join(' ')); });
      if (rel.explanationHtml) parts.push(ctx.htmlToPlainText(rel.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData
      ? (ctx.htmlToPlainText(q.specData.promptHtml) || `Relabel (${(q.specData.boxes || []).length} labels)`)
      : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      if (!st) return false;
      return !!(st.checked
        || st.rating
        || Object.keys(st.assignedChipByBox || {}).length > 0
        || Object.values(st.recallValues || {}).some(v => String(v || '').trim().length > 0));
    },
    summarizeAnswer: q => {
      const rel = q.specData;
      if (!rel) return { answer: '', explanationHtml: '' };
      const labels = (rel.boxes || []).map((b, i) => `${i + 1}. ${b.label}`);
      return { answer: labels.join('; '), explanationHtml: rel.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
