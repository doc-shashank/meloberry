(function (MBY) {
  let _ctx = null;
  let _storageKey = '';
  let _progressSaveTimer = null;
  let _suppressProgressSave = false;

  function computeContentHash(slides) {
    const str = JSON.stringify(slides || []);
    let hash = 0x811c9dc5;
    for (let i = 0; i < str.length; i++) {
      hash ^= str.charCodeAt(i);
      hash = Math.imul(hash, 0x01000193);
    }
    return (hash >>> 0).toString(16).padStart(8, '0');
  }

  function buildProgressSnapshot() {
    const ctx = _ctx;
    const answersBySlideId = {};
    const extraBuckets = { revealedStepsByBlockId: {}, flashcardRatingsById: {} };
    Object.values(MBY.questionSpecs || {}).forEach(spec => {
      if (typeof spec.serializeProgress !== 'function') return;
      const data = spec.serializeProgress(ctx);
      if (!data || typeof data !== 'object') return;
      if (spec.progressBucket === 'answersBySlideId') Object.assign(answersBySlideId, data);
      else if (spec.progressKey) extraBuckets[spec.progressKey] = data;
    });
    Object.values(MBY.blockSpecs || {}).forEach(spec => {
      if (typeof spec.serializeProgress !== 'function' || !spec.progressKey) return;
      const data = spec.serializeProgress(ctx);
      if (data && typeof data === 'object') extraBuckets[spec.progressKey] = data;
    });
    (ctx?.slideTelemetry || []).forEach(m => {
      if (!(m.id in answersBySlideId) && ctx.isGradedKind(m.kind) && (m.checkAttempts > 0 || m.isCorrect !== null)) {
        answersBySlideId[m.id] = {
          kind: m.kind,
          checkAttempts: m.checkAttempts || 0,
          firstTryCorrect: m.firstTryCorrect ?? null,
          isCorrect: m.isCorrect ?? null
        };
      }
    });
    const activeQuizQuestions = {};
    ctx?.activeQuizQuestionIdx?.forEach((qIdx, quizId) => { activeQuizQuestions[quizId] = qIdx; });
    const snapshot = {
      hasStarted: Boolean(ctx?.hasSessionStarted?.()),
      currentSlideIndex: ctx?.getCurrentIndex?.() || 0,
      activeQuizQuestions,
      answersBySlideId,
      ...extraBuckets,
      updatedAtUtc: new Date().toISOString()
    };
    ctx?.dispatchFeatures?.('onSaveProgress', snapshot, ctx);
    return snapshot;
  }

  function saveProgressNow() {
    if (_suppressProgressSave || !_ctx?.hasSessionStarted?.() || !_storageKey) return;
    if (_progressSaveTimer !== null) { clearTimeout(_progressSaveTimer); _progressSaveTimer = null; }
    try { _ctx.safeStorageSet(_storageKey, JSON.stringify(buildProgressSnapshot())); } catch {}
  }

  function scheduleProgressSave() {
    if (_suppressProgressSave || !_ctx?.hasSessionStarted?.()) return;
    if (_progressSaveTimer !== null) clearTimeout(_progressSaveTimer);
    _progressSaveTimer = setTimeout(saveProgressNow, 220);
  }

  function showResumeBanner(slideNumber) {
    const resumeBanner = document.getElementById('resumeBanner');
    const resumeBannerText = document.getElementById('resumeBannerText');
    if (!resumeBanner || !resumeBannerText) return;
    resumeBannerText.textContent = `Resumed from slide ${slideNumber}`;
    resumeBanner.classList.remove('hidden');
  }

  function hideResumeBanner() {
    document.getElementById('resumeBanner')?.classList.add('hidden');
  }

  function openResetProgressModal() {
    const resetProgressModal = document.getElementById('resetProgressModal');
    if (!resetProgressModal) {
      resetProgress();
      return;
    }
    MBY.helpers.closeReaderPopover?.();
    resetProgressModal.classList.remove('hidden');
  }

  function closeResetProgressModal() {
    document.getElementById('resetProgressModal')?.classList.add('hidden');
  }

  function tryRestoreSavedProgress() {
    const ctx = _ctx;
    if (!ctx || !_storageKey) return false;
    const raw = ctx.safeStorageGet(_storageKey);
    if (!raw) return false;
    let saved;
    try { saved = JSON.parse(raw); } catch { return false; }
    if (!saved || typeof saved !== 'object' || !saved.hasStarted || (ctx.DATA?.slides?.length || 0) === 0) return false;

    _suppressProgressSave = true;
    try {
      if (saved.activeQuizQuestions && typeof saved.activeQuizQuestions === 'object') {
        Object.entries(saved.activeQuizQuestions).forEach(([qid, idx]) => {
          if (typeof idx === 'number' && idx >= 0) ctx.activeQuizQuestionIdx.set(qid, idx);
        });
      }
      if (saved.answersBySlideId && typeof saved.answersBySlideId === 'object') {
        const customAnswerKinds = new Set();
        Object.values(MBY.questionSpecs || {}).forEach(spec => {
          if (spec.progressBucket === 'answersBySlideId' && typeof spec.restoreProgress === 'function') {
            customAnswerKinds.add(spec.kind);
            spec.restoreProgress(saved.answersBySlideId, ctx);
          }
        });
        Object.entries(saved.answersBySlideId).forEach(([id, entry]) => {
          if (!entry || typeof entry !== 'object' || customAnswerKinds.has(entry.kind)) return;
          const m = ctx.metricById.get(id);
          if (m) {
            m.checkAttempts = entry.checkAttempts || 0;
            m.firstTryCorrect = entry.firstTryCorrect ?? null;
            m.isCorrect = entry.isCorrect ?? null;
          }
        });
      }
      [...Object.values(MBY.questionSpecs || {}), ...Object.values(MBY.blockSpecs || {})].forEach(spec => {
        if (spec.progressKey && typeof spec.restoreProgress === 'function' && saved[spec.progressKey]) {
          spec.restoreProgress(saved[spec.progressKey], ctx);
        }
      });
      ctx.dispatchFeatures?.('onRestoreProgress', saved, ctx);

      const targetIdx = Math.max(0, Math.min(Number(saved.currentSlideIndex || 0), ctx.DATA.slides.length - 1));
      const targetSlide = ctx.DATA.slides[targetIdx];
      const targetQ = ctx.isMultiQuestionSlide(targetSlide) ? (ctx.activeQuizQuestionIdx.get(targetSlide.id) ?? 0) : null;
      ctx.activateRestoredSession(targetIdx, targetQ);
      showResumeBanner(targetIdx + 1);
      return true;
    } finally {
      _suppressProgressSave = false;
    }
  }

  function resetProgress() {
    const ctx = _ctx;
    if (!ctx) return;
    if (_progressSaveTimer !== null) { clearTimeout(_progressSaveTimer); _progressSaveTimer = null; }
    _suppressProgressSave = true;
    try {
      ctx.safeStorageRemove(_storageKey);
      [...Object.values(MBY.questionSpecs || {}), ...Object.values(MBY.blockSpecs || {})].forEach(spec => spec.resetState?.(ctx));
      hideResumeBanner();
      ctx.resetCoreSessionState();
      ctx.dispatchFeatures?.('onReset', ctx);
    } finally {
      _suppressProgressSave = false;
    }
  }

  MBY.helpers.onProgressChanged = scheduleProgressSave;
  MBY.helpers.saveProgressNow = saveProgressNow;
  MBY.helpers.resetProgress = resetProgress;
  MBY.helpers.getProgressStorageKey = () => _storageKey;
  MBY.helpers.openResetProgressModal = openResetProgressModal;

  MBY.registerFeature('progress-persistence', {
    priority: 50,
    init(ctx) {
      _ctx = ctx;
      _storageKey = `mby_progress_v1:${ctx.DATA?.id || 'session'}:${computeContentHash(ctx.DATA?.slides)}`;
      const resetProgressBtn = document.getElementById('resetProgressBtn');
      const resetProgressModal = document.getElementById('resetProgressModal');
      const resetProgressCancelBtn = document.getElementById('resetProgressCancelBtn');
      const resetProgressConfirmBtn = document.getElementById('resetProgressConfirmBtn');
      const resumeBannerDismiss = document.getElementById('resumeBannerDismiss');
      resetProgressBtn?.addEventListener('click', openResetProgressModal);
      resetProgressCancelBtn?.addEventListener('click', closeResetProgressModal);
      resetProgressModal?.addEventListener('click', e => { if (e.target === resetProgressModal) closeResetProgressModal(); });
      resetProgressConfirmBtn?.addEventListener('click', () => {
        closeResetProgressModal();
        resetProgress();
      });
      resumeBannerDismiss?.addEventListener('click', hideResumeBanner);
      window.addEventListener('pagehide', saveProgressNow);
      tryRestoreSavedProgress();
    },
    onSlideChange(_slide, _idx, ctx) {
      if (ctx?.hasSessionStarted?.()) scheduleProgressSave();
    },
    onKeyDown(e) {
      const resetProgressModal = document.getElementById('resetProgressModal');
      if (resetProgressModal && !resetProgressModal.classList.contains('hidden')) {
        if (e.key === 'Escape') closeResetProgressModal();
        return true;
      }
      return false;
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
