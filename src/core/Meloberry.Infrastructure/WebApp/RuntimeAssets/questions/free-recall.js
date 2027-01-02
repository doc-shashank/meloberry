(function (MBY) {
  const freeRecallStateMap = new Map();
  const FOUR_TIER_DEFS = [
    { key: 'again', label: 'Again', shortcut: '1', hint: '6h', activeCls: 'active-again' },
    { key: 'hard', label: 'Hard', shortcut: '2', hint: '12h', activeCls: 'active-hard' },
    { key: 'good', label: 'Good', shortcut: '3', hint: '1d', activeCls: 'active-good' },
    { key: 'easy', label: 'Easy', shortcut: '4', hint: '3d', activeCls: 'active-easy' }
  ];

  const MAX_FR_PHOTOS = 4;
  const MAX_FR_PHOTO_EDGE = 1600;

  async function sha256HexFromDataUri(dataUri) {
    try {
      const idx = dataUri.indexOf(',');
      const binStr = atob(idx >= 0 ? dataUri.slice(idx + 1) : dataUri);
      const bytes = new Uint8Array(binStr.length);
      for (let i = 0; i < binStr.length; i++) bytes[i] = binStr.charCodeAt(i);
      if (typeof crypto !== 'undefined' && crypto.subtle && typeof crypto.subtle.digest === 'function') {
        const digest = await crypto.subtle.digest('SHA-256', bytes);
        return Array.from(new Uint8Array(digest)).map(b => b.toString(16).padStart(2, '0')).join('');
      }
      let h1 = 0x811c9dc5;
      for (let i = 0; i < bytes.length; i++) {
        h1 ^= bytes[i];
        h1 = Math.imul(h1, 0x01000193);
      }
      return ('00000000' + (h1 >>> 0).toString(16)).slice(-8) + String(bytes.length).padStart(8, '0');
    } catch {
      return 'att' + Date.now().toString(16);
    }
  }

  function compressImageFileToAttachment(file) {
    return new Promise((resolve, reject) => {
      if (!file || !String(file.type || '').startsWith('image/')) {
        reject(new Error('Not an image file'));
        return;
      }
      const reader = new FileReader();
      reader.onerror = () => reject(new Error('Failed to read image'));
      reader.onload = () => {
        const img = new Image();
        img.onerror = () => reject(new Error('Invalid image'));
        img.onload = async () => {
          let w = img.naturalWidth || img.width || 1;
          let h = img.naturalHeight || img.height || 1;
          const longest = Math.max(w, h);
          if (longest > MAX_FR_PHOTO_EDGE) {
            const scale = MAX_FR_PHOTO_EDGE / longest;
            w = Math.max(1, Math.round(w * scale));
            h = Math.max(1, Math.round(h * scale));
          }
          const canvas = document.createElement('canvas');
          canvas.width = w;
          canvas.height = h;
          const c2d = canvas.getContext('2d');
          if (!c2d) { reject(new Error('Canvas unavailable')); return; }
          c2d.drawImage(img, 0, 0, w, h);
          const dataUri = canvas.toDataURL('image/jpeg', 0.82);
          const sha256 = await sha256HexFromDataUri(dataUri);
          resolve({
            attachmentId: 'att_' + sha256.slice(0, 12),
            mimeType: 'image/jpeg',
            sha256,
            widthPx: w,
            heightPx: h,
            dataUri
          });
        };
        img.src = String(reader.result || '');
      };
      reader.readAsDataURL(file);
    });
  }

  function createTickSvg() {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', '0 0 16 16');
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '2');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    svg.classList.add('mby-fr-saved-tick');
    const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    path.setAttribute('d', 'M3.2 8.4L6.4 11.6L12.8 4.8');
    svg.appendChild(path);
    return svg;
  }

  function createChevronSvg() {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', '0 0 16 16');
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '2');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    svg.classList.add('mby-fr-collapse-ico');
    const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    path.setAttribute('d', 'M4 10L8 6L12 10');
    svg.appendChild(path);
    return svg;
  }

  function classifyFreeRecallTier(metric) {
    const r = String(metric?.flashcardRating || '').toLowerCase();
    if (r === 'again' || r === 'hard' || r === 'good' || r === 'easy') return r;
    return null;
  }

  function buildFreeRecallCard(slide, ctx, onRated) {
    const m = ctx.metricById.get(slide.id);
    const fr = slide.specData || {};
    if (!freeRecallStateMap.has(slide.id)) {
      freeRecallStateMap.set(slide.id, {
        text: '',
        selectionStart: 0,
        selectionEnd: 0,
        scrollTop: 0,
        showingModel: false,
        collapsed: false,
        rating: null,
        revealCount: 0,
        modelAnswerRevealed: false,
        attachments: [],
        saveTimerId: null,
        rateFn: null
      });
    }
    const st = freeRecallStateMap.get(slide.id);

    const stack = mk('div', 'mby-fr-stack' + (st.collapsed ? ' is-prompt-collapsed' : ''));
    applySlideLayoutVars(stack, resolveSlideLayout(slide, 'free-recall'));

    // --- 1. Question Card (collapsible to 2 lines with fade-out) ---
    const questionCard = mk('div', 'mby-card mby-fr-question-card' + (st.collapsed ? ' is-collapsed' : ''), null, [
      createUpperTab('FREE RECALL')
    ]);

    const collapseLabel = mk('span', null, st.collapsed ? 'Expand' : 'Collapse');
    const collapseBtn = mk('button', 'mby-fr-collapse-btn hidden', null, [createChevronSvg(), collapseLabel]);
    collapseBtn.type = 'button';
    collapseBtn.setAttribute('aria-expanded', String(!st.collapsed));
    questionCard.appendChild(collapseBtn);

    const promptEl = mk('div', 'mby-prompt mby-fr-prompt');
    promptEl.innerHTML = fr.promptHtml || '';
    ctx.renderMathIn(promptEl);

    const promptWrap = mk('div', 'mby-fr-prompt-wrap' + (st.collapsed ? ' is-collapsed' : ''), null, [promptEl]);

    const mediaWrap = fr.imagePath
      ? mk('div', 'mby-prompt-media mby-fr-media-wrap', null, [ctx.makeZoomImg(fr.imagePath)])
      : null;

    const qBodyChildren = fr.imagePosition === 'below'
      ? [promptWrap, mediaWrap]
      : [mediaWrap, promptWrap];
    questionCard.appendChild(mk('div', 'mby-card-body', null, qBodyChildren));

    const computeTwoLineHeight = () => {
      const cs = window.getComputedStyle(promptEl);
      const lineHeight = parseFloat(cs.lineHeight) || (parseFloat(cs.fontSize) || 16) * 1.55;
      return Math.ceil(lineHeight * 2 + 2);
    };

    const syncCollapseMeasurements = () => {
      const twoLinePx = computeTwoLineHeight();
      const fullHeight = promptEl.scrollHeight;
      const canCollapse = fullHeight > twoLinePx + 6 || !!mediaWrap;
      collapseBtn.classList.toggle('hidden', !canCollapse);
      if (!canCollapse && st.collapsed) {
        st.collapsed = false;
        questionCard.classList.remove('is-collapsed');
        stack.classList.remove('is-prompt-collapsed');
        promptWrap.classList.remove('is-collapsed');
      }
      if (st.collapsed) {
        promptWrap.style.maxHeight = twoLinePx + 'px';
      } else {
        promptWrap.style.maxHeight = (fullHeight > 0 ? fullHeight + 8 : 2000) + 'px';
      }
      if (mediaWrap && !st.collapsed) {
        mediaWrap.style.maxHeight = (mediaWrap.scrollHeight > 0 ? mediaWrap.scrollHeight + 16 : 600) + 'px';
      }
      collapseLabel.textContent = st.collapsed ? 'Expand' : 'Collapse';
      collapseBtn.setAttribute('aria-expanded', String(!st.collapsed));
    };

    collapseBtn.addEventListener('click', () => {
      const fullHeight = promptEl.scrollHeight;
      if (!st.collapsed) {
        promptWrap.style.maxHeight = fullHeight + 'px';
        void promptWrap.offsetHeight;
      }
      st.collapsed = !st.collapsed;
      questionCard.classList.toggle('is-collapsed', st.collapsed);
      stack.classList.toggle('is-prompt-collapsed', st.collapsed);
      promptWrap.classList.toggle('is-collapsed', st.collapsed);
      syncCollapseMeasurements();
      setTimeout(() => requestAnimationFrame(ctx.updateScrollDownHint), 290);
    });

    if (typeof ResizeObserver === 'function') {
      const ro = new ResizeObserver(() => syncCollapseMeasurements());
      ro.observe(promptEl);
    }
    requestAnimationFrame(syncCollapseMeasurements);

    // --- 2. Answer Card (auto-save + Model Answer toggle + 4-tier self-rating) ---
    const answerCard = mk('div', 'mby-card mby-fr-answer-card');
    const answerTitle = mk('div', 'mby-fr-answer-title', st.showingModel ? 'Model Answer' : 'Your Answer');
    const modelToggleBtn = mk('button', 'mby-fr-model-toggle' + (st.showingModel ? ' is-active' : ''), 'Model Answer');
    modelToggleBtn.type = 'button';
    modelToggleBtn.setAttribute('aria-pressed', String(st.showingModel));

    const answerHeader = mk('div', 'mby-fr-answer-header', null, [answerTitle, modelToggleBtn]);

    const textarea = mk('textarea', 'mby-fr-textarea');
    textarea.placeholder = fr.placeholder || 'Write your answer from memory...';
    textarea.value = st.text;
    textarea.spellcheck = true;

    const modelView = mk('div', 'mby-fr-model-view hidden');
    const modelContent = mk('div', 'mby-fr-model-content');
    modelContent.innerHTML = fr.modelAnswerHtml || '';
    ctx.renderMathIn(modelContent);
    modelView.appendChild(modelContent);

    if (Array.isArray(fr.keyPointsHtml) && fr.keyPointsHtml.length > 0) {
      const kpList = mk('ul', 'mby-fr-keypoints-list');
      fr.keyPointsHtml.forEach(kpHtml => {
        const li = mk('li');
        li.innerHTML = kpHtml;
        ctx.renderMathIn(li);
        kpList.appendChild(li);
      });
      modelView.appendChild(mk('div', 'mby-fr-keypoints', null, [
        mk('div', 'mby-fr-keypoints-title', 'Key Points'),
        kpList
      ]));
    }

    if (fr.explanationHtml) {
      const expEl = mk('div', 'mby-fr-explanation');
      expEl.innerHTML = fr.explanationHtml;
      ctx.renderMathIn(expEl);
      modelView.appendChild(expEl);
    }

    const fileInput = document.createElement('input');
    fileInput.type = 'file';
    fileInput.accept = 'image/*';
    fileInput.multiple = true;
    fileInput.className = 'hidden';

    const attachBtn = mk('button', 'mby-fr-attach-btn', 'Attach Photo');
    attachBtn.type = 'button';

    const photoStrip = mk('div', 'mby-fr-photo-strip hidden');
    const savedPill = mk('span', 'mby-fr-saved-pill', null, [createTickSvg(), mk('span', null, 'Saved!')]);
    const editorFooter = mk('div', 'mby-fr-editor-footer', null, [attachBtn, fileInput, savedPill]);
    const editorStage = mk('div', 'mby-fr-editor-stage', null, [textarea, editorFooter, photoStrip, modelView]);

    const syncAttachmentsUi = () => {
      const list = Array.isArray(st.attachments) ? st.attachments : [];
      if (m) m.userResponseAttachments = list.length > 0 ? list.slice() : null;
      attachBtn.disabled = list.length >= MAX_FR_PHOTOS;
      attachBtn.textContent = list.length > 0 ? `Attach Photo (${list.length}/${MAX_FR_PHOTOS})` : 'Attach Photo';
      photoStrip.innerHTML = '';
      photoStrip.classList.toggle('hidden', list.length === 0 || st.showingModel);
      list.forEach((att, idx) => {
        const img = ctx.makeZoomImg ? ctx.makeZoomImg(att.dataUri) : mk('img', 'mby-fr-thumb-img');
        if (!ctx.makeZoomImg) img.src = att.dataUri;
        img.classList.add('mby-fr-thumb-img');
        img.alt = 'Attached handwritten answer';
        const rmBtn = mk('button', 'mby-fr-thumb-rm', '×');
        rmBtn.type = 'button';
        rmBtn.title = 'Remove photo';
        rmBtn.addEventListener('click', (ev) => {
          ev.stopPropagation();
          st.attachments.splice(idx, 1);
          syncAttachmentsUi();
          ctx.notifyProgressChanged?.();
        });
        photoStrip.appendChild(mk('div', 'mby-fr-thumb-wrap', null, [img, rmBtn]));
      });
    };

    const addImageFiles = async (fileList) => {
      const files = Array.from(fileList || []).filter(f => f && String(f.type || '').startsWith('image/'));
      if (files.length === 0) return;
      if (!Array.isArray(st.attachments)) st.attachments = [];
      const slots = MAX_FR_PHOTOS - st.attachments.length;
      if (slots <= 0) return;
      for (const file of files.slice(0, slots)) {
        try {
          const att = await compressImageFileToAttachment(file);
          if (!st.attachments.some(a => a.sha256 === att.sha256)) {
            st.attachments.push(att);
          }
        } catch {}
      }
      syncAttachmentsUi();
      savedPill.classList.add('is-visible');
      ctx.notifyProgressChanged?.();
    };

    attachBtn.addEventListener('click', () => fileInput.click());
    fileInput.addEventListener('change', () => {
      if (fileInput.files && fileInput.files.length > 0) {
        addImageFiles(fileInput.files);
      }
      fileInput.value = '';
    });

    textarea.addEventListener('paste', (ev) => {
      const items = ev.clipboardData?.items;
      if (!items) return;
      const imageFiles = [];
      for (let i = 0; i < items.length; i++) {
        if (items[i].type && items[i].type.startsWith('image/')) {
          const f = items[i].getAsFile();
          if (f) imageFiles.push(f);
        }
      }
      if (imageFiles.length > 0) {
        ev.preventDefault();
        addImageFiles(imageFiles);
      }
    });

    answerCard.addEventListener('dragover', (ev) => {
      if (st.showingModel) return;
      ev.preventDefault();
      answerCard.classList.add('is-drag-over');
    });
    answerCard.addEventListener('dragleave', () => answerCard.classList.remove('is-drag-over'));
    answerCard.addEventListener('drop', (ev) => {
      answerCard.classList.remove('is-drag-over');
      if (st.showingModel) return;
      const files = ev.dataTransfer?.files;
      if (files && files.length > 0) {
        ev.preventDefault();
        addImageFiles(files);
      }
    });

    const flushSave = (showIndicator) => {
      if (st.saveTimerId) {
        clearTimeout(st.saveTimerId);
        st.saveTimerId = null;
      }
      st.text = textarea.value;
      if (m) {
        m.userResponse = st.text;
        m.userResponseAttachments = st.attachments && st.attachments.length > 0 ? st.attachments.slice() : null;
      }
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
      if (showIndicator && (st.text.trim().length > 0 || (st.attachments && st.attachments.length > 0))) {
        savedPill.classList.add('is-visible');
      }
    };

    const autoGrow = () => {
      if (st.showingModel) return;
      textarea.style.height = 'auto';
      const minPx = st.collapsed ? 250 : 170;
      textarea.style.height = Math.max(minPx, textarea.scrollHeight + 4) + 'px';
    };

    textarea.addEventListener('input', () => {
      st.text = textarea.value;
      savedPill.classList.remove('is-visible');
      autoGrow();
      if (st.saveTimerId) clearTimeout(st.saveTimerId);
      st.saveTimerId = setTimeout(() => flushSave(true), 1000);
    });

    textarea.addEventListener('blur', () => {
      if (st.saveTimerId) flushSave(true);
    });

    const syncModelViewMode = (restoreFocus) => {
      modelToggleBtn.classList.toggle('is-active', st.showingModel);
      modelToggleBtn.setAttribute('aria-pressed', String(st.showingModel));
      answerTitle.textContent = st.showingModel ? 'Model Answer' : 'Your Answer';
      textarea.classList.toggle('hidden', st.showingModel);
      editorFooter.classList.toggle('hidden', st.showingModel);
      photoStrip.classList.toggle('hidden', st.showingModel || !st.attachments || st.attachments.length === 0);
      modelView.classList.toggle('hidden', !st.showingModel);
      if (!st.showingModel) {
        textarea.value = st.text;
        autoGrow();
        textarea.scrollTop = st.scrollTop || 0;
        if (restoreFocus) {
          textarea.focus();
          try {
            const len = textarea.value.length;
            const start = Math.min(st.selectionStart ?? len, len);
            const end = Math.min(st.selectionEnd ?? start, len);
            textarea.setSelectionRange(start, end);
          } catch {}
        }
      }
      requestAnimationFrame(ctx.updateScrollDownHint);
    };

    modelToggleBtn.addEventListener('click', () => {
      if (!st.showingModel) {
        st.selectionStart = textarea.selectionStart ?? textarea.value.length;
        st.selectionEnd = textarea.selectionEnd ?? st.selectionStart;
        st.scrollTop = textarea.scrollTop;
        if (st.saveTimerId) flushSave(false);
        else {
          st.text = textarea.value;
          if (m) m.userResponse = st.text;
        }
        st.showingModel = true;
        st.modelAnswerRevealed = true;
        st.revealCount = (st.revealCount || 0) + 1;
        if (m) {
          m.modelAnswerRevealed = true;
          m.revealCount = st.revealCount;
        }
        ctx.notifyProgressChanged?.();
        syncModelViewMode(false);
    syncAttachmentsUi();
      } else {
        st.showingModel = false;
        syncModelViewMode(true);
      }
    });

    syncModelViewMode(false);
    syncAttachmentsUi();

    // 4-tier self-rating row
    const tierBtns = FOUR_TIER_DEFS.map(def => {
      const b = mk('button', 'mby-rate-btn', null, [
        mk('span', 'mby-rate-head', null, [mk('span', null, def.label), mk('kbd', 'mby-rate-key', def.shortcut)]),
        mk('span', 'mby-rate-hint', def.hint)
      ]);
      b.type = 'button';
      b.dataset.frRating = def.key;
      return { def, btn: b };
    });

    const syncRatingButtons = (r) => {
      tierBtns.forEach(({ def, btn }) => {
        btn.classList.toggle(def.activeCls, r === def.key);
      });
    };

    const createRetry = MBY.helpers.createRetryBtn || ((onRetry, visible, label = 'Reset', compact = true) => {
      const b = mk('button', 'mby-retry-btn' + (compact ? ' is-compact' : '') + (visible ? '' : ' hidden'), label);
      b.type = 'button';
      b.addEventListener('click', () => { if (onRetry) onRetry(); });
      return b;
    });

    const resetBtn = createRetry(() => {
      st.rating = null;
      if (m) {
        m.flashcardRating = null;
        m.ratingSource = null;
      }
      syncRatingButtons(null);
      resetBtn.classList.add('hidden');
      if (onRated) onRated();
      ctx.notifyProgressChanged?.();
    }, !!st.rating, 'Reset', true);

    const rate = (r) => {
      if (st.saveTimerId) flushSave(false);
      st.rating = r;
      if (m) {
        m.userResponse = st.text;
        m.userResponseAttachments = st.attachments && st.attachments.length > 0 ? st.attachments.slice() : null;
        m.flashcardRating = r;
        m.ratingSource = 'self';
      }
      syncRatingButtons(r);
      resetBtn.classList.remove('hidden');
      if (onRated) onRated();
      ctx.notifyProgressChanged?.();
    };

    st.rateFn = rate;
    syncRatingButtons(st.rating);
    tierBtns.forEach(({ def, btn }) => btn.addEventListener('click', () => rate(def.key)));

    const ratingRow = mk('div', 'mby-fr-rating-row', null, [...tierBtns.map(x => x.btn), resetBtn]);
    answerCard.appendChild(mk('div', 'mby-fr-answer-body', null, [answerHeader, editorStage, ratingRow]));

    stack.appendChild(questionCard);
    stack.appendChild(answerCard);
    return stack;
  }

  MBY.registerQuestion('free-recall', {
    label: 'Free Recall',
    graded: false,
    render: buildFreeRecallCard,
    search: (q, parts, ctx) => {
      const fr = q.specData;
      if (!fr) return;
      parts.push(ctx.htmlToPlainText(fr.promptHtml));
      parts.push(ctx.htmlToPlainText(fr.modelAnswerHtml));
      (fr.keyPointsHtml || []).forEach(kp => parts.push(ctx.htmlToPlainText(kp)));
      if (fr.explanationHtml) parts.push(ctx.htmlToPlainText(fr.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData ? ctx.htmlToPlainText(q.specData.promptHtml) : ''),
    hasPendingAnswer: q => {
      const st = freeRecallStateMap.get(q.id);
      return !!(st && (st.rating || (st.text && st.text.trim().length > 0)));
    },
    summarizeAnswer: (q, ctx) => ({
      answer: q.specData ? ctx.htmlToPlainText(q.specData.modelAnswerHtml) : '',
      explanationHtml: q.specData?.explanationHtml || ''
    }),
    classifyTier: classifyFreeRecallTier,
    initTelemetry: (_slide, metric) => {
      metric.flashcardRating = null;
      metric.userResponse = null;
      metric.userResponseAttachments = null;
      metric.modelAnswerRevealed = false;
      metric.revealCount = 0;
      metric.ratingSource = null;
    },
    resetTelemetry: metric => {
      metric.flashcardRating = null;
      metric.userResponse = null;
      metric.userResponseAttachments = null;
      metric.modelAnswerRevealed = false;
      metric.revealCount = 0;
      metric.ratingSource = null;
    },
    isWeak: metric => classifyFreeRecallTier(metric) === 'again',
    formatReportDetails: metric => {
      const rating = metric.flashcardRating || 'unrated';
      const reveals = metric.revealCount || 0;
      const chars = metric.userResponse ? String(metric.userResponse).trim().length : 0;
      return 'Rating: ' + rating + ', Reveals: ' + reveals + ', Response: ' + chars + ' chars';
    },
    getSummaryStatus: metric => {
      const r = String(metric.flashcardRating || '').toLowerCase();
      if (r === 'easy') return { text: 'Easy', cls: 'accent', boxCls: 'correct' };
      if (r === 'good') return { text: 'Good', cls: 'ok', boxCls: 'correct' };
      if (r === 'hard') return { text: 'Hard', cls: 'warn', boxCls: 'answered' };
      if (r === 'again') return { text: 'Again', cls: 'bad', boxCls: 'wrong' };
      if (metric.userResponse && String(metric.userResponse).trim().length > 0) {
        return { text: 'Drafted', cls: 'muted', boxCls: 'answered' };
      }
      return { text: 'Unrated', cls: 'muted', boxCls: '' };
    },
    onKeyDown: (e, leafId) => {
      if (e.metaKey || e.ctrlKey || e.altKey) return false;
      const st = freeRecallStateMap.get(leafId);
      if (!st || !st.rateFn) return false;
      if (e.key === '1') { e.preventDefault(); st.rateFn('again'); return true; }
      if (e.key === '2') { e.preventDefault(); st.rateFn('hard'); return true; }
      if (e.key === '3') { e.preventDefault(); st.rateFn('good'); return true; }
      if (e.key === '4') { e.preventDefault(); st.rateFn('easy'); return true; }
      return false;
    },
    progressBucket: 'answersBySlideId',
    serializeProgress: () => {
      const out = {};
      freeRecallStateMap.forEach((st, id) => {
        if (!st.text && !st.rating && !st.modelAnswerRevealed) return;
        out[id] = {
          kind: 'free-recall',
          text: st.text || '',
          rating: st.rating || null,
          modelAnswerRevealed: Boolean(st.modelAnswerRevealed),
          revealCount: st.revealCount || 0
        };
      });
      return out;
    },
    restoreProgress: (savedEntries, ctx) => {
      if (!savedEntries || typeof savedEntries !== 'object') return;
      Object.entries(savedEntries).forEach(([id, entry]) => {
        if (!entry || entry.kind !== 'free-recall') return;
        freeRecallStateMap.set(id, {
          text: typeof entry.text === 'string' ? entry.text : '',
          selectionStart: 0,
          selectionEnd: 0,
          scrollTop: 0,
          showingModel: false,
          collapsed: false,
          rating: entry.rating || null,
          revealCount: Number(entry.revealCount || 0),
          modelAnswerRevealed: Boolean(entry.modelAnswerRevealed),
          saveTimerId: null,
          rateFn: null
        });
        const m = ctx?.metricById?.get(id);
        if (m) {
          m.userResponse = typeof entry.text === 'string' ? entry.text : null;
          m.flashcardRating = entry.rating || null;
          m.modelAnswerRevealed = Boolean(entry.modelAnswerRevealed);
          m.revealCount = Number(entry.revealCount || 0);
          m.ratingSource = entry.rating ? 'self' : null;
        }
      });
    },
    resetState: () => {
      freeRecallStateMap.forEach(st => { if (st.saveTimerId) clearTimeout(st.saveTimerId); });
      freeRecallStateMap.clear();
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
