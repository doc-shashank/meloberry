const DATA = __PAYLOAD_JSON__;
const MBY = window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} };
const track = document.getElementById('slidesTrack');
const $ = id => document.getElementById(id);
const scrollDownBtn = $('scrollDownBtn'), greetingScreen = $('greetingScreen'), greetingMeta = $('greetingMeta'), greetingGeneratorFooter = $('greetingGeneratorFooter');
/*!__BASE_CORE_JS__*/
const startSessionBtn = $('startSessionBtn'), playerTopbar = $('playerTopbar'), playerViewport = $('playerViewport'), playerControls = $('playerControls'), finishScreen = $('finishScreen');
const backToSlidesBtn = $('backToSlidesBtn'), topbarModeHint = $('topbarModeHint'), idlePauseCue = $('idlePauseCue'), prevBtn = $('prevBtn'), prevCompMenu = $('prevCompMenu'), prevCompMenuItem = $('prevCompMenuItem');
const nextBtn = $('nextBtn'), finishBtn = $('finishBtn'), continueSessionBtn = $('continueSessionBtn'), earlyFinishModal = $('earlyFinishModal'), dotsNav = $('dotsNav');
const searchModal = $('searchModal'), searchInput = $('searchInput'), searchClearBtn = $('searchClearBtn'), searchFiltersEl = $('searchFilters'), searchResultsEl = $('searchResults'), searchMetaEl = $('searchMeta'), topbarSearchBtn = $('topbarSearchBtn'), greetingSearchBtn = $('greetingSearchBtn'), searchCloseBtn = $('searchCloseBtn');
const readerControlsBtn = $('readerControlsBtn'), readerControlsPopover = $('readerControlsPopover'), resetProgressBtn = $('resetProgressBtn');
const printSheetBtn = $('printSheetBtn'), printModal = $('printModal'), printConfirmBtn = $('printConfirmBtn'), printCancelBtn = $('printCancelBtn'), printAnswerKeyEl = $('printAnswerKey');
const resumeBanner = $('resumeBanner'), resumeBannerText = $('resumeBannerText'), resumeBannerDismiss = $('resumeBannerDismiss');
const SAVE_ICON_SVG = '<svg class="mby-save-icon" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-save"/></svg>';
const GITHUB_ICON_SVG = '<svg class="mby-github-icon" viewBox="0 0 24 24" aria-hidden="true"><use href="#mby-ico-github"/></svg>';

let currentIndex = 0, isFinished = false, sessionStartedAt = new Date(), activeLeafEnterMs = null, lastVisitedLeafId = null, autoSaveSent = false, hasSessionStarted = false;
const IDLE_TIMEOUT_MS = 60_000;
let idlePausedAtMs = null, sessionIdlePausedMs = 0, _idleTimeoutHandle = null, _idleCueHideHandle = null, _lastActivityStamp = 0;
const activeQuizQuestionIdx = new Map(), quizControllers = new Map(), mcqStateMap = new Map(), flashcardStateMap = new Map(), gradedStateMap = new Map(), revealStateMap = new Map();
const _memStorage = new Map();
function safeStorageGet(key) {
  try { return window.localStorage.getItem(key); } catch { return _memStorage.get(key) ?? null; }
}
function safeStorageSet(key, val) {
  try { window.localStorage.setItem(key, val); } catch { _memStorage.set(key, val); }
}
function safeStorageRemove(key) {
  try { window.localStorage.removeItem(key); } catch { _memStorage.delete(key); }
}
function computeContentHash(slides) {
  const str = JSON.stringify(slides || []);
  let hash = 0x811c9dc5;
  for (let i = 0; i < str.length; i++) {
    hash ^= str.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return (hash >>> 0).toString(16).padStart(8, '0');
}
const READER_PREFS_KEY = 'mby_reader_prefs_v1';
const PROGRESS_STORAGE_KEY = `mby_progress_v1:${DATA.id || 'session'}:${computeContentHash(DATA.slides)}`;
const READER_SCALE_MAP = { s: '0.9', m: '1', l: '1.12', xl: '1.25' };
let _progressSaveTimer = null;
let _suppressProgressSave = false;
const isGradedKind = k => !!MBY.gradedKinds[k];
const isMultiQuestionSlide = s => !!(s && (s.kind === 'quiz' || s.kind === 'case-study') && Array.isArray(s.questions) && s.questions.length > 0);
const leafSlides = DATA.slides.flatMap(s => isMultiQuestionSlide(s) ? s.questions : [s]);
const slideTelemetry = leafSlides.map((s, idx) => ({
  slideIndex: idx + 1, id: s.id, kind: s.kind, activeTimeSpentMs: 0, idlePausedMs: 0, visitedCount: 0,
  checkAttempts: isGradedKind(s.kind) ? 0 : null,
  selectedOptionIndices: s.kind === 'mcq' ? [] : null,
  correctOptionIndices: s.kind === 'mcq' ? s.mcq.options.filter(o => o.isCorrect).map(o => o.index) : null,
  selectedDistractors: s.kind === 'mcq' ? [] : null,
  firstTryCorrect: null, isCorrect: null, flipCount: s.kind === 'flashcard' ? 0 : null, flashcardRating: null,
  subItemResults: null,
  ...(s.refKey ? { refKey: s.refKey } : {}),
  ...(s.componentId ? { componentId: s.componentId } : {}),
  ...(s.topicTitle ? { topicTitle: s.topicTitle } : {}),
  ...(s.sourceWorkspaceId ? { sourceWorkspaceId: s.sourceWorkspaceId } : {}),
  ...(s.sourceQuestionId ? { sourceQuestionId: s.sourceQuestionId } : {}),
  ...(s.sourceRefKey ? { sourceRefKey: s.sourceRefKey } : {})
}));
const metricById = new Map(slideTelemetry.map(m => [m.id, m]));

function showIdleCue(text, autoHideMs = 0) {
  if (!idlePauseCue) return;
  if (_idleCueHideHandle !== null) { clearTimeout(_idleCueHideHandle); _idleCueHideHandle = null; }
  idlePauseCue.textContent = text;
  idlePauseCue.classList.remove('hidden');
  if (autoHideMs > 0) {
    _idleCueHideHandle = setTimeout(() => { idlePauseCue.classList.add('hidden'); _idleCueHideHandle = null; }, autoHideMs);
  }
}
function clearIdleTimer() {
  if (_idleTimeoutHandle !== null) { clearTimeout(_idleTimeoutHandle); _idleTimeoutHandle = null; }
}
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
  idlePausedAtMs = null;
  sessionIdlePausedMs += pausedDelta;
  const m = metricById.get(getActiveLeafId());
  if (m) m.idlePausedMs = (m.idlePausedMs || 0) + pausedDelta;
  if (hasSessionStarted && !isFinished) {
    activeLeafEnterMs = Date.now();
    scheduleIdleTimeout();
    showIdleCue('Timer paused', 2200);
  } else {
    idlePauseCue?.classList.add('hidden');
  }
}
function noteUserActivity() {
  const now = Date.now();
  if (idlePausedAtMs !== null) {
    if (!document.hidden) resumeActiveTimer();
    _lastActivityStamp = now;
    return;
  }
  if (now - _lastActivityStamp < 1000) return;
  _lastActivityStamp = now;
  scheduleIdleTimeout();
}

