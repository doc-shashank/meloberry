const DATA = __PAYLOAD_JSON__;
const MBY = window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {}, blockSpecs: {}, questionSpecs: {}, features: [], featureMap: {} };
const track = document.getElementById('slidesTrack');
const $ = id => document.getElementById(id);
const scrollDownBtn = $('scrollDownBtn'), greetingScreen = $('greetingScreen'), greetingMeta = $('greetingMeta'), greetingGeneratorFooter = $('greetingGeneratorFooter');
/*!__BASE_CORE_JS__*/
const startSessionBtn = $('startSessionBtn'), playerTopbar = $('playerTopbar'), playerViewport = $('playerViewport'), playerControls = $('playerControls'), finishScreen = $('finishScreen');
const backToSummaryBtn = $('backToSummaryBtn'), topbarTitleBtn = $('topbarTitleBtn'), compSwitcherBtn = $('compSwitcherBtn'), compSwitcherLabel = $('compSwitcherLabel'), compSwitcherMenu = $('compSwitcherMenu');
const topbarQuestionActions = $('topbarQuestionActions'), qStripHoverEdge = $('qStripHoverEdge'), qStripTrack = $('qStripTrack'), qStripLeftBtn = $('qStripLeftBtn'), qStripRightBtn = $('qStripRightBtn');
const idlePauseCue = $('idlePauseCue'), prevBtn = $('prevBtn'), prevCompMenu = $('prevCompMenu'), prevCompMenuItem = $('prevCompMenuItem');
const nextBtn = $('nextBtn'), finishBtn = $('finishBtn'), continueSessionBtn = $('continueSessionBtn'), earlyFinishModal = $('earlyFinishModal'), dotsNav = $('dotsNav');
const SAVE_ICON_SVG = '<svg class="mby-save-icon" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-save"/></svg>';
const GITHUB_ICON_SVG = '<svg class="mby-github-icon" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-github"/></svg>';
const COMP_ICON_SVG = {
  article: '<svg class="mby-comp-item-ico" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-article"/></svg>',
  'case-study': '<svg class="mby-comp-item-ico" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-case-study"/></svg>',
  quiz: '<svg class="mby-comp-item-ico" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-quiz"/></svg>',
  summary: '<svg class="mby-comp-item-ico" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-summary"/></svg>'
};
const RETRY_ICON_SVG = '<svg class="mby-summary-retry-ico" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-retry"/></svg>';

let currentIndex = 0, isFinished = false, sessionStartedAt = new Date(), activeLeafEnterMs = null, lastVisitedLeafId = null, autoSaveSent = false, hasSessionStarted = false, hasSubmittedSession = false;
let _activeExportMenu = null, idlePausedAtMs = null, sessionIdlePausedMs = 0, _idleTimeoutHandle = null, _idleCueHideHandle = null, _lastActivityStamp = 0, _qStripHideTimer = null;
const IDLE_TIMEOUT_MS = 60_000;
const activeQuizQuestionIdx = new Map(), quizControllers = new Map(), gradedStateMap = new Map(), questionGraders = new Map(), questionActionsMap = new Map(), _memStorage = new Map();

const safeStorageGet = key => { try { return window.localStorage.getItem(key); } catch { return _memStorage.get(key) ?? null; } };
const safeStorageSet = (key, val) => { try { window.localStorage.setItem(key, val); } catch { _memStorage.set(key, val); } };
const safeStorageRemove = key => { try { window.localStorage.removeItem(key); } catch { _memStorage.delete(key); } };

const isGradedKind = k => !!MBY.gradedKinds[k];
const isMultiQuestionSlide = s => !!(s && (s.kind === 'quiz' || s.kind === 'case-study') && Array.isArray(s.questions) && s.questions.length > 0);
const leafSlides = DATA.slides.flatMap(s => isMultiQuestionSlide(s) ? s.questions : [s]);
const slideTelemetry = leafSlides.map((s, idx) => {
  const metric = {
    slideIndex: idx + 1, id: s.id, kind: s.kind, activeTimeSpentMs: 0, idlePausedMs: 0, visitedCount: 0,
    checkAttempts: isGradedKind(s.kind) ? 0 : null, selectedOptionIndices: null, correctOptionIndices: null, selectedDistractors: null,
    firstTryCorrect: null, isCorrect: null, flipCount: null, flashcardRating: null, subItemResults: null,
    ...(s.refKey ? { refKey: s.refKey } : {}), ...(s.componentId ? { componentId: s.componentId } : {}),
    ...(s.topicTitle ? { topicTitle: s.topicTitle } : {}), ...(s.sourceWorkspaceId ? { sourceWorkspaceId: s.sourceWorkspaceId } : {}),
    ...(s.sourceQuestionId ? { sourceQuestionId: s.sourceQuestionId } : {}), ...(s.sourceRefKey ? { sourceRefKey: s.sourceRefKey } : {})
  };
  MBY.questionSpecs?.[s.kind]?.initTelemetry?.(s, metric);
  return metric;
});
const metricById = new Map(slideTelemetry.map(m => [m.id, m]));

function dispatchFeatures(hookName, ...args) {
  for (const feat of Array.isArray(MBY.features) ? MBY.features : []) {
    if (typeof feat?.[hookName] === 'function') { try { feat[hookName](...args); } catch {} }
  }
}

function showIdleCue(text, autoHideMs = 0) {
  if (!idlePauseCue) return;
  if (_idleCueHideHandle !== null) { clearTimeout(_idleCueHideHandle); _idleCueHideHandle = null; }
  idlePauseCue.textContent = text;
  idlePauseCue.classList.remove('hidden');
  if (autoHideMs > 0) _idleCueHideHandle = setTimeout(() => { idlePauseCue.classList.add('hidden'); _idleCueHideHandle = null; }, autoHideMs);
}
function clearIdleTimer() { if (_idleTimeoutHandle !== null) { clearTimeout(_idleTimeoutHandle); _idleTimeoutHandle = null; } }
function scheduleIdleTimeout() {
  clearIdleTimer();
  if (!hasSessionStarted || isFinished || idlePausedAtMs !== null) return;
  _idleTimeoutHandle = setTimeout(() => pauseActiveTimer('idle'), IDLE_TIMEOUT_MS);
}
function pauseActiveTimer() {
  if (!hasSessionStarted || isFinished || idlePausedAtMs !== null) return;
  clearIdleTimer();
  if (activeLeafEnterMs !== null) {
    const m = metricById.get(getActiveLeafId());
    if (m) m.activeTimeSpentMs += Math.max(0, Math.round(Date.now() - activeLeafEnterMs));
    activeLeafEnterMs = null;
  }
  idlePausedAtMs = Date.now();
  showIdleCue('Timer paused');
}
function resumeActiveTimer() {
  if (idlePausedAtMs === null) { scheduleIdleTimeout(); return; }
  const pausedDelta = Math.max(0, Math.round(Date.now() - idlePausedAtMs));
  idlePausedAtMs = null; sessionIdlePausedMs += pausedDelta;
  const m = metricById.get(getActiveLeafId());
  if (m) m.idlePausedMs = (m.idlePausedMs || 0) + pausedDelta;
  if (hasSessionStarted && !isFinished) { activeLeafEnterMs = Date.now(); scheduleIdleTimeout(); showIdleCue('Timer resumed', 2200); }
  else idlePauseCue?.classList.add('hidden');
}
function noteUserActivity() {
  const now = Date.now();
  if (idlePausedAtMs !== null) { if (!document.hidden) resumeActiveTimer(); _lastActivityStamp = now; return; }
  if (now - _lastActivityStamp < 1000) return;
  _lastActivityStamp = now;
  scheduleIdleTimeout();
}

