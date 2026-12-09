(function (MBY) {
  const linkCardCache = new Map();
  const inSessionArticleIndex = new Map();
  const inSessionArticleExcerptCache = new Map();
  const externalSessionPreviewCache = new Map();
  const loadedPreviewDirs = new Set();
  let activePopoverAnchor = null, popoverHideTimer = null;

  function getArticlePreview(target, ctx) {
    const key = String(target || '').toLowerCase();
    if (inSessionArticleExcerptCache.has(key)) return inSessionArticleExcerptCache.get(key);
    const meta = inSessionArticleIndex.get(key);
    if (!meta) return null;
    const plain = ctx?.htmlToPlainText || (h => String(h || ''));
    const s = meta.slide;
    const parts = [];
    (s.articleBlocks || []).forEach(b => {
      if (b.title) parts.push(b.title);
      if (b.textHtml) parts.push(plain(b.textHtml));
      if (b.table) {
        if (b.table.title) parts.push(b.table.title);
        (b.table.headersHtml || []).forEach(h => parts.push(plain(h)));
        (b.table.rowsHtml || []).forEach(r => r.forEach(c => parts.push(plain(c))));
      }
      if (b.diagramExplore) {
        if (b.diagramExplore.title) parts.push(b.diagramExplore.title);
        (b.diagramExplore.hotspots || []).forEach(hs => parts.push(hs.label + ': ' + plain(hs.noteHtml)));
      }
      if (b.reveal) {
        if (b.reveal.title) parts.push(b.reveal.title);
        (b.reveal.steps || []).forEach(st => parts.push(plain(st.headingHtml) + ' ' + plain(st.bodyHtml)));
      }
    });
    const rawExcerpt = parts.join(' ').replace(/\s+/g, ' ').trim();
    const excerpt = rawExcerpt.length > 520 ? (rawExcerpt.slice(0, 519).trimEnd() + '…') : rawExcerpt;
    const entry = { slideIdx: meta.slideIdx, title: meta.title, excerpt };
    inSessionArticleExcerptCache.set(key, entry);
    return entry;
  }

  window.__mbyRegisterSessionPreview = function(payload) {
    if (!payload || !payload.sessionId) return;
    externalSessionPreviewCache.set(payload.sessionId, payload);
  };

  function findArticleSlideIndex(slides, target) {
    if (!target || !Array.isArray(slides)) return -1;
    const t = String(target).trim().toLowerCase();
    for (let i = 0; i < slides.length; i++) {
      const s = slides[i];
      if (s.kind !== 'article') continue;
      if (s.id && s.id.toLowerCase() === t) return i;
      if (s.refKey && s.refKey.toLowerCase() === t) return i;
      if (`c${s.componentIndex || (i + 1)}` === t) return i;
    }
    return -1;
  }

  function hideLinkPopoverImmediate() {
    if (popoverHideTimer) { clearTimeout(popoverHideTimer); popoverHideTimer = null; }
    activePopoverAnchor = null;
    const pop = document.getElementById('linkPreviewPopover');
    if (pop) pop.classList.add('hidden');
  }

  function scheduleHideLinkPopover() {
    if (popoverHideTimer) clearTimeout(popoverHideTimer);
    popoverHideTimer = setTimeout(hideLinkPopoverImmediate, 160);
  }

  function positionLinkPopover(pop, anchor) {
    if (!pop || !anchor) return;
    const r = anchor.getBoundingClientRect();
    const pw = Math.min(370, window.innerWidth - 24);
    const ph = Math.max(120, pop.offsetHeight || 200);
    const left = Math.max(12, Math.min(r.left, window.innerWidth - pw - 12));
    let top = r.bottom + 8;
    if (top + ph > window.innerHeight - 12 && r.top - ph - 8 > 12) {
      top = r.top - ph - 8;
    }
    pop.style.left = left + 'px';
    pop.style.top = Math.max(12, top) + 'px';
  }

  function showLinkPopover(anchor, ctx) {
    const pop = document.getElementById('linkPreviewPopover');
    if (!pop || !anchor) return;
    if (popoverHideTimer) { clearTimeout(popoverHideTimer); popoverHideTimer = null; }
    activePopoverAnchor = anchor;
    const kind = anchor.dataset.mbyKind;
    const target = anchor.dataset.mbyTarget || '';
    const sub = anchor.dataset.mbySub || '';
    pop.innerHTML = '';

    const head = mk('div', 'mby-link-popover-head');
    if (kind === 'card') {
      const card = linkCardCache.get(target.toLowerCase());
      head.appendChild(mk('span', 'mby-link-popover-badge', 'Reference Card'));
      pop.appendChild(head);
      pop.appendChild(mk('div', 'mby-link-popover-title', card?.title || anchor.textContent || target));
      if (card?.imagePath) {
        const img = mk('img', 'mby-link-popover-img');
        img.src = card.imagePath;
        img.alt = card.title || anchor.textContent || 'Reference image';
        img.addEventListener('click', () => MBY.helpers.openZoomLightbox?.(card.imagePath, card.title || img.alt));
        pop.appendChild(img);
      }
      if (card?.textHtml) {
        const bodyEl = mk('div', 'mby-link-popover-body');
        bodyEl.innerHTML = card.textHtml;
        ctx?.renderMathIn?.(bodyEl);
        pop.appendChild(bodyEl);
      }
    } else if (kind === 'article') {
      const art = getArticlePreview(target, ctx);
      head.appendChild(mk('span', 'mby-link-popover-badge', 'Article Preview'));
      pop.appendChild(head);
      pop.appendChild(mk('div', 'mby-link-popover-title', art?.title || anchor.textContent || target));
      const ex = mk('div', 'mby-link-popover-excerpt', art?.excerpt || 'In-session article reference.');
      pop.appendChild(ex);
      pop.appendChild(mk('div', 'mby-link-popover-footer', null, [mk('span', null, 'Click link to open article in deck')]));
    } else if (kind === 'session') {
      const ext = externalSessionPreviewCache.get(target);
      head.appendChild(mk('span', 'mby-link-popover-badge', 'External Session'));
      pop.appendChild(head);
      let previewTitle = ext?.title || (anchor.textContent || target);
      let previewText = ext?.description || 'Cross-session study reference. Preview loads automatically once the target session is built.';
      if (ext && sub) {
        const subLower = sub.toLowerCase();
        const matchedArt = (ext.articles || []).find(a =>
          (a.refKey && a.refKey.toLowerCase() === subLower) ||
          (a.id && a.id.toLowerCase() === subLower) ||
          `c${a.index}` === subLower);
        if (matchedArt) {
          previewTitle = `${ext.title} — ${matchedArt.title}`;
          previewText = matchedArt.excerpt || previewText;
        }
      } else if (ext && !previewText && ext.articles?.length) {
        previewText = ext.articles.map(a => a.title + (a.excerpt ? ': ' + a.excerpt : '')).join(' • ');
      }
      pop.appendChild(mk('div', 'mby-link-popover-title', previewTitle));
      pop.appendChild(mk('div', 'mby-link-popover-excerpt', previewText));
      pop.appendChild(mk('div', 'mby-link-popover-footer', null, [mk('span', null, ext ? 'Click link to open session' : 'Target session link ready (not yet built)')]));
    }

    pop.classList.remove('hidden');
    requestAnimationFrame(() => positionLinkPopover(pop, anchor));
  }

  function initLinks(ctx) {
    const data = ctx?.DATA || {};
    Object.values(data.linkCards || {}).forEach(c => {
      if (c && c.id) linkCardCache.set(String(c.id).toLowerCase(), c);
    });

    const previewDirs = new Set();
    const scanHtmlForPreviewDirs = html => {
      if (!html || html.indexOf('data-mby-preview-dir=') < 0) return;
      const re = /data-mby-preview-dir="([^"]+)"/g;
      let m;
      while ((m = re.exec(html)) !== null) {
        if (m[1]) previewDirs.add(m[1]);
      }
    };

    (data.slides || []).forEach((s, slideIdx) => {
      if (s.kind !== 'article') return;
      const cIdx = s.componentIndex || (slideIdx + 1);
      const entry = { slideIdx, slide: s, title: s.title || `Article ${cIdx}` };
      if (s.id) inSessionArticleIndex.set(String(s.id).toLowerCase(), entry);
      if (s.refKey) inSessionArticleIndex.set(String(s.refKey).toLowerCase(), entry);
      inSessionArticleIndex.set(`c${cIdx}`, entry);
      (s.articleBlocks || []).forEach(b => {
        scanHtmlForPreviewDirs(b.textHtml);
        scanHtmlForPreviewDirs(b.captionHtml);
        scanHtmlForPreviewDirs(b.titleHtml);
        if (b.table) {
          (b.table.headersHtml || []).forEach(scanHtmlForPreviewDirs);
          (b.table.rowsHtml || []).forEach(r => r.forEach(scanHtmlForPreviewDirs));
          scanHtmlForPreviewDirs(b.table.captionHtml);
          scanHtmlForPreviewDirs(b.table.footnoteHtml);
        }
        if (b.diagramExplore) {
          (b.diagramExplore.hotspots || []).forEach(hs => scanHtmlForPreviewDirs(hs.noteHtml));
        }
        if (b.reveal) {
          (b.reveal.steps || []).forEach(st => { scanHtmlForPreviewDirs(st.headingHtml); scanHtmlForPreviewDirs(st.bodyHtml); });
        }
      });
    });

    Object.entries(data.externalPreviews || {}).forEach(([sid, payload]) => {
      if (payload) externalSessionPreviewCache.set(sid, payload);
    });

    previewDirs.forEach(dir => {
      if (!dir || loadedPreviewDirs.has(dir)) return;
      loadedPreviewDirs.add(dir);
      const sc = document.createElement('script');
      sc.async = true;
      sc.src = dir.replace(/\/+$/, '') + '/preview-index.js';
      sc.onerror = () => {};
      document.head.appendChild(sc);
    });

    document.addEventListener('mouseover', e => {
      const link = e.target?.closest?.('.mby-native-link');
      if (link) { showLinkPopover(link, ctx); return; }
      const pop = document.getElementById('linkPreviewPopover');
      if (pop && pop.contains(e.target) && popoverHideTimer) {
        clearTimeout(popoverHideTimer);
        popoverHideTimer = null;
      }
    });
    document.addEventListener('mouseout', e => {
      const link = e.target?.closest?.('.mby-native-link');
      const pop = document.getElementById('linkPreviewPopover');
      const inPop = pop && pop.contains(e.target);
      if ((link || inPop) && !e.relatedTarget?.closest?.('.mby-native-link') && !pop?.contains(e.relatedTarget)) {
        scheduleHideLinkPopover();
      }
    });
    document.addEventListener('focusin', e => {
      const link = e.target?.closest?.('.mby-native-link');
      if (link) showLinkPopover(link, ctx);
    });
    document.addEventListener('focusout', e => {
      const pop = document.getElementById('linkPreviewPopover');
      if (activePopoverAnchor && !pop?.contains(e.relatedTarget) && !e.relatedTarget?.closest?.('.mby-native-link')) {
        scheduleHideLinkPopover();
      }
    });
    document.addEventListener('click', e => {
      const link = e.target?.closest?.('.mby-native-link');
      if (!link) return;
      const kind = link.dataset.mbyKind;
      if (kind === 'card') {
        e.preventDefault();
        showLinkPopover(link, ctx);
      } else if (kind === 'article') {
        e.preventDefault();
        const idx = findArticleSlideIndex(data.slides, link.dataset.mbyTarget || '');
        hideLinkPopoverImmediate();
        if (idx >= 0) ctx?.goToSlide?.(idx);
      }
    });
  }

  function applyInitialArticleHashRoute(ctx) {
    const hash = window.location.hash || '';
    const m = hash.match(/article=([^&]+)/i);
    if (!m) return;
    let target = m[1];
    try { target = decodeURIComponent(target); } catch {}
    const idx = findArticleSlideIndex(ctx?.DATA?.slides, target);
    if (idx >= 0) {
      ctx?.greetingScreen?.classList.add('hidden');
      ctx?.playerTopbar?.classList.remove('hidden');
      ctx?.playerViewport?.classList.remove('hidden');
      ctx?.playerControls?.classList.remove('hidden');
      ctx?.setSessionStarted?.();
      ctx?.goToSlide?.(idx);
    }
  }

  MBY.helpers.initLinks = initLinks;
  MBY.helpers.hideLinkPopover = hideLinkPopoverImmediate;
  MBY.helpers.isLinkPopoverOpen = () => {
    const pop = document.getElementById('linkPreviewPopover');
    return !!(pop && !pop.classList.contains('hidden'));
  };
  MBY.helpers.applyInitialArticleHashRoute = applyInitialArticleHashRoute;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
