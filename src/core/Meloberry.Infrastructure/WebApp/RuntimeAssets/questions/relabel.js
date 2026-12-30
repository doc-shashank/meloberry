(function (MBY) {
  function buildRelabelCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), rel = slide.relabel;
    const mode = rel.mode || 'bank', styleCls = 'mby-mask-' + (rel.style || 'solid');
    const boxes = rel.boxes || [];
    const card = mk('div', 'mby-card', null, [createUpperTab('RELABEL THE IMAGE • ' + mode.toUpperCase())]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'relabel'));

    if (!ctx.gradedStateMap.has(slide.id)) {
      const bankPool = mode === 'bank'
        ? MBY.helpers.deterministicShuffle([...boxes.map(b => b.label), ...(rel.distractors || [])].map((lbl, idx) => ({ chipId: idx, label: lbl })), `${slide.id}:relbank`, it => `${it.chipId}:${it.label}`)
        : [];
      ctx.gradedStateMap.set(slide.id, {
        activeBoxIdx: boxes[0]?.index ?? null,
        revealed: new Set(),
        assignedChipByBox: {},
        bankPool,
        recallValues: {},
        checked: false,
        isCorrect: null,
        rating: null,
        zoomUnlocked: false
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
    const zoomBtn = mk('button', 'mby-relabel-tool-btn' + (st.zoomUnlocked ? '' : ' hidden'), 'Zoom Image');
    zoomBtn.type = 'button';
    zoomBtn.addEventListener('click', () => ctx.openZoomLightbox(rel.imagePath, ctx.htmlToPlainText(rel.promptHtml) || 'Relabel diagram'));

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

    const unlockZoom = () => { st.zoomUnlocked = true; zoomBtn.classList.remove('hidden'); };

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
        if (st.revealed.size >= boxes.length) { unlockZoom(); if (explanationBox) explanationBox.classList.remove('hidden'); }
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

    const overlayItems = boxes.map(b => {
      const rects = MBY.helpers.effectiveRectsOf(b);
      const rectEls = rects.map(r => {
        const btn = mk('button', 'mby-mask-box ' + styleCls);
        btn.type = 'button';
        btn.style.left = (r[0] * 100) + '%';
        btn.style.top = (r[1] * 100) + '%';
        btn.style.width = (r[2] * 100) + '%';
        btn.style.height = (r[3] * 100) + '%';
        btn.title = 'Mask #' + b.index;
        btn.setAttribute('aria-label', 'Mask ' + b.index);
        bindSlotInteractions(btn, b);
        frame.appendChild(btn);
        return btn;
      });
      const badgeEl = mk('button', 'mby-callout-badge', String(b.index));
      badgeEl.type = 'button';
      badgeEl.title = 'Mask #' + b.index;
      badgeEl.setAttribute('aria-label', 'Mask ' + b.index);
      bindSlotInteractions(badgeEl, b);
      stage.appendChild(badgeEl);
      return { id: b.index, rects, rectEls, badgeEl };
    });

    callout = MBY.helpers.createCalloutOverlay(stage, frame, img, overlayItems, { avoidRects: rel.avoidRects || [] });

    if (mode === 'reveal') {
      const revAllBtn = mk('button', 'mby-relabel-tool-btn', 'Reveal All'); revAllBtn.type = 'button';
      const hideAllBtn = mk('button', 'mby-relabel-tool-btn', 'Hide All'); hideAllBtn.type = 'button';
      revAllBtn.addEventListener('click', () => {
        boxes.forEach(b => st.revealed.add(b.index));
        unlockZoom();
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
      const knownBtn = mk('button', 'mby-rate-btn' + (st.rating === 'known' ? ' active-known' : ''), 'Got It'); knownBtn.type = 'button';
      const reviewBtn = mk('button', 'mby-rate-btn' + (st.rating === 'needsReview' ? ' active-review' : ''), 'Needs Review'); reviewBtn.type = 'button';
      const feedback = mk('span');
      const retryBtn = MBY.helpers.createRetryBtn(() => {
        st.rating = null; st.checked = false; st.isCorrect = null;
        st.revealed.clear();
        knownBtn.classList.remove('active-known');
        reviewBtn.classList.remove('active-review');
        callout.clearAllStates(['revealed', 'correct', 'wrong']);
        syncBoxVisuals();
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn.classList.add('hidden');
        if (m) { m.isCorrect = null; m.flashcardRating = null; }
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      }, !!st.rating);
      const rate = r => {
        const ok = r === 'known';
        st.rating = r; st.checked = true; st.isCorrect = ok;
        unlockZoom();
        knownBtn.classList.toggle('active-known', ok);
        reviewBtn.classList.toggle('active-review', !ok);
        MBY.helpers.recordGradeAttempt(m, ok);
        if (m) m.flashcardRating = r;
        MBY.helpers.setFeedbackMessage(feedback, ok ? 'Marked as known!' : 'Flagged for review.', ok);
        retryBtn.classList.remove('hidden');
        if (explanationBox) explanationBox.classList.remove('hidden');
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      };
      knownBtn.addEventListener('click', () => rate('known'));
      reviewBtn.addEventListener('click', () => rate('needsReview'));
      actionRow = mk('div', 'mby-action-row', null, [knownBtn, reviewBtn, retryBtn, feedback]);
    } else if (mode === 'bank') {
      assignListEl = mk('div', 'mby-relabel-assignments');
      bankEl = mk('div', 'mby-relabel-bank');
      const chipById = new Map(st.bankPool.map(it => [it.chipId, it]));
      const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
      const feedback = mk('span');

      assignChipToBox = (chipId, targetBoxIdx) => {
        const destIdx = targetBoxIdx ?? st.activeBoxIdx ?? boxes[0]?.index ?? null;
        if (destIdx === null) return;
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
      };

      const retryBtn = MBY.helpers.createRetryBtn(() => {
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
        if (m) m.isCorrect = null;
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      }, st.checked);

      renderBankUi = () => {
        assignListEl.innerHTML = '';
        boxes.forEach(b => {
          const assignedId = st.assignedChipByBox[b.index];
          const assignedItem = assignedId !== undefined ? chipById.get(assignedId) : null;
          const row = mk('div', 'mby-relabel-assign-row' + (st.activeBoxIdx === b.index ? ' active' : ''));
          row.appendChild(mk('span', 'mby-mech-badge', String(b.index)));
          row.appendChild(mk('span', null, assignedItem ? assignedItem.label : '(Click or drag a label below)'));
          if (st.checked) {
            const ok = assignedItem && MBY.helpers.evaluateRecallMatch(assignedItem.label, [b.label, ...(b.aliases || [])], false, rel.caseSensitive) !== 'wrong';
            row.classList.add(ok ? 'correct' : 'wrong');
            if (!ok) row.appendChild(mk('span', 'mby-diff-fix-badge', 'Answer: ' + b.label));
          }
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
        });

        const usedIds = new Set(Object.values(st.assignedChipByBox).filter(v => v !== undefined && v !== null));
        bankEl.innerHTML = '';
        st.bankPool.forEach(item => {
          const chip = mk('button', 'mby-relabel-bank-chip mby-draggable' + (usedIds.has(item.chipId) ? ' used' : ''), item.label);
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
        });
      };

      checkBtn.addEventListener('click', () => {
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
        unlockZoom();
        renderBankUi();
        MBY.helpers.recordGradeAttempt(m, allOk);
        MBY.helpers.setFeedbackMessage(feedback, allOk ? 'All labels correct!' : 'Review highlighted boxes.', allOk);
        retryBtn.classList.remove('hidden');
        if (explanationBox) explanationBox.classList.remove('hidden');
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      });

      renderBankUi();
      layout.appendChild(assignListEl);
      layout.appendChild(bankEl);
      actionRow = mk('div', 'mby-action-row', null, [checkBtn, retryBtn, feedback]);
    } else {
      const recallPanel = mk('div', 'mby-relabel-recall-panel');
      const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
      const overrideBtn = mk('button', 'mby-override-btn hidden', 'Override: Mark Correct'); overrideBtn.type = 'button';
      const feedback = mk('span');

      boxes.forEach(b => {
        const row = mk('div', 'mby-relabel-recall-row');
        row.appendChild(mk('span', 'mby-mech-badge', String(b.index)));
        const inp = mk('input', 'mby-relabel-recall-input');
        inp.type = 'text'; inp.autocomplete = 'off'; inp.spellcheck = false; inp.placeholder = 'Label #' + b.index;
        if (st.recallValues[b.index]) inp.value = st.recallValues[b.index];
        inp.addEventListener('focus', () => { st.activeBoxIdx = b.index; syncBoxVisuals(); });
        inp.addEventListener('input', () => { st.recallValues[b.index] = inp.value; });
        inp.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); checkBtn.click(); } });
        const expEl = mk('span', 'mby-blank-expected hidden');
        recallInputMap.set(b.index, inp);
        recallExpectedMap.set(b.index, expEl);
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
          const inp = recallInputMap.get(b.index), expEl = recallExpectedMap.get(b.index);
          if (inp) { inp.value = ''; inp.classList.remove('correct', 'fuzzy-ok', 'wrong'); }
          if (expEl) { expEl.textContent = ''; expEl.classList.add('hidden'); }
        });
        callout.clearAllStates(['correct', 'wrong', 'revealed']);
        syncBoxVisuals();
        overrideBtn.classList.add('hidden');
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn.classList.add('hidden');
        if (m) m.isCorrect = null;
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      }, st.checked);

      checkBtn.addEventListener('click', () => {
        let allOk = true, anyFuzzy = false;
        const subResults = [];
        boxes.forEach(b => {
          const inp = recallInputMap.get(b.index), expEl = recallExpectedMap.get(b.index);
          const val = inp?.value || '';
          st.recallValues[b.index] = val;
          const verdict = MBY.helpers.evaluateRecallMatch(val, [b.label, ...(b.aliases || [])], rel.fuzzy, rel.caseSensitive);
          inp?.classList.remove('correct', 'fuzzy-ok', 'wrong');
          if (verdict === 'exact') {
            inp?.classList.add('correct'); callout.setSlotState(b.index, { correct: true, wrong: false, revealed: false }); expEl?.classList.add('hidden');
          } else if (verdict === 'fuzzy') {
            anyFuzzy = true; inp?.classList.add('fuzzy-ok'); callout.setSlotState(b.index, { correct: true, wrong: false, revealed: false });
            if (expEl) { expEl.textContent = 'Accepted: ' + b.label; expEl.classList.remove('hidden'); }
          } else {
            allOk = false; inp?.classList.add('wrong'); callout.setSlotState(b.index, { correct: false, wrong: true, revealed: false });
            if (expEl) { expEl.textContent = 'Answer: ' + b.label; expEl.classList.remove('hidden'); }
          }
          subResults.push({ subItemId: `pin-${b.index}`, label: b.label || `Pin #${b.index}`, passed: verdict !== 'wrong', selectedValue: val });
        });
        st.checked = true; st.isCorrect = allOk;
        if (m) m.subItemResults = subResults;
        unlockZoom();
        MBY.helpers.recordGradeAttempt(m, allOk);
        MBY.helpers.setFeedbackMessage(feedback, allOk ? (anyFuzzy ? 'Almost Correct!' : 'All labels correct!') : 'Review highlighted labels.', allOk);
        overrideBtn.classList.toggle('hidden', allOk);
        retryBtn.classList.remove('hidden');
        if (explanationBox) explanationBox.classList.remove('hidden');
        if (onAnswered) onAnswered();
        requestAnimationFrame(ctx.updateScrollDownHint);
      });

      overrideBtn.addEventListener('click', () => {
        st.isCorrect = true;
        boxes.forEach(b => {
          recallInputMap.get(b.index)?.classList.remove('wrong');
          recallInputMap.get(b.index)?.classList.add('correct');
          callout.setSlotState(b.index, { correct: true, wrong: false });
        });
        if (m) m.isCorrect = true;
        feedback.textContent = 'Marked correct (self-override).';
        feedback.style.color = 'var(--ok)';
        overrideBtn.classList.add('hidden');
        retryBtn.classList.remove('hidden');
        if (onAnswered) onAnswered();
      });

      layout.appendChild(recallPanel);
      actionRow = mk('div', 'mby-action-row', null, [checkBtn, overrideBtn, retryBtn, feedback]);
    }

    syncBoxVisuals();
    card.appendChild(mk('div', 'mby-card-body', null, [layout, actionRow, explanationBox]));
    return card;
  }

  MBY.gradedKinds['relabel'] = true;
  MBY.kindLabels['relabel'] = 'Relabel the Image';
  MBY.questions['relabel'] = buildRelabelCard;
  MBY.search['relabel'] = (q, parts, ctx) => {
    if (!q.relabel) return;
    if (q.relabel.promptHtml) parts.push(ctx.htmlToPlainText(q.relabel.promptHtml));
    (q.relabel.boxes || []).forEach(b => { parts.push(b.label); if (b.aliases) parts.push(b.aliases.join(' ')); });
    if (q.relabel.explanationHtml) parts.push(ctx.htmlToPlainText(q.relabel.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
