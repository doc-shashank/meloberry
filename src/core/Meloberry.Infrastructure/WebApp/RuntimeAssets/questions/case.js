(function (MBY) {
  function buildCaseStudySlide(slide, ctx) {
    const questions = Array.isArray(slide.questions) ? slide.questions : [];
    const blocks = Array.isArray(slide.articleBlocks) ? slide.articleBlocks : [];
    const shell = mk('div', 'mby-case-study-shell');
    applySlideLayoutVars(shell, resolveSlideLayout(slide, 'case-study', 'case-study'));

    const headerBar = mk('div', 'mby-case-study-head');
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
    vignettePane.appendChild(createUpperTab('Case Vignette'));

    const vignetteBody = mk('div', 'mby-article-blocks mby-case-vignette-body');
    blocks.forEach(b => {
      const el = ctx.renderArticleBlock ? ctx.renderArticleBlock(b, slide) : null;
      if (el) vignetteBody.appendChild(el);
    });
    const vignetteCollapse = mk('div', 'mby-case-vignette-collapse', null, [
      mk('div', 'mby-case-vignette-collapse-inner', null, [vignetteBody])
    ]);
    vignettePane.appendChild(vignetteCollapse);
    splitGrid.appendChild(vignettePane);

    let vignetteCollapsed = false;
    mobileToggleBtn.addEventListener('click', () => {
      vignetteCollapsed = !vignetteCollapsed;
      vignettePane.classList.toggle('is-collapsed', vignetteCollapsed);
      mobileToggleBtn.textContent = vignetteCollapsed ? 'Show Vignette' : 'Hide Vignette';
      mobileToggleBtn.setAttribute('aria-expanded', String(!vignetteCollapsed));
      requestAnimationFrame(ctx.updateScrollDownHint);
    });

    // Right Zone: Horizontal Sliding Step-Through Case Questions
    const mainCol = mk('div', 'mby-case-main');
    const viewport = mk('div', 'mby-quiz-viewport mby-case-subhost');
    const track = mk('div', 'mby-quiz-track');
    viewport.appendChild(track);
    mainCol.appendChild(viewport);
    splitGrid.appendChild(mainCol);
    shell.appendChild(splitGrid);

    const qSlides = [];
    const renderedSet = new Set();
    questions.forEach(() => {
      const qSlide = mk('div', 'mby-quiz-q-slide');
      qSlide.addEventListener('scroll', () => ctx.updateScrollDownHint(), { passive: true });
      track.appendChild(qSlide);
      qSlides.push(qSlide);
    });

    let currentQIdx = Math.max(0, Math.min(ctx.activeQuizQuestionIdx.get(slide.id) || 0, Math.max(0, questions.length - 1)));
    ctx.activeQuizQuestionIdx.set(slide.id, currentQIdx);

    function ensureRendered(idx) {
      if (idx < 0 || idx >= questions.length || renderedSet.has(idx)) return;
      renderedSet.add(idx);
      const qNode = ctx.renderSingleQuestionWidget(questions[idx], () => {
        updateProgressUi();
        ctx.notifyProgressChanged();
      });
      qSlides[idx].appendChild(qNode);
    }

    function updateProgressUi() {
      const gradedQs = questions.filter(q => ctx.isGradedKind(q.kind));
      const correctCount = gradedQs.filter(q => ctx.metricById.get(q.id)?.isCorrect === true).length;
      const isDeferred = ctx.getGradingMode && ctx.getGradingMode() === 'deferred' && !(ctx.isSessionSubmitted && ctx.isSessionSubmitted());
      scoreBadge.textContent = (!isDeferred && gradedQs.length > 0)
        ? `Q${currentQIdx + 1}/${questions.length} · ${correctCount}/${gradedQs.length} correct`
        : `Q${currentQIdx + 1}/${questions.length}`;
    }

    function selectQuestion(nextIdx, opts = {}) {
      if (questions.length === 0) return;
      const clamped = Math.max(0, Math.min(nextIdx, questions.length - 1));
      if (opts.flushPrevious !== false) ctx.flushActiveLeafTime();
      currentQIdx = clamped;
      ctx.activeQuizQuestionIdx.set(slide.id, clamped);

      ensureRendered(clamped);
      if (clamped + 1 < questions.length) ensureRendered(clamped + 1);
      if (clamped - 1 >= 0) ensureRendered(clamped - 1);

      const targetSlide = qSlides[clamped];
      if (targetSlide && opts.scrollToTop !== false) {
        targetSlide.scrollTop = 0;
      }

      if (opts.instant) {
        track.style.transition = 'none';
        track.style.transform = `translate3d(-${clamped * 100}%, 0, 0)`;
        void track.offsetWidth;
        track.style.transition = '';
      } else {
        track.style.transform = `translate3d(-${clamped * 100}%, 0, 0)`;
      }

      if (opts.recordVisit !== false) ctx.enterActiveLeaf();
      updateProgressUi();
      ctx.updateNavButtonsUi();
      ctx.syncTopbarQuestionActions?.();
      ctx.notifyProgressChanged();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    ctx.quizControllers.set(slide.id, {
      selectQuestion,
      getActiveScrollEl: () => qSlides[currentQIdx] || null,
      syncHeight: () => requestAnimationFrame(ctx.updateScrollDownHint)
    });

    selectQuestion(currentQIdx, { recordVisit: false, flushPrevious: false, scrollToTop: false, instant: true });
    return shell;
  }

  MBY.kindLabels['case-study'] = 'Case Study';
  MBY.helpers.buildCaseStudySlide = buildCaseStudySlide;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
