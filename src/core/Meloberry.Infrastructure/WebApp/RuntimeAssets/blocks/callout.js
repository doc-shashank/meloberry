(function (MBY) {
  function calloutDefaultTitle(tone) {
    if (tone === 'clinical') return 'Clinical Correlation';
    if (tone === 'warning') return 'Warning';
    return 'High-Yield Pearl';
  }

  function buildCalloutBlock(b, ctx) {
    if (!b.textHtml) return null;
    const tone = b.tone || 'pearl';
    const hdr = mk('div', 'mby-callout-header');
    if (b.titleHtml) { hdr.innerHTML = b.titleHtml; ctx.renderMathIn(hdr); }
    else { hdr.textContent = calloutDefaultTitle(tone); }
    const body = mk('div', 'mby-callout-body');
    body.innerHTML = b.textHtml;
    ctx.renderMathIn(body);
    const aside = mk('aside', `mby-callout mby-callout-${tone}`, null, [hdr, body]);
    aside.setAttribute('role', 'note');
    aside.dataset.blockId = b.id;
    return aside;
  }

  MBY.registerBlock('callout', {
    label: 'Callout',
    badge: 'CALLOUT',
    render: buildCalloutBlock,
    getTitle: b => b.title || '',
    search: (b, parts, ctx) => {
      if (b.titleHtml) parts.push(ctx.htmlToPlainText(b.titleHtml));
      if (b.textHtml) parts.push(ctx.htmlToPlainText(b.textHtml));
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
