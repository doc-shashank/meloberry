(function (MBY) {
  const SEARCH_FILTERS = [
    { id: 'all', label: 'All' },
    { id: 'article', label: 'Articles' },
    { id: 'question', label: 'Questions' },
    { id: 'unanswered', label: 'Unanswered' },
    { id: 'weak', label: 'Needs Review' }
  ];

  let _ctx = null;
  let _searchIndexCache = null;
  let _miniSearchCache = null;
  let _searchEntryById = null;
  let activeSearchIdx = 0;
  let activeSearchFilter = 'all';
  let currentSearchMatches = [];

  const getEls = () => ({
    searchModal: document.getElementById('searchModal'),
    searchInput: document.getElementById('searchInput'),
    searchClearBtn: document.getElementById('searchClearBtn'),
    searchFiltersEl: document.getElementById('searchFilters'),
    searchResultsEl: document.getElementById('searchResults'),
    searchMetaEl: document.getElementById('searchMeta'),
    topbarSearchBtn: document.getElementById('topbarSearchBtn'),
    searchCloseBtn: document.getElementById('searchCloseBtn')
  });

  function getSearchIndex() {
    if (_searchIndexCache) return _searchIndexCache;
    const ctx = _ctx;
    const slides = ctx?.DATA?.slides || [];
    const htmlToPlainText = ctx?.htmlToPlainText || (h => String(h || ''));
    const getComponentDisplayName = ctx?.getComponentDisplayName || (s => s?.title || '');
    const getHumanKindLabel = ctx?.getHumanKindLabel || (k => String(k || 'Item'));
    const entries = [];

    const collectQuestionSearchText = (q, parts) => {
      MBY.search[q.kind]?.(q, parts, ctx);
    };

    slides.forEach((slide, slideIdx) => {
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
            const blockSpec = MBY.blockSpecs?.[b.kind];
            const badge = blockSpec?.badge || (b.kind === 'image' ? 'FIGURE' : 'ARTICLE');
            const blockTitle = blockSpec?.getTitle?.(b) || b.title || slideName;
            entries.push({
              id: entries.length,
              slideIdx, qIdx: null, blockId: b.id, leafId: slide.id, kind: 'article', badge,
              componentTitle: slideName, title: blockTitle,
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

  function getEntryStatus(item) {
    const m = _ctx?.metricById?.get(item.leafId);
    if (!m) return { key: 'unanswered', text: '', cls: '' };
    if (item.kind === 'article') {
      return m.visitedCount > 0 ? { key: 'viewed', text: 'Viewed', cls: 'ok' } : { key: 'unanswered', text: 'Unread', cls: '' };
    }
    const spec = MBY.questionSpecs?.[m.kind];
    if (spec?.getSearchStatus) return spec.getSearchStatus(m);
    if (m.isCorrect === true) return _ctx?.isSlideWeak?.(m) ? { key: 'weak', text: 'Flagged', cls: 'bad' } : { key: 'correct', text: 'Correct', cls: 'ok' };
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
    const { searchFiltersEl, searchInput } = getEls();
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

  function renderSessionOutline(items, searchResultsEl) {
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
    const { searchModal, searchInput, searchClearBtn, searchResultsEl, searchMetaEl } = getEls();
    if (!searchResultsEl) return;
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
    const doRenderResults = () => {
      searchResultsEl.innerHTML = '';
      if (currentSearchMatches.length === 0) {
        searchResultsEl.appendChild(mk('div', 'mby-search-empty', 'No matching study blocks or questions found for this filter.'));
        return;
      }
      if (tokens.length === 0) {
        renderSessionOutline(currentSearchMatches, searchResultsEl);
        return;
      }
      currentSearchMatches.forEach((item, idx) => {
        const matchTokens = highlightTermsById?.get(item.id) || tokens;
        searchResultsEl.appendChild(buildSearchItemButton(item, idx, matchTokens));
      });
    };
    if (typeof animateLayoutHeights === 'function' && searchModal && !searchModal.classList.contains('hidden')) {
      animateLayoutHeights(searchResultsEl, doRenderResults, { durationMs: 180 });
    } else {
      doRenderResults();
    }
  }

  function openSearchModal() {
    const { searchModal, searchInput } = getEls();
    if (!searchModal) return;
    MBY.helpers.hideLinkPopover?.();
    MBY.helpers.closeReaderPopover?.();
    searchModal.classList.remove('hidden');
    activeSearchIdx = 0;
    renderSearchResults();
    requestAnimationFrame(() => { searchInput?.focus(); searchInput?.select(); });
  }

  function closeSearchModal() {
    const { searchModal } = getEls();
    if (searchModal) searchModal.classList.add('hidden');
  }

  function jumpToSearchEntry(item) {
    closeSearchModal();
    const ctx = _ctx;
    if (!ctx) return;
    ctx.ensureSessionActive?.();
    ctx.goToSlide(item.slideIdx, item.qIdx, { scrollToTop: !item.blockId });
    if (item.blockId) {
      requestAnimationFrame(() => {
        const slideEl = ctx.track?.children[item.slideIdx];
        ctx.cancelScrollAnimation?.(slideEl);
        const targetEl = slideEl?.querySelector(`[data-block-id="${CSS.escape(item.blockId)}"]`);
        if (targetEl) {
          targetEl.scrollIntoView({ behavior: 'smooth', block: 'center' });
          targetEl.classList.add('mby-search-pulse');
          setTimeout(() => targetEl.classList.remove('mby-search-pulse'), 1600);
        }
      });
    }
  }

  MBY.registerFeature('search', {
    priority: 30,
    init(ctx) {
      _ctx = ctx;
      const { topbarSearchBtn, searchCloseBtn, searchClearBtn, searchModal, searchInput } = getEls();
      topbarSearchBtn?.addEventListener('click', openSearchModal);
      searchCloseBtn?.addEventListener('click', closeSearchModal);
      searchClearBtn?.addEventListener('click', () => {
        if (searchInput) { searchInput.value = ''; searchInput.focus(); }
        activeSearchIdx = 0;
        renderSearchResults();
      });
      searchModal?.addEventListener('click', e => { if (e.target === searchModal) closeSearchModal(); });
      searchInput?.addEventListener('input', () => { activeSearchIdx = 0; renderSearchResults(); });
    },
    onKeyDown(e) {
      const { searchModal, searchResultsEl } = getEls();
      if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K')) {
        e.preventDefault();
        if (searchModal && !searchModal.classList.contains('hidden')) closeSearchModal();
        else openSearchModal();
        return true;
      }
      if (searchModal && !searchModal.classList.contains('hidden')) {
        if (e.key === 'Escape') { e.preventDefault(); closeSearchModal(); return true; }
        if (e.key === 'Tab') {
          e.preventDefault();
          const idx = SEARCH_FILTERS.findIndex(f => f.id === activeSearchFilter);
          const next = SEARCH_FILTERS[(idx + (e.shiftKey ? SEARCH_FILTERS.length - 1 : 1)) % SEARCH_FILTERS.length];
          activeSearchFilter = next.id;
          activeSearchIdx = 0;
          renderSearchResults();
          return true;
        }
        const optionEls = Array.from(searchResultsEl?.querySelectorAll('.mby-search-item') || []);
        if (e.key === 'ArrowDown' && currentSearchMatches.length > 0) {
          e.preventDefault();
          activeSearchIdx = Math.min(currentSearchMatches.length - 1, activeSearchIdx + 1);
          optionEls.forEach((el, i) => el.classList.toggle('active', i === activeSearchIdx));
          optionEls[activeSearchIdx]?.scrollIntoView({ block: 'nearest' });
          return true;
        }
        if (e.key === 'ArrowUp' && currentSearchMatches.length > 0) {
          e.preventDefault();
          activeSearchIdx = Math.max(0, activeSearchIdx - 1);
          optionEls.forEach((el, i) => el.classList.toggle('active', i === activeSearchIdx));
          optionEls[activeSearchIdx]?.scrollIntoView({ block: 'nearest' });
          return true;
        }
        if (e.key === 'Enter' && currentSearchMatches[activeSearchIdx]) {
          e.preventDefault();
          jumpToSearchEntry(currentSearchMatches[activeSearchIdx]);
          return true;
        }
        return true;
      }
      const tag = (e.target?.tagName || '').toLowerCase();
      const isTyping = tag === 'input' || tag === 'textarea' || e.target?.isContentEditable;
      if (e.key === '/' && !isTyping && !e.ctrlKey && !e.metaKey && !e.altKey) {
        e.preventDefault();
        openSearchModal();
        return true;
      }
      return false;
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
