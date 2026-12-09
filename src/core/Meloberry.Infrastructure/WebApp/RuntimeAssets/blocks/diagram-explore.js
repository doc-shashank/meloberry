(function (MBY) {
  function buildDiagramExploreBlock(b, ctx) {
    const diag = b.diagramExplore;
    const wrap = mk('div', 'mby-diagram-wrap');
    wrap.dataset.blockId = b.id;
    if (!diag) return wrap;

    const hotspots = diag.hotspots || [];
    let activeIdx = 0;
    let showAll = false;

    const head = mk('div', 'mby-diagram-head');
    if (diag.titleHtml || diag.title) {
      const tEl = mk('div', 'mby-diagram-title');
      if (diag.titleHtml) { tEl.innerHTML = diag.titleHtml; ctx.renderMathIn(tEl); }
      else tEl.textContent = diag.title;
      head.appendChild(tEl);
    }
    const nav = mk('div', 'mby-diagram-nav');
    const prevSpotBtn = mk('button', 'mby-retry-btn is-compact', 'Prev'); prevSpotBtn.type = 'button';
    const nextSpotBtn = mk('button', 'mby-retry-btn is-compact', 'Next'); nextSpotBtn.type = 'button';
    const showAllBtn = mk('button', 'mby-retry-btn is-compact', 'Show All'); showAllBtn.type = 'button';
    const zoomBtn = mk('button', 'mby-retry-btn is-compact', 'Zoom'); zoomBtn.type = 'button';
    zoomBtn.addEventListener('click', () => ctx.openZoomLightbox(diag.imagePath, diag.alt || diag.title || 'Diagram'));
    nav.appendChild(prevSpotBtn); nav.appendChild(nextSpotBtn); nav.appendChild(showAllBtn); nav.appendChild(zoomBtn);
    head.appendChild(nav);
    wrap.appendChild(head);

    const stage = mk('div', 'mby-diagram-stage');
    const img = mk('img', 'mby-diagram-img');
    img.decoding = 'async';
    img.loading = 'lazy';
    img.src = diag.imagePath;
    if (diag.alt) img.alt = diag.alt;
    stage.appendChild(img);

    const spotBtns = hotspots.map((hs, idx) => {
      const pin = mk('button', 'mby-diagram-hotspot');
      pin.type = 'button';
      pin.title = hs.label;
      pin.style.left = (hs.x * 100).toFixed(4) + '%';
      pin.style.top = (hs.y * 100).toFixed(4) + '%';
      pin.style.width = (hs.w * 100).toFixed(4) + '%';
      pin.style.height = (hs.h * 100).toFixed(4) + '%';
      pin.appendChild(mk('span', 'mby-diagram-pin', String(idx + 1)));
      pin.addEventListener('click', () => { activeIdx = idx; showAll = false; syncView(); });
      stage.appendChild(pin);
      return pin;
    });
    wrap.appendChild(stage);

    if (diag.captionHtml) {
      const cap = mk('div', 'mby-figcaption');
      cap.innerHTML = diag.captionHtml;
      ctx.renderMathIn(cap);
      wrap.appendChild(cap);
    }

    const cardHost = mk('div');
    wrap.appendChild(cardHost);

    function syncView() {
      spotBtns.forEach((btn, idx) => btn.classList.toggle('active', !showAll && idx === activeIdx));
      showAllBtn.textContent = showAll ? 'Active Only' : 'Show All';
      cardHost.innerHTML = '';
      if (hotspots.length === 0) return;

      if (showAll) {
        const list = mk('div', 'mby-diagram-all-list');
        hotspots.forEach((hs, idx) => {
          const c = mk('div', 'mby-diagram-card');
          c.appendChild(mk('div', 'mby-diagram-card-title', `${idx + 1}. ${hs.label}`));
          const body = mk('div', 'mby-diagram-card-body');
          body.innerHTML = hs.noteHtml || '';
          ctx.renderMathIn(body);
          c.appendChild(body);
          list.appendChild(c);
        });
        cardHost.appendChild(list);
      } else {
        const hs = hotspots[Math.max(0, Math.min(activeIdx, hotspots.length - 1))];
        const c = mk('div', 'mby-diagram-card');
        c.appendChild(mk('div', 'mby-diagram-card-title', `${activeIdx + 1} / ${hotspots.length} • ${hs.label}`));
        const body = mk('div', 'mby-diagram-card-body');
        body.innerHTML = hs.noteHtml || '';
        ctx.renderMathIn(body);
        c.appendChild(body);
        cardHost.appendChild(c);
      }
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    prevSpotBtn.addEventListener('click', () => { if (hotspots.length) { showAll = false; activeIdx = (activeIdx - 1 + hotspots.length) % hotspots.length; syncView(); } });
    nextSpotBtn.addEventListener('click', () => { if (hotspots.length) { showAll = false; activeIdx = (activeIdx + 1) % hotspots.length; syncView(); } });
    showAllBtn.addEventListener('click', () => { showAll = !showAll; syncView(); });
    syncView();
    return wrap;
  }

  MBY.blocks['diagram-explore'] = buildDiagramExploreBlock;
  MBY.blockSearch['diagram-explore'] = (b, parts, ctx) => {
    if (!b.diagramExplore) return;
    if (b.diagramExplore.title) parts.push(b.diagramExplore.title);
    (b.diagramExplore.hotspots || []).forEach(hs => parts.push(hs.label + ' ' + ctx.htmlToPlainText(hs.noteHtml)));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
