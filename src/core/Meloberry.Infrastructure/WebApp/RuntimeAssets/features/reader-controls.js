(function (MBY) {
  const READER_PREFS_KEY = 'mby_reader_prefs_v1';
  const READER_SCALE_MAP = { s: '0.9', m: '1', l: '1.12', xl: '1.25' };
  let _ctx = null;

  function loadReaderPrefs() {
    const raw = _ctx?.safeStorageGet?.(READER_PREFS_KEY);
    if (!raw) return {};
    try {
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === 'object' ? parsed : {};
    } catch { return {}; }
  }

  function saveReaderPrefs(prefs) {
    try { _ctx?.safeStorageSet?.(READER_PREFS_KEY, JSON.stringify(prefs)); } catch {}
  }

  function syncReaderControlsUi() {
    const readerControlsPopover = document.getElementById('readerControlsPopover');
    const activeTheme = (document.documentElement.dataset.theme || _ctx?.DATA?.themeMode || 'berry').toLowerCase();
    const activeScale = document.documentElement.dataset.readerScale || 'm';
    const activeWidth = document.documentElement.dataset.readingWidth || 'comfortable';
    const activeFcMode = document.documentElement.dataset.fcMode || '4-tier';
    const activeGradingMode = document.documentElement.dataset.gradingMode || 'immediate';
    document.querySelectorAll('[data-reader-grading-mode]').forEach(btn => {
      const on = btn.dataset.readerGradingMode === activeGradingMode;
      btn.classList.toggle('active', on);
      btn.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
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
    const gradingModeKey = merged.gradingMode === 'deferred' ? 'deferred' : 'immediate';
    const prevGradingMode = document.documentElement.dataset.gradingMode || 'immediate';
    document.documentElement.dataset.gradingMode = gradingModeKey;
    if (prevGradingMode === 'deferred' && gradingModeKey === 'immediate' && _ctx?.hasSessionStarted?.()) {
      _ctx?.gradeAllPendingQuestions?.();
    }
    if (persist) saveReaderPrefs({ theme: document.documentElement.dataset.theme, fontScale: scaleKey, readingWidth: widthKey, flashcardMode: fcModeKey, gradingMode: gradingModeKey });
    syncReaderControlsUi();
    requestAnimationFrame(() => _ctx?.updateScrollDownHint?.());
  }

  function closeReaderPopover() {
    const readerControlsPopover = document.getElementById('readerControlsPopover');
    const readerControlsBtn = document.getElementById('readerControlsBtn');
    if (!readerControlsPopover) return;
    readerControlsPopover.classList.add('hidden');
    readerControlsBtn?.setAttribute('aria-expanded', 'false');
  }

  function toggleReaderPopover() {
    const readerControlsPopover = document.getElementById('readerControlsPopover');
    const readerControlsBtn = document.getElementById('readerControlsBtn');
    if (!readerControlsPopover) return;
    const willOpen = readerControlsPopover.classList.contains('hidden');
    readerControlsPopover.classList.toggle('hidden', !willOpen);
    readerControlsBtn?.setAttribute('aria-expanded', willOpen ? 'true' : 'false');
    if (willOpen) syncReaderControlsUi();
  }

  MBY.helpers.applyReaderPrefs = applyReaderPrefs;
  MBY.helpers.closeReaderPopover = closeReaderPopover;

  MBY.registerFeature('reader-controls', {
    priority: 5,
    init(ctx) {
      _ctx = ctx;
      const readerControlsBtn = document.getElementById('readerControlsBtn');
      const readerControlsPopover = document.getElementById('readerControlsPopover');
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
      document.querySelectorAll('[data-reader-grading-mode]').forEach(btn => {
        btn.addEventListener('click', () => applyReaderPrefs({ gradingMode: btn.dataset.readerGradingMode }, true));
      });
      readerControlsPopover?.querySelectorAll('[data-reader-fc-mode]').forEach(btn => {
        btn.addEventListener('click', () => applyReaderPrefs({ flashcardMode: btn.dataset.readerFcMode }, true));
      });
      document.addEventListener('click', e => {
        if (readerControlsPopover && !readerControlsPopover.classList.contains('hidden') && !readerControlsPopover.contains(e.target) && e.target !== readerControlsBtn) {
          closeReaderPopover();
        }
      });
      applyReaderPrefs(loadReaderPrefs(), false);
    },
    onKeyDown(e) {
      const readerControlsPopover = document.getElementById('readerControlsPopover');
      if (e.key === 'Escape' && readerControlsPopover && !readerControlsPopover.classList.contains('hidden')) {
        closeReaderPopover();
        return true;
      }
      return false;
    },
    onReset() {
      closeReaderPopover();
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