function getActiveLeafId() {
  const s = DATA.slides[currentIndex];
  if (!s) return null;
  return isMultiQuestionSlide(s) ? s.questions[Math.max(0, Math.min(activeQuizQuestionIdx.get(s.id) || 0, s.questions.length - 1))].id : s.id;
}
function enterActiveLeaf(forceRecord = false) {
  const leafId = getActiveLeafId();
  if (!leafId) return;
  if (forceRecord || leafId !== lastVisitedLeafId) {
    const m = metricById.get(leafId);
    if (m) m.visitedCount += 1;
    lastVisitedLeafId = leafId;
  }
  if (idlePausedAtMs === null && !document.hidden) { activeLeafEnterMs = Date.now(); scheduleIdleTimeout(); }
}
function flushActiveLeafTime() {
  if (idlePausedAtMs !== null) {
    const pausedDelta = Math.max(0, Math.round(Date.now() - idlePausedAtMs));
    idlePausedAtMs = Date.now(); sessionIdlePausedMs += pausedDelta;
    const m = metricById.get(getActiveLeafId());
    if (m) m.idlePausedMs = (m.idlePausedMs || 0) + pausedDelta;
    return;
  }
  if (activeLeafEnterMs === null) return;
  const m = metricById.get(getActiveLeafId());
  if (m) m.activeTimeSpentMs += Math.max(0, Math.round(Date.now() - activeLeafEnterMs));
  activeLeafEnterMs = Date.now();
}
function populateGeneratorFooter(footerEl, includeTimestamp) {
  if (!footerEl || !DATA.generator) return;
  const g = DATA.generator, appName = g.appName || 'Meloberry', rawVer = String(g.version || '').trim();
  const ver = rawVer ? (rawVer.startsWith('v') ? rawVer : ('v' + rawVer)) : '';
  footerEl.innerHTML = '';
  const ghLink = mk('a', 'mby-generator-link');
  ghLink.href = g.repositoryUrl || 'https://github.com/doc-shashank/meloberry';
  ghLink.target = '_blank'; ghLink.rel = 'noopener noreferrer';
  ghLink.innerHTML = `${GITHUB_ICON_SVG}<span>GitHub</span>`;
  footerEl.appendChild(ghLink);
  footerEl.appendChild(mk('span', 'mby-generator-meta', `Generator: ${appName} ${ver}${includeTimestamp && g.generatedAtUtc ? ` • Built ${g.generatedAtUtc.slice(0, 10)}` : ''}`));
}

const _plainDiv = document.createElement('div');
function htmlToPlainText(html) {
  if (!html) return '';
  _plainDiv.innerHTML = html;
  return (_plainDiv.textContent || '').replace(/\s+/g, ' ').trim();
}
/*!__RENDER_MATH_BLOCK__*/MBY.helpers.renderMathIn = renderMathIn;

function ensureSessionActive() {
  if (!greetingScreen.classList.contains('hidden')) {
    hasSessionStarted = true;
    greetingScreen.classList.add('hidden'); playerTopbar.classList.remove('hidden'); playerViewport.classList.remove('hidden'); playerControls.classList.remove('hidden');
    sessionStartedAt = new Date(); activeLeafEnterMs = null; lastVisitedLeafId = null;
  } else if (isFinished) {
    returnToSlides();
  }
}
function activateRestoredSession(targetIdx, targetQ) {
  hasSessionStarted = true;
  greetingScreen.classList.add('hidden'); playerTopbar.classList.remove('hidden'); playerViewport.classList.remove('hidden'); playerControls.classList.remove('hidden');
  goToSlide(targetIdx, targetQ, { scrollToTop: true });
}
function resetCoreSessionState() {
  gradedStateMap.clear(); activeQuizQuestionIdx.clear(); quizControllers.clear(); questionGraders.clear(); questionActionsMap.clear(); hydratedSlides.clear();
  hasSubmittedSession = false; backToSummaryBtn?.classList.add('hidden');
  sessionIdlePausedMs = 0; idlePausedAtMs = null; clearIdleTimer(); idlePauseCue?.classList.add('hidden');
  slideTelemetry.forEach(m => {
    m.activeTimeSpentMs = 0; m.idlePausedMs = 0; m.visitedCount = 0;
    if (isGradedKind(m.kind)) m.checkAttempts = 0;
    m.firstTryCorrect = null; m.isCorrect = null; m.subItemResults = null; m.flashcardRating = null;
    MBY.questionSpecs?.[m.kind]?.resetTelemetry?.(m);
  });
  Array.from(track.children).forEach(el => { el.innerHTML = ''; });
  if (isFinished) returnToSlides();
  if (DATA.slides.length > 0 && greetingScreen.classList.contains('hidden')) goToSlide(0, 0, { scrollToTop: true });
}

const ctx = {
  DATA, track, slideTelemetry, questionGraders, metricById,
  greetingScreen, playerTopbar, playerViewport, playerControls,
  activeQuizQuestionIdx, quizControllers, gradedStateMap,
  isGradedKind, isMultiQuestionSlide, ensureSessionActive, activateRestoredSession, resetCoreSessionState,
  dispatchFeatures, safeStorageGet, safeStorageSet, safeStorageRemove, renderMathIn, htmlToPlainText,
  flushActiveLeafTime, enterActiveLeaf,
  getCurrentIndex: () => currentIndex,
  hasSessionStarted: () => hasSessionStarted,
  getGradingMode: () => document.documentElement.dataset.gradingMode || 'immediate',
  isSessionSubmitted: () => hasSubmittedSession,
  registerQuestionActions: (leafId, actions) => {
    if (!leafId || !actions) return;
    questionActionsMap.set(leafId, actions);
    if (leafId === getActiveLeafId() && hasSessionStarted && !isFinished) syncTopbarQuestionActions();
  },
  setSessionStarted: () => { hasSessionStarted = true; sessionStartedAt = new Date(); activeLeafEnterMs = null; lastVisitedLeafId = null; idlePausedAtMs = null; sessionIdlePausedMs = 0; clearIdleTimer(); idlePauseCue?.classList.add('hidden'); },
  syncTopbarQuestionActions: () => syncTopbarQuestionActions(),
  isSlideWeak: s => isSlideWeak(s),
  getHumanKindLabel: k => getHumanKindLabel(k),
  getComponentDisplayName: s => getComponentDisplayName(s),
  gradeAllPendingQuestions: () => gradeAllPendingQuestions(),
  ensureSlideRendered: (i, eager) => ensureSlideRendered(i, eager),
  returnToSlides: () => returnToSlides(),
  cancelScrollAnimation: el => cancelScrollAnimation(el),
  notifyProgressChanged: () => MBY.helpers.onProgressChanged?.(),
  makeZoomImg: (src, alt) => MBY.helpers.makeZoomImg ? MBY.helpers.makeZoomImg(src, alt, ctx) : mk('img', 'mby-media-img'),
  openZoomLightbox: (src, alt, overlayBuilder) => MBY.helpers.openZoomLightbox?.(src, alt, overlayBuilder),
  updateScrollDownHint: () => updateScrollDownHint(),
  refreshBottomQuestionStrip: () => refreshBottomQuestionStrip(),
  renderSingleQuestionWidget: (q, onChanged, onFlipStart, onFlipEnd) => renderSingleQuestionWidget(q, onChanged, onFlipStart, onFlipEnd),
  renderArticleBlock: (b, slide) => renderArticleBlock(b, slide),
  closePrevCompMenu: () => closePrevCompMenu(),
  updateNavButtonsUi: () => updateNavButtonsUi(),
  scrollSlideToTop: el => scrollSlideToTop(el),
  goToSlide: (idx, targetQIdx, opts) => goToSlide(idx, targetQIdx, opts)
};

