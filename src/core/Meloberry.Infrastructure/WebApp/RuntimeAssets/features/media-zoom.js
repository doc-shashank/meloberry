(function (MBY) {
/*!__CREATE_ZOOMABLE_IMAGE_NODE_JS__*/
  let zoomScale = 1, zoomTx = 0, zoomTy = 0, isDraggingZoom = false, dragStartX = 0, dragStartY = 0;
  let zoomInitialized = false;

  function updateZoomTransform() {
    const zoomTargetWrap = document.getElementById('zoomTargetWrap') || document.getElementById('zoomTargetImg');
    const zoomPercentBadge = document.getElementById('zoomPercentBadge');
    const zoomResetBtn = document.getElementById('zoomResetBtn');
    if (zoomScale <= 1) { zoomScale = 1; zoomTx = 0; zoomTy = 0; }
    if (zoomTargetWrap) zoomTargetWrap.style.transform = `translate(${zoomTx}px, ${zoomTy}px) scale(${zoomScale})`;
    if (zoomPercentBadge) zoomPercentBadge.textContent = `${Math.round(zoomScale * 100)}%`;
    if (zoomResetBtn) zoomResetBtn.classList.toggle('hidden', zoomScale <= 1.01);
  }

  function openZoomLightbox(src, alt, overlayBuilder = null) {
    const imageZoomModal = document.getElementById('imageZoomModal');
    const zoomTargetImg = document.getElementById('zoomTargetImg');
    const zoomOverlayHost = document.getElementById('zoomOverlayHost');
    if (!imageZoomModal || !zoomTargetImg) return;
    zoomTargetImg.src = src;
    zoomTargetImg.alt = alt || 'Zoomed diagram';
    if (zoomOverlayHost) {
      zoomOverlayHost.innerHTML = '';
      if (typeof overlayBuilder === 'function') {
        const node = overlayBuilder();
        if (node) zoomOverlayHost.appendChild(node);
      }
    }
    zoomScale = 1; zoomTx = 0; zoomTy = 0;
    updateZoomTransform();
    imageZoomModal.classList.remove('hidden');
  }

  function closeZoomLightbox() {
    const imageZoomModal = document.getElementById('imageZoomModal');
    if (imageZoomModal) imageZoomModal.classList.add('hidden');
  }

  function isZoomOpen() {
    const imageZoomModal = document.getElementById('imageZoomModal');
    return !!(imageZoomModal && !imageZoomModal.classList.contains('hidden'));
  }

  function initZoom() {
    if (zoomInitialized) return;
    const zoomInBtn = document.getElementById('zoomInBtn');
    const zoomOutBtn = document.getElementById('zoomOutBtn');
    const zoomResetBtn = document.getElementById('zoomResetBtn');
    const zoomCloseBtn = document.getElementById('zoomCloseBtn');
    const zoomStage = document.getElementById('zoomStage');
    if (!zoomStage && !zoomCloseBtn) return;
    zoomInitialized = true;
    zoomInBtn?.addEventListener('click', () => { zoomScale = Math.min(5, zoomScale + 0.5); updateZoomTransform(); });
    zoomOutBtn?.addEventListener('click', () => { zoomScale = Math.max(1, zoomScale - 0.5); updateZoomTransform(); });
    zoomResetBtn?.addEventListener('click', () => { zoomScale = 1; updateZoomTransform(); });
    zoomCloseBtn?.addEventListener('click', closeZoomLightbox);
    if (zoomStage) {
      zoomStage.addEventListener('wheel', e => { e.preventDefault(); zoomScale = Math.max(1, Math.min(5, zoomScale + (e.deltaY < 0 ? 0.25 : -0.25))); updateZoomTransform(); }, { passive: false });
      zoomStage.addEventListener('dblclick', () => { zoomScale = zoomScale > 1.05 ? 1 : 2.5; updateZoomTransform(); });
      zoomStage.addEventListener('pointerdown', e => {
        if (zoomScale <= 1) return;
        isDraggingZoom = true;
        dragStartX = e.clientX - zoomTx;
        dragStartY = e.clientY - zoomTy;
        const wrap = document.getElementById('zoomTargetWrap') || document.getElementById('zoomTargetImg');
        wrap?.classList.add('is-dragging-zoom');
        zoomStage.setPointerCapture(e.pointerId);
      });
      zoomStage.addEventListener('pointermove', e => { if (!isDraggingZoom) return; zoomTx = e.clientX - dragStartX; zoomTy = e.clientY - dragStartY; updateZoomTransform(); });
      const endZoomDrag = () => {
        isDraggingZoom = false;
        const wrap = document.getElementById('zoomTargetWrap') || document.getElementById('zoomTargetImg');
        wrap?.classList.remove('is-dragging-zoom');
      };
      zoomStage.addEventListener('pointerup', endZoomDrag);
      zoomStage.addEventListener('pointercancel', endZoomDrag);
    }
  }

  MBY.helpers.initZoom = initZoom;
  MBY.helpers.makeZoomImg = (src, alt, ctx) => createZoomableImageNode(src, openZoomLightbox, () => requestAnimationFrame(() => ctx?.updateScrollDownHint?.()), alt);
  MBY.helpers.openZoomLightbox = openZoomLightbox;
  MBY.helpers.closeZoomLightbox = closeZoomLightbox;
  MBY.helpers.isZoomOpen = isZoomOpen;

  MBY.registerFeature('media-zoom', {
    priority: 10,
    init() {
      initZoom();
    },
    onKeyDown(e) {
      if (!isZoomOpen()) return false;
      if (e.key === 'Escape') closeZoomLightbox();
      return true;
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
