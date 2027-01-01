(function (MBY) {
  function buildMatchCard(slide, ctx, onAnswered) {
    const mt = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab('MATCHING')]); applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'match'));
    const st = ctx.gradedStateMap.get(slide.id) || {
      assignments: {},
      selectedOptId: null,
      checked: false,
      isCorrect: null,
      poolOrder: MBY.helpers.shuffleArray(mt.rightPool, mt.shuffleBank !== false, o => String(o.optionId)).map(o => o.optionId)
    };
    ctx.gradedStateMap.set(slide.id, st);

    const optById = new Map(mt.rightPool.map(o => [o.optionId, o]));
    const body = mk('div', 'mby-card-body');
    if (mt.titleHtml) {
      const tEl = mk('div', 'mby-diff-title');
      tEl.innerHTML = mt.titleHtml;
      ctx.renderMathIn(tEl);
      body.appendChild(tEl);
    }

    const renderRichContent = (container, html, imagePath) => {
      container.innerHTML = '';
      if (imagePath) {
        const img = mk('img', 'mby-match-thumb');
        img.src = imagePath;
        img.alt = ctx.htmlToPlainText(html) || 'Match item';
        img.loading = 'lazy';
        img.decoding = 'async';
        img.draggable = false;
        container.appendChild(img);
      }
      if (html) {
        const sp = mk('span');
        sp.innerHTML = html;
        ctx.renderMathIn(sp);
        container.appendChild(sp);
      }
    };

    const wrap = mk('div', 'mby-match-wrap');
    if (mt.leftHeaderHtml || mt.rightHeaderHtml) {
      const hdrRow = mk('div', 'mby-match-header-row');
      const lHdr = mk('div', 'mby-match-col-hdr');
      if (mt.leftHeaderHtml) { lHdr.innerHTML = mt.leftHeaderHtml; ctx.renderMathIn(lHdr); }
      const rHdr = mk('div', 'mby-match-col-hdr');
      if (mt.rightHeaderHtml) { rHdr.innerHTML = mt.rightHeaderHtml; ctx.renderMathIn(rHdr); }
      hdrRow.appendChild(lHdr);
      hdrRow.appendChild(rHdr);
      wrap.appendChild(hdrRow);
    }
    const rowsEl = mk('div', 'mby-match-rows');
    const bankEl = mk('div', 'mby-match-bank');
    wrap.appendChild(rowsEl);
    wrap.appendChild(bankEl);
    body.appendChild(wrap);

    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const feedback = mk('span', 'mby-feedback-inline');
    const explanationBox = MBY.helpers.createExplanationBox(mt.explanationHtml, st.checked, ctx);

    let pairEntries = [];
    const chipNodeMap = new Map();

    function assignOption(pairId, optId) {
      let fromRect = null;
      if (optId !== null && optId !== undefined) {
        const prevPair = pairEntries.find(e => st.assignments[e.pair.pairId] === optId);
        if (prevPair && prevPair.pair.pairId !== pairId) {
          fromRect = prevPair.valSpan.getBoundingClientRect();
        } else {
          fromRect = chipNodeMap.get(optId)?.getBoundingClientRect() || null;
        }
      }
      const doMutate = () => {
        if (optId !== null && optId !== undefined) {
          for (const [k, v] of Object.entries(st.assignments)) {
            if (v === optId) delete st.assignments[k];
          }
          st.assignments[pairId] = optId;
        } else {
          delete st.assignments[pairId];
        }
        st.selectedOptId = null;
        st.checked = false;
        st.isCorrect = null;
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        renderMatchUi();
        ctx.refreshBottomQuestionStrip?.();
      };
      const resizeTargets = [rowsEl, ...pairEntries.map(e => e.slotCol)];
      if (typeof animateLayoutHeights === 'function') {
        animateLayoutHeights(resizeTargets, doMutate, { durationMs: 220, clip: false });
      } else {
        doMutate();
      }
      if (fromRect && typeof flipElementFromRect === 'function') {
        const destEntry = pairEntries.find(e => e.pair.pairId === pairId);
        if (destEntry) requestAnimationFrame(() => flipElementFromRect(destEntry.valSpan, fromRect, 220));
      }
    }

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      const doRetry = () => {
        st.assignments = {};
        st.selectedOptId = null;
        st.checked = false;
        st.isCorrect = null;
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn.classList.add('hidden');
        renderMatchUi();
      };
      const resizeTargets = [rowsEl, ...pairEntries.map(e => e.slotCol)];
      if (typeof animateLayoutHeights === 'function') animateLayoutHeights(resizeTargets, doRetry, { durationMs: 220, clip: false });
      else doRetry();
      const m = ctx.metricById.get(slide.id); if (m) { m.isCorrect = null; m.subItemResults = null; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
    }, st.checked);

    pairEntries = mt.pairs.map(pair => {
      const row = mk('div', 'mby-match-row');
      const left = mk('div', 'mby-match-left');
      renderRichContent(left, pair.leftHtml, pair.leftImagePath);
      row.appendChild(left);

      const slotCol = mk('div', 'mby-match-slot-col');
      const slot = mk('button', 'mby-match-slot');
      slot.type = 'button';
      const valSpan = mk('span', 'mby-match-val');
      const clrSpan = mk('span', 'mby-diff-subnote mby-match-clr', '✕');
      clrSpan.addEventListener('click', e => { e.stopPropagation(); assignOption(pair.pairId, null); });
      const phSpan = mk('span', 'mby-diff-subnote', '(Click or drop match)');
      const fixSpan = mk('span', 'mby-diff-fix-badge');
      if (pair.rightHtml) {
        fixSpan.innerHTML = '→ ' + pair.rightHtml;
        ctx.renderMathIn(fixSpan);
      } else if (pair.rightImagePath) {
        fixSpan.textContent = '→ (See image)';
      }
      const fixWrap = mk('div', 'mby-match-fix-wrap mby-collapse hidden', null, [
        mk('div', 'mby-collapse-inner', null, [fixSpan])
      ]);

      MBY.helpers.bindDropTarget(slot, 'application/x-mby-match-opt', e => {
        const raw = e.dataTransfer?.getData('application/x-mby-match-opt');
        if (raw !== undefined && raw !== '') assignOption(pair.pairId, Number(raw));
      });
      slot.addEventListener('click', () => {
        if (st.selectedOptId !== null) assignOption(pair.pairId, st.selectedOptId);
        else if (st.assignments[pair.pairId] !== undefined) assignOption(pair.pairId, null);
      });
      slotCol.appendChild(slot);
      slotCol.appendChild(fixWrap);
      row.appendChild(slotCol);
      rowsEl.appendChild(row);
      return { pair, slotCol, slot, valSpan, clrSpan, phSpan, fixWrap };
    });

    st.poolOrder.map(id => optById.get(id)).filter(Boolean).forEach(opt => {
      const chip = mk('button', 'mby-match-chip' + (opt.imagePath ? ' has-img' : ''));
      chip.type = 'button';
      chip.draggable = true;
      chip.dataset.flipKey = String(opt.optionId);
      renderRichContent(chip, opt.html, opt.imagePath);
      chip.addEventListener('dragstart', e => {
        if (e.dataTransfer) { e.dataTransfer.setData('application/x-mby-match-opt', String(opt.optionId)); e.dataTransfer.effectAllowed = 'move'; }
      });
      chip.addEventListener('click', () => {
        st.selectedOptId = st.selectedOptId === opt.optionId ? null : opt.optionId;
        renderMatchUi();
      });
      chipNodeMap.set(opt.optionId, chip);
      bankEl.appendChild(chip);
    });

    function renderMatchUi() {
      pairEntries.forEach(({ pair, slot, valSpan, clrSpan, phSpan, fixWrap }) => {
        const optId = st.assignments[pair.pairId];
        const assigned = optId !== undefined ? optById.get(optId) : null;
        slot.classList.toggle('filled', !!assigned);
        slot.classList.toggle('target-ready', st.selectedOptId !== null);
        slot.classList.remove('correct', 'wrong');
        if (assigned) {
          if (valSpan.dataset.optId !== String(optId)) {
            valSpan.dataset.optId = String(optId);
            renderRichContent(valSpan, assigned.html, assigned.imagePath);
          }
          slot.replaceChildren(valSpan, clrSpan);
        } else {
          delete valSpan.dataset.optId;
          slot.replaceChildren(phSpan);
        }
        if (st.checked) {
          const ok = !!(assigned && assigned.correctPairId === pair.pairId);
          slot.classList.add(ok ? 'correct' : 'wrong');
          fixWrap.classList.toggle('hidden', ok);
        } else {
          fixWrap.classList.add('hidden');
        }
      });

      const usedOptIds = new Set(Object.values(st.assignments).filter(v => v !== undefined && v !== null));
      chipNodeMap.forEach((chip, optionId) => {
        chip.classList.toggle('used', usedOptIds.has(optionId));
        chip.classList.toggle('selected', st.selectedOptId === optionId);
      });
      retryBtn.classList.toggle('hidden', !st.checked);
    }

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && (st.checked || Object.keys(st.assignments).length === 0)) return;
      const subResults = mt.pairs.map(p => {
        const oid = st.assignments[p.pairId];
        const assigned = oid !== undefined ? optById.get(oid) : null;
        const passed = !!(assigned && assigned.correctPairId === p.pairId);
        return { subItemId: `pair-${p.pairId}`, label: ctx.htmlToPlainText(p.leftHtml) || `Pair ${p.pairId}`, passed, selectedValue: assigned ? ctx.htmlToPlainText(assigned.html) : '' };
      });
      const okCount = subResults.filter(r => r.passed).length;
      const ok = okCount === mt.pairs.length;
      st.checked = true;
      st.isCorrect = ok;
      const m = ctx.metricById.get(slide.id);
      if (m) m.subItemResults = subResults;
      MBY.helpers.recordGradeAttempt(m, ok);
      MBY.helpers.setFeedbackMessage(feedback, ok ? 'Correct!' : `${okCount} / ${mt.pairs.length} pairs correct.`, ok);
      if (explanationBox) explanationBox.classList.remove('hidden');
      renderMatchUi();
      if (onAnswered) onAnswered();
    };
    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);

    renderMatchUi();
    MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn }, ctx, slide.id);
    body.appendChild(feedback);
    if (explanationBox) body.appendChild(explanationBox);
    card.appendChild(body);
    return card;
  }

  MBY.registerQuestion('match', {
    label: 'Matching',
    graded: true,
    render: buildMatchCard,
    search: (q, parts, ctx) => {
      const mt = q.specData;
      if (!mt) return;
      if (mt.titleHtml) parts.push(ctx.htmlToPlainText(mt.titleHtml));
      (mt.pairs || []).forEach(p => { parts.push(ctx.htmlToPlainText(p.leftHtml)); parts.push(ctx.htmlToPlainText(p.rightHtml)); });
      if (mt.explanationHtml) parts.push(ctx.htmlToPlainText(mt.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData
      ? (ctx.htmlToPlainText(q.specData.titleHtml) || (q.specData.pairs || []).map(p => ctx.htmlToPlainText(p.leftHtml)).filter(Boolean).join(', '))
      : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || Object.keys(st.assignments || {}).length > 0));
    },
    summarizeAnswer: (q, ctx) => {
      const mt = q.specData;
      if (!mt) return { answer: '', explanationHtml: '' };
      const pairs = (mt.pairs || []).map(p => `${ctx.htmlToPlainText(p.leftHtml)} = ${ctx.htmlToPlainText(p.rightHtml)}`);
      return { answer: pairs.join('; '), explanationHtml: mt.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
