(function (MBY) {
/*!__EDITOR_GRADED_FEEDBACK_JS__*/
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
    return mk('div', 'mby-explanation-box' + (initiallyVisible ? '' : ' hidden'), null, [mk('div', 'mby-explanation-title', 'Explanation'), content]);
  }
  function recordGradeAttempt(m, isCorrect) {
    if (!m) return;
    m.checkAttempts = (m.checkAttempts || 0) + 1;
    if (m.firstTryCorrect === null) m.firstTryCorrect = isCorrect;
    m.isCorrect = isCorrect;
    MBY.helpers.onProgressChanged?.();
  }
  function setFeedbackMessage(el, text, isCorrect) {
    el.textContent = text;
    el.style.color = isCorrect ? 'var(--ok)' : 'var(--bad)';
    el.style.fontWeight = '600';
  }

  MBY.helpers.createRetryBtn = createRetryBtn;
  MBY.helpers.createExplanationBox = createExplanationBox;
  MBY.helpers.recordGradeAttempt = recordGradeAttempt;
  MBY.helpers.setFeedbackMessage = setFeedbackMessage;
  MBY.helpers.renderMcqFeedback = renderMcqFeedback;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