function renderSingleQuestionWidget(q, onChanged, onFlipStart, onFlipEnd) {
  const builder = MBY.questions[q.kind];
  const node = builder ? builder(q, ctx, onChanged, onFlipStart, onFlipEnd) : mk('div', 'mby-card', 'Unsupported question type: ' + q.kind);
  if (q.sourceCitation) appendCitationBadge(node, q.sourceCitation);
  return node;
}

function isSlideWeak(s) {
  const spec = MBY.questionSpecs?.[s.kind];
  if (spec?.isWeak) return Boolean(spec.isWeak(s));
  if (isGradedKind(s.kind)) {
    if (s.isCorrect !== true || (s.checkAttempts || 0) >= 3) return true;
    return Array.isArray(s.subItemResults) && s.subItemResults.some(r => r && r.passed === false);
  }
  return false;
}

function buildAnalysisReport() {
  flushActiveLeafTime(); clearIdleTimer();
  const completedAt = new Date();
  const totalDurationMs = Math.max(0, Math.max(0, completedAt.getTime() - sessionStartedAt.getTime()) - sessionIdlePausedMs);
  const graded = slideTelemetry.filter(s => isGradedKind(s.kind));
  const ratedCards = slideTelemetry.filter(s => typeof MBY.questionSpecs?.[s.kind]?.classifyTier === 'function');
  const articles = slideTelemetry.filter(s => s.kind === 'article');
  const gradedCorrectFinal = graded.filter(m => m.isCorrect === true).length, gradedCorrectFirstTry = graded.filter(m => m.firstTryCorrect === true).length;
  const gradedAccuracyPercent = graded.length === 0 ? 100 : Math.round((gradedCorrectFinal / graded.length) * 1000) / 10;
  const flashcardRatings = { again: 0, hard: 0, good: 0, easy: 0 };
  ratedCards.forEach(c => { const t = MBY.questionSpecs?.[c.kind]?.classifyTier?.(c); if (t && t in flashcardRatings) flashcardRatings[t] += 1; });
  return {
    schemaVersion: '1.0', workspaceId: DATA.id, title: DATA.title, subject: DATA.subject || null, topic: DATA.topic || null,
    startedAtUtc: sessionStartedAt.toISOString(), completedAtUtc: completedAt.toISOString(),
    totalDurationMs, idlePausedMs: sessionIdlePausedMs, sessionMode: DATA.sessionMode || 'standard',
    summary: {
      totalSlides: leafSlides.length, gradedTotal: graded.length, gradedCorrectFirstTry, gradedCorrectFinal, gradedAccuracyPercent,
      flashcardTotal: ratedCards.length, flashcardRatings, articleSlidesViewed: articles.filter(a => a.visitedCount > 0).length
    },
    slides: slideTelemetry.map(s => ({ ...s })), weakItemIds: slideTelemetry.filter(isSlideWeak).map(s => s.id)
  };
}

function buildAnalysisMarkdown(report) {
  const fr = report.summary.flashcardRatings || { again: 0, hard: 0, good: 0, easy: 0 };
  const idleNote = report.idlePausedMs > 0 ? ` (idle paused: ${(report.idlePausedMs / 1000).toFixed(1)}s)` : '';
  const lines = ['# Meloberry Session Analysis — ' + report.workspaceId, '', '- **Title:** ' + report.title, '- **Mode:** ' + (report.sessionMode || 'standard'), '- **Started (UTC):** ' + report.startedAtUtc, '- **Completed (UTC):** ' + report.completedAtUtc, '- **Active Duration:** ' + (report.totalDurationMs / 1000).toFixed(1) + 's' + idleNote, '', '## Summary', '',
    '- **Total Content Slides:** ' + report.summary.totalSlides,
    '- **Graded Questions:** ' + report.summary.gradedCorrectFinal + ' / ' + report.summary.gradedTotal + ' correct (' + report.summary.gradedAccuracyPercent.toFixed(1) + '% | First-try: ' + report.summary.gradedCorrectFirstTry + ')',
    '- **Flashcards:** ' + fr.again + ' again, ' + fr.hard + ' hard, ' + fr.good + ' good, ' + fr.easy + ' easy (of ' + report.summary.flashcardTotal + ')',
    '- **Articles Viewed:** ' + report.summary.articleSlidesViewed, ''];
  if (report.weakItemIds.length > 0) { lines.push('## Weak / Review Items', ''); report.weakItemIds.forEach(id => lines.push('- `' + id + '`')); lines.push(''); }
  lines.push('## Per-Slide Breakdown', '', '| # | ID | RefKey | Kind | Active (s) | Visits | Result / Details |', '| :---: | :--- | :--- | :--- | ---: | ---: | :--- |');
  report.slides.forEach(s => {
    let d = s.visitedCount > 0 ? 'Viewed' : 'Skipped';
    const spec = MBY.questionSpecs?.[s.kind];
    if (isGradedKind(s.kind)) {
      const parts = ['Correct: ' + (s.isCorrect === true ? 'Yes' : 'No'), 'Checks: ' + (s.checkAttempts || 0)];
      spec?.formatReportDetails?.(s, parts);
      if (Array.isArray(s.selectedDistractors) && s.selectedDistractors.length > 0) parts.push('Distractors: ' + s.selectedDistractors.join('; '));
      if (Array.isArray(s.subItemResults) && s.subItemResults.length > 0) parts.push('Sub-items: ' + s.subItemResults.filter(r => r.passed).length + '/' + s.subItemResults.length);
      d = parts.join(', ');
    } else if (spec?.formatReportDetails) {
      d = spec.formatReportDetails(s);
    }
    lines.push('| ' + s.slideIndex + ' | `' + s.id + '` | ' + (s.refKey ? '`' + s.refKey + '`' : '—') + ' | ' + s.kind + ' | ' + ((s.activeTimeSpentMs || 0) / 1000).toFixed(1) + ' | ' + s.visitedCount + ' | ' + d + ' |');
  });
  return lines.join('\n');
}

