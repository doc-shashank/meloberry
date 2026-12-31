(async () => {
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const settle = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
  const out = { slidesChecked: 0, imagesChecked: 0, brokenAssets: [], overflowIssues: [], katexErrors: [], consoleErrors: [], overlayTargets: [] };
  if (typeof DATA !== 'object' || !Array.isArray(DATA.slides)) {
    out.consoleErrors.push('DATA.slides not found on page.');
    return out;
  }
  const startBtn = document.getElementById('startSessionBtn');
  if (!startBtn) { out.consoleErrors.push('#startSessionBtn missing'); return out; }

  // Eliminate slide/quiz track transition lag so layout measurements never occur mid-animation
  const verifyStyle = document.createElement('style');
  verifyStyle.textContent = '.mby-slides-track, .mby-quiz-track, .mby-quiz-viewport { transition-duration: 0ms !important; }';
  document.head.appendChild(verifyStyle);

  startBtn.click();
  await settle();

  const imgsSeen = new Set();
  const isHorizontallyScrollable = el => {
    const ox = getComputedStyle(el).overflowX;
    return ox === 'auto' || ox === 'scroll';
  };
  const checkOverflowOnElement = (el, cardRect, sIdx, qLabel) => {
    const tag = el.tagName?.toLowerCase();
    if (!tag || tag === 'table' || tag === 'pre' || el.classList?.contains('math') || isHorizontallyScrollable(el)) return;
    const r = el.getBoundingClientRect();
    if (r.width <= 0 || r.height <= 0) return;
    if (r.right > cardRect.right + 4 || r.left < cardRect.left - 4) {
      out.overflowIssues.push(`Horizontal overflow on slide ${sIdx + 1}${qLabel}: ${tag}.${el.className}`);
      return;
    }
    if (el.clientWidth > 0 && el.scrollWidth > el.clientWidth + 4 && !el.querySelector?.('table, pre, .math')) {
      out.overflowIssues.push(`Horizontal overflow on slide ${sIdx + 1}${qLabel}: ${tag}.${el.className}`);
    }
  };
  const checkCardOverflow = (card, sIdx, qLabel) => {
    if (!card) return;
    const cardRect = card.getBoundingClientRect();
    if (cardRect.width <= 0) return;
    const children = card.querySelectorAll('.mby-card-body > *, .mby-article-blocks > *, .mby-flashcard-face.is-active .mby-flashcard-body > *');
    for (const child of children) {
      const tag = child.tagName?.toLowerCase();
      if (tag === 'table' || tag === 'pre' || child.classList?.contains('math')) continue;
      if (child.classList?.contains('mby-native-table')) {
        for (const sub of child.querySelectorAll('.mby-table-toolbar, .mby-table-caption, .mby-table-footnote'))
          checkOverflowOnElement(sub, cardRect, sIdx, qLabel);
        continue;
      }
      if (child.classList?.contains('mby-diff-wrap')) {
        for (const sub of child.querySelectorAll('.mby-diff-title, .mby-diff-bank'))
          checkOverflowOnElement(sub, cardRect, sIdx, qLabel);
        continue;
      }
      if (child.parentElement?.classList?.contains('mby-article-blocks') && tag === 'div' && child.querySelector?.('table, pre, .math')) {
        for (const sub of child.children)
          checkOverflowOnElement(sub, cardRect, sIdx, qLabel);
        continue;
      }
      checkOverflowOnElement(child, cardRect, sIdx, qLabel);
    }
    for (const optBtn of card.querySelectorAll('.mby-option-btn')) {
      checkOverflowOnElement(optBtn, cardRect, sIdx, qLabel);
    }
  };

  const checkSlide = async (sIdx, qIdx, qLabel) => {
    const track = document.getElementById('slidesTrack');
    const slideEl = track?.children?.[sIdx];
    if (!slideEl) return;
    const scopeEl = (qIdx !== null)
      ? (slideEl.querySelectorAll('.mby-quiz-q-slide')[qIdx] || slideEl)
      : slideEl;

    const imgs = Array.from(scopeEl.querySelectorAll('img'));
    for (const img of imgs) {
      if (!img.complete) {
        await Promise.race([
          new Promise(res => { img.addEventListener('load', res, { once: true }); img.addEventListener('error', res, { once: true }); }),
          sleep(1500)
        ]);
      }
      const src = img.getAttribute('src') || img.src || '';
      if (!imgsSeen.has(src)) { imgsSeen.add(src); out.imagesChecked += 1; }
      if (!img.complete || img.naturalWidth === 0)
        out.brokenAssets.push(`Image failed to decode on slide ${sIdx + 1}${qLabel}: ${src}`);
    }
    const kErrors = scopeEl.querySelectorAll('.katex-error');
    if (kErrors.length > 0)
      out.katexErrors.push(`${kErrors.length} KaTeX parse error(s) on slide ${sIdx + 1}${qLabel}`);

    const card = scopeEl.querySelector('.mby-card, .mby-flashcard-scene');
    checkCardOverflow(card, sIdx, qLabel);

    // Verify Relabel & Diagram-Explore image stage dimensions and overlay bounds (within 4px tolerance)
    const relabelStages = card?.querySelectorAll('.mby-relabel-stage, .mby-diagram-stage') || [];
    if (relabelStages.length > 0) {
      out.overlayTargets.push({ slideIndex: sIdx, questionIndex: qIdx, kind: card?.querySelector('.mby-diagram-stage') ? 'diagram-explore' : 'relabel' });
    }
    for (const stage of relabelStages) {
      const stageImg = stage.querySelector('.mby-relabel-img, .mby-diagram-img');
      const imgRect = stageImg?.getBoundingClientRect();
      if (!imgRect || imgRect.width <= 0 || imgRect.height <= 0) {
        out.brokenAssets.push(`Diagram/Relabel stage image has zero dimensions on slide ${sIdx + 1}${qLabel}`);
        continue;
      }
      for (const box of stage.querySelectorAll('.mby-mask-box, .mby-mask-path, .mby-diagram-hotspot')) {
        const br = box.getBoundingClientRect();
        if (br.left < imgRect.left - 4 || br.top < imgRect.top - 4 ||
            br.right > imgRect.right + 4 || br.bottom > imgRect.bottom + 4) {
          out.overflowIssues.push(`Overlay hotspot/mask out of image bounds on slide ${sIdx + 1}${qLabel}`);
        }
      }
    }

    // Exercise Diagram-Explore hotspot click and verify annotation card KaTeX/overflow
    const diagSpots = card?.querySelectorAll('.mby-diagram-hotspot') || [];
    if (diagSpots.length > 0) {
      diagSpots[0].click();
      await settle();
      checkCardOverflow(card, sIdx, `${qLabel} (Diagram Card)`);
      const diagKErrs = scopeEl.querySelectorAll('.katex-error');
      if (diagKErrs.length > 0)
        out.katexErrors.push(`${diagKErrs.length} diagram hotspot KaTeX error(s) on slide ${sIdx + 1}${qLabel}`);
    }

    // Exercise Progressive Reveal unlock button
    const revBtns = card?.querySelectorAll('.mby-reveal-unlock-btn') || [];
    if (revBtns.length > 0) {
      revBtns[0].click();
      await settle();
      checkCardOverflow(card, sIdx, `${qLabel} (Reveal)`);
    }

    // Exercise interactive mechanism/classify/match/numeric widgets before grading
    const mechChips = card?.querySelectorAll('.mby-mech-chip, .mby-classify-chip, .mby-match-chip') || [];
    if (mechChips.length > 0) {
      mechChips[0].click();
      await settle();
    }
    const clsBucket = card?.querySelector('.mby-classify-bucket');
    if (clsBucket) { clsBucket.click(); await settle(); }
    const matchSlot = card?.querySelector('.mby-match-slot');
    if (matchSlot) { matchSlot.click(); await settle(); }
    const numIn = card?.querySelector('.mby-numeric-input');
    if (numIn) {
      numIn.value = '10';
      numIn.dispatchEvent(new Event('input', { bubbles: true }));
      await settle();
    }

    // Exercise interactive relabel mask overlay clicks to verify zero runtime console errors
    const maskBoxes = card?.querySelectorAll('.mby-mask-box, .mby-mask-path') || [];
    if (maskBoxes.length > 0) {
      maskBoxes[0].dispatchEvent(new MouseEvent('click', { bubbles: true }));
      await settle();
    }

    // Exercise Case-Group sub-question tabs if present
    const caseTabs = card?.querySelectorAll('.mby-case-tab') || [];
    if (caseTabs.length > 0) {
      for (let ctIdx = 0; ctIdx < caseTabs.length; ctIdx++) {
        caseTabs[ctIdx].click();
        await settle();
        checkCardOverflow(card, sIdx, `${qLabel} (Case Part ${ctIdx + 1})`);
        const subCheck = card?.querySelector('.mby-case-subhost .mby-check-btn');
        if (subCheck) {
          subCheck.click();
          await settle();
          checkCardOverflow(card, sIdx, `${qLabel} (Case Part ${ctIdx + 1} Checked)`);
        }
        const subKErrs = scopeEl.querySelectorAll('.katex-error');
        if (subKErrs.length > 0)
          out.katexErrors.push(`${subKErrs.length} case sub-question KaTeX error(s) on slide ${sIdx + 1}${qLabel}`);
      }
    } else {
      // Trigger Check Answer for graded questions (with or without explanation) and verify post-check layout
      const checkBtn = card?.querySelector('.mby-check-btn');
      if (checkBtn) {
        checkBtn.click();
        await settle();
        checkCardOverflow(card, sIdx, `${qLabel} (Checked)`);
        const postKErrors = scopeEl.querySelectorAll('.katex-error');
        if (postKErrors.length > 0)
          out.katexErrors.push(`${postKErrors.length} post-check KaTeX parse error(s) on slide ${sIdx + 1}${qLabel}`);
      }
    }

    // Exercise Native Table hide/show toggles if present (B-3)
    const tblBtns = card?.querySelectorAll('.mby-th-hideable') || [];
    for (const tb of tblBtns) {
      tb.click();
      await settle();
      tb.click();
      await settle();
    }

    // Flip flashcards to verify back-face layout as well
    if (card?.classList?.contains('mby-flashcard-scene')) {
      const backFace = card.querySelector('.mby-flashcard-back');
      if (backFace && !backFace.classList.contains('is-active')) {
        card.click();
        const deadline = Date.now() + 1200;
        while (Date.now() < deadline && (card.classList.contains('is-flipping') || !backFace.classList.contains('is-active'))) {
          await sleep(20);
        }
        await settle();
        checkCardOverflow(card, sIdx, `${qLabel} (Back)`);
      }
    }
  };

  for (let i = 0; i < DATA.slides.length; i++) {
    if (typeof goToSlide === 'function') goToSlide(i);
    await settle();
    out.slidesChecked += 1;
    const slide = DATA.slides[i];
    if ((slide?.kind === 'quiz' || slide?.kind === 'case-study') && Array.isArray(slide.questions) && slide.questions.length > 0) {
      const stripBoxes = document.querySelectorAll('#playerControls .mby-strip-box');
      if (stripBoxes.length > 0) {
        for (let q = 0; q < slide.questions.length; q++) {
          const boxBtn = document.querySelector(`#playerControls .mby-strip-box[data-q-idx="${q}"]`);
          if (boxBtn) boxBtn.click();
          else if (q > 0) document.getElementById('nextBtn')?.click();
          await settle();
          await checkSlide(i, q, ` Q${q + 1}`);
        }
      } else {
        for (let q = 0; q < slide.questions.length; q++) {
          if (q > 0) document.getElementById('nextBtn')?.click();
          await settle();
          await checkSlide(i, q, ` Q${q + 1}`);
        }
      }
    } else {
      await checkSlide(i, null, '');
    }
  }

  // Test search modal open & live filter
  const searchBtn = document.getElementById('topbarSearchBtn');
  const searchModal = document.getElementById('searchModal');
  const searchInput = document.getElementById('searchInput');
  if (searchBtn && searchModal && searchInput) {
    searchBtn.click();
    await settle();
    if (searchModal.classList.contains('hidden'))
      out.consoleErrors.push('Search modal failed to open on button click.');
    searchInput.value = 'a';
    searchInput.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
    document.getElementById('searchCloseBtn')?.click();
  } else {
    out.consoleErrors.push('Search UI elements missing.');
  }

  // Test Reader Controls popover (theme switch, font scale, reading width) + localStorage progress + print mode toggle
  const readerBtn = document.getElementById('readerControlsBtn');
  const readerPop = document.getElementById('readerControlsPopover');
  if (readerBtn && readerPop) {
    readerBtn.click();
    await settle();
    if (readerPop.classList.contains('hidden'))
      out.consoleErrors.push('Reader controls popover failed to open.');
    readerPop.querySelector('[data-reader-theme="paper"]')?.click();
    readerPop.querySelector('[data-reader-scale="l"]')?.click();
    readerPop.querySelector('[data-reader-width="wide"]')?.click();
    await settle();
    if (document.documentElement.dataset.theme !== 'paper' || document.documentElement.dataset.readingWidth !== 'wide')
      out.consoleErrors.push('Reader controls failed to apply theme or reading width.');
    readerPop.querySelector('[data-reader-scale="m"]')?.click();
    readerPop.querySelector('[data-reader-width="comfortable"]')?.click();
    readerBtn.click();
    await settle();
  } else {
    out.consoleErrors.push('Reader controls elements missing.');
  }

  if (window.MBY?.helpers?.saveProgressNow && window.MBY?.helpers?.getProgressStorageKey) {
    window.MBY.helpers.saveProgressNow();
    const key = window.MBY.helpers.getProgressStorageKey();
    const rawSaved = localStorage.getItem(key);
    if (!rawSaved) out.consoleErrors.push('Progress was not persisted to localStorage.');
    window.MBY.helpers.resetProgress?.();
    await settle();
    if (localStorage.getItem(key)) out.consoleErrors.push('Reset Progress did not clear localStorage key.');
  }

  if (window.MBY?.helpers?.preparePrintMode && window.MBY?.helpers?.cleanupPrintMode) {
    window.MBY.helpers.preparePrintMode('worksheet');
    if (document.documentElement.dataset.printMode !== 'worksheet')
      out.consoleErrors.push('Worksheet print mode attribute not applied.');
    window.MBY.helpers.preparePrintMode('answer-key');
    if (document.documentElement.dataset.printMode !== 'answer-key')
      out.consoleErrors.push('Answer-key print mode attribute not applied.');
    window.MBY.helpers.cleanupPrintMode();
  }
  return out;
})()
