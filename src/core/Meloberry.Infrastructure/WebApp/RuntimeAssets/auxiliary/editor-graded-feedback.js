function renderMcqFeedback(feedbackEl, isCorrect) {
  feedbackEl.textContent = isCorrect ? 'Correct!' : 'Review highlighted options.';
  feedbackEl.style.color = isCorrect ? 'var(--ok)' : 'var(--bad)';
  feedbackEl.style.fontWeight = '600';
}
