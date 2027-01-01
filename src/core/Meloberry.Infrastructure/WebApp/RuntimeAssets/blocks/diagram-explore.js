(function (MBY) {
  function buildDiagramExploreBlock(b, ctx) {
    const diag = b.specData;
    const wrap = mk('div', 'mby-diagram-wrap');
    wrap.dataset.blockId = b.id;
    if (!diag) return wrap;

    const hotspots = diag.hotspots || [];
    let activeIdx = 0;
    let showAll = false;

    const head = mk('div', 'mby-diagram-head');
    if (diag.titleHtml) {
      const tEl = mk('div', 'mby-diagram-title');
      tEl.innerHTML = diag.titleHtml;
      ctx.renderMathIn(tEl);
      head.appendChild(tEl);
    }
    const nav = mk('div', 'mby-diagram-nav');
    const prevSpotBtn = mk('button', 'mby-retry-btn is-compact', 'Prev'); prevSpotBtn.type = 'button';
    const nextSpotBtn = mk('button', 'mby-retry-btn is-compact', 'Next'); nextSpotBtn.type = 'button';
    const showAllBtn = mk('button', 'mby-retry-btn is-compact', 'Show All'); showAllBtn.type = 'button';
    const zoomBtn = mk('button', 'mby-retry-btn is-compact', 'Zoom'); zoomBtn.type = 'button';
    zoomBtn.addEventListener('click', () => ctx.openZoomLightbox(diag.imagePath, diag.alt || (diag.titleHtml ? ctx.htmlToPlainText(diag.titleHtml) : 'Diagram')));
    nav.appendChild(prevSpotBtn); nav.appendChild(nextSpotBtn); nav.appendChild(showAllBtn); nav.appendChild(zoomBtn);
    head.appendChild(nav);
    wrap.appendChild(head);

    const stage = mk('div', 'mby-diagram-stage mby-callout-stage');
    const frame = mk('div', 'mby-callout-frame');
    const img = mk('img', 'mby-diagram-img');
    img.decoding = 'async';
    img.loading = 'lazy';
    img.src = diag.imagePath;
    if (diag.alt) img.alt = diag.alt;
    frame.appendChild(img);
    stage.appendChild(frame);

    let callout = null;
    const bindHotspotEvents = (el, idx) => {
      el.addEventListener('click', () => { activeIdx = idx; showAll = false; syncView(); });
      el.addEventListener('mouseenter', () => callout?.setSlotState(idx, { hover: true }));
      el.addEventListener('mouseleave', () => callout?.setSlotState(idx, { hover: false }));
    };

    const overlayItems = hotspots.map((hs, idx) => {
      const rects = MBY.helpers.effectiveRectsOf(hs);
      const rectEls = rects.map(r => {
        const pin = mk('button', 'mby-diagram-hotspot');
        pin.type = 'button';
        pin.title = hs.label;
        pin.setAttribute('aria-label', `${idx + 1}. ${hs.label}`);
        pin.style.left = (r[0] * 100).toFixed(4) + '%';
        pin.style.top = (r[1] * 100).toFixed(4) + '%';
        pin.style.width = (r[2] * 100).toFixed(4) + '%';
        pin.style.height = (r[3] * 100).toFixed(4) + '%';
        bindHotspotEvents(pin, idx);
        frame.appendChild(pin);
        return pin;
      });
      const badgeEl = mk('button', 'mby-callout-badge', String(idx + 1));
      badgeEl.type = 'button';
      badgeEl.title = hs.label;
      badgeEl.setAttribute('aria-label', `${idx + 1}. ${hs.label}`);
      bindHotspotEvents(badgeEl, idx);
      stage.appendChild(badgeEl);
      return { id: idx, rects, rectEls, badgeEl };
    });
    callout = MBY.helpers.createCalloutOverlay(stage, frame, img, overlayItems, { avoidRects: diag.avoidRects || [] });
    wrap.appendChild(stage);

    if (diag.captionHtml) {
      const cap = mk('div', 'mby-figcaption');
      cap.innerHTML = diag.captionHtml;
      ctx.renderMathIn(cap);
      wrap.appendChild(cap);
    }

    const cardHost = mk('div', 'mby-diagram-card-host');
    wrap.appendChild(cardHost);

    function syncView(animate = true) {
      hotspots.forEach((_, idx) => callout.setSlotState(idx, { active: !showAll && idx === activeIdx }));
      showAllBtn.textContent = showAll ? 'Active Only' : 'Show All';
      const doRender = () => {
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
      };
      if (animate && typeof animateLayoutHeights === 'function') {
        animateLayoutHeights(cardHost, doRender, { durationMs: 240, onDone: () => requestAnimationFrame(ctx.updateScrollDownHint) });
      } else {
        doRender();
      }
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    prevSpotBtn.addEventListener('click', () => { if (hotspots.length) { showAll = false; activeIdx = (activeIdx - 1 + hotspots.length) % hotspots.length; syncView(true); } });
    nextSpotBtn.addEventListener('click', () => { if (hotspots.length) { showAll = false; activeIdx = (activeIdx + 1) % hotspots.length; syncView(true); } });
    showAllBtn.addEventListener('click', () => { showAll = !showAll; syncView(true); });
    syncView(false);
    return wrap;
  }

  MBY.registerBlock('diagram-explore', {
    label: 'Diagram Explore',
    badge: 'DIAGRAM',
    render: buildDiagramExploreBlock,
    getTitle: b => b.title || b.specData?.title || '',
    search: (b, parts, ctx) => {
      const diag = b.specData;
      if (!diag) return;
      if (diag.titleHtml) parts.push(ctx.htmlToPlainText(diag.titleHtml));
      (diag.hotspots || []).forEach(hs => parts.push(hs.label + ': ' + ctx.htmlToPlainText(hs.noteHtml)));
    },
    scanHtml: (b, scan) => {
      const diag = b.specData;
      if (!diag) return;
      (diag.hotspots || []).forEach(hs => scan(hs.noteHtml));
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
