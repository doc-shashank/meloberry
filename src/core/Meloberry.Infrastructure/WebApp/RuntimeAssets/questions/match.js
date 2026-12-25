(function (MBY) {
  function buildMatchCard(slide, ctx, onAnswered) {
    const mt = slide.match;
    const card = mk('div', 'mby-card', null, [createUpperTab('MATCHING')]); applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'match'));
    const st = ctx.gradedStateMap.get(slide.id) || {
      assignments: {},
      selectedOptId: null,
      checked: false,
      isCorrect: null,
      poolOrder: MBY.helpers.deterministicShuffle(mt.rightPool, `${slide.id}:mth`, o => String(o.optionId)).map(o => o.optionId)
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

    const wrap = mk('div', 'mby-match-wrap');
    const rowsEl = mk('div', 'mby-match-rows');
    const bankEl = mk('div', 'mby-match-bank');
    wrap.appendChild(rowsEl);
    wrap.appendChild(bankEl);
    body.appendChild(wrap);

    const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
    const feedback = mk('span');
    const explanationBox = MBY.helpers.createExplanationBox(mt.explanationHtml, st.checked, ctx);

    function assignOption(pairId, optId) {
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
    }

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.assignments = {};
      st.selectedOptId = null;
      st.checked = false;
      st.isCorrect = null;
      feedback.textContent = '';
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      renderMatchUi();
      const m = ctx.metricById.get(slide.id); if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
    }, st.checked);

    const pairEntries = mt.pairs.map(pair => {
      const row = mk('div', 'mby-match-row');
      const left = mk('div', 'mby-match-left');
      left.innerHTML = pair.leftHtml;
      ctx.renderMathIn(left);
      row.appendChild(left);

      const slot = mk('button', 'mby-match-slot');
      slot.type = 'button';
      const valSpan = mk('span');
      const clrSpan = mk('span', 'mby-diff-subnote', '✕');
      clrSpan.addEventListener('click', e => { e.stopPropagation(); assignOption(pair.pairId, null); });
      const phSpan = mk('span', 'mby-diff-subnote', '(Click or drop match)');
      const fixSpan = mk('span', 'mby-diff-fix-badge hidden');
      fixSpan.innerHTML = '→ ' + pair.rightHtml;
      ctx.renderMathIn(fixSpan);

      MBY.helpers.bindDropTarget(slot, 'application/x-mby-match-opt', e => {
        const raw = e.dataTransfer?.getData('application/x-mby-match-opt');
        if (raw !== undefined && raw !== '') assignOption(pair.pairId, Number(raw));
      });
      slot.addEventListener('click', () => {
        if (st.selectedOptId !== null) assignOption(pair.pairId, st.selectedOptId);
        else if (st.assignments[pair.pairId] !== undefined) assignOption(pair.pairId, null);
      });
      row.appendChild(slot);
      rowsEl.appendChild(row);
      return { pair, slot, valSpan, clrSpan, phSpan, fixSpan };
    });

    const chipNodeMap = new Map();
    st.poolOrder.map(id => optById.get(id)).filter(Boolean).forEach(opt => {
      const chip = mk('button', 'mby-match-chip');
      chip.type = 'button';
      chip.draggable = true;
      chip.innerHTML = opt.html;
      ctx.renderMathIn(chip);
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
      pairEntries.forEach(({ pair, slot, valSpan, clrSpan, phSpan, fixSpan }) => {
        const optId = st.assignments[pair.pairId];
        const assigned = optId !== undefined ? optById.get(optId) : null;
        slot.classList.toggle('filled', !!assigned);
        slot.classList.toggle('target-ready', st.selectedOptId !== null);
        slot.classList.remove('correct', 'wrong');
        const slotNodes = [];
        if (assigned) {
          if (valSpan.dataset.optId !== String(optId)) {
            valSpan.dataset.optId = String(optId);
            valSpan.innerHTML = assigned.html;
            ctx.renderMathIn(valSpan);
          }
          slotNodes.push(valSpan, clrSpan);
        } else {
          delete valSpan.dataset.optId;
          slotNodes.push(phSpan);
        }
        if (st.checked) {
          const ok = !!(assigned && assigned.correctPairId === pair.pairId);
          slot.classList.add(ok ? 'correct' : 'wrong');
          fixSpan.classList.toggle('hidden', ok);
          if (!ok) slotNodes.push(fixSpan);
        } else {
          fixSpan.classList.add('hidden');
        }
        slot.replaceChildren(...slotNodes);
      });

      const usedOptIds = new Set(Object.values(st.assignments).filter(v => v !== undefined && v !== null));
      chipNodeMap.forEach((chip, optionId) => {
        chip.classList.toggle('used', usedOptIds.has(optionId));
        chip.classList.toggle('selected', st.selectedOptId === optionId);
      });
      retryBtn.classList.toggle('hidden', !st.checked);
    }

    checkBtn.addEventListener('click', () => {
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
    });

    renderMatchUi();
    body.appendChild(mk('div', 'mby-action-row', null, [checkBtn, retryBtn, feedback]));
    if (explanationBox) body.appendChild(explanationBox);
    card.appendChild(body);
    return card;
  }

  MBY.gradedKinds['match'] = true;
  MBY.kindLabels['match'] = 'Matching';
  MBY.questions['match'] = buildMatchCard;
  MBY.search['match'] = (q, parts, ctx) => {
    if (!q.match) return;
    if (q.match.titleHtml) parts.push(ctx.htmlToPlainText(q.match.titleHtml));
    (q.match.pairs || []).forEach(p => { parts.push(ctx.htmlToPlainText(p.leftHtml)); parts.push(ctx.htmlToPlainText(p.rightHtml)); });
    if (q.match.explanationHtml) parts.push(ctx.htmlToPlainText(q.match.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