function downloadTextFile(filename, content, mimeType) {
  const url = URL.createObjectURL(new Blob([content], { type: mimeType })), a = mk('a');
  a.href = url; a.download = filename; document.body.appendChild(a); a.click(); document.body.removeChild(a); URL.revokeObjectURL(url);
}
async function postAnalysisIfHosted(report, markdown, statusEl) {
  if (!window.location.protocol.startsWith('http')) { statusEl.textContent = 'Offline mode: use Export .analysis.json / Export .md to save reports.'; return; }
  try {
    const res = await fetch('/api/analysis', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ report, markdown }) });
    statusEl.textContent = res.ok ? ('Saved to reports: ' + (await res.json()).jsonPath) : 'Could not auto-save to server; use Download buttons.';
  } catch { statusEl.textContent = 'Server unreachable; use Download buttons.'; }
}

function getActiveScrollElement() {
  const activeSlideEl = track.children[currentIndex], slide = DATA.slides[currentIndex];
  if (!activeSlideEl) return null;
  return (isMultiQuestionSlide(slide) && quizControllers.get(slide.id)?.getActiveScrollEl?.()) || activeSlideEl;
}
function getActiveCardElement() {
  const activeSlideEl = track.children[currentIndex], slide = DATA.slides[currentIndex];
  if (!activeSlideEl) return null;
  if (slide?.kind === 'quiz' || slide?.kind === 'case-study') {
    const qSlide = activeSlideEl.querySelectorAll('.mby-quiz-q-slide')[activeQuizQuestionIdx.get(slide.id) || 0];
    if (qSlide) return qSlide.querySelector('.mby-fr-stack, .mby-card, .mby-flashcard-scene') || qSlide;
    if (slide?.kind === 'case-study') return activeSlideEl.querySelector('.mby-case-main .mby-fr-stack, .mby-case-main .mby-card, .mby-case-main') || activeSlideEl;
  }
  return activeSlideEl.querySelector('.mby-fr-stack, .mby-card, .mby-flashcard-scene');
}
function updateScrollDownHint() {
  if (!scrollDownBtn) return;
  if (!greetingScreen.classList.contains('hidden') || isFinished || playerViewport.classList.contains('hidden')) { scrollDownBtn.classList.add('hidden'); return; }
  const scrollEl = getActiveScrollElement();
  if (!scrollEl || (scrollEl.scrollHeight - scrollEl.scrollTop - scrollEl.clientHeight) <= 8) { scrollDownBtn.classList.add('hidden'); return; }
  const cardEl = getActiveCardElement(), vpRect = playerViewport.getBoundingClientRect();
  if (!cardEl || vpRect.width <= 0) { scrollDownBtn.classList.add('hidden'); return; }
  scrollDownBtn.style.left = Math.max(12, Math.min((cardEl.getBoundingClientRect().right - vpRect.left) + 12, Math.max(12, vpRect.width - 52))) + 'px';
  scrollDownBtn.classList.remove('hidden');
}

function getHumanKindLabel(kind) { return MBY.kindLabels[kind] || ({ article: 'Article', quiz: 'Quiz', 'case-study': 'Case Study' })[kind] || String(kind || 'Item').toUpperCase(); }
function getQuestionFirstLine(q) {
  if (!q) return '';
  const raw = MBY.questionSpecs?.[q.kind]?.getFirstLine?.(q, ctx) || '';
  return String(raw).split(/\r?\n/)[0].trim() || getHumanKindLabel(q.kind);
}
function gradeAllPendingQuestions() {
  for (let i = 0; i < DATA.slides.length; i++) ensureSlideRendered(i, false);
  questionGraders.forEach(fn => { try { fn(true); } catch {} });
}
function getSummaryItemStatus(s) {
  const spec = MBY.questionSpecs?.[s.kind];
  if (spec?.getSummaryStatus) return spec.getSummaryStatus(s);
  if (isGradedKind(s.kind)) {
    if (s.isCorrect === true) return { text: isSlideWeak(s) ? 'Flagged' : 'Correct', cls: isSlideWeak(s) ? 'warn' : 'ok', boxCls: isSlideWeak(s) ? 'answered' : 'correct' };
    if (s.isCorrect === false) return { text: 'Missed', cls: 'bad', boxCls: 'wrong' };
    return { text: 'Unrated', cls: 'muted', boxCls: '' };
  }
  return { text: s.visitedCount > 0 ? 'Viewed' : 'Unrated', cls: 'muted', boxCls: '' };
}

