(function (MBY) {
  MBY.helpers.buildBundledQuiz = function (quizSlide, ctx) {
    const baseProfileKey = quizSlide.questions?.[0]?.kind === 'flashcard' ? 'flashcard' : 'mcq';
    const wrap = mk('div', 'mby-quiz-bundle'); applySlideLayoutVars(wrap, resolveSlideLayout(quizSlide, baseProfileKey));
    const questions = quizSlide.questions || [];
    if (!ctx.activeQuizQuestionIdx.has(quizSlide.id)) ctx.activeQuizQuestionIdx.set(quizSlide.id, 0);
    const qTrack = mk('div', 'mby-quiz-track'), qViewport = mk('div', 'mby-quiz-viewport', null, [qTrack]);
    const qSlides = [];
    const hydratedQuestions = new Set();

    questions.forEach(() => {
      const qSlide = mk('div', 'mby-quiz-q-slide');
      qSlide.addEventListener('scroll', () => ctx.updateScrollDownHint(), { passive: true });
      qSlides.push(qSlide);
      qTrack.appendChild(qSlide);
    });

    function ensureQuestionRendered(qIdx, eagerImages = false) {
      if (qIdx < 0 || qIdx >= questions.length) return;
      const qSlide = qSlides[qIdx];
      if (!hydratedQuestions.has(qIdx)) {
        hydratedQuestions.add(qIdx);
        const q = questions[qIdx];
        const onItemChanged = () => {
          ctx.refreshBottomQuestionStrip?.();
          requestAnimationFrame(() => ctx.updateScrollDownHint());
        };
        if (q) qSlide.appendChild(ctx.renderSingleQuestionWidget(q, onItemChanged, null, null));
      }
      if (eagerImages && qSlide) {
        qSlide.querySelectorAll('img').forEach(img => { img.loading = 'eager'; });
      }
    }

    qTrack.addEventListener('transitionend', e => { if (e.target === qTrack && e.propertyName === 'transform') requestAnimationFrame(ctx.updateScrollDownHint); });

    function selectQuestion(qIdx, opts = { recordVisit: true, flushPrevious: true, scrollToTop: true }) {
      if (questions.length === 0) return;
      const { recordVisit = true, flushPrevious = true, scrollToTop = true } = opts || {};
      ctx.closePrevCompMenu();
      if (flushPrevious) ctx.flushActiveLeafTime();
      const clamped = Math.max(0, Math.min(qIdx, questions.length - 1));
      ensureQuestionRendered(clamped, true);
      // Reset incoming question's vertical scroll BEFORE horizontal slide begins so it always enters from top
      if (scrollToTop && qSlides[clamped]) qSlides[clamped].scrollTop = 0;
      ctx.activeQuizQuestionIdx.set(quizSlide.id, clamped);
      if (recordVisit && ctx.greetingScreen.classList.contains('hidden') && ctx.DATA.slides[ctx.getCurrentIndex()]?.id === quizSlide.id) {
        ctx.enterActiveLeaf();
      }
      qTrack.style.transform = 'translateX(-' + (clamped * 100) + '%)';
      ctx.refreshBottomQuestionStrip?.();
      ctx.updateNavButtonsUi();
      ctx.syncTopbarQuestionActions?.();
      requestAnimationFrame(() => ctx.updateScrollDownHint());
      if (clamped + 1 < questions.length) {
        const idle = window.requestIdleCallback || (fn => setTimeout(fn, 120));
        idle(() => ensureQuestionRendered(clamped + 1, false));
      }
    }

    ctx.quizControllers.set(quizSlide.id, {
      selectQuestion,
      syncHeight: () => ctx.updateScrollDownHint(),
      getQuestionCount: () => questions.length,
      getActiveScrollEl: () => qSlides[ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0] || null
    });
    wrap.appendChild(qViewport);
    selectQuestion(ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0, { recordVisit: false, flushPrevious: false, scrollToTop: false });
    return wrap;
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