function getActiveLeafId() {
  const s = DATA.slides[currentIndex];
  if (!s) return null;
  if (isMultiQuestionSlide(s)) return s.questions[Math.max(0, Math.min(activeQuizQuestionIdx.get(s.id) || 0, s.questions.length - 1))].id;
  return s.id;
}
function enterActiveLeaf(forceRecord = false) {
  const leafId = getActiveLeafId();
  if (!leafId) return;
  if (forceRecord || leafId !== lastVisitedLeafId) {
    const m = metricById.get(leafId);
    if (m) m.visitedCount += 1;
    lastVisitedLeafId = leafId;
  }
  if (idlePausedAtMs === null && !document.hidden) {
    activeLeafEnterMs = Date.now();
    scheduleIdleTimeout();
  }
}
function flushActiveLeafTime() {
  if (idlePausedAtMs !== null) {
    const pausedDelta = Math.max(0, Math.round(Date.now() - idlePausedAtMs));
    idlePausedAtMs = Date.now();
    sessionIdlePausedMs += pausedDelta;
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
  const g = DATA.generator;
  const appName = g.appName || 'Meloberry';
  const rawVer = String(g.version || '').trim();
  const ver = rawVer ? (rawVer.startsWith('v') ? rawVer : ('v' + rawVer)) : '';
  const repoUrl = g.repositoryUrl || 'https://github.com/doc-shashank/meloberry';
  footerEl.innerHTML = '';
  const ghLink = mk('a', 'mby-generator-link');
  ghLink.href = repoUrl;
  ghLink.target = '_blank';
  ghLink.rel = 'noopener noreferrer';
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

const ctx = {
  DATA,
  getCurrentIndex: () => currentIndex,
  setSessionStarted: () => { sessionStartedAt = new Date(); activeLeafEnterMs = null; lastVisitedLeafId = null; idlePausedAtMs = null; sessionIdlePausedMs = 0; clearIdleTimer(); idlePauseCue?.classList.add('hidden'); },
  greetingScreen, playerTopbar, playerViewport, playerControls,
  activeQuizQuestionIdx, quizControllers, mcqStateMap, flashcardStateMap, gradedStateMap, revealStateMap,
  metricById,
  isGradedKind,
  renderMathIn,
  htmlToPlainText,
  notifyProgressChanged: () => scheduleProgressSave(),
  makeZoomImg: (src, alt) => MBY.helpers.makeZoomImg ? MBY.helpers.makeZoomImg(src, alt, ctx) : mk('img', 'mby-media-img'),
  openZoomLightbox: (src, alt) => MBY.helpers.openZoomLightbox?.(src, alt),
  updateScrollDownHint: () => updateScrollDownHint(),
  renderSingleQuestionWidget: (q, onChanged, onFlipStart, onFlipEnd) => renderSingleQuestionWidget(q, onChanged, onFlipStart, onFlipEnd),
  renderArticleBlock: (b, slide) => renderArticleBlock(b, slide),
  closePrevCompMenu: () => closePrevCompMenu(),
  flushActiveLeafTime,
  enterActiveLeaf,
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

function classifyFlashcardTier(c) {
  const r = String(c.flashcardRating || '').toLowerCase();
  if (r === 'again' || r === 'needsreview') return 'again';
  if (r === 'hard') return 'hard';
  if (r === 'good') return 'good';
  if (r === 'easy') return 'easy';
  if (r === 'known') {
    const flips = c.flipCount || 0;
    if (flips <= 1 && c.activeTimeSpentMs > 0 && c.activeTimeSpentMs <= 12000) return 'easy';
    if (flips >= 3 || c.activeTimeSpentMs >= 45000) return 'hard';
    return 'good';
  }
  return null;
}

function isSlideWeak(s) {
  if (isGradedKind(s.kind)) {
    if (s.isCorrect !== true) return true;
    if ((s.checkAttempts || 0) >= 3) return true;
    if (Array.isArray(s.subItemResults) && s.subItemResults.some(r => r && r.passed === false)) return true;
    return false;
  }
  if (s.kind === 'flashcard') {
    const tier = classifyFlashcardTier(s);
    return tier === 'again';
  }
  return false;
}

function buildAnalysisReport() {
  flushActiveLeafTime();
  clearIdleTimer();
  const completedAt = new Date();
  const wallDurationMs = Math.max(0, completedAt.getTime() - sessionStartedAt.getTime());
  const totalDurationMs = Math.max(0, wallDurationMs - sessionIdlePausedMs);
  const graded = slideTelemetry.filter(s => isGradedKind(s.kind)), cards = slideTelemetry.filter(s => s.kind === 'flashcard'), articles = slideTelemetry.filter(s => s.kind === 'article');
  const gradedCorrectFinal = graded.filter(m => m.isCorrect === true).length, gradedCorrectFirstTry = graded.filter(m => m.firstTryCorrect === true).length;
  const gradedAccuracyPercent = graded.length === 0 ? 100 : Math.round((gradedCorrectFinal / graded.length) * 1000) / 10;
  const flashcardRatings = { again: 0, hard: 0, good: 0, easy: 0 };
  cards.forEach(c => { const t = classifyFlashcardTier(c); if (t) flashcardRatings[t] += 1; });
  const weakItemIds = slideTelemetry.filter(isSlideWeak).map(s => s.id);
  return {
    schemaVersion: '1.0', workspaceId: DATA.id, title: DATA.title,
    subject: DATA.subject || null, topic: DATA.topic || null,
    startedAtUtc: sessionStartedAt.toISOString(), completedAtUtc: completedAt.toISOString(),
    totalDurationMs, idlePausedMs: sessionIdlePausedMs,
    sessionMode: DATA.sessionMode || 'standard',
    summary: {
      totalSlides: leafSlides.length,
      gradedTotal: graded.length,
      gradedCorrectFirstTry,
      gradedCorrectFinal,
      gradedAccuracyPercent,
      flashcardTotal: cards.length,
      flashcardRatings,
      articleSlidesViewed: articles.filter(a => a.visitedCount > 0).length
    },
    slides: slideTelemetry.map(s => ({ ...s })), weakItemIds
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
    if (isGradedKind(s.kind)) {
      const parts = ['Correct: ' + (s.isCorrect === true ? 'Yes' : 'No'), 'Checks: ' + (s.checkAttempts || 0)];
      if (s.kind === 'mcq') parts.push('Selected: [' + (s.selectedOptionIndices || []).join(',') + ']');
      if (Array.isArray(s.selectedDistractors) && s.selectedDistractors.length > 0) parts.push('Distractors: ' + s.selectedDistractors.join('; '));
      if (Array.isArray(s.subItemResults) && s.subItemResults.length > 0) parts.push('Sub-items: ' + s.subItemResults.filter(r => r.passed).length + '/' + s.subItemResults.length);
      d = parts.join(', ');
    } else if (s.kind === 'flashcard') d = 'Flips: ' + (s.flipCount || 0) + ', Rating: ' + (s.flashcardRating || 'unrated');
    const rk = s.refKey ? '`' + s.refKey + '`' : '—';
    lines.push('| ' + s.slideIndex + ' | `' + s.id + '` | ' + rk + ' | ' + s.kind + ' | ' + ((s.activeTimeSpentMs || 0) / 1000).toFixed(1) + ' | ' + s.visitedCount + ' | ' + d + ' |');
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

function getActiveCardElement() {
  const activeSlideEl = track.children[currentIndex], slide = DATA.slides[currentIndex];
  if (!activeSlideEl) return null;
  if (slide?.kind === 'quiz') {
    const qSlide = activeSlideEl.querySelectorAll('.mby-quiz-q-slide')[activeQuizQuestionIdx.get(slide.id) || 0];
    return qSlide ? (qSlide.querySelector('.mby-card, .mby-flashcard-scene') || qSlide) : null;
  }
  return activeSlideEl.querySelector('.mby-card, .mby-flashcard-scene');
}

function updateScrollDownHint() {
  if (!scrollDownBtn) return;
  if (!greetingScreen.classList.contains('hidden') || isFinished || playerViewport.classList.contains('hidden')) { scrollDownBtn.classList.add('hidden'); return; }
  const activeSlideEl = track.children[currentIndex];
  if (!activeSlideEl || (activeSlideEl.scrollHeight - activeSlideEl.scrollTop - activeSlideEl.clientHeight) <= 8) { scrollDownBtn.classList.add('hidden'); return; }
  const cardEl = getActiveCardElement(), vpRect = playerViewport.getBoundingClientRect();
  if (!cardEl || vpRect.width <= 0) { scrollDownBtn.classList.add('hidden'); return; }
  scrollDownBtn.style.left = Math.max(12, Math.min((cardEl.getBoundingClientRect().right - vpRect.left) + 12, Math.max(12, vpRect.width - 52))) + 'px';
  scrollDownBtn.classList.remove('hidden');
}

function getHumanKindLabel(kind) {
  return MBY.kindLabels[kind] || ({ article: 'Article', quiz: 'Quiz', 'case-study': 'Case Study' })[kind] || String(kind || 'Item').toUpperCase();
}

function openFinishScreen(triggerSave) {
  isFinished = true;
  if (scrollDownBtn) scrollDownBtn.classList.add('hidden');
  playerViewport.classList.add('hidden'); playerControls.classList.add('hidden');
  finishScreen.classList.remove('hidden'); backToSlidesBtn.classList.remove('hidden');
  topbarModeHint.textContent = 'Session Analysis';

  const report = buildAnalysisReport(), markdown = buildAnalysisMarkdown(report), metricBySlideId = new Map(report.slides.map(s => [s.id, s]));
  activeLeafEnterMs = null;
  finishScreen.innerHTML = '';
  const body = mk('div', 'mby-card-body');
  body.dataset.workspaceId = report.workspaceId;
  const modeLabel = report.sessionMode === 'cram' ? 'Cram Practice (non-destructive) · ' : (report.sessionMode === 'review' ? 'Review Deck · ' : '');
  const idleMeta = report.idlePausedMs > 0 ? ` · Idle paused ${(report.idlePausedMs / 1000).toFixed(1)}s` : '';
  body.appendChild(mk('div', 'mby-summary-header', null, [
    mk('h2', null, report.title || 'Session Summary'),
    mk('div', 'mby-summary-meta', `${modeLabel}Active time ${(report.totalDurationMs / 1000).toFixed(1)}s${idleMeta}`)
  ]));

  const fr = report.summary.flashcardRatings || { again: 0, hard: 0, good: 0, easy: 0 };
  const fcPositive = fr.hard + fr.good + fr.easy;
  const statItems = [];
  if (report.summary.gradedTotal > 0) {
    statItems.push(['Graded Score', `${report.summary.gradedCorrectFinal} / ${report.summary.gradedTotal}`]);
    statItems.push(['Accuracy', `${report.summary.gradedAccuracyPercent.toFixed(1)}%`]);
  }
  if (report.summary.flashcardTotal > 0) {
    statItems.push(['Flashcards Passed', `${fcPositive} / ${report.summary.flashcardTotal}`]);
  }
  const articleTotal = report.slides.filter(s => s.kind === 'article').length;
  if (articleTotal > 0) {
    statItems.push(['Articles Viewed', `${report.summary.articleSlidesViewed} / ${articleTotal}`]);
  }
  if (statItems.length > 0) {
    const grid = mk('div', 'mby-stats-grid', null, statItems.map(([l, v]) => mk('div', 'mby-stat-box', null, [mk('div', 'mby-stat-label', l), mk('div', 'mby-stat-value', v)])));
    body.appendChild(grid);
  }

  if (report.summary.gradedTotal === 0 && report.summary.flashcardTotal === 0) {
    body.appendChild(mk('div', 'mby-review-box ok', `Reading session complete — ${report.summary.articleSlidesViewed} of ${articleTotal} article(s) viewed.`));
  } else if (report.weakItemIds.length === 0) {
    const okMsg = report.summary.flashcardTotal === 0
      ? 'All graded questions look solid — no review flags raised.'
      : (report.summary.gradedTotal === 0 ? 'All flashcards passed — no review flags raised.' : 'All graded questions & flashcards look solid — no review flags raised.');
    body.appendChild(mk('div', 'mby-review-box ok', okMsg));
  } else {
    const chips = mk('div', 'mby-weak-chips', null, report.weakItemIds.map(id => {
      const s = metricBySlideId.get(id);
      const chip = mk('button', 'mby-weak-chip', s ? `#${s.slideIndex} ${getHumanKindLabel(s.kind)}` : 'Review Item');
      chip.type = 'button';
      chip.dataset.questionId = id;
      chip.addEventListener('click', () => {
        const entry = getSearchIndex().find(e => e.leafId === id);
        if (entry) jumpToSearchEntry(entry);
      });
      return chip;
    }));
    body.appendChild(mk('div', 'mby-review-box warn', null, [mk('div', 'mby-review-title', `Needs Review (${report.weakItemIds.length})`), chips]));
  }

  body.appendChild(mk('strong', null, `Item-by-Item Breakdown (${report.slides.length})`));
  const list = mk('div', 'mby-breakdown-list', null, report.slides.map(s => {
    let statusText = s.visitedCount > 0 ? 'Viewed' : 'Skipped', statusCls = s.visitedCount > 0 ? 'accent' : 'muted', activity = `Visits: ${s.visitedCount}`;
    if (isGradedKind(s.kind)) {
      const weak = isSlideWeak(s);
      statusText = s.isCorrect === true ? (weak ? 'Flagged' : 'Correct') : 'Missed';
      statusCls = s.isCorrect === true ? (weak ? 'warn' : 'ok') : 'bad';
      const subNote = Array.isArray(s.subItemResults) && s.subItemResults.length > 0
        ? ` • Parts: ${s.subItemResults.filter(r => r.passed).length}/${s.subItemResults.length}`
        : '';
      activity = `Checks: ${s.checkAttempts || 0}${subNote} • Visits: ${s.visitedCount}`;
    } else if (s.kind === 'flashcard') {
      const r = String(s.flashcardRating || '').toLowerCase();
      if (r === 'easy') { statusText = 'Easy'; statusCls = 'accent'; }
      else if (r === 'good' || r === 'known') { statusText = r === 'known' ? 'Known' : 'Good'; statusCls = 'ok'; }
      else if (r === 'hard') { statusText = 'Hard'; statusCls = 'warn'; }
      else if (r === 'again' || r === 'needsreview') { statusText = r === 'again' ? 'Again' : 'Review'; statusCls = 'bad'; }
      else { statusText = 'Unrated'; statusCls = 'muted'; }
      activity = `Flips: ${s.flipCount || 0} • Visits: ${s.visitedCount}`;
    }
    const left = mk('div', 'mby-breakdown-left'), right = mk('div', 'mby-breakdown-right');
    left.innerHTML = `<span class="mby-idx-badge">#${s.slideIndex}</span><div><div class="mby-item-kind">${escapeHtml(getHumanKindLabel(s.kind))}</div><div class="mby-item-sub">${escapeHtml(activity)}</div></div>`;
    right.innerHTML = `<span class="mby-status-pill ${statusCls}">${statusText}</span><span class="mby-item-sub">${((s.activeTimeSpentMs || 0) / 1000).toFixed(1)}s</span>`;
    const rowEl = mk('div', 'mby-breakdown-item', null, [left, right]);
    rowEl.dataset.componentId = s.id;
    rowEl.dataset.slideKind = s.kind;
    return rowEl;
  }));
  body.appendChild(list); body.appendChild(mk('hr', 'mby-divider'));

  const dlJson = mk('button', 'mby-nav-btn primary', 'Export .analysis.json'); dlJson.type = 'button';
  dlJson.addEventListener('click', () => downloadTextFile(report.workspaceId + '.analysis.json', JSON.stringify(report, null, 2), 'application/json'));
  const dlMd = mk('button', 'mby-nav-btn', 'Export .analysis.md'); dlMd.type = 'button';
  dlMd.addEventListener('click', () => downloadTextFile(report.workspaceId + '.analysis.md', markdown, 'text/markdown'));
  const statusEl = mk('div', 'mby-save-status');
  body.appendChild(mk('div', 'mby-export-stack', null, [mk('div', 'mby-export-row', null, [dlJson, dlMd])]));
  body.appendChild(statusEl);

  const card = mk('div', 'mby-card', null, [createUpperTab('SESSION SUMMARY'), body]);
  if (DATA.generator) { const f = mk('div', 'mby-generator-footer'); populateGeneratorFooter(f, true); card.appendChild(f); }
  finishScreen.appendChild(card);

  if (!autoSaveSent && triggerSave) { autoSaveSent = true; postAnalysisIfHosted(report, markdown, statusEl); }
}

function returnToSlides() {
  isFinished = false; autoSaveSent = false; finishScreen.classList.add('hidden');
  playerViewport.classList.remove('hidden'); playerControls.classList.remove('hidden'); backToSlidesBtn.classList.add('hidden');
  topbarModeHint.textContent = ''; activeLeafEnterMs = Date.now(); requestAnimationFrame(updateScrollDownHint);
}
const closePrevCompMenu = () => { if (prevCompMenu) prevCompMenu.classList.add('hidden'); };
function getActiveQuizContext() {
  const slide = DATA.slides[currentIndex], isQuiz = isMultiQuestionSlide(slide);
  return { slide, isQuiz, qIdx: isQuiz ? (activeQuizQuestionIdx.get(slide.id) || 0) : 0, qCount: isQuiz ? slide.questions.length : 0 };
}
function isAtFinalSaveStep() {
  const { isQuiz, qIdx, qCount } = getActiveQuizContext();
  return (currentIndex >= DATA.slides.length - 1) && (!isQuiz || qIdx >= qCount - 1);
}
function getComponentDisplayName(slide) {
  return slide?.title || getHumanKindLabel(slide?.kind);
}
function updateNavButtonsUi() {
  const { isQuiz, qIdx } = getActiveQuizContext();
  prevBtn.disabled = (currentIndex === 0) && (!isQuiz || qIdx === 0);
  if (isAtFinalSaveStep()) { nextBtn.innerHTML = SAVE_ICON_SVG + '<span>Next</span>'; nextBtn.title = 'Save and Finish Session'; }
  else { nextBtn.textContent = 'Next →'; nextBtn.title = isQuiz ? 'Click for next question, hold to finish early' : 'Click for next component, hold to finish early'; }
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
    const d = mk('div');
    d.dataset.blockId = b.id;
    d.innerHTML = b.textHtml;
    renderMathIn(d);
    out = d;
  } else if (b.kind === 'image' && b.imagePath) {
    const plainCap = htmlToPlainText(b.captionHtml);
    const figChildren = [ctx.makeZoomImg(b.imagePath, b.alt || plainCap)];
    if (b.captionHtml) {
      const figCap = mk('figcaption', 'mby-figcaption');
      figCap.innerHTML = b.captionHtml;
      renderMathIn(figCap);
      figChildren.push(figCap);
    }
    const fig = mk('figure', 'mby-figure', null, figChildren);
    fig.dataset.blockId = b.id;
    applySlideLayoutVars(fig, resolveSlideLayout(slide, 'article', 'image'));
    out = fig;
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
      const card = mk('div', 'mby-card', null, [createUpperTab(slide.title ? 'ARTICLE • ' + slide.title : 'ARTICLE')]);
      applySlideLayoutVars(card, resolveSlideLayout(slide, 'article', 'text'));
      const stack = mk('div', 'mby-article-blocks', null, (slide.articleBlocks || []).map(b => renderArticleBlock(b, slide)));
      card.appendChild(mk('div', 'mby-card-body', null, [stack]));
      slideEl.appendChild(card);
    } else if (slide.kind === 'case-study' && MBY.helpers.buildCaseStudySlide) {
      slideEl.appendChild(MBY.helpers.buildCaseStudySlide(slide, ctx));
    } else if (slide.kind === 'quiz') {
      slideEl.appendChild(MBY.helpers.buildBundledQuiz(slide, ctx));
    } else {
      slideEl.appendChild(renderSingleQuestionWidget(slide, null));
    }
  }
  if (eagerImages) {
    slideEl.querySelectorAll('img').forEach(img => { img.loading = 'eager'; });
  }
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
  updateNavButtonsUi();
  Array.from(dotsNav.children).forEach((d, i) => d.classList.toggle('active', i === currentIndex));
  if (shouldScrollToTop) scrollSlideToTop(track.children[currentIndex]);
  else cancelScrollAnimation(track.children[currentIndex]);
  requestAnimationFrame(() => { if (isMultiQuestionSlide(slide)) quizControllers.get(slide.id)?.syncHeight(); updateScrollDownHint(); });
  if (currentIndex + 1 < DATA.slides.length) {
    const idle = window.requestIdleCallback || (fn => setTimeout(fn, 120));
    idle(() => ensureSlideRendered(currentIndex + 1, false));
  }
  if (hasSessionStarted) scheduleProgressSave();
}
function navigatePrevious() {
  closePrevCompMenu();
  const { slide, isQuiz, qIdx } = getActiveQuizContext();
  if (isQuiz && qIdx > 0) quizControllers.get(slide.id)?.selectQuestion(qIdx - 1);
  else if (currentIndex > 0) goToSlide(currentIndex - 1);
}
function navigateNext() {
  closePrevCompMenu();
  const { slide, isQuiz, qIdx, qCount } = getActiveQuizContext();
  if (isQuiz && qIdx < qCount - 1) quizControllers.get(slide.id)?.selectQuestion(qIdx + 1);
  else if (currentIndex >= DATA.slides.length - 1) openFinishScreen(true);
  else goToSlide(currentIndex + 1);
}

function renderSlides() {
  document.documentElement.style.setProperty('--slide-ms', (DATA.slideTransitionMs || '380') + 'ms');
  if (DATA.profiles?.link) {
    applyLinkRootLayoutVars(DATA.profiles.link);
  }
  const articleCount = DATA.slides.filter(s => s.kind === 'article').length;
  const questionCount = leafSlides.filter(s => s.kind !== 'article').length;
  const greetingParts = [];
  if (articleCount > 0) greetingParts.push(`${articleCount} Article${articleCount === 1 ? '' : 's'}`);
  if (questionCount > 0) greetingParts.push(`${questionCount} Question${questionCount === 1 ? '' : 's'}`);
  greetingMeta.textContent = greetingParts.join('  •  ');
  populateGeneratorFooter(greetingGeneratorFooter, false);

  DATA.slides.forEach((slide, idx) => {
    const slideEl = mk('section', 'mby-slide');
    slideEl.dataset.slideIdx = String(idx);
    slideEl.addEventListener('scroll', updateScrollDownHint, { passive: true });
    track.appendChild(slideEl);
    const dot = mk('button', 'mby-dot'); dot.type = 'button'; dot.title = getComponentDisplayName(slide); dot.addEventListener('click', () => goToSlide(idx)); dotsNav.appendChild(dot);
  });

  track.addEventListener('transitionend', e => { if (e.target === track && e.propertyName === 'transform') requestAnimationFrame(updateScrollDownHint); });
  window.addEventListener('resize', () => requestAnimationFrame(updateScrollDownHint));
  if (scrollDownBtn) scrollDownBtn.addEventListener('click', () => track.children[currentIndex]?.scrollBy({ top: 180, behavior: 'smooth' }));
  MBY.helpers.initZoom?.(ctx);
  MBY.helpers.initLinks?.(ctx);
  MBY.helpers.applyInitialArticleHashRoute?.(ctx);
}

startSessionBtn.addEventListener('click', () => {
  hasSessionStarted = true;
  greetingScreen.classList.add('hidden'); playerTopbar.classList.remove('hidden'); playerViewport.classList.remove('hidden'); playerControls.classList.remove('hidden');
  sessionStartedAt = new Date(); activeLeafEnterMs = null; lastVisitedLeafId = null; goToSlide(0);
  saveProgressNow();
});
backToSlidesBtn.addEventListener('click', returnToSlides);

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

bindLongPress(prevBtn, { delayMs: 500, preventContextMenu: true, canTrigger: () => getActiveQuizContext().isQuiz && currentIndex > 0,
  onLongPress: () => { const prevSlide = DATA.slides[currentIndex - 1]; prevCompMenuItem.textContent = 'Previous ' + getComponentDisplayName(prevSlide); prevCompMenu.classList.remove('hidden'); }, onClick: navigatePrevious });
prevCompMenuItem.addEventListener('click', e => { e.stopPropagation(); closePrevCompMenu(); if (currentIndex > 0) goToSlide(currentIndex - 1); });
document.addEventListener('click', e => { if (!prevCompMenu.classList.contains('hidden') && !prevCompMenu.contains(e.target) && e.target !== prevBtn) closePrevCompMenu(); });
bindLongPress(nextBtn, { delayMs: 550, preventContextMenu: false, canTrigger: () => !isAtFinalSaveStep(), onLongPress: () => earlyFinishModal.classList.remove('hidden'), onClick: navigateNext });
continueSessionBtn.addEventListener('click', () => earlyFinishModal.classList.add('hidden'));
finishBtn.addEventListener('click', () => { earlyFinishModal.classList.add('hidden'); openFinishScreen(true); });
let _searchIndexCache = null;
let _miniSearchCache = null;
let _searchEntryById = null;
function getSearchIndex() {
  if (_searchIndexCache) return _searchIndexCache;
  const entries = [];
  const collectQuestionSearchText = (q, parts) => {
    MBY.search[q.kind]?.(q, parts, ctx);
  };
  DATA.slides.forEach((slide, slideIdx) => {
    const slideName = getComponentDisplayName(slide);
    if (slide.kind === 'article') {
      (slide.articleBlocks || []).forEach(b => {
        const parts = [];
        if (slide.title) parts.push(slide.title);
        if (b.title) parts.push(b.title);
        if (b.textHtml) parts.push(htmlToPlainText(b.textHtml));
        if (b.captionHtml) parts.push(htmlToPlainText(b.captionHtml));
        if (b.alt) parts.push(b.alt);
        MBY.blockSearch[b.kind]?.(b, parts, ctx);
        const rawText = parts.join(' ').replace(/\s+/g, ' ').trim();
        if (rawText) {
          const badge = b.kind === 'table' ? 'TABLE' : (b.kind === 'callout' ? 'CALLOUT' : (b.kind === 'diagram-explore' ? 'DIAGRAM' : (b.kind === 'reveal' ? 'REVEAL' : (b.kind === 'image' ? 'FIGURE' : 'ARTICLE'))));
          entries.push({
            id: entries.length,
            slideIdx, qIdx: null, blockId: b.id, leafId: slide.id, kind: 'article', badge,
            componentTitle: slideName, title: b.title || b.table?.title || b.diagramExplore?.title || b.reveal?.title || slideName,
            refKey: slide.refKey || '', titleLower: (slideName + ' ' + (b.title || '')).toLowerCase(),
            rawText, lower: rawText.toLowerCase()
          });
        }
      });
    } else if (slide.kind === 'case-study') {
      (slide.articleBlocks || []).forEach(b => {
        const parts = [];
        if (slide.title) parts.push(slide.title);
        if (b.title) parts.push(b.title);
        if (b.textHtml) parts.push(htmlToPlainText(b.textHtml));
        if (b.captionHtml) parts.push(htmlToPlainText(b.captionHtml));
        if (b.alt) parts.push(b.alt);
        MBY.blockSearch[b.kind]?.(b, parts, ctx);
        const rawText = parts.join(' ').replace(/\s+/g, ' ').trim();
        if (rawText) {
          entries.push({
            id: entries.length,
            slideIdx, qIdx: null, blockId: b.id, leafId: slide.id, kind: 'article', badge: 'CASE VIGNETTE',
            componentTitle: slideName, title: b.title || slideName,
            refKey: slide.refKey || '', titleLower: (slideName + ' ' + (b.title || '')).toLowerCase(),
            rawText, lower: rawText.toLowerCase()
          });
        }
      });
      (slide.questions || []).forEach((q, qIdx) => {
        const parts = [slideName];
        collectQuestionSearchText(q, parts);
        const rawText = parts.join(' ').replace(/\s+/g, ' ').trim();
        if (rawText) {
          entries.push({
            id: entries.length,
            slideIdx, qIdx, blockId: null, leafId: q.id, kind: 'question', badge: `Q${qIdx + 1} • ${getHumanKindLabel(q.kind).toUpperCase()}`,
            componentTitle: slideName, title: `${slideName} • Q${qIdx + 1}`,
            refKey: q.refKey || '', titleLower: (slideName + ' q' + (qIdx + 1) + ' ' + getHumanKindLabel(q.kind)).toLowerCase(),
            rawText, lower: rawText.toLowerCase()
          });
        }
      });
    } else if (slide.kind === 'quiz' && Array.isArray(slide.questions)) {
      slide.questions.forEach((q, qIdx) => {
        const parts = [slideName];
        collectQuestionSearchText(q, parts);
        const rawText = parts.join(' ').replace(/\s+/g, ' ').trim();
        if (rawText) {
          entries.push({
            id: entries.length,
            slideIdx, qIdx, blockId: null, leafId: q.id, kind: 'question', badge: `Q${qIdx + 1} • ${getHumanKindLabel(q.kind).toUpperCase()}`,
            componentTitle: slideName, title: `${slideName} • Q${qIdx + 1}`,
            refKey: q.refKey || '', titleLower: (slideName + ' q' + (qIdx + 1) + ' ' + getHumanKindLabel(q.kind)).toLowerCase(),
            rawText, lower: rawText.toLowerCase()
          });
        }
      });
    } else if (MBY.search[slide.kind]) {
      const parts = [slideName];
      collectQuestionSearchText(slide, parts);
      const rawText = parts.join(' ').replace(/\s+/g, ' ').trim();
      if (rawText) {
        entries.push({
          id: entries.length,
          slideIdx, qIdx: null, blockId: null, leafId: slide.id, kind: 'question', badge: getHumanKindLabel(slide.kind).toUpperCase(),
          componentTitle: slideName, title: slideName,
          refKey: slide.refKey || '', titleLower: (slideName + ' ' + getHumanKindLabel(slide.kind)).toLowerCase(),
          rawText, lower: rawText.toLowerCase()
        });
      }
    }
  });
  _searchIndexCache = entries;
  _searchEntryById = new Map(entries.map(e => [e.id, e]));
  if (typeof MiniSearch === 'function') {
    const engine = new MiniSearch({
      idField: 'id',
      fields: ['title', 'refKey', 'componentTitle', 'rawText'],
      storeFields: [],
      searchOptions: {
        boost: { title: 3, refKey: 2.5, componentTitle: 1.5, rawText: 1 },
        prefix: true,
        fuzzy: term => (term.length > 3 ? 0.2 : false),
        combineWith: 'AND'
      }
    });
    engine.addAll(entries);
    _miniSearchCache = engine;
  }
  return entries;
}

function querySearchEntries(rawQ, tokens) {
  const allEntries = getSearchIndex();
  if (!rawQ || tokens.length === 0) {
    return { entries: allEntries, highlightTermsById: null };
  }
  const q = rawQ.toLowerCase();
  const highlightTermsById = new Map();
  if (_miniSearchCache && _searchEntryById) {
    let hits = _miniSearchCache.search(rawQ, {
      boost: { title: 3, refKey: 2.5, componentTitle: 1.5, rawText: 1 },
      prefix: true,
      fuzzy: term => (term.length > 3 ? 0.2 : false),
      combineWith: 'AND'
    });
    if (hits.length === 0 && tokens.length > 1) {
      hits = _miniSearchCache.search(rawQ, {
        boost: { title: 3, refKey: 2.5, componentTitle: 1.5, rawText: 1 },
        prefix: true,
        fuzzy: 0.25,
        combineWith: 'OR'
      });
    }
    const seen = new Set();
    const entries = [];
    for (const hit of hits) {
      const entry = _searchEntryById.get(hit.id);
      if (!entry || seen.has(entry.id)) continue;
      seen.add(entry.id);
      entries.push(entry);
      const terms = Array.isArray(hit.terms) && hit.terms.length > 0 ? hit.terms : tokens;
      highlightTermsById.set(entry.id, terms);
    }
    // Supplement with exact substring matches for symbolic/formula tokens MiniSearch strips
    for (const entry of allEntries) {
      if (seen.has(entry.id)) continue;
      if (tokens.every(t => entry.lower.includes(t) || entry.titleLower.includes(t) || (entry.refKey && entry.refKey.toLowerCase().includes(t)))) {
        seen.add(entry.id);
        entries.push(entry);
        highlightTermsById.set(entry.id, tokens);
      }
    }
    return { entries, highlightTermsById };
  }
  const matched = allEntries
    .filter(item => tokens.every(t => item.lower.includes(t) || item.titleLower.includes(t)))
    .map(item => ({ item, score: scoreSearchEntry(item, tokens, q) }))
    .sort((a, b) => b.score - a.score || a.item.slideIdx - b.item.slideIdx)
    .map(x => x.item);
  return { entries: matched, highlightTermsById: null };
}

let activeSearchIdx = 0;
let activeSearchFilter = 'all';
let currentSearchMatches = [];
const SEARCH_FILTERS = [
  { id: 'all', label: 'All' },
  { id: 'article', label: 'Articles' },
  { id: 'question', label: 'Questions' },
  { id: 'unanswered', label: 'Unanswered' },
  { id: 'weak', label: 'Needs Review' }
];

function getEntryStatus(item) {
  const m = metricById.get(item.leafId);
  if (!m) return { key: 'unanswered', text: '', cls: '' };
  if (item.kind === 'article') {
    return m.visitedCount > 0 ? { key: 'viewed', text: 'Viewed', cls: 'ok' } : { key: 'unanswered', text: 'Unread', cls: '' };
  }
  if (m.kind === 'flashcard') {
    const r = String(m.flashcardRating || '').toLowerCase();
    if (r === 'known' || r === 'good' || r === 'easy') return { key: 'correct', text: r === 'easy' ? 'Easy' : (r === 'good' ? 'Good' : 'Known'), cls: 'ok' };
    if (r === 'hard') return { key: 'correct', text: 'Hard', cls: '' };
    if (r === 'needsreview' || r === 'again') return { key: 'weak', text: r === 'again' ? 'Again' : 'Needs Review', cls: 'bad' };
    return { key: 'unanswered', text: 'Unrated', cls: '' };
  }
  if (m.isCorrect === true) return isSlideWeak(m) ? { key: 'weak', text: 'Flagged', cls: 'bad' } : { key: 'correct', text: 'Correct', cls: 'ok' };
  if (m.isCorrect === false) return { key: 'weak', text: 'Needs Review', cls: 'bad' };
  return { key: 'unanswered', text: 'Unanswered', cls: '' };
}

function matchesSearchFilter(item, filterId) {
  if (filterId === 'all') return true;
  if (filterId === 'article') return item.kind === 'article';
  if (filterId === 'question') return item.kind === 'question';
  const st = getEntryStatus(item);
  if (filterId === 'unanswered') return st.key === 'unanswered';
  if (filterId === 'weak') return st.key === 'weak';
  return true;
}

function renderSearchFilters(textMatched) {
  if (!searchFiltersEl) return;
  searchFiltersEl.innerHTML = '';
  SEARCH_FILTERS.forEach(f => {
    const count = textMatched.filter(it => matchesSearchFilter(it, f.id)).length;
    const pill = mk('button', 'mby-search-filter-pill' + (activeSearchFilter === f.id ? ' active' : ''));
    pill.type = 'button';
    pill.setAttribute('role', 'tab');
    pill.setAttribute('aria-selected', activeSearchFilter === f.id ? 'true' : 'false');
    pill.textContent = `${f.label} (${count})`;
    pill.addEventListener('click', () => {
      activeSearchFilter = f.id;
      activeSearchIdx = 0;
      renderSearchResults();
      searchInput?.focus();
    });
    searchFiltersEl.appendChild(pill);
  });
}

function scoreSearchEntry(item, tokens, fullQuery) {
  let score = 0;
  if (fullQuery && item.titleLower.includes(fullQuery)) score += 45;
  if (fullQuery && item.lower.includes(fullQuery)) score += 25;
  tokens.forEach(t => {
    if (item.titleLower.includes(t)) score += 20;
    if (item.refKey && item.refKey.toLowerCase().includes(t)) score += 15;
    if (item.lower.includes(t)) score += 8;
  });
  return score;
}

function highlightMatchSnippet(rawText, tokens) {
  let center = 0;
  const lower = rawText.toLowerCase();
  for (const t of tokens) {
    const pos = lower.indexOf(t);
    if (pos >= 0) { center = pos; break; }
  }
  const start = Math.max(0, center - 45);
  const end = Math.min(rawText.length, start + 165);
  const slice = (start > 0 ? '...' : '') + rawText.slice(start, end) + (end < rawText.length ? '...' : '');
  if (tokens.length === 0) return escapeHtml(slice);
  const uniqueTokens = Array.from(new Set(tokens)).sort((a, b) => b.length - a.length);
  const pattern = uniqueTokens.map(t => t.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|');
  const regex = new RegExp(pattern, 'gi');
  let out = '', lastIdx = 0, match;
  while ((match = regex.exec(slice)) !== null) {
    if (match[0].length === 0) { regex.lastIndex += 1; continue; }
    if (match.index > lastIdx) out += escapeHtml(slice.slice(lastIdx, match.index));
    out += '<mark>' + escapeHtml(match[0]) + '</mark>';
    lastIdx = match.index + match[0].length;
  }
  if (lastIdx < slice.length) out += escapeHtml(slice.slice(lastIdx));
  return out;
}

function buildSearchItemButton(item, idx, tokens) {
  const btn = mk('button', 'mby-search-item' + (idx === activeSearchIdx ? ' active' : ''));
  btn.type = 'button';
  btn.setAttribute('role', 'option');
  const row = mk('div', 'mby-search-item-row');
  const meta = mk('div', 'mby-search-item-meta');
  meta.appendChild(mk('span', 'mby-search-badge', item.badge));
  meta.appendChild(mk('span', 'mby-search-crumb', item.title));
  row.appendChild(meta);
  const st = getEntryStatus(item);
  if (st.text) row.appendChild(mk('span', 'mby-search-status' + (st.cls ? ' ' + st.cls : ''), st.text));
  btn.appendChild(row);
  const snip = mk('div', 'mby-search-item-snippet');
  snip.innerHTML = highlightMatchSnippet(item.rawText, tokens);
  btn.appendChild(snip);
  btn.addEventListener('click', () => jumpToSearchEntry(item));
  return btn;
}

function renderSessionOutline(items) {
  let lastComp = null;
  items.forEach((item, idx) => {
    if (item.componentTitle !== lastComp) {
      lastComp = item.componentTitle;
      searchResultsEl.appendChild(mk('div', 'mby-search-group-hdr', item.componentTitle));
    }
    searchResultsEl.appendChild(buildSearchItemButton(item, idx, []));
  });
}

function renderSearchResults() {
  const rawQ = (searchInput?.value || '').trim();
  if (searchClearBtn) searchClearBtn.classList.toggle('hidden', rawQ.length === 0);
  const q = rawQ.toLowerCase();
  const tokens = q.split(/\s+/).filter(Boolean);
  const { entries: textMatched, highlightTermsById } = querySearchEntries(rawQ, tokens);
  renderSearchFilters(textMatched);

  const filtered = textMatched.filter(item => matchesSearchFilter(item, activeSearchFilter));
  currentSearchMatches = filtered.slice(0, 40);

  if (activeSearchIdx >= currentSearchMatches.length) activeSearchIdx = Math.max(0, currentSearchMatches.length - 1);
  if (searchMetaEl) {
    searchMetaEl.textContent = tokens.length === 0
      ? `Session outline • ${currentSearchMatches.length} of ${filtered.length} item(s)`
      : `${filtered.length} match(es) for "${rawQ}"`;
  }
  searchResultsEl.innerHTML = '';
  if (currentSearchMatches.length === 0) {
    searchResultsEl.appendChild(mk('div', 'mby-search-empty', 'No matching study blocks or questions found for this filter.'));
    return;
  }
  if (tokens.length === 0) {
    renderSessionOutline(currentSearchMatches);
    return;
  }
  currentSearchMatches.forEach((item, idx) => {
    const matchTokens = highlightTermsById?.get(item.id) || tokens;
    searchResultsEl.appendChild(buildSearchItemButton(item, idx, matchTokens));
  });
}

function openSearchModal() {
  if (!searchModal) return;
  MBY.helpers.hideLinkPopover?.();
  searchModal.classList.remove('hidden');
  activeSearchIdx = 0;
  renderSearchResults();
  requestAnimationFrame(() => { searchInput?.focus(); searchInput?.select(); });
}
function closeSearchModal() { if (searchModal) searchModal.classList.add('hidden'); }
function jumpToSearchEntry(item) {
  closeSearchModal();
  if (!greetingScreen.classList.contains('hidden')) {
    hasSessionStarted = true;
    greetingScreen.classList.add('hidden'); playerTopbar.classList.remove('hidden'); playerViewport.classList.remove('hidden'); playerControls.classList.remove('hidden');
    sessionStartedAt = new Date(); activeLeafEnterMs = null; lastVisitedLeafId = null;
  } else if (isFinished) {
    returnToSlides();
  }
  goToSlide(item.slideIdx, item.qIdx, { scrollToTop: !item.blockId });
  if (item.blockId) {
    requestAnimationFrame(() => {
      const slideEl = track.children[item.slideIdx];
      cancelScrollAnimation(slideEl);
      const targetEl = slideEl?.querySelector(`[data-block-id="${CSS.escape(item.blockId)}"]`);
      if (targetEl) {
        targetEl.scrollIntoView({ behavior: 'smooth', block: 'center' });
        targetEl.classList.add('mby-search-pulse');
        setTimeout(() => targetEl.classList.remove('mby-search-pulse'), 1600);
      }
    });
  }
}

topbarSearchBtn?.addEventListener('click', openSearchModal);
greetingSearchBtn?.addEventListener('click', openSearchModal);
searchCloseBtn?.addEventListener('click', closeSearchModal);
searchClearBtn?.addEventListener('click', () => {
  if (searchInput) { searchInput.value = ''; searchInput.focus(); }
  activeSearchIdx = 0;
  renderSearchResults();
});
searchModal?.addEventListener('click', e => { if (e.target === searchModal) closeSearchModal(); });
searchInput?.addEventListener('input', () => { activeSearchIdx = 0; renderSearchResults(); });

document.addEventListener('keydown', e => {
  if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K')) {
    e.preventDefault();
    if (searchModal && !searchModal.classList.contains('hidden')) closeSearchModal();
    else openSearchModal();
    return;
  }
  if (!searchModal?.classList.contains('hidden')) {
    if (e.key === 'Escape') { e.preventDefault(); closeSearchModal(); return; }
    if (e.key === 'Tab') {
      e.preventDefault();
      const idx = SEARCH_FILTERS.findIndex(f => f.id === activeSearchFilter);
      const next = SEARCH_FILTERS[(idx + (e.shiftKey ? SEARCH_FILTERS.length - 1 : 1)) % SEARCH_FILTERS.length];
      activeSearchFilter = next.id;
      activeSearchIdx = 0;
      renderSearchResults();
      return;
    }
    const optionEls = Array.from(searchResultsEl.querySelectorAll('.mby-search-item'));
    if (e.key === 'ArrowDown' && currentSearchMatches.length > 0) {
      e.preventDefault();
      activeSearchIdx = Math.min(currentSearchMatches.length - 1, activeSearchIdx + 1);
      optionEls.forEach((el, i) => el.classList.toggle('active', i === activeSearchIdx));
      optionEls[activeSearchIdx]?.scrollIntoView({ block: 'nearest' });
      return;
    }
    if (e.key === 'ArrowUp' && currentSearchMatches.length > 0) {
      e.preventDefault();
      activeSearchIdx = Math.max(0, activeSearchIdx - 1);
      optionEls.forEach((el, i) => el.classList.toggle('active', i === activeSearchIdx));
      optionEls[activeSearchIdx]?.scrollIntoView({ block: 'nearest' });
      return;
    }
    if (e.key === 'Enter' && currentSearchMatches[activeSearchIdx]) {
      e.preventDefault();
      jumpToSearchEntry(currentSearchMatches[activeSearchIdx]);
      return;
    }
    return;
  }
  if (e.key === 'Escape' && MBY.helpers.isLinkPopoverOpen?.()) {
    MBY.helpers.hideLinkPopover?.();
    return;
  }
  const tag = (e.target?.tagName || '').toLowerCase();
  const isTyping = tag === 'input' || tag === 'textarea' || e.target?.isContentEditable;
  if (e.key === '/' && !isTyping && !e.ctrlKey && !e.metaKey && !e.altKey) {
    e.preventDefault();
    openSearchModal();
    return;
  }
  if (MBY.helpers.isZoomOpen?.()) { if (e.key === 'Escape') MBY.helpers.closeZoomLightbox?.(); return; }
  if (!earlyFinishModal.classList.contains('hidden')) { if (e.key === 'Escape') earlyFinishModal.classList.add('hidden'); return; }
  if (printModal && !printModal.classList.contains('hidden')) { if (e.key === 'Escape') closePrintModal(); return; }
  if (readerControlsPopover && !readerControlsPopover.classList.contains('hidden') && e.key === 'Escape') { closeReaderPopover(); return; }
  if (!prevCompMenu.classList.contains('hidden') && e.key === 'Escape') { closePrevCompMenu(); return; }
  if (!isTyping && greetingScreen.classList.contains('hidden') && !isFinished) {
    if (e.key === 'ArrowLeft') navigatePrevious();
    if (e.key === 'ArrowRight') navigateNext();
    if (!e.ctrlKey && !e.metaKey && !e.altKey && ['1', '2', '3', '4'].includes(e.key)) {
      const leafId = getActiveLeafId();
      const fcState = leafId ? flashcardStateMap.get(leafId) : null;
      if (fcState && fcState.flipped && typeof fcState.rateFn === 'function') {
        e.preventDefault();
        const isTwoState = document.documentElement.dataset.fcMode === '2-state';
        const keyMap = isTwoState
          ? { '1': 'needsReview', '2': 'known', '3': 'known', '4': 'known' }
          : { '1': 'again', '2': 'hard', '3': 'good', '4': 'easy' };
        fcState.rateFn(keyMap[e.key]);
      }
    }
  }
});

function loadReaderPrefs() {
  const raw = safeStorageGet(READER_PREFS_KEY);
  if (!raw) return {};
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : {};
  } catch { return {}; }
}
function saveReaderPrefs(prefs) {
  try { safeStorageSet(READER_PREFS_KEY, JSON.stringify(prefs)); } catch {}
}
function syncReaderControlsUi() {
  const activeTheme = (document.documentElement.dataset.theme || DATA.themeMode || 'berry').toLowerCase();
  const activeScale = document.documentElement.dataset.readerScale || 'm';
  const activeWidth = document.documentElement.dataset.readingWidth || 'comfortable';
  const activeFcMode = document.documentElement.dataset.fcMode || '4-tier';
  readerControlsPopover?.querySelectorAll('[data-reader-theme]').forEach(btn => {
    const on = btn.dataset.readerTheme === activeTheme;
    btn.classList.toggle('active', on);
    btn.setAttribute('aria-pressed', on ? 'true' : 'false');
  });
  readerControlsPopover?.querySelectorAll('[data-reader-scale]').forEach(btn => {
    const on = btn.dataset.readerScale === activeScale;
    btn.classList.toggle('active', on);
    btn.setAttribute('aria-pressed', on ? 'true' : 'false');
  });
  readerControlsPopover?.querySelectorAll('[data-reader-width]').forEach(btn => {
    const on = btn.dataset.readerWidth === activeWidth;
    btn.classList.toggle('active', on);
    btn.setAttribute('aria-pressed', on ? 'true' : 'false');
  });
  readerControlsPopover?.querySelectorAll('[data-reader-fc-mode]').forEach(btn => {
    const on = btn.dataset.readerFcMode === activeFcMode;
    btn.classList.toggle('active', on);
    btn.setAttribute('aria-pressed', on ? 'true' : 'false');
  });
}
function applyReaderPrefs(prefs, persist = false) {
  const current = loadReaderPrefs();
  const merged = { ...current, ...(prefs || {}) };
  if (merged.theme && ['berry', 'light', 'dark', 'paper'].includes(String(merged.theme).toLowerCase())) {
    document.documentElement.dataset.theme = String(merged.theme).toLowerCase();
  }
  const scaleKey = merged.fontScale && READER_SCALE_MAP[merged.fontScale] ? merged.fontScale : 'm';
  document.documentElement.dataset.readerScale = scaleKey;
  document.documentElement.style.setProperty('--mby-reader-scale', READER_SCALE_MAP[scaleKey]);
  const widthKey = merged.readingWidth === 'wide' ? 'wide' : 'comfortable';
  document.documentElement.dataset.readingWidth = widthKey;
  const fcModeKey = merged.flashcardMode === '2-state' ? '2-state' : '4-tier';
  document.documentElement.dataset.fcMode = fcModeKey;
  if (persist) saveReaderPrefs({ theme: document.documentElement.dataset.theme, fontScale: scaleKey, readingWidth: widthKey, flashcardMode: fcModeKey });
  syncReaderControlsUi();
  requestAnimationFrame(updateScrollDownHint);
}
function closeReaderPopover() {
  if (!readerControlsPopover) return;
  readerControlsPopover.classList.add('hidden');
  readerControlsBtn?.setAttribute('aria-expanded', 'false');
}
function toggleReaderPopover() {
  if (!readerControlsPopover) return;
  const willOpen = readerControlsPopover.classList.contains('hidden');
  readerControlsPopover.classList.toggle('hidden', !willOpen);
  readerControlsBtn?.setAttribute('aria-expanded', willOpen ? 'true' : 'false');
  if (willOpen) syncReaderControlsUi();
}

function buildProgressSnapshot() {
  const answersBySlideId = {};
  mcqStateMap.forEach((st, id) => {
    answersBySlideId[id] = {
      kind: 'mcq',
      selected: Array.from(st.selected || []).sort((a, b) => a - b),
      checked: Boolean(st.checked),
      isCorrect: st.isCorrect ?? null
    };
  });
  slideTelemetry.forEach(m => {
    if (m.kind !== 'mcq' && isGradedKind(m.kind) && (m.checkAttempts > 0 || m.isCorrect !== null)) {
      answersBySlideId[m.id] = {
        kind: m.kind,
        checkAttempts: m.checkAttempts || 0,
        firstTryCorrect: m.firstTryCorrect ?? null,
        isCorrect: m.isCorrect ?? null
      };
    }
  });
  const revealedStepsByBlockId = {};
  revealStateMap.forEach((count, blockId) => { revealedStepsByBlockId[blockId] = count; });
  const flashcardRatingsById = {};
  flashcardStateMap.forEach((st, id) => {
    if (st.rating || st.flipped) flashcardRatingsById[id] = { flipped: Boolean(st.flipped), rating: st.rating || null };
  });
  const activeQuizQuestions = {};
  activeQuizQuestionIdx.forEach((qIdx, quizId) => { activeQuizQuestions[quizId] = qIdx; });
  return {
    hasStarted: hasSessionStarted,
    currentSlideIndex: currentIndex,
    activeQuizQuestions,
    answersBySlideId,
    revealedStepsByBlockId,
    flashcardRatingsById,
    updatedAtUtc: new Date().toISOString()
  };
}
function saveProgressNow() {
  if (_suppressProgressSave || !hasSessionStarted) return;
  if (_progressSaveTimer !== null) { clearTimeout(_progressSaveTimer); _progressSaveTimer = null; }
  try { safeStorageSet(PROGRESS_STORAGE_KEY, JSON.stringify(buildProgressSnapshot())); } catch {}
}
function scheduleProgressSave() {
  if (_suppressProgressSave || !hasSessionStarted) return;
  if (_progressSaveTimer !== null) clearTimeout(_progressSaveTimer);
  _progressSaveTimer = setTimeout(saveProgressNow, 220);
}
function showResumeBanner(slideNumber) {
  if (!resumeBanner || !resumeBannerText) return;
  resumeBannerText.textContent = `Resumed from slide ${slideNumber}`;
  resumeBanner.classList.remove('hidden');
}
function hideResumeBanner() {
  resumeBanner?.classList.add('hidden');
}
function tryRestoreSavedProgress() {
  const raw = safeStorageGet(PROGRESS_STORAGE_KEY);
  if (!raw) return false;
  let saved;
  try { saved = JSON.parse(raw); } catch { return false; }
  if (!saved || typeof saved !== 'object' || !saved.hasStarted || DATA.slides.length === 0) return false;

  _suppressProgressSave = true;
  try {
    if (saved.activeQuizQuestions && typeof saved.activeQuizQuestions === 'object') {
      Object.entries(saved.activeQuizQuestions).forEach(([qid, idx]) => {
        if (typeof idx === 'number' && idx >= 0) activeQuizQuestionIdx.set(qid, idx);
      });
    }
    if (saved.answersBySlideId && typeof saved.answersBySlideId === 'object') {
      Object.entries(saved.answersBySlideId).forEach(([id, entry]) => {
        if (!entry || typeof entry !== 'object') return;
        const m = metricById.get(id);
        if (entry.kind === 'mcq') {
          const sel = new Set(Array.isArray(entry.selected) ? entry.selected : []);
          mcqStateMap.set(id, { selected: sel, checked: Boolean(entry.checked), isCorrect: entry.isCorrect ?? null });
          if (m && entry.checked) {
            m.selectedOptionIndices = Array.from(sel).sort((a, b) => a - b);
            m.isCorrect = entry.isCorrect ?? null;
            m.checkAttempts = Math.max(1, m.checkAttempts || 0);
          }
        } else if (m) {
          m.checkAttempts = entry.checkAttempts || 0;
          m.firstTryCorrect = entry.firstTryCorrect ?? null;
          m.isCorrect = entry.isCorrect ?? null;
        }
      });
    }
    if (saved.revealedStepsByBlockId && typeof saved.revealedStepsByBlockId === 'object') {
      Object.entries(saved.revealedStepsByBlockId).forEach(([blockId, count]) => {
        if (typeof count === 'number' && count >= 0) revealStateMap.set(blockId, count);
      });
    }
    if (saved.flashcardRatingsById && typeof saved.flashcardRatingsById === 'object') {
      Object.entries(saved.flashcardRatingsById).forEach(([id, entry]) => {
        if (!entry || typeof entry !== 'object') return;
        flashcardStateMap.set(id, { flipped: Boolean(entry.flipped), rating: entry.rating || null });
        const m = metricById.get(id);
        if (m && entry.rating) m.flashcardRating = entry.rating;
      });
    }

    hasSessionStarted = true;
    greetingScreen.classList.add('hidden');
    playerTopbar.classList.remove('hidden');
    playerViewport.classList.remove('hidden');
    playerControls.classList.remove('hidden');
    const targetIdx = Math.max(0, Math.min(Number(saved.currentSlideIndex || 0), DATA.slides.length - 1));
    const targetSlide = DATA.slides[targetIdx];
    const targetQ = isMultiQuestionSlide(targetSlide) ? (activeQuizQuestionIdx.get(targetSlide.id) ?? 0) : null;
    goToSlide(targetIdx, targetQ, { scrollToTop: true });
    showResumeBanner(targetIdx + 1);
    return true;
  } finally {
    _suppressProgressSave = false;
  }
}
function resetProgress() {
  if (_progressSaveTimer !== null) { clearTimeout(_progressSaveTimer); _progressSaveTimer = null; }
  _suppressProgressSave = true;
  try {
    safeStorageRemove(PROGRESS_STORAGE_KEY);
    mcqStateMap.clear();
    flashcardStateMap.clear();
    gradedStateMap.clear();
    revealStateMap.clear();
    activeQuizQuestionIdx.clear();
    quizControllers.clear();
    hydratedSlides.clear();
    sessionIdlePausedMs = 0;
    idlePausedAtMs = null;
    clearIdleTimer();
    idlePauseCue?.classList.add('hidden');
    slideTelemetry.forEach(m => {
      m.activeTimeSpentMs = 0;
      m.idlePausedMs = 0;
      m.visitedCount = 0;
      if (isGradedKind(m.kind)) m.checkAttempts = 0;
      if (m.kind === 'mcq') { m.selectedOptionIndices = []; m.selectedDistractors = []; }
      m.firstTryCorrect = null;
      m.isCorrect = null;
      m.subItemResults = null;
      if (m.kind === 'flashcard') m.flipCount = 0;
      m.flashcardRating = null;
    });
    Array.from(track.children).forEach(el => { el.innerHTML = ''; });
    hideResumeBanner();
    closeReaderPopover();
    if (isFinished) returnToSlides();
    if (DATA.slides.length > 0 && greetingScreen.classList.contains('hidden')) {
      goToSlide(0, 0, { scrollToTop: true });
    }
  } finally {
    _suppressProgressSave = false;
  }
}

function summarizeQuestionAnswer(q) {
  if (q.kind === 'mcq' && q.mcq) {
    const correct = (q.mcq.options || []).filter(o => o.isCorrect).map(o => htmlToPlainText(o.textHtml) || `Option ${o.index}`);
    return { answer: correct.join('; ') || '—', explanationHtml: q.mcq.explanationHtml || '' };
  }
  if (q.kind === 'flashcard' && q.flashcard) {
    return { answer: htmlToPlainText(q.flashcard.back?.textHtml) || 'See back of card', explanationHtml: '' };
  }
  if (q.kind === 'fill-blank' && q.fillBlank) {
    const ans = (q.fillBlank.blanks || []).map((b, i) => `Blank ${i + 1}: ${(b.answers || []).join(' / ')}`);
    return { answer: ans.join('; '), explanationHtml: q.fillBlank.explanationHtml || '' };
  }
  if (q.kind === 'assertion-reason' && q.assertionReason) {
    return { answer: q.assertionReason.answer || '', explanationHtml: q.assertionReason.explanationHtml || '' };
  }
  if (q.kind === 'spot-error' && q.spotError) {
    if (q.spotError.noError) return { answer: 'No error', explanationHtml: q.spotError.explanationHtml || '' };
    const fixes = (q.spotError.segments || []).filter(s => s.isError).map(s => `${htmlToPlainText(s.html)} → ${(s.corrections || []).join(' / ')}`);
    return { answer: fixes.join('; '), explanationHtml: q.spotError.explanationHtml || '' };
  }
  if (q.kind === 'diff' && q.differentiation) {
    const cells = (q.differentiation.specialCells || []).map(sc => {
      const vals = sc.isBlank ? sc.answers : sc.corrections;
      return `Row ${sc.rowIndex + 1}, Col ${sc.colIndex + 1}: ${(vals || []).join(' / ')}`;
    });
    return { answer: cells.join('; ') || 'See completed table', explanationHtml: q.differentiation.explanationHtml || '' };
  }
  if (q.kind === 'mechanism' && q.mechanism) {
    const ordered = (q.mechanism.steps || []).filter(s => !s.isDistractor).sort((a, b) => a.orderGroup - b.orderGroup).map((s, i) => `${i + 1}. ${htmlToPlainText(s.html)}`);
    return { answer: ordered.join(' → '), explanationHtml: q.mechanism.explanationHtml || '' };
  }
  if (q.kind === 'relabel' && q.relabel) {
    const labels = (q.relabel.boxes || []).map((b, i) => `${i + 1}. ${b.label}`);
    return { answer: labels.join('; '), explanationHtml: q.relabel.explanationHtml || '' };
  }
  if (q.kind === 'classify' && q.classify) {
    const bMap = new Map((q.classify.buckets || []).map(b => [b.bucketId, htmlToPlainText(b.nameHtml)]));
    const items = (q.classify.items || []).map(it => `${htmlToPlainText(it.html)} → ${bMap.get(it.bucketId) || ''}`);
    return { answer: items.join('; '), explanationHtml: q.classify.explanationHtml || '' };
  }
  if (q.kind === 'match' && q.match) {
    const pairs = (q.match.pairs || []).map(p => `${htmlToPlainText(p.leftHtml)} = ${htmlToPlainText(p.rightHtml)}`);
    return { answer: pairs.join('; '), explanationHtml: q.match.explanationHtml || '' };
  }
  if (q.kind === 'numeric' && q.numeric) {
    const unit = q.numeric.unit ? ` ${q.numeric.unit}` : '';
    return { answer: `${q.numeric.answer}${unit} (±${q.numeric.tolerance}${q.numeric.toleranceMode === 'percent' ? '%' : ''})`, explanationHtml: q.numeric.explanationHtml || '' };
  }
  return { answer: '', explanationHtml: '' };
}
function buildPrintAnswerKey() {
  if (!printAnswerKeyEl) return;
  printAnswerKeyEl.innerHTML = '';
  const items = [];
  let qCounter = 0;
  DATA.slides.forEach((slide, sIdx) => {
    const qList = isMultiQuestionSlide(slide) ? slide.questions : (slide.kind !== 'article' ? [slide] : []);
    qList.forEach(q => {
      qCounter += 1;
      const summary = summarizeQuestionAnswer(q);
      const itemEl = mk('div', 'mby-print-key-item');
      itemEl.appendChild(mk('div', 'mby-print-key-head', `Q${qCounter} (Slide ${sIdx + 1} • ${getHumanKindLabel(q.kind)})`));
      if (summary.answer) itemEl.appendChild(mk('div', 'mby-print-key-body', `Answer: ${summary.answer}`));
      if (summary.explanationHtml) {
        const expEl = mk('div', 'mby-print-key-body');
        expEl.innerHTML = summary.explanationHtml;
        renderMathIn(expEl);
        itemEl.appendChild(expEl);
      }
      items.push(itemEl);
    });
  });
  if (items.length === 0) return;
  printAnswerKeyEl.appendChild(mk('h2', 'mby-print-key-title', 'Answer Key & Explanations'));
  items.forEach(el => printAnswerKeyEl.appendChild(el));
}
function openPrintModal() {
  if (!printModal) return;
  closeReaderPopover();
  printModal.classList.remove('hidden');
}
function closePrintModal() {
  printModal?.classList.add('hidden');
}
function preparePrintMode(mode) {
  const normalized = mode === 'answer-key' ? 'answer-key' : 'worksheet';
  for (let i = 0; i < DATA.slides.length; i++) ensureSlideRendered(i, true);
  if (normalized === 'answer-key') buildPrintAnswerKey();
  else if (printAnswerKeyEl) printAnswerKeyEl.innerHTML = '';
  document.documentElement.dataset.printMode = normalized;
}
function cleanupPrintMode() {
  delete document.documentElement.dataset.printMode;
}

readerControlsBtn?.addEventListener('click', e => { e.stopPropagation(); toggleReaderPopover(); });
readerControlsPopover?.addEventListener('click', e => e.stopPropagation());
readerControlsPopover?.querySelectorAll('[data-reader-theme]').forEach(btn => {
  btn.addEventListener('click', () => applyReaderPrefs({ theme: btn.dataset.readerTheme }, true));
});
readerControlsPopover?.querySelectorAll('[data-reader-scale]').forEach(btn => {
  btn.addEventListener('click', () => applyReaderPrefs({ fontScale: btn.dataset.readerScale }, true));
});
readerControlsPopover?.querySelectorAll('[data-reader-width]').forEach(btn => {
  btn.addEventListener('click', () => applyReaderPrefs({ readingWidth: btn.dataset.readerWidth }, true));
});
readerControlsPopover?.querySelectorAll('[data-reader-fc-mode]').forEach(btn => {
  btn.addEventListener('click', () => applyReaderPrefs({ flashcardMode: btn.dataset.readerFcMode }, true));
});
document.addEventListener('visibilitychange', () => {
  if (document.hidden) pauseActiveTimer();
  else if (hasSessionStarted && !isFinished) resumeActiveTimer();
});
['pointerdown', 'keydown', 'wheel', 'touchstart', 'mousemove'].forEach(evt => {
  window.addEventListener(evt, noteUserActivity, { passive: true });
});
resetProgressBtn?.addEventListener('click', () => resetProgress());
resumeBannerDismiss?.addEventListener('click', hideResumeBanner);
printSheetBtn?.addEventListener('click', openPrintModal);
printCancelBtn?.addEventListener('click', closePrintModal);
printModal?.addEventListener('click', e => { if (e.target === printModal) closePrintModal(); });
printConfirmBtn?.addEventListener('click', () => {
  const chosen = printModal?.querySelector('input[name="mbyPrintMode"]:checked')?.value || 'worksheet';
  closePrintModal();
  preparePrintMode(chosen);
  requestAnimationFrame(() => window.print());
});
window.addEventListener('afterprint', cleanupPrintMode);
window.addEventListener('pagehide', saveProgressNow);
document.addEventListener('click', e => {
  if (readerControlsPopover && !readerControlsPopover.classList.contains('hidden') && !readerControlsPopover.contains(e.target) && e.target !== readerControlsBtn) {
    closeReaderPopover();
  }
});

MBY.helpers.onProgressChanged = scheduleProgressSave;
MBY.helpers.saveProgressNow = saveProgressNow;
MBY.helpers.resetProgress = resetProgress;
MBY.helpers.getProgressStorageKey = () => PROGRESS_STORAGE_KEY;
MBY.helpers.applyReaderPrefs = applyReaderPrefs;
MBY.helpers.preparePrintMode = preparePrintMode;
MBY.helpers.cleanupPrintMode = cleanupPrintMode;

applyReaderPrefs(loadReaderPrefs(), false);
renderSlides();
tryRestoreSavedProgress();
/*!__THEME_BRIDGE_JS__*/
