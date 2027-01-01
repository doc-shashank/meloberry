(function (MBY) {
/*!__EDITOR_GRADED_FEEDBACK_JS__*/
  const FOUR_TIER_SRS_DEFS = [
    { key: 'again', label: 'Again', shortcut: '1', hint: '6h', activeCls: 'active-again' },
    { key: 'hard', label: 'Hard', shortcut: '2', hint: '12h', activeCls: 'active-hard' },
    { key: 'good', label: 'Good', shortcut: '3', hint: '1d', activeCls: 'active-good' },
    { key: 'easy', label: 'Easy', shortcut: '4', hint: '3d', activeCls: 'active-easy' }
  ];

  function createRetryBtn(onRetry, visible, label = 'Retry', compact = false) {
    const btn = mk('button', 'mby-retry-btn' + (compact ? ' is-compact' : '') + (visible ? '' : ' hidden'), label);
    btn.type = 'button';
    btn.addEventListener('click', () => { if (onRetry) onRetry(); });
    return btn;
  }

  function createExplanationBox(html, initiallyVisible = false, ctx = null) {
    if (!html) return null;
    const content = mk('div');
    content.innerHTML = html;
    (ctx?.renderMathIn || MBY.helpers.renderMathIn)?.(content);
    const cardInner = mk('div', 'mby-explanation-card', null, [mk('div', 'mby-explanation-title', 'Explanation'), content]);
    const collapseInner = mk('div', 'mby-collapse-inner', null, [cardInner]);
    return mk('div', 'mby-explanation-box mby-collapse' + (initiallyVisible ? '' : ' hidden'), null, [collapseInner]);
  }

  function recordGradeAttempt(m, isCorrect) {
    if (!m) return;
    m.checkAttempts = (m.checkAttempts || 0) + 1;
    if (m.firstTryCorrect === null) m.firstTryCorrect = isCorrect;
    m.isCorrect = isCorrect;
    MBY.helpers.onProgressChanged?.();
  }

  function setFeedbackMessage(el, text, isCorrect) {
    if (!el) return;
    // Suppress verbose "Review highlighted..." helper text per redesigned badge chrome
    el.textContent = '';
    el.classList.add('hidden');
  }

  function mountCardTopActions(card, { checkBtn, retryBtn, overrideBtn } = {}, ctx = null, slideId = null) {
    if (!card) return null;

    if (overrideBtn) {
      overrideBtn.textContent = 'Override';
    }
    if (checkBtn) {
      checkBtn.textContent = 'Check';
      checkBtn.title = 'Check answer (Ctrl+Enter)';
    }

    if (ctx && typeof ctx.registerQuestionActions === 'function' && slideId) {
      if (overrideBtn) overrideBtn.classList.add('mby-topbar-action-btn', 'mby-edge-override-btn');
      if (retryBtn) retryBtn.classList.add('mby-topbar-action-btn', 'mby-edge-retry-btn');
      if (checkBtn) checkBtn.classList.add('mby-topbar-action-btn', 'mby-edge-check-btn');
      ctx.registerQuestionActions(slideId, { overrideBtn: overrideBtn || null, retryBtn: retryBtn || null, checkBtn: checkBtn || null });
      return null;
    }

    let headerRow = card.querySelector(':scope > .mby-card-edge-bar');
    const existingTab = card.querySelector(':scope > .mby-type-tab');
    if (!headerRow) {
      headerRow = mk('div', 'mby-card-edge-bar');
      if (existingTab) {
        existingTab.replaceWith(headerRow);
        headerRow.appendChild(existingTab);
      } else {
        card.prepend(headerRow);
      }
    }
    const rightWrap = mk('div', 'mby-card-edge-actions');

    if (overrideBtn) {
      overrideBtn.classList.add('mby-edge-badge-btn', 'mby-edge-override-btn');
      rightWrap.appendChild(overrideBtn);
    }
    if (retryBtn) {
      retryBtn.classList.add('mby-edge-badge-btn', 'mby-edge-retry-btn');
      rightWrap.appendChild(retryBtn);
    }
    if (checkBtn) {
      checkBtn.classList.add('mby-edge-badge-btn', 'mby-edge-check-btn');
      rightWrap.appendChild(checkBtn);
    }
    headerRow.appendChild(rightWrap);
    return rightWrap;
  }

  function createSelfRatingRow(initialRating, onRate, onReset) {
    const tier4Btns = FOUR_TIER_SRS_DEFS.map(def => {
      const b = mk('button', 'mby-rate-btn', null, [
        mk('span', 'mby-rate-head', null, [mk('span', null, def.label), mk('kbd', 'mby-rate-key', def.shortcut)]),
        mk('span', 'mby-rate-hint', def.hint)
      ]);
      b.type = 'button';
      b.dataset.fcRating = def.key;
      return { def, btn: b };
    });
    const knownBtn = mk('button', 'mby-rate-btn', 'Got It'); knownBtn.type = 'button';
    const reviewBtn = mk('button', 'mby-rate-btn', 'Needs Review'); reviewBtn.type = 'button';
    const resetBtn = createRetryBtn(() => {
      sync(null);
      resetBtn.classList.add('hidden');
      if (onReset) onReset();
    }, !!initialRating, 'Reset', true);

    function sync(r) {
      tier4Btns.forEach(({ def, btn }) => {
        btn.classList.toggle(def.activeCls, r === def.key || (def.key === 'again' && r === 'needsReview') || (def.key === 'good' && r === 'known'));
      });
      knownBtn.classList.toggle('active-known', r === 'known' || r === 'good' || r === 'easy' || r === 'hard');
      reviewBtn.classList.toggle('active-review', r === 'needsReview' || r === 'again');
      resetBtn.classList.toggle('hidden', !r);
    }

    const rate = r => {
      sync(r);
      if (onRate) onRate(r);
    };

    tier4Btns.forEach(({ def, btn }) => btn.addEventListener('click', e => { e.stopPropagation(); rate(def.key); }));
    knownBtn.addEventListener('click', e => { e.stopPropagation(); rate('known'); });
    reviewBtn.addEventListener('click', e => { e.stopPropagation(); rate('needsReview'); });
    resetBtn.addEventListener('click', e => e.stopPropagation());
    sync(initialRating);

    const row = mk('div', 'mby-rating-row', null, [
      mk('div', 'mby-rating-4tier', null, tier4Btns.map(x => x.btn)),
      mk('div', 'mby-rating-2state', null, [knownBtn, reviewBtn]),
      resetBtn
    ]);
    return { row, rate, sync };
  }

  MBY.helpers.createRetryBtn = createRetryBtn;
  MBY.helpers.createExplanationBox = createExplanationBox;
  MBY.helpers.recordGradeAttempt = recordGradeAttempt;
  MBY.helpers.setFeedbackMessage = setFeedbackMessage;
  MBY.helpers.renderMcqFeedback = () => {};
  MBY.helpers.mountCardTopActions = mountCardTopActions;
  MBY.helpers.createSelfRatingRow = createSelfRatingRow;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
