(function (MBY) {
  function buildCaseGroupCard(slide, ctx, onAnswered) {
    const cs = slide.caseGroup;
    const subQuestions = cs.questions || [];
    const card = mk('div', 'mby-card', null, [createUpperTab(cs.title ? 'CASE STUDY • ' + cs.title : 'CASE STUDY')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'case'));

    const st = ctx.gradedStateMap.get(slide.id) || { activePartIdx: 0, checked: false, isCorrect: null };
    ctx.gradedStateMap.set(slide.id, st);

    subQuestions.forEach((sq, idx) => {
      if (!ctx.metricById.has(sq.id)) {
        ctx.metricById.set(sq.id, {
          slideIndex: idx + 1, id: sq.id, kind: sq.kind, timeSpentMs: 0, visitedCount: 0,
          checkAttempts: ctx.isGradedKind(sq.kind) ? 0 : null,
          selectedOptionIndices: sq.kind === 'mcq' ? [] : null,
          correctOptionIndices: sq.kind === 'mcq' ? (sq.mcq?.options || []).filter(o => o.isCorrect).map(o => o.index) : null,
          firstTryCorrect: null, isCorrect: null, flipCount: sq.kind === 'flashcard' ? 0 : null, flashcardRating: null
        });
      }
    });

    const body = mk('div', 'mby-card-body');
    const useSplit = !!cs.imagePath || ctx.htmlToPlainText(cs.stemHtml || '').length > 160;
    const layout = mk('div', 'mby-case-layout' + (useSplit ? ' has-split' : ''));

    const stemBox = mk('div', 'mby-case-stem');
    const stemHeader = mk('div', 'mby-case-stem-head');
    stemHeader.appendChild(mk('span', 'mby-case-stem-badge', 'Case Stem'));
    const scoreBadge = mk('span', 'mby-step-counter');
    stemHeader.appendChild(scoreBadge);
    stemBox.appendChild(stemHeader);

    const stemContent = mk('div');
    stemContent.innerHTML = cs.stemHtml || '';
    ctx.renderMathIn(stemContent);
    stemBox.appendChild(stemContent);

    if (cs.imagePath) {
      const imgWrap = ctx.makeZoomImg(cs.imagePath, cs.title || 'Case figure');
      stemBox.appendChild(imgWrap);
      if (cs.captionHtml) {
        const capEl = mk('div', 'mby-figcaption');
        capEl.innerHTML = cs.captionHtml;
        ctx.renderMathIn(capEl);
        stemBox.appendChild(capEl);
      }
    }
    layout.appendChild(stemBox);

    const mainCol = mk('div', 'mby-case-main');
    const tabsRow = mk('div', 'mby-case-tabs');
    const subHost = mk('div', 'mby-case-subhost');
    const explanationBox = MBY.helpers.createExplanationBox(cs.explanationHtml, false, ctx);
    mainCol.appendChild(tabsRow);
    mainCol.appendChild(subHost);
    layout.appendChild(mainCol);
    body.appendChild(layout);
    if (explanationBox) body.appendChild(explanationBox);
    card.appendChild(body);

    function recomputeAggregate() {
      const gradedSubs = subQuestions.filter(sq => ctx.isGradedKind(sq.kind));
      const gradedMetrics = gradedSubs.map(sq => ctx.metricById.get(sq.id));
      const correctCount = gradedMetrics.filter(sm => sm?.isCorrect === true).length;
      const attemptsSum = gradedMetrics.reduce((acc, sm) => acc + (sm?.checkAttempts || 0), 0);
      const allChecked = gradedMetrics.length > 0 && gradedMetrics.every(sm => sm && sm.isCorrect !== null);
      const allCorrect = allChecked && gradedMetrics.every(sm => sm?.isCorrect === true);
      const allFirstTry = allChecked && gradedMetrics.every(sm => sm?.firstTryCorrect === true);
      const allFlashcardsRated = gradedSubs.length === 0 && subQuestions.length > 0 && subQuestions.every(sq => Boolean(ctx.metricById.get(sq.id)?.flashcardRating));

      scoreBadge.textContent = gradedSubs.length > 0
        ? `${correctCount} / ${gradedSubs.length} parts correct`
        : `${subQuestions.length} parts`;

      st.checked = allChecked;
      st.isCorrect = allChecked ? allCorrect : null;
      const parentMetric = ctx.metricById.get(slide.id);
      if (parentMetric) {
        parentMetric.checkAttempts = attemptsSum;
        parentMetric.isCorrect = allChecked ? allCorrect : null;
        parentMetric.firstTryCorrect = allChecked ? allFirstTry : null;
        parentMetric.subItemResults = subQuestions.map((sq, idx) => {
          const sm = ctx.metricById.get(sq.id);
          const fcR = String(sm?.flashcardRating || '').toLowerCase();
          const passed = sq.kind === 'flashcard'
            ? (fcR === 'known' || fcR === 'hard' || fcR === 'good' || fcR === 'easy')
            : (sm?.isCorrect === true);
          const sel = sq.kind === 'flashcard'
            ? (sm?.flashcardRating || null)
            : (Array.isArray(sm?.selectedOptionIndices) && sm.selectedOptionIndices.length > 0 ? '[' + sm.selectedOptionIndices.join(',') + ']' : null);
          return { subItemId: sq.id, label: `Part ${idx + 1} (${MBY.kindLabels[sq.kind] || sq.kind})`, passed, selectedValue: sel };
        });
      }
      if (explanationBox && (allChecked || allFlashcardsRated)) explanationBox.classList.remove('hidden');
    }

    const partNodeCache = new Map();
    subQuestions.forEach((_, idx) => {
      const tab = mk('button', 'mby-case-tab', `Part ${idx + 1}`);
      tab.type = 'button';
      tab.addEventListener('click', () => { st.activePartIdx = idx; renderTabsAndActiveSub(); });
      tabsRow.appendChild(tab);
    });

    function renderTabsOnly() {
      Array.from(tabsRow.children).forEach((tab, idx) => {
        const sq = subQuestions[idx];
        const sm = sq ? ctx.metricById.get(sq.id) : null;
        tab.classList.toggle('active', idx === st.activePartIdx);
        const fcR = String(sm?.flashcardRating || '').toLowerCase();
        const fcOk = fcR === 'known' || fcR === 'hard' || fcR === 'good' || fcR === 'easy';
        const fcBad = fcR === 'needsreview' || fcR === 'again';
        tab.classList.toggle('correct', !!(sm && (sm.isCorrect === true || (sm.isCorrect !== false && fcOk))));
        tab.classList.toggle('wrong', !!(sm && (sm.isCorrect === false || fcBad)));
      });
    }

    function renderTabsAndActiveSub() {
      recomputeAggregate();
      renderTabsOnly();
      partNodeCache.forEach(node => node.classList.add('hidden'));
      const activeIdx = Math.max(0, Math.min(st.activePartIdx, subQuestions.length - 1));
      const activeSq = subQuestions[activeIdx];
      if (activeSq) {
        let partNode = partNodeCache.get(activeIdx);
        if (!partNode) {
          partNode = ctx.renderSingleQuestionWidget(activeSq, () => {
            recomputeAggregate();
            renderTabsOnly();
            if (onAnswered) onAnswered();
          });
          partNodeCache.set(activeIdx, partNode);
          subHost.appendChild(partNode);
        }
        partNode.classList.remove('hidden');
      }
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    renderTabsAndActiveSub();
    return card;
  }

  MBY.gradedKinds['case'] = true;
  MBY.kindLabels['case'] = 'Case Study';
  MBY.questions['case'] = buildCaseGroupCard;
  MBY.search['case'] = (q, parts, ctx) => {
    if (!q.caseGroup) return;
    if (q.caseGroup.titleHtml) parts.push(ctx.htmlToPlainText(q.caseGroup.titleHtml));
    parts.push(ctx.htmlToPlainText(q.caseGroup.stemHtml));
    (q.caseGroup.questions || []).forEach(sq => MBY.search[sq.kind]?.(sq, parts, ctx));
    if (q.caseGroup.explanationHtml) parts.push(ctx.htmlToPlainText(q.caseGroup.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
