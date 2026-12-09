const MAGNIFIER_ICON_SVG = __MAGNIFIER_ICON_SVG_JSON__;
function createZoomableImageNode(src, onZoom, onLoad, alt) {
  const wrap = mk('div', 'mby-media-wrap' + (onZoom ? '' : ' is-static'));
  const img = mk('img', 'mby-media-img');
  img.decoding = 'async';
  img.loading = 'lazy';
  img.src = src;
  if (alt) img.alt = alt;
  if (onLoad) img.addEventListener('load', onLoad);
  wrap.appendChild(img);
  if (onZoom) {
    const hint = mk('span', 'mby-zoom-hint');
    hint.innerHTML = MAGNIFIER_ICON_SVG;
    hint.setAttribute('aria-hidden', 'true');
    wrap.appendChild(hint);
    wrap.addEventListener('click', e => { e.stopPropagation(); onZoom(src, alt); });
  }
  return wrap;
}