function openFinishScreen(triggerSave) {
  hasSubmittedSession = true;
  if ((document.documentElement.dataset.gradingMode || 'immediate') === 'deferred') gradeAllPendingQuestions();
  isFinished = true; closePrevCompMenu(); backToSummaryBtn?.classList.add('hidden');
  scrollDownBtn?.classList.add('hidden'); playerViewport.classList.add('hidden'); playerControls.classList.add('hidden');
  finishScreen.classList.remove('hidden');
  syncTopbarQuestionActions(); refreshCompSwitcherUi(); updateNavButtonsUi();

  const report = buildAnalysisReport(), markdown = buildAnalysisMarkdown(report), metricBySlideId = new Map(report.slides.map(s => [s.id, s]));
  activeLeafEnterMs = null; finishScreen.innerHTML = '';
  const body = mk('div', 'mby-card-body'); body.dataset.workspaceId = report.workspaceId;
  const modeLabel = report.sessionMode === 'cram' ? 'Cram Practice (non-destructive) · ' : (report.sessionMode === 'review' ? 'Review Deck · ' : '');
  const idleMeta = report.idlePausedMs > 0 ? ` · Idle paused ${(report.idlePausedMs / 1000).toFixed(1)}s` : '';

  const exportMenu = mk('div', 'mby-export-menu hidden'); exportMenu.setAttribute('role', 'menu');
  const dlJsonItem = mk('button', 'mby-dropdown-item', 'Export .analysis.json'); dlJsonItem.type = 'button'; dlJsonItem.setAttribute('role', 'menuitem');
  dlJsonItem.addEventListener('click', () => { exportMenu.classList.add('hidden'); downloadTextFile(report.workspaceId + '.analysis.json', JSON.stringify(report, null, 2), 'application/json'); });
  const dlMdItem = mk('button', 'mby-dropdown-item', 'Export .analysis.md'); dlMdItem.type = 'button'; dlMdItem.setAttribute('role', 'menuitem');
  dlMdItem.addEventListener('click', () => { exportMenu.classList.add('hidden'); downloadTextFile(report.workspaceId + '.analysis.md', markdown, 'text/markdown'); });
  exportMenu.appendChild(dlJsonItem); exportMenu.appendChild(dlMdItem);

  const retrySessionBtn = mk('button', 'mby-nav-btn mby-summary-retry-btn'); retrySessionBtn.type = 'button';
  retrySessionBtn.title = 'Reset progress and retry session'; retrySessionBtn.innerHTML = `${RETRY_ICON_SVG}<span>Retry</span>`;
  retrySessionBtn.addEventListener('click', () => MBY.helpers.openResetProgressModal?.());

  const exportBtn = mk('button', 'mby-nav-btn primary mby-summary-export-btn', 'Export ▾'); exportBtn.type = 'button';
  exportBtn.addEventListener('click', e => { e.stopPropagation(); exportMenu.classList.toggle('hidden'); });
  _activeExportMenu = exportMenu;

  body.appendChild(mk('div', 'mby-summary-header', null, [
    mk('div', 'mby-summary-header-info', null, [
      mk('h2', null, report.title || 'Session Summary'),
      mk('div', 'mby-summary-meta', `${modeLabel}Active time ${(report.totalDurationMs / 1000).toFixed(1)}s${idleMeta}`)
    ]),
    mk('div', 'mby-summary-header-actions', null, [retrySessionBtn, mk('div', 'mby-export-wrap', null, [exportBtn, exportMenu])])
  ]));

  const gridTokens = [];
  DATA.slides.forEach((slide, slideIdx) => {
    const qTitle = getComponentDisplayName(slide);
    if (isMultiQuestionSlide(slide)) {
      gridTokens.push({ type: 'sep', title: qTitle });
      slide.questions.slice(0, 99).forEach((q, qIdx) => gridTokens.push({ type: 'q', num: qIdx + 1, slideIdx, qIdx, q, metric: metricBySlideId.get(q.id), quizTitle: qTitle }));
    } else if (slide.kind !== 'article') {
      gridTokens.push({ type: 'sep', title: qTitle }, { type: 'q', num: 1, slideIdx, qIdx: null, q: slide, metric: metricBySlideId.get(slide.id), quizTitle: qTitle });
    }
  });

  const detailInner = mk('div', 'mby-collapse-inner'), detailHost = mk('div', 'mby-sum-detail-host mby-collapse hidden', null, [detailInner]);
  let selectedTokenId = null;
  function renderDetailBox(tok) {
    if (!tok || tok.type !== 'q') { detailHost.classList.add('hidden'); return; }
    const wasHidden = detailHost.classList.contains('hidden');
    const buildBox = () => {
      detailInner.innerHTML = '';
      const m = tok.metric || { activeTimeSpentMs: 0, kind: tok.q.kind }, st = getSummaryItemStatus(m);
      const viewBtn = mk('button', 'mby-nav-btn primary', 'View'); viewBtn.type = 'button'; viewBtn.style.padding = '6px 14px'; viewBtn.style.fontSize = '12.5px';
      viewBtn.addEventListener('click', () => { returnToSlides(); backToSummaryBtn?.classList.remove('hidden'); goToSlide(tok.slideIdx, tok.qIdx, { scrollToTop: true }); });
      detailInner.appendChild(mk('div', 'mby-sum-detail', null, [
        mk('div', 'mby-sum-detail-kind', `${getHumanKindLabel(tok.q.kind)} · ${tok.quizTitle}`),
        mk('div', 'mby-sum-detail-line', getQuestionFirstLine(tok.q)),
        mk('div', 'mby-sum-detail-meta', null, [
          mk('div', 'mby-sum-detail-stats', null, [mk('span', null, `${((m.activeTimeSpentMs || 0) / 1000).toFixed(1)}s`), mk('span', null, '|'), mk('span', `mby-status-pill ${st.cls}`, st.text)]),
          viewBtn
        ])
      ]));
    };
    if (!wasHidden && typeof animateLayoutHeights === 'function') animateLayoutHeights(detailInner, buildBox, { durationMs: 200 });
    else buildBox();
    detailHost.classList.remove('hidden');
  }

  if (gridTokens.length === 0) {
    const articleTotal = report.slides.filter(s => s.kind === 'article').length;
    body.appendChild(mk('div', 'mby-review-box ok', `Reading session complete — ${report.summary.articleSlidesViewed} of ${articleTotal} article(s) viewed.`));
  } else {
    const PAGE_SIZE = 50; let pageStart = 0;
    const gridWrap = mk('div', 'mby-sum-grid-wrap'), gridEl = mk('div', 'mby-sum-grid');
    const upBtn = mk('button', 'mby-sum-vscroll-btn hidden', '▲'); upBtn.type = 'button'; upBtn.title = 'Previous 50 items';
    const dnBtn = mk('button', 'mby-sum-vscroll-btn hidden', '▼'); dnBtn.type = 'button'; dnBtn.title = 'Next 50 items';
    function renderGridPage() {
      gridEl.innerHTML = '';
      const needsPager = gridTokens.length > PAGE_SIZE;
      upBtn.classList.toggle('hidden', !needsPager); dnBtn.classList.toggle('hidden', !needsPager);
      upBtn.disabled = pageStart <= 0; dnBtn.disabled = pageStart + PAGE_SIZE >= gridTokens.length;
      gridTokens.slice(pageStart, pageStart + PAGE_SIZE).forEach(tok => {
        if (tok.type === 'sep') {
          const sep = mk('div', 'mby-sum-sep', '>'); sep.appendChild(mk('span', 'mby-sum-tooltip', tok.title)); gridEl.appendChild(sep);
        } else {
          const st = getSummaryItemStatus(tok.metric || { kind: tok.q.kind });
          const btn = mk('button', `mby-q-box ${st.boxCls}` + (selectedTokenId === tok.q.id ? ' active' : ''), String(tok.num));
          btn.type = 'button'; btn.dataset.questionId = tok.q.id;
          btn.addEventListener('click', () => { selectedTokenId = selectedTokenId === tok.q.id ? null : tok.q.id; renderGridPage(); renderDetailBox(selectedTokenId ? tok : null); });
          gridEl.appendChild(btn);
        }
      });
    }
    upBtn.addEventListener('click', () => { pageStart = Math.max(0, pageStart - PAGE_SIZE); if (typeof animateLayoutHeights === 'function') animateLayoutHeights(gridEl, renderGridPage, { durationMs: 200 }); else renderGridPage(); });
    dnBtn.addEventListener('click', () => { if (pageStart + PAGE_SIZE < gridTokens.length) { pageStart += PAGE_SIZE; if (typeof animateLayoutHeights === 'function') animateLayoutHeights(gridEl, renderGridPage, { durationMs: 200 }); else renderGridPage(); } });
    renderGridPage();
    gridWrap.appendChild(upBtn); gridWrap.appendChild(gridEl); gridWrap.appendChild(dnBtn);
    body.appendChild(gridWrap); body.appendChild(detailHost);
  }

  const statusEl = mk('div', 'mby-save-status'); body.appendChild(statusEl);
  const card = mk('div', 'mby-card', null, [createUpperTab('SESSION SUMMARY'), body]);
  if (DATA.generator) { const f = mk('div', 'mby-generator-footer'); populateGeneratorFooter(f, true); card.appendChild(f); }
  finishScreen.appendChild(card);

  dispatchFeatures('onFinish', report, ctx);
  if (!autoSaveSent && triggerSave) { autoSaveSent = true; postAnalysisIfHosted(report, markdown, statusEl); }
}

function syncTopbarQuestionActions() {
  if (!topbarQuestionActions) return;
  const actions = (!isFinished && hasSessionStarted && greetingScreen.classList.contains('hidden')) ? questionActionsMap.get(getActiveLeafId()) : null;
  const btns = actions ? [actions.overrideBtn, actions.retryBtn, actions.checkBtn].filter(Boolean) : [];
  if (btns.length === 0) { topbarQuestionActions.replaceChildren(); topbarQuestionActions.classList.add('hidden'); return; }
  topbarQuestionActions.replaceChildren(...btns);
  topbarQuestionActions.classList.remove('hidden');
}

