function attachFlashcardFlip(scene, inner, frontFace, backFace, flipMs, getFlipped, setFlipped, onFlipStart, onFlipEnd) {
  let flipTimer = null, flipToken = 0;
  function measureFaceNaturalHeight(faceEl) {
    if (getComputedStyle(faceEl).display !== 'none' && !scene.classList.contains('is-flipping')) return Math.ceil(faceEl.offsetHeight);
    const prev = [faceEl.style.display, faceEl.style.position, faceEl.style.left, faceEl.style.top, faceEl.style.height, faceEl.style.width, faceEl.style.visibility];
    Object.assign(faceEl.style, { display: 'flex', position: 'absolute', left: '-9999px', top: '0', height: 'auto', width: (scene.clientWidth || scene.offsetWidth || 840) + 'px', visibility: 'hidden' });
    const h = Math.ceil(faceEl.offsetHeight);
    [faceEl.style.display, faceEl.style.position, faceEl.style.left, faceEl.style.top, faceEl.style.height, faceEl.style.width, faceEl.style.visibility] = prev;
    return h;
  }
  function settleFlip(token) {
    if (token !== flipToken) return;
    if (flipTimer !== null) { clearTimeout(flipTimer); flipTimer = null; }
    scene.classList.remove('is-flipping');
    scene.style.transition = ''; scene.style.height = '';
    inner.style.transition = ''; inner.style.transform = '';
    frontFace.classList.toggle('is-active', !getFlipped());
    backFace.classList.toggle('is-active', getFlipped());
    if (onFlipEnd) onFlipEnd();
  }
  inner.addEventListener('transitionend', e => { if (e.target === inner && e.propertyName === 'transform') settleFlip(flipToken); });
  function triggerFlip() {
    flipToken += 1;
    const myToken = flipToken;
    if (flipTimer !== null) clearTimeout(flipTimer);
    const was = getFlipped(), fromFace = was ? backFace : frontFace, toFace = was ? frontFace : backFace;
    const fromH = scene.classList.contains('is-flipping') ? (Math.ceil(scene.getBoundingClientRect().height) || measureFaceNaturalHeight(fromFace)) : measureFaceNaturalHeight(fromFace);
    const toH = measureFaceNaturalHeight(toFace);
    scene.style.transition = 'none'; scene.style.height = fromH + 'px';
    inner.style.transition = 'none';
    if (!scene.classList.contains('is-flipping')) { inner.style.transform = was ? 'rotateY(180deg)' : 'rotateY(0deg)'; scene.classList.add('is-flipping'); }
    else inner.style.transform = getComputedStyle(inner).transform;
    void inner.offsetWidth;
    setFlipped(!was);
    const ease = 'cubic-bezier(0.4, 0, 0.2, 1)';
    scene.style.transition = 'height ' + flipMs + 'ms ' + ease;
    inner.style.transition = 'transform ' + flipMs + 'ms ' + ease;
    scene.style.height = toH + 'px';
    inner.style.transform = getFlipped() ? 'rotateY(180deg)' : 'rotateY(0deg)';
    if (onFlipStart) onFlipStart(toH, flipMs);
    flipTimer = setTimeout(() => settleFlip(myToken), flipMs + 60);
  }
  triggerFlip.cancel = () => {
    flipToken += 1;
    if (flipTimer !== null) { clearTimeout(flipTimer); flipTimer = null; }
  };
  return triggerFlip;
}
