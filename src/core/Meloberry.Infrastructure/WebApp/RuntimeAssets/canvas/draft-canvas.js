const CANVAS_DATA = __CANVAS_DATA_JSON__;
const DATA = {
  id: 'draft-canvas',
  title: CANVAS_DATA.compTitle || 'Draft',
  profiles: CANVAS_DATA.profiles || {},
  extensions: {
    'native-links': {
      linkCards: CANVAS_DATA.linkCards || {}
    }
  },
  slides: []
};
const MBY = window.MBY || (window.MBY = { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
const stageEl = document.getElementById('canvasStage');
const _plainDiv = document.createElement('div');
function htmlToPlainText(html) {
  if (!html) return '';
  _plainDiv.innerHTML = html;
  return (_plainDiv.textContent || '').replace(/\s+/g, ' ').trim();
}
/*!__RENDER_MATH_BLOCK__*/
MBY.helpers.renderMathIn = renderMathIn;

const mcqStateMap = new Map();
const flashcardStateMap = new Map();
const gradedStateMap = new Map();
const metricById = new Map();
const isGradedKind = k => Boolean(MBY.gradedKinds && MBY.gradedKinds[k]);
const ctx = {
  DATA,
  getCurrentIndex: () => 0,
  setSessionStarted: () => {},
  greetingScreen: { classList: { contains: () => true } },
  activeQuizQuestionIdx: new Map(),
  quizControllers: new Map(),
  mcqStateMap,
  flashcardStateMap,
  gradedStateMap,
  metricById,
  isGradedKind,
  renderMathIn,
  htmlToPlainText,
  makeZoomImg: (src, alt) => MBY.helpers.makeZoomImg ? MBY.helpers.makeZoomImg(src, alt, ctx) : mk('img', 'mby-media-img'),
  openZoomLightbox: (src, alt) => MBY.helpers.openZoomLightbox?.(src, alt),
  updateScrollDownHint: () => {},
  renderSingleQuestionWidget: (q, onChanged, onFlipStart, onFlipEnd) => {
    const builder = MBY.questions[q.kind];
    const node = builder ? builder(q, ctx, onChanged, onFlipStart, onFlipEnd) : mk('div', 'mby-card', 'Unsupported question type: ' + q.kind);
    if (q.sourceCitation) appendCitationBadge(node, q.sourceCitation);
    return node;
  },
  closePrevCompMenu: () => {},
  flushActiveLeafTime: () => {},
  enterActiveLeaf: () => {},
  updateNavButtonsUi: () => {},
  scrollSlideToTop: () => {},
  goToSlide: () => {}
};

MBY.helpers.initZoom?.();
if (DATA.profiles?.link) applyLinkRootLayoutVars(DATA.profiles.link, stageEl);

function createSpecChrome(spec) {
  const chrome = mk('div', 'cv-spec-chrome');
  const label = spec.subtype ? `${spec.topic} · ${spec.subtype}` : spec.topic;
  chrome.appendChild(mk('span', 'cv-spec-pill', label));
  const editBtn = mk('button', 'cv-spec-edit-btn', 'Edit');
  editBtn.type = 'button';
  editBtn.dataset.cvEditSpec = spec.specId;
  editBtn.dataset.cvEditComp = CANVAS_DATA.compId;
  chrome.appendChild(editBtn);
  return chrome;
}

function renderEmptyPlaceholder(spec) {
  const wrap = mk('div', 'cv-empty-placeholder');
  wrap.dataset.canvasCompId = CANVAS_DATA.compId;
  wrap.dataset.canvasSpecId = spec.specId;
  wrap.dataset.canvasTopic = spec.topic;
  const left = mk('div', 'cv-empty-left');
  const icon = mk('span', 'cv-empty-icon');
  icon.setAttribute('aria-hidden', 'true');
  icon.innerHTML = spec.iconSvg || '';
  const meta = mk('div');
  const title = mk('div', 'cv-empty-title', spec.topic);
  if (spec.subtype) title.appendChild(mk('span', 'cv-spec-pill', spec.subtype));
  meta.appendChild(title);
  meta.appendChild(mk('div', 'cv-empty-sub', 'Click to add content...'));
  left.appendChild(icon);
  left.appendChild(meta);
  const starterBtn = mk('button', 'cv-starter-btn', '+ Starter');
  starterBtn.type = 'button';
  starterBtn.dataset.cvStarterComp = CANVAS_DATA.compId;
  starterBtn.dataset.cvStarterSpec = spec.specId;
  wrap.appendChild(left);
  wrap.appendChild(starterBtn);
  return wrap;
}

function renderErrorBlock(spec) {
  const box = mk('div', 'cv-spec-error');
  box.appendChild(mk('div', 'cv-spec-error-title', `${spec.topic}: ${spec.errorMessage || 'Invalid spec syntax'}`));
  if (spec.errorHint) box.appendChild(mk('div', 'cv-spec-error-hint', spec.errorHint));
  box.appendChild(mk('div', 'cv-spec-error-hint', 'Click to edit and fix this spec.'));
  return box;
}

function renderArticleBlockNode(b, slideStub) {
  let out = null;
  if (b.kind === 'text' && b.textHtml) {
    const d = mk('div');
    d.dataset.blockId = b.id;
    d.innerHTML = b.textHtml;
    applySlideLayoutVars(d, resolveSlideLayout(slideStub, 'article', 'text'));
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
    applySlideLayoutVars(fig, resolveSlideLayout(slideStub, 'article', 'image'));
    out = fig;
  } else {
    const builder = MBY.blocks[b.kind];
    if (!builder) return null;
    const el = builder(b, ctx);
    if (el) applySlideLayoutVars(el, resolveSlideLayout(slideStub, 'article', b.kind));
    out = el;
  }
  if (out && b.sourceCitation) appendCitationBadge(out, b.sourceCitation);
  return out;
}

function renderLinkCardPreview(lc) {
  const box = mk('div', 'cv-link-card-preview');
  const head = mk('div', 'cv-link-card-head');
  head.appendChild(mk('span', 'cv-link-card-badge', `Link Card · mby://card/${lc.id}`));
  if (lc.title) head.appendChild(mk('strong', null, lc.title));
  box.appendChild(head);
  if (lc.imagePath) {
    box.appendChild(ctx.makeZoomImg(lc.imagePath, lc.title || lc.id));
  }
  if (lc.textHtml) {
    const body = mk('div', 'mby-link-popover-body');
    body.innerHTML = lc.textHtml;
    renderMathIn(body);
    box.appendChild(body);
  }
  return box;
}

let canvasMode = 'edit';
let suppressClickAfterDrag = false;

function createBottomAddTrigger(kind) {
  const wrap = mk('div', 'cv-bottom-add-wrap');
  const btn = mk('button', `cv-bottom-add-btn ${kind === 'quiz' ? 'kind-quiz' : ''}`, kind === 'quiz' ? '+ Add Question' : '+ Add Block');
  btn.type = 'button';
  btn.dataset.cvBottomAdd = kind;
  wrap.appendChild(btn);
  return wrap;
}

function renderCanvas() {
  stageEl.innerHTML = '';
  if (!CANVAS_DATA.hasComponent) {
    const card = mk('div', 'mby-card', null, [
      mk('div', 'mby-card-body cv-empty-state', null, [
        mk('h3', null, 'No slides yet'),
        mk('p', null, 'Use the + button on the right rail to add an Article or Quiz.')
      ])
    ]);
    applySlideLayoutVars(card, resolveSlideLayout({ id: '', kind: 'article' }, 'article', 'text'));
    stageEl.appendChild(card);
    return;
  }

  const specs = CANVAS_DATA.specs || [];
  if (CANVAS_DATA.compKind === 'quiz') {
    const qSpec = specs[0];
    if (!qSpec) {
      const shell = mk('div', 'cv-card-shell');
      const card = mk('div', 'mby-card', null, [
        createUpperTab(`QUIZ · ${CANVAS_DATA.compTitle}`),
        mk('div', 'mby-card-body cv-empty-state', null, [
          mk('p', null, 'This quiz has no questions yet. Click + Add Question below or hover the active slide.')
        ])
      ]);
      applySlideLayoutVars(card, resolveSlideLayout({ id: CANVAS_DATA.compId, kind: 'mcq' }, 'mcq', 'mcq'));
      shell.appendChild(card);
      shell.appendChild(createBottomAddTrigger('quiz'));
      stageEl.appendChild(shell);
      return;
    }

    const bundleWrap = mk('div', 'mby-quiz-bundle');
    const qList = Array.isArray(CANVAS_DATA.quizQuestions) ? CANVAS_DATA.quizQuestions : [];
    if (qList.length > 0) {
      const pillsRow = mk('div', 'mby-quiz-pills');
      pillsRow.id = 'cvQuizPillsRow';
      for (const qp of qList) {
        const pill = mk('button', 'mby-q-pill', 'Q' + qp.index);
        pill.type = 'button';
        pill.title = `Q${qp.index} · ${qp.topic || 'question'} (drag to reorder)`;
        if (qp.specId === CANVAS_DATA.activeQuestionSpecId) {
          pill.classList.add('active');
        }
        pill.dataset.cvSelectQuestion = qp.specId;
        pillsRow.appendChild(pill);
      }
      bundleWrap.appendChild(pillsRow);
    }

    const qBaseKey = qSpec.topic === 'flashcard' ? 'flashcard' : 'mcq';
    const qLayout = resolveSlideLayout({ id: CANVAS_DATA.compId, kind: qSpec.topic || 'mcq' }, qBaseKey, qSpec.topic || 'mcq');
    const shell = mk('div', 'cv-card-shell');

    if (qSpec.isEmpty) {
      const card = mk('div', 'mby-card', null, [
        createUpperTab(`QUIZ · ${CANVAS_DATA.compTitle}`),
        mk('div', 'mby-card-body', null, [renderEmptyPlaceholder(qSpec)])
      ]);
      applySlideLayoutVars(card, qLayout);
      shell.appendChild(card);
      shell.appendChild(createBottomAddTrigger('quiz'));
      bundleWrap.appendChild(shell);
      stageEl.appendChild(bundleWrap);
      return;
    }

    const wrap = mk('div', 'cv-spec-block cv-quiz-wrap');
    wrap.dataset.canvasCompId = CANVAS_DATA.compId;
    wrap.dataset.canvasSpecId = qSpec.specId;
    wrap.dataset.canvasTopic = qSpec.topic;
    wrap.appendChild(createSpecChrome(qSpec));
    if (qSpec.linkedFilePath) {
      wrap.appendChild(mk('div', 'cv-linked-badge', `Linked: ${qSpec.linkedFilePath}`));
    }
    if (qSpec.errorMessage || !qSpec.question) {
      const card = mk('div', 'mby-card', null, [
        createUpperTab(`QUIZ · ${CANVAS_DATA.compTitle}`),
        mk('div', 'mby-card-body', null, [renderErrorBlock(qSpec)])
      ]);
      applySlideLayoutVars(card, qLayout);
      wrap.appendChild(card);
    } else {
      const widget = ctx.renderSingleQuestionWidget(qSpec.question, null, null, null);
      wrap.appendChild(widget);
    }
    shell.appendChild(wrap);
    shell.appendChild(createBottomAddTrigger('quiz'));
    bundleWrap.appendChild(shell);
    stageEl.appendChild(bundleWrap);
    return;
  }

  const slideStub = { id: CANVAS_DATA.compId, kind: 'article' };
  const shell = mk('div', 'cv-card-shell');
  const card = mk('div', 'mby-card');
  applySlideLayoutVars(card, resolveSlideLayout(slideStub, 'article', 'text'));
  card.appendChild(createUpperTab(`ARTICLE · ${CANVAS_DATA.compTitle}`));
  const cardBody = mk('div', 'mby-card-body');

  if (specs.length === 0) {
    cardBody.appendChild(mk('div', 'cv-empty-state', null, [
      mk('p', null, 'This article has no blocks yet. Click + Add Block below or hover the active slide.')
    ]));
  } else {
    const stack = mk('div', 'mby-article-blocks');
    stack.id = 'cvArticleBlocksStack';
    for (const spec of specs) {
      if (spec.isEmpty) {
        stack.appendChild(renderEmptyPlaceholder(spec));
        continue;
      }
      const wrapper = mk('div', 'cv-spec-block');
      wrapper.dataset.canvasCompId = CANVAS_DATA.compId;
      wrapper.dataset.canvasSpecId = spec.specId;
      wrapper.dataset.canvasTopic = spec.topic;
      wrapper.appendChild(createSpecChrome(spec));

      if (spec.linkedFilePath) {
        wrapper.appendChild(mk('div', 'cv-linked-badge', `Linked: ${spec.linkedFilePath}`));
      }

      if (spec.errorMessage) {
        wrapper.appendChild(renderErrorBlock(spec));
      } else {
        let renderedAny = false;
        for (const b of spec.blocks || []) {
          const node = renderArticleBlockNode(b, slideStub);
          if (node) { wrapper.appendChild(node); renderedAny = true; }
        }
        for (const lc of spec.linkCards || []) {
          wrapper.appendChild(renderLinkCardPreview(lc));
          renderedAny = true;
        }
        if (!renderedAny) {
          wrapper.appendChild(renderErrorBlock({ ...spec, errorMessage: 'No renderable content parsed for this spec.' }));
        }
      }
      stack.appendChild(wrapper);
    }
    cardBody.appendChild(stack);
  }

  card.appendChild(cardBody);
  shell.appendChild(card);
  shell.appendChild(createBottomAddTrigger('article'));
  stageEl.appendChild(shell);

  if (MBY.helpers.initLinks && Object.keys(DATA.extensions?.['native-links']?.linkCards || {}).length > 0) {
    MBY.helpers.initLinks(ctx);
  }
}

renderCanvas();

window.addEventListener('message', (ev) => {
  const msg = ev.data;
  if (!msg || typeof msg !== 'object') return;
  if (msg.type === 'mby-host-theme' && typeof msg.theme === 'string') {
    const valid = ['berry', 'light', 'dark', 'paper'].includes(msg.theme) ? msg.theme : 'berry';
    document.documentElement.setAttribute('data-app-theme', valid);
    stageEl.setAttribute('data-theme', valid);
  } else if (msg.type === 'mby-canvas-mode') {
    canvasMode = msg.mode === 'interact' ? 'interact' : 'edit';
    document.body.setAttribute('data-canvas-mode', canvasMode);
  } else if (msg.type === 'mby-canvas-highlight') {
    for (const el of stageEl.querySelectorAll('[data-canvas-spec-id]')) {
      el.classList.toggle('cv-selected', Boolean(msg.specId) && el.dataset.canvasSpecId === msg.specId);
    }
  }
});

const INTERACTIVE_SELECTOR = [
  'button', 'input', 'textarea', 'select', 'a', 'label',
  '.mby-th-hideable', '.mby-cell-masked', '.mby-diagram-hotspot',
  '.mby-flashcard-scene', '.mby-case-tab', '.mby-native-link',
  '.mby-reveal-card', '.mby-mcq-opt', '.mby-error-chip',
  '.mby-classify-chip', '.mby-match-card', '.mby-mech-card',
  '.mby-relabel-box', '.mby-media-wrap:not(.is-static)'
].join(',');

function selectSpecBlock(specEl, ev) {
  const r = specEl.getBoundingClientRect();
  window.parent.postMessage({
    type: 'mby-canvas-select',
    compId: specEl.dataset.canvasCompId || '',
    specId: specEl.dataset.canvasSpecId || '',
    clientX: typeof ev?.clientX === 'number' ? ev.clientX : r.left + r.width / 2,
    clientY: typeof ev?.clientY === 'number' ? ev.clientY : r.top + 24,
    rect: { left: r.left, top: r.top, right: r.right, bottom: r.bottom, width: r.width, height: r.height }
  }, '*');
}

function flipChildren(container, beforeRects) {
  for (const el of Array.from(container.children)) {
    const first = beforeRects.get(el);
    if (!first) continue;
    const last = el.getBoundingClientRect();
    const dx = first.left - last.left;
    const dy = first.top - last.top;
    if (Math.abs(dx) < 0.5 && Math.abs(dy) < 0.5) continue;
    el.style.transition = 'none';
    el.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
    void el.offsetHeight;
    el.style.transition = 'transform 180ms cubic-bezier(0.22, 1, 0.36, 1)';
    el.style.transform = 'translate3d(0, 0, 0)';
    setTimeout(() => { el.style.transition = ''; el.style.transform = ''; }, 200);
  }
}

document.addEventListener('pointerdown', (ev) => {
  if (canvasMode !== 'edit' || ev.button !== 0) return;
  if (ev.target.closest('button:not(.mby-q-pill), input, textarea, select, a, #imageZoomModal, #linkPreviewPopover')) return;

  const qPill = ev.target.closest('#cvQuizPillsRow .mby-q-pill[data-cv-select-question]');
  const artBlock = !qPill ? ev.target.closest('#cvArticleBlocksStack > [data-canvas-spec-id]') : null;
  const dragEl = qPill || artBlock;
  if (!dragEl) return;

  const container = dragEl.parentElement;
  if (!container || container.children.length < 2) return;
  const isHorizontal = Boolean(qPill);
  const specId = isHorizontal ? dragEl.dataset.cvSelectQuestion : dragEl.dataset.canvasSpecId;
  const startIndex = Array.from(container.children).indexOf(dragEl);
  if (startIndex < 0 || !specId) return;

  const startX = ev.clientX;
  const startY = ev.clientY;
  let dragging = false;
  let ghost = null;
  let grabOffX = 0;
  let grabOffY = 0;

  const onMove = (mv) => {
    if (!dragging) {
      if (Math.hypot(mv.clientX - startX, mv.clientY - startY) < 6) return;
      dragging = true;
      const r = dragEl.getBoundingClientRect();
      grabOffX = mv.clientX - r.left;
      grabOffY = mv.clientY - r.top;
      ghost = dragEl.cloneNode(true);
      ghost.className = dragEl.className + ' cv-drag-ghost';
      ghost.style.width = r.width + 'px';
      ghost.style.height = r.height + 'px';
      ghost.style.left = r.left + 'px';
      ghost.style.top = r.top + 'px';
      document.body.appendChild(ghost);
      dragEl.classList.add('cv-dragging');
    }
    if (ghost) {
      ghost.style.left = (mv.clientX - grabOffX) + 'px';
      ghost.style.top = (mv.clientY - grabOffY) + 'px';
    }

    const siblings = Array.from(container.children).filter(el => el !== dragEl);
    let insertBeforeEl = null;
    for (const sib of siblings) {
      const sr = sib.getBoundingClientRect();
      const mid = isHorizontal ? (sr.left + sr.width / 2) : (sr.top + sr.height / 2);
      const pos = isHorizontal ? mv.clientX : mv.clientY;
      if (pos < mid) {
        insertBeforeEl = sib;
        break;
      }
    }
    const curNext = dragEl.nextElementSibling;
    if (insertBeforeEl !== curNext) {
      const before = new Map(Array.from(container.children).map(el => [el, el.getBoundingClientRect()]));
      container.insertBefore(dragEl, insertBeforeEl);
      flipChildren(container, before);
    }
  };

  const finish = () => {
    window.removeEventListener('pointermove', onMove);
    window.removeEventListener('pointerup', finish);
    window.removeEventListener('pointercancel', finish);
    if (!dragging) return;
    suppressClickAfterDrag = true;
    setTimeout(() => { suppressClickAfterDrag = false; }, 60);
    ghost?.remove();
    dragEl.classList.remove('cv-dragging');
    const finalIndex = Array.from(container.children).indexOf(dragEl);
    if (finalIndex >= 0 && finalIndex !== startIndex) {
      window.parent.postMessage({
        type: 'mby-canvas-move-spec',
        compId: CANVAS_DATA.compId,
        specId,
        targetIndex: finalIndex
      }, '*');
    }
  };

  window.addEventListener('pointermove', onMove);
  window.addEventListener('pointerup', finish);
  window.addEventListener('pointercancel', finish);
});

document.addEventListener('click', (ev) => {
  if (suppressClickAfterDrag) {
    ev.preventDefault();
    ev.stopPropagation();
    return;
  }

  const bottomAddBtn = ev.target.closest('[data-cv-bottom-add]');
  if (bottomAddBtn && canvasMode === 'edit') {
    ev.preventDefault();
    ev.stopPropagation();
    const r = bottomAddBtn.getBoundingClientRect();
    window.parent.postMessage({
      type: 'mby-canvas-add-spec',
      compId: CANVAS_DATA.compId,
      compKind: CANVAS_DATA.compKind,
      rect: { left: r.left, top: r.top, right: r.right, bottom: r.bottom, width: r.width, height: r.height }
    }, '*');
    return;
  }

  const qPillBtn = ev.target.closest('[data-cv-select-question]');
  if (qPillBtn) {
    ev.preventDefault();
    ev.stopPropagation();
    window.parent.postMessage({
      type: 'mby-canvas-select-question',
      specId: qPillBtn.dataset.cvSelectQuestion || ''
    }, '*');
    return;
  }

  if (canvasMode === 'interact') {
    return;
  }

  const starterBtn = ev.target.closest('[data-cv-starter-spec]');
  if (starterBtn) {
    ev.preventDefault();
    ev.stopPropagation();
    window.parent.postMessage({
      type: 'mby-canvas-starter',
      compId: starterBtn.dataset.cvStarterComp || '',
      specId: starterBtn.dataset.cvStarterSpec || ''
    }, '*');
    return;
  }

  const editBtn = ev.target.closest('[data-cv-edit-spec]');
  if (editBtn) {
    ev.preventDefault();
    ev.stopPropagation();
    const specEl = editBtn.closest('[data-canvas-spec-id]');
    if (specEl) selectSpecBlock(specEl, ev);
    return;
  }

  if (ev.target.closest('#imageZoomModal, #linkPreviewPopover')) return;

  const specEl = ev.target.closest('[data-canvas-spec-id]');
  if (specEl) {
    if (!specEl.classList.contains('cv-empty-placeholder') &&
        !ev.target.closest('.cv-spec-error') &&
        ev.target.closest(INTERACTIVE_SELECTOR)) {
      return;
    }
    ev.preventDefault();
    ev.stopPropagation();
    selectSpecBlock(specEl, ev);
    return;
  }

  window.parent.postMessage({ type: 'mby-canvas-dismiss' }, '*');
});
