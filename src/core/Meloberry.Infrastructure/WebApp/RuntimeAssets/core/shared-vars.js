function mk(tag, cls, text, children) {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text !== undefined && text !== null) n.textContent = text;
  if (children) children.forEach(c => { if (c) n.appendChild(c); });
  return n;
}
function escapeHtml(value) {
  return String(value ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;');
}
const _mbyHeightAnimState = new WeakMap();
const _mbyFlipAnimState = new WeakMap();
const _mbyTableAnimState = new WeakMap();
function prefersReducedMotion() {
  return typeof window !== 'undefined' && typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}
function animateLayoutHeights(targets, mutateFn, opts) {
  const els = (Array.isArray(targets) ? targets : [targets]).filter(Boolean);
  if (typeof mutateFn !== 'function') return;
  if (els.length === 0 || prefersReducedMotion()) {
    mutateFn();
    opts?.onDone?.();
    return;
  }
  const durationMs = opts?.durationMs ?? 220;
  const clip = opts?.clip !== false;
  const snapshots = els.map(el => {
    const prev = _mbyHeightAnimState.get(el);
    if (prev) {
      clearTimeout(prev.timer);
      if (prev.onEnd) el.removeEventListener('transitionend', prev.onEnd);
      _mbyHeightAnimState.delete(el);
    }
    const startH = el.getBoundingClientRect().height;
    el.style.transition = '';
    el.style.height = '';
    el.style.overflow = '';
    return { el, startH };
  });
  mutateFn();
  const animated = [];
  snapshots.forEach(({ el, startH }) => {
    const endH = el.getBoundingClientRect().height;
    if (Math.abs(endH - startH) >= 1) {
      animated.push({ el, startH, endH });
    }
  });
  if (animated.length === 0) {
    opts?.onDone?.();
    return;
  }
  animated.forEach(({ el, startH }) => {
    el.style.transition = 'none';
    el.style.height = startH + 'px';
    if (clip) el.style.overflow = 'hidden';
  });
  void animated[0].el.offsetHeight;
  let remaining = animated.length;
  const finishOne = () => {
    remaining -= 1;
    if (remaining <= 0) opts?.onDone?.();
  };
  animated.forEach(({ el, endH }) => {
    el.style.transition = 'height ' + durationMs + 'ms cubic-bezier(0.22, 1, 0.36, 1)';
    el.style.height = endH + 'px';
    let done = false;
    const cleanup = () => {
      if (done) return;
      done = true;
      const cur = _mbyHeightAnimState.get(el);
      if (cur) {
        clearTimeout(cur.timer);
        if (cur.onEnd) el.removeEventListener('transitionend', cur.onEnd);
        _mbyHeightAnimState.delete(el);
      }
      el.style.height = '';
      el.style.transition = '';
      el.style.overflow = '';
      finishOne();
    };
    const onEnd = e => {
      if (e.target === el && e.propertyName === 'height') cleanup();
    };
    el.addEventListener('transitionend', onEnd);
    const timer = setTimeout(cleanup, durationMs + 50);
    _mbyHeightAnimState.set(el, { timer, onEnd });
  });
}
function flipElementFromRect(el, fromRect, durationMs = 220) {
  if (!el || !fromRect || prefersReducedMotion()) return;
  const prev = _mbyFlipAnimState.get(el);
  if (prev) {
    clearTimeout(prev);
    _mbyFlipAnimState.delete(el);
  }
  const toRect = el.getBoundingClientRect();
  const dx = fromRect.left - toRect.left;
  const dy = fromRect.top - toRect.top;
  if (Math.abs(dx) < 1 && Math.abs(dy) < 1) return;
  el.style.transition = 'none';
  el.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
  void el.offsetHeight;
  el.style.transition = `transform ${durationMs}ms cubic-bezier(0.22, 1, 0.36, 1)`;
  el.style.transform = 'translate3d(0, 0, 0)';
  const timer = setTimeout(() => {
    el.style.transition = '';
    el.style.transform = '';
    _mbyFlipAnimState.delete(el);
  }, durationMs + 30);
  _mbyFlipAnimState.set(el, timer);
}
function animateTableLayout(tableEl, scrollEl, mutateFn, opts) {
  if (typeof mutateFn !== 'function') return;
  if (!tableEl || prefersReducedMotion()) {
    mutateFn();
    opts?.onDone?.();
    return;
  }
  const durationMs = opts?.durationMs ?? 220;
  const prev = _mbyTableAnimState.get(tableEl);
  if (prev) {
    clearTimeout(prev.timer);
    tableEl.style.tableLayout = '';
    prev.cols.forEach(c => { c.style.transition = ''; c.style.width = ''; });
    if (prev.scrollEl) { prev.scrollEl.style.transition = ''; prev.scrollEl.style.height = ''; }
    _mbyTableAnimState.delete(tableEl);
  }
  const headerCells = Array.from(tableEl.querySelectorAll('thead th'));
  const startWidths = headerCells.map(th => th.getBoundingClientRect().width);
  const startH = scrollEl ? scrollEl.getBoundingClientRect().height : 0;

  mutateFn();

  const endWidths = headerCells.map(th => th.getBoundingClientRect().width);
  const endH = scrollEl ? scrollEl.getBoundingClientRect().height : 0;
  const widthChanged = startWidths.length > 0 && startWidths.some((w, i) => w > 0 && Math.abs((endWidths[i] || 0) - w) >= 1);
  const heightChanged = !!(scrollEl && Math.abs(endH - startH) >= 1);

  if (!widthChanged && !heightChanged) {
    opts?.onDone?.();
    return;
  }

  let cols = [];
  if (widthChanged) {
    let colgroup = tableEl.querySelector(':scope > colgroup.mby-anim-colgroup');
    if (!colgroup) {
      colgroup = document.createElement('colgroup');
      colgroup.className = 'mby-anim-colgroup';
      tableEl.prepend(colgroup);
    }
    while (colgroup.children.length < headerCells.length) colgroup.appendChild(document.createElement('col'));
    while (colgroup.children.length > headerCells.length) colgroup.lastElementChild.remove();
    cols = Array.from(colgroup.children);
    tableEl.style.tableLayout = 'fixed';
    cols.forEach((col, i) => {
      col.style.transition = 'none';
      col.style.width = startWidths[i] + 'px';
    });
  }
  if (heightChanged && scrollEl) {
    scrollEl.style.transition = 'none';
    scrollEl.style.height = startH + 'px';
  }
  void tableEl.offsetWidth;

  if (widthChanged) {
    cols.forEach((col, i) => {
      col.style.transition = `width ${durationMs}ms cubic-bezier(0.22, 1, 0.36, 1)`;
      col.style.width = endWidths[i] + 'px';
    });
  }
  if (heightChanged && scrollEl) {
    scrollEl.style.transition = `height ${durationMs}ms cubic-bezier(0.22, 1, 0.36, 1)`;
    scrollEl.style.height = endH + 'px';
  }

  const cleanup = () => {
    const cur = _mbyTableAnimState.get(tableEl);
    if (!cur) return;
    clearTimeout(cur.timer);
    tableEl.style.tableLayout = '';
    cur.cols.forEach(c => { c.style.transition = ''; c.style.width = ''; });
    if (cur.scrollEl) { cur.scrollEl.style.transition = ''; cur.scrollEl.style.height = ''; }
    _mbyTableAnimState.delete(tableEl);
    opts?.onDone?.();
  };
  const timer = setTimeout(cleanup, durationMs + 45);
  _mbyTableAnimState.set(tableEl, { timer, cols, scrollEl });
}
const MBY_FONT_STACKS = {
  system: '',
  serif: "Georgia, Cambria, 'Times New Roman', serif",
  editorial: "'Palatino Linotype', 'Book Antiqua', Palatino, Georgia, serif",
  geometric: "'Trebuchet MS', 'Avenir Next', 'Segoe UI', sans-serif",
  mono: "'Cascadia Code', 'Fira Code', ui-monospace, Consolas, monospace"
};
const MBY_SHADOW_PRESETS = {
  none: 'none',
  subtle: '0 4px 16px rgba(15, 10, 20, 0.08)',
  elevated: '0 14px 36px rgba(15, 10, 20, 0.16)'
};
const MBY_MATCH_RATIOS = {
  '1:1': 'minmax(0, 1fr) minmax(0, 1fr)',
  '1:1.2': 'minmax(0, 1fr) minmax(0, 1.2fr)',
  '1:1.5': 'minmax(0, 1fr) minmax(0, 1.5fr)'
};
function setColorCssVar(el, cssVar, val) {
  if (!val || String(val).toLowerCase() === 'theme') el.style.removeProperty(cssVar);
  else el.style.setProperty(cssVar, String(val));
}
function applySlideLayoutVars(el, l) {
  if (!l) return;
  const map = {
    cardMaxWidthPx: ['--card-max-width', 'px'],
    cardPaddingPx: ['--card-padding', 'px'],
    cardBorderRadiusPx: ['--card-radius', 'px'],
    cardBorderWidthPx: ['--card-border-width', 'px'],
    typeTabFontSizePx: ['--type-tab-font-size', 'px'],
    promptFontSizePx: ['--prompt-font-size', 'px'],
    promptFontWeight: ['--prompt-font-weight', ''],
    promptLineHeight: ['--prompt-line-height', ''],
    bodyFontSizePx: ['--body-font-size', 'px'],
    bodyLineHeight: ['--body-line-height', ''],
    imageMaxHeightPx: ['--image-max-height', 'px'],
    imageBorderRadiusPx: ['--image-radius', 'px'],
    figurePaddingPx: ['--figure-padding', 'px'],
    figureBorderRadiusPx: ['--figure-radius', 'px'],
    figcaptionFontSizePx: ['--figcaption-size', 'px'],
    actionBtnRadiusPx: ['--action-btn-radius', 'px'],
    explanationFontSizePx: ['--explanation-size', 'px'],
    contentAlign: ['--content-align', ''],
    optionColumns: ['--option-columns', ''],
    optionGapPx: ['--option-gap', 'px'],
    optionPaddingPx: ['--option-padding', 'px'],
    optionBorderRadiusPx: ['--option-radius', 'px'],
    blockSpacingPx: ['--block-spacing', 'px'],
    inlineCodeFontSizePct: ['--inline-code-size', '%'],
    codeBlockFontSizePx: ['--code-block-size', 'px'],
    codeBlockPaddingPx: ['--code-block-padding', 'px'],
    codeBlockRadiusPx: ['--code-block-radius', 'px'],
    blockquoteBorderWidthPx: ['--blockquote-border-w', 'px'],
    calloutPaddingPx: ['--callout-padding', 'px'],
    calloutBorderRadiusPx: ['--callout-radius', 'px'],
    calloutAccentBarPx: ['--callout-accent-bar', 'px'],
    calloutHeaderFontSizePx: ['--callout-header-size', 'px'],
    calloutHeaderWeight: ['--callout-header-weight', ''],
    calloutHeaderTransform: ['--callout-header-transform', ''],
    tableTitleFontSizePx: ['--table-title-size', 'px'],
    tableCellPaddingPx: ['--table-cell-padding', 'px'],
    tableMaskBlurPx: ['--table-mask-blur', 'px'],
    tableCaptionFontSizePx: ['--table-caption-size', 'px'],
    diagramTitleFontSizePx: ['--diagram-title-size', 'px'],
    hotspotPinSizePx: ['--hotspot-pin-size', 'px'],
    hotspotBorderRadiusPx: ['--hotspot-radius', 'px'],
    diagramCardPaddingPx: ['--diagram-card-padding', 'px'],
    revealTitleFontSizePx: ['--reveal-title-size', 'px'],
    revealStepGapPx: ['--reveal-step-gap', 'px'],
    revealStepPaddingPx: ['--reveal-step-padding', 'px'],
    revealStepRadiusPx: ['--reveal-step-radius', 'px'],
    revealUnlockBtnRadiusPx: ['--reveal-unlock-radius', 'px'],
    linkCardMaxWidthPx: ['--link-card-max-width', 'px'],
    linkUnderlineStyle: ['--link-underline', ''],
    linkCardPaddingPx: ['--link-card-padding', 'px'],
    linkCardRadiusPx: ['--link-card-radius', 'px'],
    linkTitleFontSizePx: ['--link-title-size', 'px'],
    linkExcerptMaxHeightPx: ['--link-excerpt-max-h', 'px'],
    arStackGapPx: ['--ar-stack-gap', 'px'],
    arBoxPaddingPx: ['--ar-box-padding', 'px'],
    arBoxRadiusPx: ['--ar-box-radius', 'px'],
    flashcardMinHeightPx: ['--flashcard-min-height', 'px'],
    rateBtnGapPx: ['--rate-btn-gap', 'px'],
    rateBtnRadiusPx: ['--rate-btn-radius', 'px'],
    blankInputMinWidthPx: ['--blank-input-min-width', 'px'],
    blankInputMaxWidthPx: ['--blank-input-max-width', 'px'],
    blankInputRadiusPx: ['--blank-input-radius', 'px'],
    errorChipRadiusPx: ['--error-chip-radius', 'px'],
    errorChipPaddingX: ['--error-chip-px', 'px'],
    diffCellPaddingPx: ['--diff-cell-padding', 'px'],
    diffCellRadiusPx: ['--diff-cell-radius', 'px'],
    diffBankChipSizePx: ['--diff-bank-chip-size', 'px'],
    diffBankChipRadiusPx: ['--diff-bank-chip-radius', 'px'],
    diffBankGapPx: ['--diff-bank-gap', 'px'],
    mechSlotGapPx: ['--mech-slot-gap', 'px'],
    mechZonePaddingPx: ['--mech-zone-padding', 'px'],
    mechSlotPaddingPx: ['--mech-slot-padding', 'px'],
    mechSlotRadiusPx: ['--mech-slot-radius', 'px'],
    mechChipFontSizePx: ['--mech-chip-size', 'px'],
    mechChipRadiusPx: ['--mech-chip-radius', 'px'],
    maskBoxRadiusPx: ['--mask-radius', 'px'],
    maskBadgeSizePx: ['--mask-badge-size', 'px'],
    maskBlurStrengthPx: ['--mask-blur', 'px'],
    relabelChipRadiusPx: ['--relabel-chip-radius', 'px'],
    bucketColumns: ['--bucket-columns', ''],
    bucketGapPx: ['--bucket-gap', 'px'],
    bucketMinHeightPx: ['--bucket-min-h', 'px'],
    bucketRadiusPx: ['--bucket-radius', 'px'],
    classifyChipRadiusPx: ['--classify-chip-radius', 'px'],
    matchGapPx: ['--match-gap', 'px'],
    matchCellRadiusPx: ['--match-cell-radius', 'px'],
    matchSlotBorderStyle: ['--match-slot-border-style', ''],
    matchChipRadiusPx: ['--match-chip-radius', 'px'],
    numericInputWidthPx: ['--numeric-input-width', 'px'],
    numericInputFontSizePx: ['--numeric-font-size', 'px'],
    numericInputRadiusPx: ['--numeric-radius', 'px'],
    numericInputAlign: ['--numeric-align', ''],
    caseStemMaxHeightPx: ['--case-stem-max-height', 'px'],
    caseSplitGapPx: ['--case-split-gap', 'px'],
    caseStemPaddingPx: ['--case-stem-padding', 'px'],
    caseStemRadiusPx: ['--case-stem-radius', 'px'],
    caseTabRadiusPx: ['--case-tab-radius', 'px']
  };
  Object.entries(map).forEach(([k, [cssVar, unit]]) => { if (l[k] !== undefined && l[k] !== '') el.style.setProperty(cssVar, l[k] + unit); });

  const colorMap = {
    cardBgColor: '--card-bg',
    cardBorderColor: '--card-border-color',
    typeTabTextColor: '--type-tab-color',
    typeTabBgColor: '--type-tab-bg',
    promptTextColor: '--prompt-color',
    bodyTextColor: '--body-color',
    figureBgColor: '--figure-bg',
    figcaptionColor: '--figcaption-color',
    checkBtnBgColor: '--check-btn-bg',
    explanationAccentColor: '--explanation-accent',
    inlineCodeTextColor: '--inline-code-color',
    inlineCodeBgColor: '--inline-code-bg',
    codeBlockAccentColor: '--code-block-accent',
    blockquoteAccentColor: '--blockquote-accent',
    blockquoteBgColor: '--blockquote-bg',
    calloutPearlColor: '--callout-pearl-custom',
    calloutClinicalColor: '--callout-clinical-custom',
    calloutWarningColor: '--callout-warning-custom',
    tableTitleColor: '--table-title-color',
    tableHeaderBgColor: '--table-header-bg',
    tableHeaderTextColor: '--table-header-color',
    tableHideableBgColor: '--table-hideable-bg-custom',
    tableHideableTextColor: '--table-hideable-color-custom',
    tableBorderColor: '--table-border-color',
    tableCaptionColor: '--table-caption-color',
    diagramTitleColor: '--diagram-title-color',
    hotspotColor: '--hotspot-color',
    diagramCardBorderColor: '--diagram-card-border',
    diagramCardTitleColor: '--diagram-card-title-color',
    revealTitleColor: '--reveal-title-color',
    revealNextAccentColor: '--reveal-next-accent',
    revealUnlockBtnColor: '--reveal-unlock-color',
    linkTextColor: '--link-color',
    linkCardBgColor: '--link-card-bg',
    linkBadgeColor: '--link-badge-color',
    optionSelectedColor: '--option-selected-color',
    arLabelColor: '--ar-label-color',
    sideLabelColor: '--side-label-color',
    blankInputBgColor: '--blank-input-bg',
    blankInputBorderColor: '--blank-input-border',
    errorChipBorderColor: '--error-chip-border',
    errorChipSelectedColor: '--error-chip-selected',
    diffHeaderBgColor: '--diff-header-bg',
    diffHeaderTextColor: '--diff-header-color',
    mechBadgeBgColor: '--mech-badge-bg',
    mechBadgeTextColor: '--mech-badge-color',
    maskSolidColor: '--mask-solid-color',
    bucketTitleColor: '--bucket-title-color',
    bucketBgColor: '--bucket-bg',
    classifyChipBgColor: '--classify-chip-bg',
    matchLeftBgColor: '--match-left-bg',
    numericUnitBgColor: '--numeric-unit-bg',
    numericUnitTextColor: '--numeric-unit-color',
    caseStemBgColor: '--case-stem-bg',
    caseBadgeColor: '--case-badge-color',
    caseTabActiveColor: '--case-tab-active-color'
  };
  Object.entries(colorMap).forEach(([k, cssVar]) => { if (k in l) setColorCssVar(el, cssVar, l[k]); });

  if ('promptFontFamily' in l) {
    const stack = MBY_FONT_STACKS[l.promptFontFamily] || '';
    if (stack) el.style.setProperty('--prompt-font-family', stack); else el.style.removeProperty('--prompt-font-family');
  }
  if ('bodyFontFamily' in l) {
    const stack = MBY_FONT_STACKS[l.bodyFontFamily] || '';
    if (stack) el.style.setProperty('--body-font-family', stack); else el.style.removeProperty('--body-font-family');
  }
  if (l.cardShadow) el.style.setProperty('--card-shadow', MBY_SHADOW_PRESETS[l.cardShadow] || 'none');
  if (l.matchColumnRatio) el.style.setProperty('--match-cols', MBY_MATCH_RATIOS[l.matchColumnRatio] || MBY_MATCH_RATIOS['1:1.2']);
  if (l.revealLockedOpacityPct) el.style.setProperty('--reveal-locked-opacity', String(Math.max(0.1, Math.min(1, Number(l.revealLockedOpacityPct) / 100))));
  if (l.showTypeTab !== undefined) el.dataset.showTypeTab = String(l.showTypeTab);
  if (l.showSideLabel !== undefined) el.dataset.showSideLabel = String(l.showSideLabel);
  if (l.tableZebraStriping !== undefined) el.dataset.zebra = String(l.tableZebraStriping);
  if (l.caseLayoutMode) el.dataset.caseLayout = String(l.caseLayoutMode);
  if (l.linkUnderlineStyle) el.dataset.linkUnderline = String(l.linkUnderlineStyle);
  if (l.tableHeaderPaddingPx) el.style.setProperty('--table-header-padding', l.tableHeaderPaddingPx + 'px');
  if ('calloutHeaderColor' in l) setColorCssVar(el, '--callout-header-color', l.calloutHeaderColor);
  if (l.mediaAlign) {
    const alignMap = { left: 'flex-start', center: 'center', right: 'flex-end' };
    el.style.setProperty('--media-align', alignMap[l.mediaAlign] || 'center');
  }
}
function applyLinkRootLayoutVars(l, targetEl) {
  if (!l) return;
  const root = targetEl || document.documentElement;
  if (l.linkCardMaxWidthPx) root.style.setProperty('--link-card-max-width', l.linkCardMaxWidthPx + 'px');
  if (l.linkCardPaddingPx) root.style.setProperty('--link-card-padding', l.linkCardPaddingPx + 'px');
  if (l.linkCardRadiusPx) root.style.setProperty('--link-card-radius', l.linkCardRadiusPx + 'px');
  if (l.linkTitleFontSizePx) root.style.setProperty('--link-title-size', l.linkTitleFontSizePx + 'px');
  if (l.linkExcerptMaxHeightPx) root.style.setProperty('--link-excerpt-max-h', l.linkExcerptMaxHeightPx + 'px');
  if (l.linkUnderlineStyle) { root.style.setProperty('--link-underline', l.linkUnderlineStyle); root.dataset.linkUnderline = String(l.linkUnderlineStyle); }
  if ('linkTextColor' in l) setColorCssVar(root, '--link-color', l.linkTextColor);
  if ('linkCardBgColor' in l) setColorCssVar(root, '--link-card-bg', l.linkCardBgColor);
  if ('linkBadgeColor' in l) setColorCssVar(root, '--link-badge-color', l.linkBadgeColor);
}
function resolveSlideLayout(slide, baseProfileKey, specKey) {
  const key = baseProfileKey || (slide.kind === 'article' ? 'article' : (slide.kind === 'flashcard' ? 'flashcard' : 'mcq'));
  const sk = specKey || slide.kind;
  const profiles = typeof DATA !== 'undefined' && DATA.profiles ? DATA.profiles : {};
  return { ...(profiles[key] || {}), ...(sk && sk !== key ? (profiles[sk] || {}) : {}), ...(slide.layoutOverrides || {}) };
}
function createUpperTab(label) { return mk('div', 'mby-type-tab', label); }
function createCitationBadge(citation) {
  if (!citation || !citation.pageNumber) return null;
  const label = citation.label || (citation.sourceTitle ? (citation.sourceTitle + ' · p. ' + citation.pageNumber) : ('p. ' + citation.pageNumber));
  const btn = mk('button', 'mby-citation-badge');
  btn.type = 'button';
  btn.title = 'Open source PDF at page ' + citation.pageNumber;
  btn.dataset.citationPage = String(citation.pageNumber);
  if (citation.documentId) btn.dataset.citationDocId = citation.documentId;
  if (citation.figureId) btn.dataset.citationFigureId = citation.figureId;
  btn.innerHTML = '<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 2.5h5.5L13 6v7.5a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-10a1 1 0 0 1 1-1z"/><path d="M9.5 2.5V6H13"/></svg><span></span>';
  const span = btn.querySelector('span');
  if (span) span.textContent = label;
  btn.addEventListener('click', ev => {
    ev.preventDefault();
    ev.stopPropagation();
    const payload = { type: 'meloberry.openCitation', citation };
    try {
      if (window.parent && window.parent !== window) window.parent.postMessage(payload, '*');
    } catch {}
    try {
      if (window.chrome?.webview?.postMessage) window.chrome.webview.postMessage(payload);
    } catch {}
  });
  return btn;
}
function appendCitationBadge(container, citation) {
  if (!container || !citation || !citation.pageNumber) return container;
  const badge = createCitationBadge(citation);
  if (!badge) return container;
  const target = container.querySelector?.('.mby-card-body') || container;
  const row = mk('div', 'mby-citation-row', null, [badge]);
  target.appendChild(row);
  return container;
}