function returnToSlides() {
  isFinished = false; autoSaveSent = false; finishScreen.classList.add('hidden'); playerViewport.classList.remove('hidden');
  activeLeafEnterMs = Date.now(); refreshCompSwitcherUi(); updateNavButtonsUi(); syncTopbarQuestionActions(); refreshBottomQuestionStrip();
  requestAnimationFrame(updateScrollDownHint);
}
function returnToGreeting() {
  flushActiveLeafTime(); clearIdleTimer(); isFinished = false; backToSummaryBtn?.classList.add('hidden');
  closeCompSwitcher(); MBY.helpers.closeReaderPopover?.(); syncTopbarQuestionActions();
  finishScreen.classList.add('hidden'); playerTopbar.classList.add('hidden'); playerViewport.classList.add('hidden'); playerControls.classList.add('hidden');
  greetingScreen.classList.remove('hidden');
}
function closeCompSwitcher() { compSwitcherMenu?.classList.add('hidden'); compSwitcherBtn?.setAttribute('aria-expanded', 'false'); }
function getComponentIconSvg(kind) { return COMP_ICON_SVG[kind] || COMP_ICON_SVG.quiz; }
function buildComponentSwitcherMenu() {
  if (!compSwitcherMenu) return;
  compSwitcherMenu.innerHTML = '';
  DATA.slides.forEach((slide, idx) => {
    const item = mk('button', 'mby-dropdown-item mby-comp-item' + (!isFinished && idx === currentIndex ? ' active' : ''));
    item.type = 'button'; item.setAttribute('role', 'menuitem');
    item.innerHTML = `${getComponentIconSvg(slide.kind)}<span class="mby-comp-item-title">${escapeHtml(getComponentDisplayName(slide))}</span>`;
    item.addEventListener('click', () => { closeCompSwitcher(); if (isFinished) returnToSlides(); goToSlide(idx); });
    compSwitcherMenu.appendChild(item);
  });
  if (hasSubmittedSession || isFinished) {
    compSwitcherMenu.appendChild(mk('hr', 'mby-popover-sep'));
    const sumItem = mk('button', 'mby-dropdown-item mby-comp-item' + (isFinished ? ' active' : ''));
    sumItem.type = 'button'; sumItem.setAttribute('role', 'menuitem'); sumItem.dataset.compSummary = 'true';
    sumItem.innerHTML = `${getComponentIconSvg('summary')}<span class="mby-comp-item-title">Session Summary</span>`;
    sumItem.addEventListener('click', () => { closeCompSwitcher(); if (!isFinished) openFinishScreen(false); });
    compSwitcherMenu.appendChild(sumItem);
  }
}
function refreshCompSwitcherUi() {
  const slide = DATA.slides[currentIndex];
  if (compSwitcherLabel) compSwitcherLabel.textContent = isFinished ? 'Session Summary' : (getComponentDisplayName(slide) || '');
  buildComponentSwitcherMenu();
}
function scheduleQStripAutoHide() {
  if (_qStripHideTimer !== null) { clearTimeout(_qStripHideTimer); _qStripHideTimer = null; }
  if (!playerControls || playerControls.classList.contains('hidden')) return;
  _qStripHideTimer = setTimeout(() => { playerControls.classList.add('is-collapsed'); _qStripHideTimer = null; }, 5000);
}
function showQStrip() { if (_qStripHideTimer !== null) { clearTimeout(_qStripHideTimer); _qStripHideTimer = null; } playerControls?.classList.remove('is-collapsed'); }
function hasPendingAnswer(q) { return Boolean(q && MBY.questionSpecs?.[q.kind]?.hasPendingAnswer?.(q, ctx)); }
function refreshBottomQuestionStrip() {
  if (!playerControls || !qStripTrack) return;
  const slide = DATA.slides[currentIndex];
  if (isFinished || !hasSessionStarted || !greetingScreen.classList.contains('hidden') || !isMultiQuestionSlide(slide)) {
    playerControls.classList.add('hidden');
    if (_qStripHideTimer !== null) { clearTimeout(_qStripHideTimer); _qStripHideTimer = null; }
    return;
  }
  const questions = (slide.questions || []).slice(0, 99), activeQIdx = activeQuizQuestionIdx.get(slide.id) || 0;
  playerControls.classList.remove('hidden'); qStripTrack.innerHTML = '';
  questions.forEach((q, idx) => {
    const m = metricById.get(q.id);
    const extraCls = idx === activeQIdx ? ' active' : (m?.isCorrect === true ? ' correct' : (m?.isCorrect === false ? ' wrong' : (hasPendingAnswer(q) ? ' answered' : '')));
    const box = mk('button', 'mby-q-box' + extraCls, String(idx + 1)); box.type = 'button'; box.title = `Question ${idx + 1}`;
    box.addEventListener('click', () => quizControllers.get(slide.id)?.selectQuestion(idx));
    qStripTrack.appendChild(box);
  });
  const showArrows = questions.length > 15;
  qStripLeftBtn?.classList.toggle('hidden', !showArrows); qStripRightBtn?.classList.toggle('hidden', !showArrows);
  if (showArrows) qStripTrack.children[activeQIdx]?.scrollIntoView({ behavior: 'smooth', inline: 'nearest', block: 'nearest' });
}

const closePrevCompMenu = () => { if (prevCompMenu) prevCompMenu.classList.add('hidden'); };
function getActiveQuizContext() {
  const slide = DATA.slides[currentIndex], isQuiz = isMultiQuestionSlide(slide);
  return { slide, isQuiz, qIdx: isQuiz ? (activeQuizQuestionIdx.get(slide.id) || 0) : 0, qCount: isQuiz ? slide.questions.length : 0 };
}
function isAtFinalSaveStep() { const { isQuiz, qIdx, qCount } = getActiveQuizContext(); return (currentIndex >= DATA.slides.length - 1) && (!isQuiz || qIdx >= qCount - 1); }
function getComponentDisplayName(slide) { return slide?.title || getHumanKindLabel(slide?.kind); }
function updateNavButtonsUi() {
  if (isFinished) {
    prevBtn.disabled = false; prevBtn.title = 'Back to slides'; prevBtn.setAttribute('aria-label', 'Back to slides');
    nextBtn.innerHTML = SAVE_ICON_SVG; nextBtn.disabled = true; nextBtn.title = 'Session Summary'; nextBtn.setAttribute('aria-label', 'Session Summary');
    return;
  }
  const { isQuiz, qIdx } = getActiveQuizContext();
  prevBtn.disabled = (currentIndex === 0) && (!isQuiz || qIdx === 0);
  prevBtn.title = 'Previous (hold for previous section)'; prevBtn.setAttribute('aria-label', 'Previous');
  nextBtn.disabled = false;
  if (isAtFinalSaveStep()) { nextBtn.innerHTML = SAVE_ICON_SVG; nextBtn.title = 'Save and Finish Session'; nextBtn.setAttribute('aria-label', 'Save and Finish Session'); }
  else { nextBtn.textContent = '>'; nextBtn.title = isQuiz ? 'Click for next question, hold to finish early' : 'Click for next component, hold to finish early'; nextBtn.setAttribute('aria-label', 'Next'); }
}

