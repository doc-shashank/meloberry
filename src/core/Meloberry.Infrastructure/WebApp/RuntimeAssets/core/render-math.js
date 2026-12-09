function renderMathIn(root) {
  if (!root || typeof katex === 'undefined') return;
  root.querySelectorAll('.math').forEach(el => {
    let tex = (el.textContent || '').trim();
    const isDisplay = el.tagName === 'DIV' || (tex.startsWith('\\[') && tex.endsWith('\\]'));
    if ((tex.startsWith('\\(') && tex.endsWith('\\)')) || (tex.startsWith('\\[') && tex.endsWith('\\]')))
      tex = tex.slice(2, -2).trim();
    try { katex.render(tex, el, { displayMode: isDisplay, throwOnError: false }); } catch {}
  });
}
