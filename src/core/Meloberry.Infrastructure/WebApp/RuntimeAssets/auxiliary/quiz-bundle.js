(function (MBY) {
  MBY.helpers.buildBundledQuiz = function (quizSlide, ctx) {
    const baseProfileKey = quizSlide.questions?.[0]?.kind === 'flashcard' ? 'flashcard' : 'mcq';
    const wrap = mk('div', 'mby-quiz-bundle'); applySlideLayoutVars(wrap, resolveSlideLayout(quizSlide, baseProfileKey));
    const questions = quizSlide.questions || [];
    if (!ctx.activeQuizQuestionIdx.has(quizSlide.id)) ctx.activeQuizQuestionIdx.set(quizSlide.id, 0);
    const pillsRow = mk('div', 'mby-quiz-pills'), qTrack = mk('div', 'mby-quiz-track'), qViewport = mk('div', 'mby-quiz-viewport', null, [qTrack]);
    const qSlides = [];
    const hydratedQuestions = new Set();
    const pillButtons = questions.map((_, idx) => {
      const pill = mk('button', 'mby-q-pill', 'Q' + (idx + 1)); pill.type = 'button';
      pill.addEventListener('click', () => selectQuestion(idx));
      pillsRow.appendChild(pill); return pill;
    });

    function syncQuizViewportHeight(qIdx) {
      const cardEl = qSlides[qIdx]?.firstElementChild || qSlides[qIdx];
      const h = cardEl ? Math.ceil(cardEl.getBoundingClientRect().height) : 0;
      if (h > 0) qViewport.style.height = h + 'px';
    }
    function refreshPills(activeQIdx) {
      questions.forEach((q, idx) => {
        const answered = Boolean(
          (q.kind === 'mcq' && ctx.mcqStateMap.get(q.id)?.checked) ||
          (q.kind === 'flashcard' && !!ctx.flashcardStateMap.get(q.id)?.rating) ||
          (ctx.isGradedKind(q.kind) && q.kind !== 'mcq' && ctx.gradedStateMap.get(q.id)?.checked)
        );
        pillButtons[idx].classList.toggle('active', idx === activeQIdx);
        pillButtons[idx].classList.toggle('answered', idx !== activeQIdx && answered);
      });
    }

    questions.forEach(() => {
      const qSlide = mk('div', 'mby-quiz-q-slide');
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
          const activeQ = ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0;
          refreshPills(activeQ);
          requestAnimationFrame(() => { if (!qSlides[activeQ]?.firstElementChild?.classList.contains('is-flipping')) syncQuizViewportHeight(activeQ); ctx.updateScrollDownHint(); });
        };
        const onFlipStart = (h, ms) => { qViewport.style.transition = 'height ' + ms + 'ms cubic-bezier(0.4, 0, 0.2, 1)'; if (h > 0) qViewport.style.height = h + 'px'; };
        const onFlipEnd = () => { qViewport.style.transition = ''; syncQuizViewportHeight(ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0); };
        if (q) qSlide.appendChild(ctx.renderSingleQuestionWidget(q, onItemChanged, onFlipStart, onFlipEnd));
      }
      if (eagerImages && qSlide) {
        qSlide.querySelectorAll('img').forEach(img => { img.loading = 'eager'; });
      }
    }

    const ro = typeof ResizeObserver !== 'undefined'
      ? new ResizeObserver(() => {
          const activeQ = ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0;
          if (!qSlides[activeQ]?.firstElementChild?.classList.contains('is-flipping')) syncQuizViewportHeight(activeQ);
          if (ctx.DATA.slides[ctx.getCurrentIndex()]?.id === quizSlide.id) ctx.updateScrollDownHint();
        })
      : null;

    qTrack.addEventListener('transitionend', e => { if (e.target === qTrack && e.propertyName === 'transform') requestAnimationFrame(ctx.updateScrollDownHint); });
    qViewport.addEventListener('transitionend', e => { if (e.target === qViewport && e.propertyName === 'height') requestAnimationFrame(ctx.updateScrollDownHint); });

    function selectQuestion(qIdx, opts = { recordVisit: true, flushPrevious: true, scrollToTop: true }) {
      if (questions.length === 0) return;
      const { recordVisit = true, flushPrevious = true, scrollToTop = true } = opts || {};
      ctx.closePrevCompMenu();
      if (flushPrevious) ctx.flushActiveLeafTime();
      const clamped = Math.max(0, Math.min(qIdx, questions.length - 1));
      ensureQuestionRendered(clamped, true);
      if (ro) {
        ro.disconnect();
        const activeCard = qSlides[clamped]?.firstElementChild;
        if (activeCard) ro.observe(activeCard);
      }
      ctx.activeQuizQuestionIdx.set(quizSlide.id, clamped);
      if (recordVisit && ctx.greetingScreen.classList.contains('hidden') && ctx.DATA.slides[ctx.getCurrentIndex()]?.id === quizSlide.id) {
        ctx.enterActiveLeaf();
      }
      qTrack.style.transform = 'translateX(-' + (clamped * 100) + '%)';
      refreshPills(clamped); ctx.updateNavButtonsUi();
      if (scrollToTop) ctx.scrollSlideToTop(wrap.closest('.mby-slide'));
      requestAnimationFrame(() => { syncQuizViewportHeight(clamped); ctx.updateScrollDownHint(); });
      if (clamped + 1 < questions.length) {
        const idle = window.requestIdleCallback || (fn => setTimeout(fn, 120));
        idle(() => ensureQuestionRendered(clamped + 1, false));
      }
    }

    ctx.quizControllers.set(quizSlide.id, { selectQuestion, syncHeight: () => syncQuizViewportHeight(ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0), getQuestionCount: () => questions.length });
    if (quizSlide.title) wrap.appendChild(mk('div', 'mby-quiz-section-title', quizSlide.title));
    wrap.appendChild(pillsRow); wrap.appendChild(qViewport);
    selectQuestion(ctx.activeQuizQuestionIdx.get(quizSlide.id) || 0, { recordVisit: false, flushPrevious: false, scrollToTop: false });
    return wrap;
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
