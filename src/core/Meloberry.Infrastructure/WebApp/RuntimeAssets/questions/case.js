(function (MBY) {
  function buildCaseStudySlide(slide, ctx) {
    const questions = Array.isArray(slide.questions) ? slide.questions : [];
    const blocks = Array.isArray(slide.articleBlocks) ? slide.articleBlocks : [];
    const shell = mk('div', 'mby-case-study-shell');
    applySlideLayoutVars(shell, resolveSlideLayout(slide, 'case-study', 'case-study'));

    const headerBar = mk('div', 'mby-case-study-head');
    const titleWrap = mk('div', 'mby-case-study-title-wrap');
    titleWrap.appendChild(mk('span', 'mby-case-stem-badge', 'Case Study'));
    if (slide.title) titleWrap.appendChild(mk('h2', 'mby-case-study-title', slide.title));
    headerBar.appendChild(titleWrap);

    const mobileToggleBtn = mk('button', 'mby-case-mobile-toggle', 'Hide Vignette');
    mobileToggleBtn.type = 'button';
    mobileToggleBtn.setAttribute('aria-expanded', 'true');
    headerBar.appendChild(mobileToggleBtn);

    const scoreBadge = mk('span', 'mby-step-counter');
    headerBar.appendChild(scoreBadge);
    shell.appendChild(headerBar);

    const splitGrid = mk('div', 'mby-case-layout has-split');

    // Left Zone (Desktop) / Collapsible Top Sheet (Mobile): Scrollable Case Vignette
    const vignettePane = mk('aside', 'mby-case-vignette-pane');
    const vignetteHead = mk('div', 'mby-case-stem-head');
    vignetteHead.appendChild(mk('span', 'mby-case-pane-label', 'Case Vignette'));
    vignettePane.appendChild(vignetteHead);

    const vignetteBody = mk('div', 'mby-article-blocks mby-case-vignette-body');
    blocks.forEach(b => {
      const el = ctx.renderArticleBlock ? ctx.renderArticleBlock(b, slide) : null;
      if (el) vignetteBody.appendChild(el);
    });
    vignettePane.appendChild(vignetteBody);
    splitGrid.appendChild(vignettePane);

    let vignetteCollapsed = false;
    mobileToggleBtn.addEventListener('click', () => {
      vignetteCollapsed = !vignetteCollapsed;
      vignettePane.classList.toggle('is-collapsed', vignetteCollapsed);
      mobileToggleBtn.textContent = vignetteCollapsed ? 'Show Vignette' : 'Hide Vignette';
      mobileToggleBtn.setAttribute('aria-expanded', String(!vignetteCollapsed));
      requestAnimationFrame(ctx.updateScrollDownHint);
    });

    // Right Zone: Interactive Step-Through Case Questions
    const mainCol = mk('div', 'mby-case-main');
    const tabsRow = mk('div', 'mby-case-tabs');
    const qHost = mk('div', 'mby-case-subhost');
    mainCol.appendChild(tabsRow);
    mainCol.appendChild(qHost);
    splitGrid.appendChild(mainCol);
    shell.appendChild(splitGrid);

    const nodeCache = new Map();
    let currentQIdx = Math.max(0, Math.min(ctx.activeQuizQuestionIdx.get(slide.id) || 0, Math.max(0, questions.length - 1)));
    ctx.activeQuizQuestionIdx.set(slide.id, currentQIdx);

    function updateProgressUi() {
      const gradedQs = questions.filter(q => ctx.isGradedKind(q.kind));
      const correctCount = gradedQs.filter(q => ctx.metricById.get(q.id)?.isCorrect === true).length;
      scoreBadge.textContent = gradedQs.length > 0
        ? `Q${currentQIdx + 1}/${questions.length} · ${correctCount}/${gradedQs.length} correct`
        : `Q${currentQIdx + 1}/${questions.length}`;

      Array.from(tabsRow.children).forEach((tab, idx) => {
        const q = questions[idx];
        const m = q ? ctx.metricById.get(q.id) : null;
        tab.classList.toggle('active', idx === currentQIdx);
        const fcR = String(m?.flashcardRating || '').toLowerCase();
        const fcOk = fcR === 'known' || fcR === 'hard' || fcR === 'good' || fcR === 'easy';
        const fcBad = fcR === 'needsreview' || fcR === 'again';
        tab.classList.toggle('correct', !!(m && (m.isCorrect === true || (m.isCorrect !== false && fcOk))));
        tab.classList.toggle('wrong', !!(m && (m.isCorrect === false || fcBad)));
      });
    }

    questions.forEach((q, idx) => {
      const tab = mk('button', 'mby-case-tab', `Q${idx + 1}`);
      tab.type = 'button';
      tab.title = `Question ${idx + 1} (${MBY.kindLabels[q.kind] || q.kind})`;
      tab.addEventListener('click', () => selectQuestion(idx));
      tabsRow.appendChild(tab);
    });

    function selectQuestion(nextIdx, opts = {}) {
      if (questions.length === 0) return;
      const clamped = Math.max(0, Math.min(nextIdx, questions.length - 1));
      if (opts.flushPrevious !== false) ctx.flushActiveLeafTime();
      currentQIdx = clamped;
      ctx.activeQuizQuestionIdx.set(slide.id, clamped);

      nodeCache.forEach(node => node.classList.add('hidden'));
      const activeQ = questions[clamped];
      if (activeQ) {
        let qNode = nodeCache.get(clamped);
        if (!qNode) {
          qNode = ctx.renderSingleQuestionWidget(activeQ, () => {
            updateProgressUi();
            ctx.notifyProgressChanged();
          });
          nodeCache.set(clamped, qNode);
          qHost.appendChild(qNode);
        }
        qNode.classList.remove('hidden');
      }

      if (opts.recordVisit !== false) ctx.enterActiveLeaf();
      updateProgressUi();
      ctx.updateNavButtonsUi();
      if (opts.scrollToTop !== false) {
        const slideWrap = shell.closest('.mby-slide');
        if (slideWrap) ctx.scrollSlideToTop(slideWrap);
      }
      ctx.notifyProgressChanged();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    ctx.quizControllers.set(slide.id, {
      selectQuestion,
      syncHeight: () => requestAnimationFrame(ctx.updateScrollDownHint)
    });

    selectQuestion(currentQIdx, { recordVisit: false, flushPrevious: false, scrollToTop: false });
    return shell;
  }

  MBY.kindLabels['case-study'] = 'Case Study';
  MBY.helpers.buildCaseStudySlide = buildCaseStudySlide;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
