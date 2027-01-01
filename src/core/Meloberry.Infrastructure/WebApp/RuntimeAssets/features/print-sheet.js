(function (MBY) {
  let _ctx = null;

  function summarizeQuestionAnswer(q) {
    const spec = MBY.questionSpecs?.[q.kind];
    if (spec?.summarizeAnswer) return spec.summarizeAnswer(q, _ctx);
    return { answer: '', explanationHtml: '' };
  }

  function buildPrintAnswerKey() {
    const printAnswerKeyEl = document.getElementById('printAnswerKey');
    const ctx = _ctx;
    if (!printAnswerKeyEl || !ctx) return;
    printAnswerKeyEl.innerHTML = '';
    const items = [];
    let qCounter = 0;
    const slides = ctx.DATA?.slides || [];
    const isMulti = ctx.isMultiQuestionSlide || (s => !!(s && (s.kind === 'quiz' || s.kind === 'case-study') && Array.isArray(s.questions) && s.questions.length > 0));
    const getHumanKindLabel = ctx.getHumanKindLabel || (k => String(k || 'Item'));
    slides.forEach((slide, sIdx) => {
      const qList = isMulti(slide) ? slide.questions : (slide.kind !== 'article' ? [slide] : []);
      qList.forEach(q => {
        qCounter += 1;
        const summary = summarizeQuestionAnswer(q);
        const itemEl = mk('div', 'mby-print-key-item');
        itemEl.appendChild(mk('div', 'mby-print-key-head', `Q${qCounter} (Slide ${sIdx + 1} • ${getHumanKindLabel(q.kind)})`));
        if (summary.answer) itemEl.appendChild(mk('div', 'mby-print-key-body', `Answer: ${summary.answer}`));
        if (summary.explanationHtml) {
          const expEl = mk('div', 'mby-print-key-body');
          expEl.innerHTML = summary.explanationHtml;
          ctx.renderMathIn?.(expEl);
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
    const printModal = document.getElementById('printModal');
    if (!printModal) return;
    MBY.helpers.closeReaderPopover?.();
    printModal.classList.remove('hidden');
  }

  function closePrintModal() {
    const printModal = document.getElementById('printModal');
    printModal?.classList.add('hidden');
  }

  function preparePrintMode(mode) {
    const normalized = mode === 'answer-key' ? 'answer-key' : 'worksheet';
    const ctx = _ctx;
    const slideCount = ctx?.DATA?.slides?.length || 0;
    for (let i = 0; i < slideCount; i++) ctx?.ensureSlideRendered?.(i, true);
    const printAnswerKeyEl = document.getElementById('printAnswerKey');
    if (normalized === 'answer-key') buildPrintAnswerKey();
    else if (printAnswerKeyEl) printAnswerKeyEl.innerHTML = '';
    document.documentElement.dataset.printMode = normalized;
    ctx?.dispatchFeatures?.('onBeforePrint', normalized, ctx);
  }

  function cleanupPrintMode() {
    delete document.documentElement.dataset.printMode;
    _ctx?.dispatchFeatures?.('onAfterPrint', _ctx);
  }

  MBY.helpers.preparePrintMode = preparePrintMode;
  MBY.helpers.cleanupPrintMode = cleanupPrintMode;

  MBY.registerFeature('print-sheet', {
    priority: 40,
    init(ctx) {
      _ctx = ctx;
      const printSheetBtn = document.getElementById('printSheetBtn');
      const printModal = document.getElementById('printModal');
      const printCancelBtn = document.getElementById('printCancelBtn');
      const printConfirmBtn = document.getElementById('printConfirmBtn');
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
    },
    onKeyDown(e) {
      const printModal = document.getElementById('printModal');
      if (printModal && !printModal.classList.contains('hidden')) {
        if (e.key === 'Escape') closePrintModal();
        return true;
      }
      return false;
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
