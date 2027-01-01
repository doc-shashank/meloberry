(function (MBY) {
  const TABLE_EYE_SVG = '<svg class="mby-th-eye-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><use href="#mby-ico-eye"/></svg>';
  const TABLE_EYE_OFF_SVG = '<svg class="mby-th-eye-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><use href="#mby-ico-eye-off"/></svg>';

  function buildNativeTableBlock(b, ctx) {
    const t = b.specData;
    if (!t) return null;
    const wrap = mk('div', 'mby-native-table' + (t.stickyFirstCol ? ' mby-sticky-col' : ''));
    wrap.dataset.blockId = b.id;

    const hiddenCols = new Set();
    const hideableSet = new Set(t.hideableCols || []);
    const tdByCol = new Map();

    if (t.titleHtml) {
      const toolbar = mk('div', 'mby-table-toolbar');
      const titleEl = mk('div', 'mby-table-title');
      titleEl.innerHTML = t.titleHtml;
      ctx.renderMathIn(titleEl);
      toolbar.appendChild(titleEl);
      wrap.appendChild(toolbar);
    }

    const scroll = mk('div', 'mby-table-scroll');
    const tableEl = mk('table');
    const thead = mk('thead');
    const headTr = mk('tr');
    (t.headersHtml || []).forEach((hHtml, idx) => {
      const colNum = idx + 1;
      const th = mk('th');
      if (t.alignments?.[idx]) th.style.textAlign = t.alignments[idx];
      if (hideableSet.has(colNum)) {
        th.classList.add('mby-th-hideable');
        th.tabIndex = 0;
        th.setAttribute('role', 'button');
        th.setAttribute('aria-pressed', 'false');
        th.title = 'Click to hide or show column';
        const inner = mk('span', 'mby-th-hideable-inner');
        const lbl = mk('span');
        lbl.innerHTML = hHtml;
        ctx.renderMathIn(lbl);
        const eyeWrap = mk('span');
        eyeWrap.innerHTML = TABLE_EYE_SVG;
        inner.appendChild(lbl);
        inner.appendChild(eyeWrap);
        th.appendChild(inner);
        const toggleColumn = () => {
          const isHidden = hiddenCols.has(colNum);
          if (isHidden) hiddenCols.delete(colNum); else hiddenCols.add(colNum);
          const nowHidden = hiddenCols.has(colNum);
          th.classList.toggle('is-col-hidden', nowHidden);
          th.setAttribute('aria-pressed', nowHidden ? 'true' : 'false');
          eyeWrap.innerHTML = nowHidden ? TABLE_EYE_OFF_SVG : TABLE_EYE_SVG;
          (tdByCol.get(colNum) || []).forEach(td => {
            td.classList.toggle('mby-cell-masked', nowHidden);
            td.classList.remove('peek');
          });
        };
        th.addEventListener('click', toggleColumn);
        th.addEventListener('keydown', e => {
          if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            toggleColumn();
          }
        });
      } else {
        th.innerHTML = hHtml;
        ctx.renderMathIn(th);
      }
      headTr.appendChild(th);
    });
    thead.appendChild(headTr);
    tableEl.appendChild(thead);

    const tbody = mk('tbody');
    (t.rowsHtml || []).forEach(row => {
      const tr = mk('tr');
      row.forEach((cellHtml, idx) => {
        const colNum = idx + 1;
        const td = mk('td');
        if (t.alignments?.[idx]) td.style.textAlign = t.alignments[idx];
        const inner = mk('div', 'mby-cell-inner');
        inner.innerHTML = cellHtml;
        ctx.renderMathIn(inner);
        td.appendChild(inner);
        if (hideableSet.has(colNum)) {
          if (!tdByCol.has(colNum)) tdByCol.set(colNum, []);
          tdByCol.get(colNum).push(td);
          td.addEventListener('click', () => { if (td.classList.contains('mby-cell-masked')) td.classList.toggle('peek'); });
        }
        tr.appendChild(td);
      });
      tbody.appendChild(tr);
    });
    tableEl.appendChild(tbody);
    scroll.appendChild(tableEl);
    wrap.appendChild(scroll);

    if (t.captionHtml) {
      const cap = mk('div', 'mby-table-caption');
      cap.innerHTML = t.captionHtml;
      ctx.renderMathIn(cap);
      wrap.appendChild(cap);
    }
    if (t.footnoteHtml) {
      const fn = mk('div', 'mby-table-footnote');
      fn.innerHTML = t.footnoteHtml;
      ctx.renderMathIn(fn);
      wrap.appendChild(fn);
    }
    return wrap;
  }

  MBY.registerBlock('table', {
    label: 'Table',
    badge: 'TABLE',
    render: buildNativeTableBlock,
    getTitle: b => b.title || b.specData?.title || '',
    search: (b, parts, ctx) => {
      const t = b.specData;
      if (!t) return;
      if (t.titleHtml) parts.push(ctx.htmlToPlainText(t.titleHtml));
      (t.headersHtml || []).forEach(h => parts.push(ctx.htmlToPlainText(h)));
      (t.rowsHtml || []).forEach(r => r.forEach(c => parts.push(ctx.htmlToPlainText(c))));
      if (t.captionHtml) parts.push(ctx.htmlToPlainText(t.captionHtml));
      if (t.footnoteHtml) parts.push(ctx.htmlToPlainText(t.footnoteHtml));
    },
    scanHtml: (b, scan) => {
      const t = b.specData;
      if (!t) return;
      (t.headersHtml || []).forEach(scan);
      (t.rowsHtml || []).forEach(r => r.forEach(scan));
      scan(t.captionHtml);
      scan(t.footnoteHtml);
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