const activeScrollAnimMap = new WeakMap();
function cancelScrollAnimation(slideEl) {
  if (!slideEl) return;
  const prevId = activeScrollAnimMap.get(slideEl);
  if (prevId) { cancelAnimationFrame(prevId); activeScrollAnimMap.delete(slideEl); }
}
function scrollSlideToTop(slideEl) {
  if (!slideEl) return;
  cancelScrollAnimation(slideEl);
  const startTop = slideEl.scrollTop; if (startTop <= 0) { slideEl.scrollTop = 0; return; }
  const startMs = performance.now();
  function step(now) {
    const t = Math.min(1, (now - startMs) / 220);
    slideEl.scrollTop = Math.round(startTop * (1 - Math.pow(1 - t, 3)));
    if (t < 1) activeScrollAnimMap.set(slideEl, requestAnimationFrame(step));
    else { slideEl.scrollTop = 0; activeScrollAnimMap.delete(slideEl); updateScrollDownHint(); }
  }
  activeScrollAnimMap.set(slideEl, requestAnimationFrame(step));
}

function renderArticleBlock(b, slide) {
  let out = null;
  if (b.kind === 'text' && b.textHtml) {
    const d = mk('div'); d.dataset.blockId = b.id; d.innerHTML = b.textHtml; renderMathIn(d); out = d;
  } else if (b.kind === 'image' && b.imagePath) {
    const figChildren = [ctx.makeZoomImg(b.imagePath, b.alt || htmlToPlainText(b.captionHtml))];
    if (b.captionHtml) { const figCap = mk('figcaption', 'mby-figcaption'); figCap.innerHTML = b.captionHtml; renderMathIn(figCap); figChildren.push(figCap); }
    const fig = mk('figure', 'mby-figure', null, figChildren); fig.dataset.blockId = b.id;
    applySlideLayoutVars(fig, resolveSlideLayout(slide, 'article', 'image')); out = fig;
  } else {
    const blockBuilder = MBY.blocks[b.kind];
    if (!blockBuilder) return null;
    const blockEl = blockBuilder(b, ctx);
    if (blockEl) applySlideLayoutVars(blockEl, resolveSlideLayout(slide, 'article', b.kind));
    out = blockEl;
  }
  if (out && b.sourceCitation) appendCitationBadge(out, b.sourceCitation);
  return out;
}

const hydratedSlides = new Set();
function ensureSlideRendered(idx, eagerImages = false) {
  if (idx < 0 || idx >= DATA.slides.length) return;
  const slideEl = track.children[idx];
  if (!slideEl) return;
  if (!hydratedSlides.has(idx)) {
    hydratedSlides.add(idx);
    const slide = DATA.slides[idx];
    if (slide.kind === 'article') {
      const card = mk('div', 'mby-card'); applySlideLayoutVars(card, resolveSlideLayout(slide, 'article', 'text'));
      card.appendChild(mk('div', 'mby-card-body', null, [mk('div', 'mby-article-blocks', null, (slide.articleBlocks || []).map(b => renderArticleBlock(b, slide)))]));
      slideEl.appendChild(card);
    } else if (slide.kind === 'case-study' && MBY.helpers.buildCaseStudySlide) {
      slideEl.appendChild(MBY.helpers.buildCaseStudySlide(slide, ctx));
    } else if (slide.kind === 'quiz') {
      slideEl.classList.add('is-quiz-host'); slideEl.appendChild(MBY.helpers.buildBundledQuiz(slide, ctx));
    } else {
      slideEl.appendChild(renderSingleQuestionWidget(slide, null));
    }
  }
  if (eagerImages) slideEl.querySelectorAll('img').forEach(img => { img.loading = 'eager'; });
}

function goToSlide(idx, targetQIdx = null, opts = {}) {
  if (DATA.slides.length === 0) return;
  const shouldScrollToTop = opts?.scrollToTop !== false;
  closePrevCompMenu(); flushActiveLeafTime();
  currentIndex = Math.max(0, Math.min(idx, DATA.slides.length - 1));
  ensureSlideRendered(currentIndex, true);
  const slide = DATA.slides[currentIndex];
  if (isMultiQuestionSlide(slide) && targetQIdx !== null && targetQIdx !== undefined) {
    quizControllers.get(slide.id)?.selectQuestion(targetQIdx, { recordVisit: false, flushPrevious: false, scrollToTop: shouldScrollToTop });
  }
  enterActiveLeaf();
  track.style.transform = 'translateX(-' + (currentIndex * 100) + '%)';
  updateNavButtonsUi(); refreshCompSwitcherUi(); syncTopbarQuestionActions(); refreshBottomQuestionStrip();
  if (isMultiQuestionSlide(slide)) { showQStrip(); scheduleQStripAutoHide(); }
  Array.from(dotsNav.children).forEach((d, i) => d.classList.toggle('active', i === currentIndex));
  if (shouldScrollToTop && !isMultiQuestionSlide(slide)) scrollSlideToTop(track.children[currentIndex]);
  else cancelScrollAnimation(track.children[currentIndex]);
  requestAnimationFrame(() => { if (isMultiQuestionSlide(slide)) quizControllers.get(slide.id)?.syncHeight(); updateScrollDownHint(); });
  if (currentIndex + 1 < DATA.slides.length) {
    const idle = window.requestIdleCallback || (fn => setTimeout(fn, 120));
    idle(() => ensureSlideRendered(currentIndex + 1, false));
  }
  dispatchFeatures('onSlideChange', slide, currentIndex, ctx);
}
window.goToSlide = goToSlide;

function navigatePrevious() {
  closePrevCompMenu();
  if (isFinished) { returnToSlides(); return; }
  const { slide, isQuiz, qIdx } = getActiveQuizContext();
  if (isQuiz && qIdx > 0) quizControllers.get(slide.id)?.selectQuestion(qIdx - 1);
  else if (currentIndex > 0) goToSlide(currentIndex - 1);
}
function navigateNext() {
  closePrevCompMenu();
  if (isFinished) return;
  const { slide, isQuiz, qIdx, qCount } = getActiveQuizContext();
  if (isQuiz && qIdx < qCount - 1) quizControllers.get(slide.id)?.selectQuestion(qIdx + 1);
  else if (currentIndex >= DATA.slides.length - 1) openFinishScreen(true);
  else goToSlide(currentIndex + 1);
}

