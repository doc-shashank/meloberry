(function (MBY) {
  function buildClassifyCard(slide, ctx, onAnswered) {
    const cl = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab('CLASSIFICATION')]); applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'classify'));
    const st = ctx.gradedStateMap.get(slide.id) || {
      placements: {},
      selectedItemId: null,
      checked: false,
      isCorrect: null,
      order: MBY.helpers.shuffleArray(cl.items, cl.shuffleBank !== false, it => String(it.itemId)).map(it => it.itemId)
    };
    ctx.gradedStateMap.set(slide.id, st);

    const bucketNameById = new Map(cl.buckets.map(b => [b.bucketId, ctx.htmlToPlainText(b.nameHtml)]));

    const body = mk('div', 'mby-card-body');
    if (cl.titleHtml) {
      const titleEl = mk('div', 'mby-diff-title');
      titleEl.innerHTML = cl.titleHtml;
      ctx.renderMathIn(titleEl);
      body.appendChild(titleEl);
    }

    const poolEl = mk('div', 'mby-classify-pool');
    const bucketsEl = mk('div', 'mby-classify-buckets');
    const classifyWrap = mk('div', 'mby-classify-wrap', null, [poolEl, bucketsEl]);
    body.appendChild(classifyWrap);

    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const feedback = mk('span', 'mby-feedback-inline');
    const explanationBox = MBY.helpers.createExplanationBox(cl.explanationHtml, st.checked, ctx);

    let bucketEntries = [];
    const getResizeEls = () => [poolEl, ...bucketEntries.map(b => b.box)];

    function assignItem(itemId, bucketId) {
      const doMutate = () => {
        if (bucketId === null || bucketId === undefined) delete st.placements[itemId];
        else st.placements[itemId] = bucketId;
        st.selectedItemId = null;
        st.checked = false;
        st.isCorrect = null;
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        renderClassifyUi();
        ctx.refreshBottomQuestionStrip?.();
      };
      if (MBY.helpers.flipAnimate) MBY.helpers.flipAnimate(classifyWrap, '.mby-classify-chip', el => el.dataset.flipKey, doMutate, 220, { resizeEls: getResizeEls() });
      else doMutate();
    }

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      const doRetry = () => {
        st.placements = {};
        st.selectedItemId = null;
        st.checked = false;
        st.isCorrect = null;
        st.order = MBY.helpers.shuffleArray(cl.items, cl.shuffleBank !== false, it => String(it.itemId)).map(it => it.itemId);
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn.classList.add('hidden');
        renderClassifyUi();
      };
      if (MBY.helpers.flipAnimate) MBY.helpers.flipAnimate(classifyWrap, '.mby-classify-chip', el => el.dataset.flipKey, doRetry, 240, { resizeEls: getResizeEls() });
      else doRetry();
      const m = ctx.metricById.get(slide.id); if (m) { m.isCorrect = null; m.subItemResults = null; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
    }, st.checked);

    const hasDistractors = cl.items.some(it => it.isDistractor || it.bucketId === null || it.bucketId === undefined);
    const poolEmptyEl = mk('span', 'mby-diff-subnote', hasDistractors ? 'Leave distractors here — click a chip or bucket to adjust.' : 'All items sorted — click a chip or bucket to adjust.');
    const chipEntryMap = new Map();
    cl.items.forEach(it => {
      const chip = mk('button', 'mby-classify-chip' + (it.imagePath ? ' has-img' : ''));
      chip.type = 'button';
      chip.draggable = true;
      chip.dataset.flipKey = String(it.itemId);
      if (it.imagePath) {
        const thumb = mk('img', 'mby-classify-thumb');
        thumb.src = it.imagePath;
        thumb.alt = ctx.htmlToPlainText(it.html) || 'Item image';
        thumb.loading = 'lazy';
        thumb.decoding = 'async';
        thumb.draggable = false;
        chip.appendChild(thumb);
      }
      if (it.html) {
        const span = mk('span');
        span.innerHTML = it.html;
        ctx.renderMathIn(span);
        chip.appendChild(span);
      }
      const fixSpan = mk('span', 'mby-classify-fix hidden');
      chip.appendChild(fixSpan);
      chip.addEventListener('dragstart', e => {
        if (e.dataTransfer) { e.dataTransfer.setData('application/x-mby-classify-item', String(it.itemId)); e.dataTransfer.effectAllowed = 'move'; }
      });
      chip.addEventListener('click', e => {
        e.stopPropagation();
        st.selectedItemId = st.selectedItemId === it.itemId ? null : it.itemId;
        renderClassifyUi();
      });
      chipEntryMap.set(it.itemId, { item: it, chip, fixSpan });
    });

    bucketEntries = cl.buckets.map(b => {
      const box = mk('div', 'mby-classify-bucket');
      const bTitle = mk('div', 'mby-classify-bucket-title');
      bTitle.innerHTML = b.nameHtml;
      ctx.renderMathIn(bTitle);
      box.appendChild(bTitle);
      const itemsRow = mk('div', 'mby-classify-bucket-items');
      box.appendChild(itemsRow);
      MBY.helpers.bindDropTarget(box, 'application/x-mby-classify-item', e => {
        const raw = e.dataTransfer?.getData('application/x-mby-classify-item');
        if (raw !== undefined && raw !== '') assignItem(Number(raw), b.bucketId);
      });
      box.addEventListener('click', () => { if (st.selectedItemId !== null) assignItem(st.selectedItemId, b.bucketId); });
      bucketsEl.appendChild(box);
      return { bucket: b, box, itemsRow };
    });

    MBY.helpers.bindDropTarget(poolEl, 'application/x-mby-classify-item', e => {
      const raw = e.dataTransfer?.getData('application/x-mby-classify-item');
      if (raw !== undefined && raw !== '') assignItem(Number(raw), null);
    });
    poolEl.addEventListener('click', () => { if (st.selectedItemId !== null) assignItem(st.selectedItemId, null); });

    const isItemCorrect = (item) => {
      const placed = st.placements[item.itemId];
      if (item.isDistractor || item.bucketId === null || item.bucketId === undefined) {
        return placed === undefined;
      }
      return placed === item.bucketId;
    };

    function renderClassifyUi() {
      chipEntryMap.forEach(({ item, chip, fixSpan }) => {
        chip.classList.toggle('selected', st.selectedItemId === item.itemId);
        chip.classList.remove('correct', 'wrong');
        fixSpan.classList.add('hidden');
        if (st.checked) {
          const ok = isItemCorrect(item);
          chip.classList.add(ok ? 'correct' : 'wrong');
          if (!ok) {
            const isDist = item.isDistractor || item.bucketId === null || item.bucketId === undefined;
            fixSpan.textContent = isDist ? '→ Distractor' : ('→ ' + (bucketNameById.get(item.bucketId) || ''));
            fixSpan.classList.remove('hidden');
          }
        }
      });

      const unplacedChips = st.order.filter(id => st.placements[id] === undefined).map(id => chipEntryMap.get(id)?.chip).filter(Boolean);
      if (unplacedChips.length === 0) poolEl.replaceChildren(poolEmptyEl);
      else poolEl.replaceChildren(...unplacedChips);

      bucketEntries.forEach(({ bucket, box, itemsRow }) => {
        box.classList.toggle('target-ready', st.selectedItemId !== null);
        const placedChips = st.order.filter(id => st.placements[id] === bucket.bucketId).map(id => chipEntryMap.get(id)?.chip).filter(Boolean);
        itemsRow.replaceChildren(...placedChips);
      });
      retryBtn.classList.toggle('hidden', !st.checked);
    }

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && (st.checked || Object.keys(st.placements).length === 0)) return;
      const subResults = cl.items.map(it => {
        const placedBucketId = st.placements[it.itemId];
        const passed = isItemCorrect(it);
        return { subItemId: `item-${it.itemId}`, label: ctx.htmlToPlainText(it.html) || `Item ${it.itemId}`, passed, selectedValue: placedBucketId !== undefined ? (bucketNameById.get(placedBucketId) || '') : '(pool)' };
      });
      const okCount = subResults.filter(r => r.passed).length;
      const ok = subResults.every(r => r.passed);
      st.checked = true;
      st.isCorrect = ok;
      const m = ctx.metricById.get(slide.id);
      if (m) m.subItemResults = subResults;
      MBY.helpers.recordGradeAttempt(m, ok);
      MBY.helpers.setFeedbackMessage(feedback, ok ? `Correct! All ${cl.items.length} items sorted.` : `${okCount} / ${cl.items.length} correct.`, ok);
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (MBY.helpers.flipAnimate) MBY.helpers.flipAnimate(classifyWrap, '.mby-classify-chip', el => el.dataset.flipKey, renderClassifyUi, 220, { resizeEls: getResizeEls() });
      else renderClassifyUi();
      if (onAnswered) onAnswered();
    };
    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);

    renderClassifyUi();
    MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn }, ctx, slide.id);
    body.appendChild(feedback);
    if (explanationBox) body.appendChild(explanationBox);
    card.appendChild(body);
    return card;
  }

  MBY.registerQuestion('classify', {
    label: 'Classification',
    graded: true,
    render: buildClassifyCard,
    search: (q, parts, ctx) => {
      const cl = q.specData;
      if (!cl) return;
      if (cl.titleHtml) parts.push(ctx.htmlToPlainText(cl.titleHtml));
      (cl.buckets || []).forEach(b => parts.push(ctx.htmlToPlainText(b.nameHtml)));
      (cl.items || []).forEach(it => parts.push(ctx.htmlToPlainText(it.html)));
      if (cl.explanationHtml) parts.push(ctx.htmlToPlainText(cl.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData
      ? (ctx.htmlToPlainText(q.specData.titleHtml) || (q.specData.buckets || []).map(b => ctx.htmlToPlainText(b.nameHtml)).join(' / '))
      : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || Object.keys(st.placements || {}).length > 0));
    },
    summarizeAnswer: (q, ctx) => {
      const cl = q.specData;
      if (!cl) return { answer: '', explanationHtml: '' };
      const bMap = new Map((cl.buckets || []).map(b => [b.bucketId, ctx.htmlToPlainText(b.nameHtml)]));
      const items = (cl.items || []).map(it => {
        const isDist = it.isDistractor || it.bucketId === null || it.bucketId === undefined;
        return `${ctx.htmlToPlainText(it.html)} → ${isDist ? 'Distractor' : (bMap.get(it.bucketId) || '')}`;
      });
      return { answer: items.join('; '), explanationHtml: cl.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