function renderSlides() {
  document.documentElement.style.setProperty('--slide-ms', (DATA.slideTransitionMs || '380') + 'ms');
  if (DATA.profiles?.link) applyLinkRootLayoutVars(DATA.profiles.link);
  const articleCount = DATA.slides.filter(s => s.kind === 'article').length, questionCount = leafSlides.filter(s => s.kind !== 'article').length;
  const greetingParts = [];
  if (articleCount > 0) greetingParts.push(`${articleCount} Article${articleCount === 1 ? '' : 's'}`);
  if (questionCount > 0) greetingParts.push(`${questionCount} Question${questionCount === 1 ? '' : 's'}`);
  greetingMeta.textContent = greetingParts.join('  •  ');
  populateGeneratorFooter(greetingGeneratorFooter, false);
  DATA.slides.forEach((slide, idx) => {
    const slideEl = mk('section', 'mby-slide'); slideEl.dataset.slideIdx = String(idx);
    slideEl.addEventListener('scroll', updateScrollDownHint, { passive: true });
    track.appendChild(slideEl);
    const dot = mk('button', 'mby-dot'); dot.type = 'button'; dot.title = getComponentDisplayName(slide); dot.addEventListener('click', () => goToSlide(idx)); dotsNav.appendChild(dot);
  });
  track.addEventListener('transitionend', e => { if (e.target === track && e.propertyName === 'transform') requestAnimationFrame(updateScrollDownHint); });
  window.addEventListener('resize', () => requestAnimationFrame(updateScrollDownHint));
  scrollDownBtn?.addEventListener('click', () => getActiveScrollElement()?.scrollBy({ top: 180, behavior: 'smooth' }));
}

startSessionBtn.addEventListener('click', () => {
  hasSessionStarted = true; hasSubmittedSession = false;
  greetingScreen.classList.add('hidden'); playerTopbar.classList.remove('hidden'); playerViewport.classList.remove('hidden');
  sessionStartedAt = new Date(); activeLeafEnterMs = null; lastVisitedLeafId = null; goToSlide(0);
  MBY.helpers.saveProgressNow?.();
});
backToSummaryBtn?.addEventListener('click', () => { backToSummaryBtn.classList.add('hidden'); openFinishScreen(false); });
topbarTitleBtn?.addEventListener('click', returnToGreeting);
compSwitcherBtn?.addEventListener('click', e => {
  e.stopPropagation();
  const willOpen = compSwitcherMenu.classList.contains('hidden');
  MBY.helpers.closeReaderPopover?.();
  compSwitcherMenu.classList.toggle('hidden', !willOpen);
  compSwitcherBtn.setAttribute('aria-expanded', willOpen ? 'true' : 'false');
});
qStripLeftBtn?.addEventListener('click', () => qStripTrack?.scrollBy({ left: -240, behavior: 'smooth' }));
qStripRightBtn?.addEventListener('click', () => qStripTrack?.scrollBy({ left: 240, behavior: 'smooth' }));
playerControls?.addEventListener('mouseenter', showQStrip);
playerControls?.addEventListener('mouseleave', scheduleQStripAutoHide);
qStripHoverEdge?.addEventListener('mouseenter', showQStrip);
qStripHoverEdge?.addEventListener('click', showQStrip);

function bindLongPress(btn, opts) {
  let timer = null, triggered = false;
  const clear = () => { if (timer !== null) { clearTimeout(timer); timer = null; } };
  btn.addEventListener('pointerdown', e => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    triggered = false;
    if (opts.canTrigger()) timer = setTimeout(() => { triggered = true; opts.onLongPress(); }, opts.delayMs);
  });
  ['pointerup', 'pointerleave', 'pointercancel'].forEach(ev => btn.addEventListener(ev, clear));
  if (opts.preventContextMenu) btn.addEventListener('contextmenu', e => { if (opts.canTrigger()) e.preventDefault(); });
  btn.addEventListener('click', () => { if (triggered) { triggered = false; return; } opts.onClick(); });
}

bindLongPress(prevBtn, { delayMs: 500, preventContextMenu: true, canTrigger: () => !isFinished && getActiveQuizContext().isQuiz && currentIndex > 0,
  onLongPress: () => { prevCompMenuItem.textContent = 'Previous ' + getComponentDisplayName(DATA.slides[currentIndex - 1]); prevCompMenu.classList.remove('hidden'); }, onClick: navigatePrevious });
prevCompMenuItem.addEventListener('click', e => { e.stopPropagation(); closePrevCompMenu(); if (currentIndex > 0) goToSlide(currentIndex - 1); });
document.addEventListener('click', e => {
  if (!prevCompMenu.classList.contains('hidden') && !prevCompMenu.contains(e.target) && e.target !== prevBtn) closePrevCompMenu();
  if (_activeExportMenu && !_activeExportMenu.classList.contains('hidden')) _activeExportMenu.classList.add('hidden');
  if (compSwitcherMenu && !compSwitcherMenu.classList.contains('hidden') && !compSwitcherMenu.contains(e.target) && !compSwitcherBtn?.contains(e.target)) closeCompSwitcher();
});
bindLongPress(nextBtn, { delayMs: 550, preventContextMenu: false, canTrigger: () => !isFinished && !isAtFinalSaveStep(), onLongPress: () => earlyFinishModal.classList.remove('hidden'), onClick: navigateNext });
continueSessionBtn.addEventListener('click', () => earlyFinishModal.classList.add('hidden'));
finishBtn.addEventListener('click', () => { earlyFinishModal.classList.add('hidden'); openFinishScreen(true); });

document.addEventListener('keydown', e => {
  for (const feat of MBY.features || []) {
    if (typeof feat?.onKeyDown === 'function' && feat.onKeyDown(e, ctx)) return;
  }
  if (!earlyFinishModal.classList.contains('hidden')) { if (e.key === 'Escape') earlyFinishModal.classList.add('hidden'); return; }
  if (!prevCompMenu.classList.contains('hidden')) { if (e.key === 'Escape') closePrevCompMenu(); return; }
  const tag = (e.target?.tagName || '').toLowerCase(), isTyping = tag === 'input' || tag === 'textarea' || e.target?.isContentEditable;
  if (greetingScreen.classList.contains('hidden') && !isFinished) {
    const canGradeNow = (document.documentElement.dataset.gradingMode || 'immediate') !== 'deferred';
    if ((e.ctrlKey || e.metaKey) && e.key === 'Enter' && !e.altKey && !e.defaultPrevented) {
      if (canGradeNow) { const fn = questionGraders.get(getActiveLeafId()); if (typeof fn === 'function') { e.preventDefault(); fn(false); } }
      return;
    }
    if (!isTyping) {
      if (e.key === 'ArrowLeft') navigatePrevious();
      if (e.key === 'ArrowRight') navigateNext();
      if (e.key === 'Enter' && !e.defaultPrevented && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey && canGradeNow) {
        const interactive = tag === 'button' || tag === 'a' || tag === 'select' || tag === 'summary' || !!e.target?.closest?.('button, a, select, summary, [role="button"]');
        if (!interactive) { const fn = questionGraders.get(getActiveLeafId()); if (typeof fn === 'function') { e.preventDefault(); fn(false); } }
      }
      const leafId = getActiveLeafId(), leafMetric = leafId ? metricById.get(leafId) : null;
      if (leafMetric && MBY.questionSpecs?.[leafMetric.kind]?.onKeyDown?.(e, leafId, ctx)) return;
    }
  }
});

document.addEventListener('visibilitychange', () => { if (document.hidden) pauseActiveTimer(); else if (hasSessionStarted && !isFinished) resumeActiveTimer(); });
['pointerdown', 'keydown', 'wheel', 'touchstart', 'mousemove'].forEach(evt => window.addEventListener(evt, noteUserActivity, { passive: true }));

renderSlides();
dispatchFeatures('init', ctx);
/*!__THEME_BRIDGE_JS__*/
