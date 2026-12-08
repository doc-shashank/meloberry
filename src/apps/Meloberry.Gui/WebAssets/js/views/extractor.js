import { rpc, toast, esc } from "../rpc.js";
import { appState, setState, subscribe } from "../state.js";
import { formatBytes, copyToClipboard } from "../utils.js";

function formatEngineLabel(status, available) {
  if (!available) return "MELOMG Missing";
  const raw = String(status?.activeInferenceEngine || "").toLowerCase();
  if (raw.includes("directml") || raw.includes("dml")) return "DirectML";
  if (raw.includes("cpu")) return "CPU";
  if (raw.includes("fallback") || raw.includes("managed")) return "Fallback";
  return status?.activeInferenceEngine || "Ready";
}

function computeRelativeAssetPath(filePath, workspaceDir, knownRelPath) {
  if (knownRelPath) return knownRelPath.replace(/\\/g, "/");
  const normFile = String(filePath || "").replace(/\\/g, "/");
  const normWs = String(workspaceDir || "").replace(/\\/g, "/").replace(/\/+$/, "");
  if (normWs && normFile.toLowerCase().startsWith(`${normWs.toLowerCase()}/`)) {
    return normFile.slice(normWs.length + 1);
  }
  const baseName = normFile.split("/").pop() || "figure.png";
  return `assets/${baseName}`;
}

export function createExtractorController(containerEl, { onRefreshToolchain } = {}) {
  let active = false;
  let showRuntimeSetup = false;
  let runtimeSetupTouched = false;
  let scanOptsOpen = false;
  let exportOptsOpen = false;
  let selectedProvider = "directml";
  let includeModel = true;
  let pdfPath = "";
  let scannedPdfPath = "";
  let scannedConfidence = null;
  let discoveredPdfs = [];
  let scanningWorkspacePdfs = false;
  let workspaceScanEmpty = false;
  let pdfDiscoveryReqId = 0;
  let ingestReqId = 0;
  let extractReqId = 0;
  let confidence = 0.35;
  let ingestSummary = null;
  let selectedFigureIds = new Set();

  const normPath = (p) => String(p || "").trim().replace(/[\\/]+/g, "\\").toLowerCase();

  const getFigureKey = (fig, idx) =>
    fig?.figureId || `${fig?.figureNumber || "fig"}#${idx}`;

  const clearIngestState = () => {
    ingestSummary = null;
    scannedPdfPath = "";
    scannedConfidence = null;
    selectedFigureIds = new Set();
    figureFilter = "";
  };
  let figureFilter = "";
  let customSelectors = "";
  let outputDir = "";
  let format = "png";
  let focusedIndex = -1;
  let zoomScale = 1;
  let panX = 0;
  let panY = 0;
  let captionPopupOpen = false;
  let dpi = 220;
  let includeCaption = false;
  let maskMode = "off";
  let maskPattern = "";
  let maskStyle = "solid";
  let defaultsLoaded = false;
  let userModifiedExportOpts = false;
  let extracted = [];
  let previewUrls = {};
  let addedRelativePaths = {};
  let maskCounts = {};
  let maskBoxesByFigureId = {};
  let showMaskOverlay = true;
  let activePanCleanup = null;
  let progressText = "";
  let progressPercent = null;
  let selectFiguresOpen = false;
  let busy = false;
  let cacheStatus = null;
  let cacheStatusLoading = false;

  subscribe((_state, reason) => {
    if (reason === "toolchain" || reason === "melomg-installed") {
      if (appState.melomgAvailable && !defaultsLoaded) {
        void refreshDefaults();
      }
      if (active) render();
    }
  });

  const refreshDefaults = async ({ force = false } = {}) => {
    if (!appState.melomgAvailable) return;
    if (defaultsLoaded && !force && userModifiedExportOpts) return;
    try {
      const cfg = await rpc.call("melomg.config.get");
      if (!cfg) return;
      defaultsLoaded = true;
      if (!userModifiedExportOpts || force) {
        if (cfg.format === "png" || cfg.format === "jpg") format = cfg.format;
        if (typeof cfg.dpi === "number" && Number.isFinite(cfg.dpi) && cfg.dpi >= 72 && cfg.dpi <= 600) dpi = cfg.dpi;
        if (typeof cfg.includeCaption === "boolean") includeCaption = cfg.includeCaption;
        if (["solid", "blur", "pixelate", "whiteout"].includes(cfg.maskStyle)) maskStyle = cfg.maskStyle;
        if (active) render();
      }
    } catch {
      // Non-fatal: keep local defaults
    }
  };

  const refreshCacheStatus = async () => {
    if (!appState.melomgAvailable) {
      cacheStatus = null;
      return;
    }
    cacheStatusLoading = true;
    try {
      cacheStatus = await rpc.call("melomg.cache.status");
    } catch {
      cacheStatus = null;
    } finally {
      cacheStatusLoading = false;
      const infoEl = containerEl.querySelector("#ext-cache-summary");
      if (infoEl) {
        infoEl.textContent = formatCacheSummary();
      }
    }
  };

  const formatCacheSummary = () => {
    if (cacheStatusLoading) return "Checking cache...";
    if (!cacheStatus) return "Cache: unknown";
    const docs = Number(cacheStatus.cachedDocumentCount || 0);
    const temps = Number(cacheStatus.orphanTempCount || 0);
    const bytes = formatBytes(cacheStatus.totalBytes) || "0 B";
    return `${docs} doc${docs === 1 ? "" : "s"}${temps > 0 ? `, ${temps} temp` : ""} · ${bytes}`;
  };

  const browseForPdf = async () => {
    captureFormValues();
    try {
      const res = await rpc.call("shell.dialog.openFile", {
        title: "Select Source PDF",
        filter: "PDF Documents (*.pdf)|*.pdf"
      });
      if (res?.path) {
        if (normPath(res.path) !== normPath(pdfPath)) {
          clearIngestState();
        }
        pdfPath = res.path;
        render();
      }
    } catch (err) {
      toast(err.message, "error");
    }
  };

  const discoverWorkspacePdfs = async () => {
    const reqId = ++pdfDiscoveryReqId;
    const wsDir = appState.activeWorkspaceDir || "";

    if (!wsDir) {
      discoveredPdfs = [];
      scanningWorkspacePdfs = false;
      workspaceScanEmpty = true;
      if (active) render();
      return;
    }

    scanningWorkspacePdfs = true;
    workspaceScanEmpty = false;
    if (active) render();

    try {
      const res = await rpc.call("workspace.discoverPdfs", { directory: wsDir });
      if (reqId !== pdfDiscoveryReqId) return;
      discoveredPdfs = Array.isArray(res) ? res : [];
      scanningWorkspacePdfs = false;

      if (discoveredPdfs.length > 0) {
        workspaceScanEmpty = false;
        const firstPath = discoveredPdfs[0].fullPath || discoveredPdfs[0].path || "";
        if (!pdfPath && firstPath) {
          pdfPath = firstPath;
        }
        if (active) render();
      } else {
        workspaceScanEmpty = true;
        if (active) render();
      }
    } catch {
      if (reqId !== pdfDiscoveryReqId) return;
      discoveredPdfs = [];
      scanningWorkspacePdfs = false;
      workspaceScanEmpty = true;
      if (active) render();
    }
  };

  const captureFormValues = () => {
    const provEl = containerEl.querySelector("#ext-provider");
    if (provEl) selectedProvider = provEl.value;
    const incEl = containerEl.querySelector("#ext-include-model");
    if (incEl) includeModel = incEl.checked;
    const pdfEl = containerEl.querySelector("#ext-pdf-path");
    if (pdfEl) pdfPath = pdfEl.value.trim();
    const confEl = containerEl.querySelector("#ext-conf");
    if (confEl) {
      const parsed = parseFloat(confEl.value);
      if (Number.isFinite(parsed)) confidence = parsed;
    }
    const selEl = containerEl.querySelector("#ext-selectors");
    if (selEl) customSelectors = selEl.value;
    const outEl = containerEl.querySelector("#ext-out-dir");
    if (outEl) outputDir = outEl.value.trim();
    const fmtEl = containerEl.querySelector("#ext-format");
    if (fmtEl) format = fmtEl.value;
    const dpiEl = containerEl.querySelector("#ext-dpi");
    if (dpiEl) {
      const parsed = parseInt(dpiEl.value, 10);
      if (Number.isFinite(parsed)) dpi = parsed;
    }
    const capEl = containerEl.querySelector("#ext-caption");
    if (capEl) includeCaption = capEl.checked;
    const modeEl = containerEl.querySelector("#ext-mask-mode");
    if (modeEl) maskMode = modeEl.value;
    const styleEl = containerEl.querySelector("#ext-mask-style");
    if (styleEl) maskStyle = styleEl.value;
    const patEl = containerEl.querySelector("#ext-mask-pattern");
    if (patEl) maskPattern = patEl.value;
  };

  const syncActionButtons = () => {
    const melomgReady = Boolean(appState.melomgAvailable);
    const hasPdf = Boolean(pdfPath.trim());
    const scanBtn = containerEl.querySelector("#ext-scan");
    if (scanBtn) {
      scanBtn.disabled = busy || !melomgReady || !hasPdf;
      const alreadyScannedSame = Boolean(ingestSummary && normPath(pdfPath) === normPath(scannedPdfPath));
      const confChanged = alreadyScannedSame && scannedConfidence !== null && Math.abs(confidence - scannedConfidence) > 0.001;
      scanBtn.textContent = busy ? "Scanning..." : (confChanged ? "Re-scan" : (alreadyScannedSame ? "Re-scan PDF" : "Scan PDF"));
    }
    const runBtn = containerEl.querySelector("#ext-run");
    if (runBtn) runBtn.disabled = busy || !melomgReady || (!ingestSummary && !hasPdf);
  };

  const runIngest = async ({ forceRefresh = false } = {}) => {
    if (!appState.melomgAvailable || busy) return;
    pdfPath = containerEl.querySelector("#ext-pdf-path")?.value.trim() || pdfPath;
    if (!pdfPath) {
      toast("Choose a PDF file first.", "warn");
      return;
    }
    const confidenceOverride = parseFloat(containerEl.querySelector("#ext-conf")?.value);
    if (Number.isFinite(confidenceOverride)) confidence = confidenceOverride;

    const alreadyLoadedSamePdf = Boolean(ingestSummary && normPath(pdfPath) === normPath(scannedPdfPath));
    const confChanged = alreadyLoadedSamePdf && scannedConfidence !== null && Math.abs(confidence - scannedConfidence) > 0.001;
    if (alreadyLoadedSamePdf && !confChanged && !forceRefresh) return;

    const reqId = ++ingestReqId;
    busy = true;
    render();
    try {
      const res = await rpc.call("melomg.pdf.ingest", {
        pdfPath,
        workspaceDirectory: appState.activeWorkspaceDir || undefined,
        confidenceOverride: Number.isFinite(confidence) ? confidence : undefined,
        refresh: Boolean(forceRefresh || confChanged)
      });
      if (reqId !== ingestReqId) return;
      ingestSummary = res;
      scannedPdfPath = pdfPath;
      scannedConfidence = confidence;
      selectedFigureIds = new Set();
      figureFilter = "";
      selectFiguresOpen = true;
      toast(`Detected ${ingestSummary?.figureCount ?? 0} figure(s).`, "ok");
    } catch (err) {
      if (reqId !== ingestReqId) return;
      toast(err.message, "error");
    } finally {
      if (reqId === ingestReqId) {
        busy = false;
        setProgress("");
        if (active) render();
      }
    }
  };

  const setProgress = (payload) => {
    if (payload && typeof payload === "object") {
      progressText = payload.message || payload.stage || "";
      progressPercent = typeof payload.percent === "number" && Number.isFinite(payload.percent)
        ? Math.max(0, Math.min(100, Math.round(payload.percent)))
        : null;
    } else {
      progressText = payload ? String(payload) : "";
      if (!progressText) progressPercent = null;
    }
    const el = containerEl.querySelector("#ext-progress");
    if (el) {
      el.textContent = progressText;
      el.classList.toggle("hidden", !progressText);
    }
    const wrap = containerEl.querySelector("#ext-progress-wrap");
    if (wrap) {
      wrap.classList.toggle("hidden", !busy && !progressText);
      const bar = wrap.querySelector(".progress-bar");
      if (bar) {
        bar.classList.toggle("is-indeterminate", busy && progressPercent === null);
        bar.style.width = progressPercent !== null ? `${progressPercent}%` : (busy ? "35%" : "100%");
      }
    }
  };

  const getFilteredFigures = () => {
    const figures = Array.isArray(ingestSummary?.figures) ? ingestSummary.figures : [];
    const indexed = figures.map((fig, idx) => ({ fig, idx, key: getFigureKey(fig, idx) }));
    const q = figureFilter.trim().toLowerCase();
    if (!q) return indexed;
    return indexed.filter(({ fig }) => {
      const haystack = [
        fig.figureNumber,
        fig.figureId,
        fig.pageNumber != null ? `p.${fig.pageNumber}` : "",
        fig.category,
        fig.caption
      ]
        .filter(Boolean)
        .join(" ")
        .toLowerCase();
      return haystack.includes(q);
    });
  };

  const getExportOptionsSummary = () => {
    const maskText = maskMode === "all" ? "Mask All" : maskMode === "pattern" ? "Mask Pattern" : "Mask Off";
    return `${format.toUpperCase()} · ${dpi} DPI · ${maskText}`;
  };

  const getScanOptionsSummary = () => {
    const hasCustom = Boolean(customSelectors.trim());
    return hasCustom ? `Conf ${confidence} · Selectors` : `Conf ${confidence}`;
  };

  const syncOptionBadges = () => {
    const scanLabel = containerEl.querySelector("#ext-scan-opts-label");
    if (scanLabel) scanLabel.textContent = getScanOptionsSummary();
    const expLabel = containerEl.querySelector("#ext-export-opts-label");
    if (expLabel) expLabel.textContent = getExportOptionsSummary();
  };

  const getFocusedItem = () => (focusedIndex >= 0 && focusedIndex < extracted.length ? extracted[focusedIndex] : null);

  const renderFocusPanelInner = () => {
    const focusedItem = getFocusedItem();
    if (!focusedItem) return "";
    const filePath = focusedItem.imagePath || "";
    const imgUrl = previewUrls[filePath];
    const figBoxes = maskBoxesByFigureId[focusedItem.figureId] || (Array.isArray(focusedItem.masks) ? focusedItem.masks : []);
    const maskCount = maskCounts[focusedItem.figureId] ?? figBoxes.length;
    const addedRel = addedRelativePaths[filePath];
    const canAddToWorkspace = Boolean(appState.activeWorkspaceDir && filePath);
    const captionText = String(focusedItem.caption || "").trim();
    const dims = focusedItem.pixelWidth && focusedItem.pixelHeight ? `${focusedItem.pixelWidth}×${focusedItem.pixelHeight}` : "";
    const metaLine = [
      focusedItem.pageNumber ? `p.${focusedItem.pageNumber}` : "",
      dims,
      maskCount > 0 ? `${maskCount} mask${maskCount === 1 ? "" : "s"}` : ""
    ].filter(Boolean).join(" · ");

    const overlayHtml = showMaskOverlay && figBoxes.length > 0
      ? `<div class="ext-mask-overlay-layer" id="ext-mask-overlay-layer">
          ${figBoxes.map((b, i) => {
            const left = Math.max(0, Math.min(100, (Number(b.x) || 0) * 100));
            const top = Math.max(0, Math.min(100, (Number(b.y) || 0) * 100));
            const width = Math.max(0, Math.min(100 - left, (Number(b.width) || 0) * 100));
            const height = Math.max(0, Math.min(100 - top, (Number(b.height) || 0) * 100));
            const lbl = b.labelText || `#${(b.index ?? i) + 1}`;
            return `<div class="ext-mask-box" style="left:${left.toFixed(2)}%;top:${top.toFixed(2)}%;width:${width.toFixed(2)}%;height:${height.toFixed(2)}%;" title="${esc(lbl)}"><span class="ext-mask-box-label">${esc(lbl)}</span></div>`;
          }).join("")}
        </div>`
      : "";

    return `
      <div class="row-between gap-8">
        <div style="min-width:0;">
          <h3 style="margin:0;font-size:14.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(focusedItem.figureNumber || focusedItem.figureId || "Figure")}</h3>
          ${metaLine ? `<div class="muted" style="font-size:11.5px;">${esc(metaLine)}</div>` : ""}
        </div>
        <button class="btn btn-xs btn-ghost" type="button" id="ext-focus-close" title="Close preview">✕</button>
      </div>

      <div class="ext-magnify-toolbar">
        <div class="row gap-6">
          <button class="btn btn-xs btn-ghost" type="button" id="ext-zoom-out" title="Zoom out">−</button>
          <span id="ext-zoom-pct" class="pill">${Math.round(zoomScale * 100)}%</span>
          <button class="btn btn-xs btn-ghost" type="button" id="ext-zoom-in" title="Zoom in">+</button>
          <button class="btn btn-xs btn-ghost" type="button" id="ext-zoom-reset">Reset</button>
        </div>
        <span class="muted" style="font-size:11px;">Scroll to zoom · Drag when zoomed</span>
      </div>

      <div id="ext-magnify-stage" class="ext-magnify-stage ${zoomScale > 1 ? "can-pan" : ""}">
        ${imgUrl
          ? `<div id="ext-magnify-canvas" class="ext-magnify-canvas" style="transform:translate(${panX}px, ${panY}px) scale(${zoomScale});">
              <img id="ext-magnify-img" class="ext-magnify-img" src="${esc(imgUrl)}" alt="${esc(focusedItem.figureNumber || focusedItem.figureId || "Figure")}" draggable="false" />
              ${overlayHtml}
            </div>`
          : `<span class="muted">No preview available</span>`}
      </div>

      ${addedRel ? `<div class="muted" style="font-size:11px;font-family:Consolas,monospace;">Workspace asset: ${esc(addedRel)}</div>` : ""}

      <div class="row gap-6 wrap">
        <button class="btn btn-xs btn-ghost" type="button" data-automask="${esc(focusedItem.figureId || "")}" ${busy ? "disabled" : ""}>Auto-Mask</button>
        ${figBoxes.length > 0 ? `<button class="btn btn-xs btn-ghost" type="button" id="ext-toggle-mask-overlay">${showMaskOverlay ? "Hide Masks" : "Show Masks"}</button>` : ""}
        ${maskCount > 0 ? `<button class="btn btn-xs btn-accent-soft" type="button" data-reextract-fig="${esc(focusedItem.figureId || "")}" ${busy ? "disabled" : ""}>Apply Masks</button>` : ""}
        <button class="btn btn-xs btn-ghost" type="button" data-copy-rel="${esc(filePath)}">Copy Rel</button>
        <button class="btn btn-xs btn-ghost" type="button" data-add-asset="${esc(filePath)}" ${canAddToWorkspace ? "" : "disabled title=\"Activate or open a project workspace first\""}>
          ${addedRel ? "Added" : "Add Asset"}
        </button>
        <button class="btn btn-xs btn-ghost" type="button" data-open-img="${esc(filePath)}">Show</button>
      </div>

      ${captionText ? `
        <button type="button" id="ext-caption-box" class="ext-caption-box" title="Click to read full caption">
          <span class="ext-caption-clamp">${esc(captionText)}</span>
          <span class="ext-caption-hint">Click to view full caption</span>
        </button>
      ` : `<div class="muted" style="font-size:11.5px;padding:6px 2px;">No caption detected for this figure.</div>`}
    `;
  };

  const renderCaptionModalHtml = () => {
    const focusedItem = getFocusedItem();
    if (!captionPopupOpen || !focusedItem?.caption) return "";
    return `
      <div id="ext-caption-modal" class="modal-backdrop">
        <div class="modal-card" style="max-width:600px;">
          <div class="modal-head">
            <h3>${esc(focusedItem.figureNumber || focusedItem.figureId || "Figure")} — Full Caption</h3>
            <button id="ext-caption-close" class="btn btn-xs btn-ghost" type="button">Close</button>
          </div>
          <div class="modal-body">
            <p class="ext-caption-modal-text">${esc(focusedItem.caption)}</p>
          </div>
          <div class="modal-foot">
            <button id="ext-caption-copy" class="btn btn-h30 btn-ghost" type="button">Copy Caption</button>
            <button id="ext-caption-done" class="btn btn-h30 btn-primary" type="button">Done</button>
          </div>
        </div>
      </div>
    `;
  };

  const bindCaptionModalEvents = () => {
    const focusedItem = getFocusedItem();
    containerEl.querySelector("#ext-caption-close")?.addEventListener("click", () => {
      captionPopupOpen = false;
      syncFocusPanelInPlace();
    });
    containerEl.querySelector("#ext-caption-done")?.addEventListener("click", () => {
      captionPopupOpen = false;
      syncFocusPanelInPlace();
    });
    containerEl.querySelector("#ext-caption-modal")?.addEventListener("click", (e) => {
      if (e.target === containerEl.querySelector("#ext-caption-modal")) {
        captionPopupOpen = false;
        syncFocusPanelInPlace();
      }
    });
    containerEl.querySelector("#ext-caption-copy")?.addEventListener("click", async () => {
      const cap = focusedItem?.caption || "";
      if (!cap) return;
      const copied = await copyToClipboard(cap);
      toast(copied ? "Copied full caption." : "Clipboard unavailable.", copied ? "ok" : "warn");
    });
  };

  const bindFocusPanelEvents = () => {
    activePanCleanup?.();
    activePanCleanup = null;
    const panel = containerEl.querySelector("#ext-focus-panel");
    if (!panel) return;

    panel.querySelector("#ext-focus-close")?.addEventListener("click", () => {
      focusedIndex = -1;
      captionPopupOpen = false;
      syncFocusPanelInPlace();
    });

    const magnifyStage = panel.querySelector("#ext-magnify-stage");
    const applyZoomTransform = () => {
      const canvas = panel.querySelector("#ext-magnify-canvas");
      if (canvas) canvas.style.transform = `translate(${panX}px, ${panY}px) scale(${zoomScale})`;
      const pct = panel.querySelector("#ext-zoom-pct");
      if (pct) pct.textContent = `${Math.round(zoomScale * 100)}%`;
      magnifyStage?.classList.toggle("can-pan", zoomScale > 1);
    };

    panel.querySelector("#ext-zoom-in")?.addEventListener("click", () => {
      zoomScale = Math.min(5, Math.round((zoomScale + 0.25) * 100) / 100);
      applyZoomTransform();
    });
    panel.querySelector("#ext-zoom-out")?.addEventListener("click", () => {
      zoomScale = Math.max(0.5, Math.round((zoomScale - 0.25) * 100) / 100);
      if (zoomScale <= 1) {
        panX = 0;
        panY = 0;
      }
      applyZoomTransform();
    });
    panel.querySelector("#ext-zoom-reset")?.addEventListener("click", () => {
      zoomScale = 1;
      panX = 0;
      panY = 0;
      applyZoomTransform();
    });

    magnifyStage?.addEventListener("wheel", (e) => {
      e.preventDefault();
      const delta = e.deltaY < 0 ? 0.2 : -0.2;
      zoomScale = Math.max(0.5, Math.min(5, Math.round((zoomScale + delta) * 100) / 100));
      if (zoomScale <= 1) {
        panX = 0;
        panY = 0;
      }
      applyZoomTransform();
    }, { passive: false });

    magnifyStage?.addEventListener("mousedown", (e) => {
      if (e.button !== 0 || zoomScale <= 1) return;
      e.preventDefault();
      activePanCleanup?.();
      const startX = e.clientX - panX;
      const startY = e.clientY - panY;
      magnifyStage.classList.add("is-dragging");
      const onMove = (mv) => {
        panX = mv.clientX - startX;
        panY = mv.clientY - startY;
        applyZoomTransform();
      };
      const cleanupPan = () => {
        magnifyStage.classList.remove("is-dragging");
        window.removeEventListener("mousemove", onMove);
        window.removeEventListener("mouseup", cleanupPan);
        window.removeEventListener("blur", cleanupPan);
        if (activePanCleanup === cleanupPan) activePanCleanup = null;
      };
      activePanCleanup = cleanupPan;
      window.addEventListener("mousemove", onMove);
      window.addEventListener("mouseup", cleanupPan);
      window.addEventListener("blur", cleanupPan);
    });

    panel.querySelector("#ext-caption-box")?.addEventListener("click", () => {
      captionPopupOpen = true;
      syncFocusPanelInPlace();
    });

    panel.querySelector("#ext-toggle-mask-overlay")?.addEventListener("click", () => {
      showMaskOverlay = !showMaskOverlay;
      syncFocusPanelInPlace();
    });

    for (const btn of panel.querySelectorAll("[data-automask]")) {
      btn.addEventListener("click", async () => {
        const figId = btn.dataset.automask;
        const targetIdx = focusedIndex;
        const targetExtractReqId = extractReqId;
        if (!figId || targetIdx < 0) return;
        btn.disabled = true;
        try {
          const boxes = await rpc.call("melomg.figure.automask", { figureId: figId });
          if (targetExtractReqId !== extractReqId || extracted[targetIdx]?.figureId !== figId) return;
          const list = Array.isArray(boxes) ? boxes : [];
          maskBoxesByFigureId[figId] = list;
          maskCounts[figId] = list.length;
          showMaskOverlay = true;
          toast(`Auto-masked ${list.length} label region(s). Click "Apply Masks" to bake onto disk.`, "ok");
          const stripItem = containerEl.querySelector(`[data-focus-idx="${targetIdx}"]`);
          if (stripItem) {
            const existingPill = stripItem.querySelector(".pill-accent");
            if (list.length > 0) {
              if (existingPill) {
                existingPill.textContent = `${list.length}m`;
              } else {
                const headerRow = stripItem.querySelector(".row-between");
                if (headerRow) {
                  const pill = document.createElement("span");
                  pill.className = "pill pill-accent";
                  pill.textContent = `${list.length}m`;
                  headerRow.appendChild(pill);
                }
              }
            } else if (existingPill) {
              existingPill.remove();
            }
          }
          if (active && focusedIndex === targetIdx) syncFocusPanelInPlace();
        } catch (err) {
          if (targetExtractReqId !== extractReqId) return;
          toast(err.message, "error");
          if (btn.isConnected) btn.disabled = false;
        }
      });
    }

    for (const btn of panel.querySelectorAll("[data-reextract-fig]")) {
      btn.addEventListener("click", async () => {
        const figId = btn.dataset.reextractFig;
        const targetIdx = focusedIndex;
        const targetExtractReqId = extractReqId;
        const focusedItem = getFocusedItem();
        if (!figId || !focusedItem || targetIdx < 0) return;
        btn.disabled = true;
        btn.textContent = "Applying...";
        try {
          const res = await rpc.call("melomg.pdf.extract", {
            target: ingestSummary?.documentId || pdfPath,
            sourcePdfPath: pdfPath || undefined,
            selectors: [figId],
            outputDirectory: outputDir || undefined,
            format,
            dpi,
            includeCaption,
            ignoreSavedMasks: false,
            obfuscateStyle: maskStyle
          });
          if (targetExtractReqId !== extractReqId || extracted[targetIdx]?.figureId !== figId) return;
          const updated = Array.isArray(res) ? res[0] : null;
          if (updated?.imagePath) {
            extracted[targetIdx] = updated;
            const mapped = await rpc.call("shell.assets.map", { filePath: updated.imagePath });
            if (targetExtractReqId !== extractReqId || extracted[targetIdx]?.figureId !== figId) return;
            if (mapped?.url) {
              previewUrls[updated.imagePath] = mapped.url;
              const stripImg = containerEl.querySelector(`[data-focus-idx="${targetIdx}"] img`);
              if (stripImg) stripImg.src = mapped.url;
            }
            toast("Applied saved masks to extracted figure.", "ok");
          }
          if (active && focusedIndex === targetIdx) syncFocusPanelInPlace();
        } catch (err) {
          if (targetExtractReqId !== extractReqId) return;
          toast(err.message, "error");
          if (btn.isConnected) {
            btn.disabled = false;
            btn.textContent = "Apply Masks";
          }
        }
      });
    }

    for (const btn of panel.querySelectorAll("[data-copy-rel]")) {
      btn.addEventListener("click", async () => {
        const p = btn.dataset.copyRel;
        if (!p) return;
        const rel = computeRelativeAssetPath(p, appState.activeWorkspaceDir, addedRelativePaths[p]);
        const copied = await copyToClipboard(rel);
        toast(copied ? `Copied '${rel}'.` : `Relative path: ${rel}`, copied ? "ok" : "warn");
      });
    }

    for (const btn of panel.querySelectorAll("[data-add-asset]")) {
      btn.addEventListener("click", async () => {
        const p = btn.dataset.addAsset;
        const wsDir = appState.activeWorkspaceDir;
        const targetExtractReqId = extractReqId;
        if (!p || !wsDir || btn.disabled) return;
        btn.disabled = true;
        try {
          const res = await rpc.call("workspace.assets.add", {
            sourceFilePath: p,
            targetDirectory: wsDir,
            kind: "image"
          });
          if (targetExtractReqId !== extractReqId || appState.activeWorkspaceDir !== wsDir) return;
          if (res?.relativeAssetPath) {
            addedRelativePaths[p] = res.relativeAssetPath;
          }
          toast(`Added to workspace: ${res?.relativeAssetPath || "assets/"}`, "ok");
          if (active) syncFocusPanelInPlace();
        } catch (err) {
          toast(err.message, "error");
          if (btn.isConnected) btn.disabled = false;
        }
      });
    }

    for (const btn of panel.querySelectorAll("[data-open-img]")) {
      btn.addEventListener("click", async () => {
        const p = btn.dataset.openImg;
        if (p) {
          try {
            await rpc.call("shell.openPath", { path: p });
          } catch (err) {
            toast(err.message, "error");
          }
        }
      });
    }
  };

  const syncFocusPanelInPlace = () => {
    const shell = containerEl.querySelector(".extractor-shell");
    const panel = containerEl.querySelector("#ext-focus-panel");
    const captionHost = containerEl.querySelector("#ext-caption-modal-host");
    if (!shell || !panel) {
      render();
      return;
    }
    const isFocused = Boolean(getFocusedItem());
    shell.classList.toggle("is-focused", isFocused);
    for (const btn of containerEl.querySelectorAll("[data-focus-idx]")) {
      const idx = parseInt(btn.dataset.focusIdx, 10);
      btn.classList.toggle("is-selected", idx === focusedIndex);
    }
    panel.innerHTML = renderFocusPanelInner();
    bindFocusPanelEvents();
    if (captionHost) {
      captionHost.innerHTML = renderCaptionModalHtml();
      bindCaptionModalEvents();
    }
  };

  const render = () => {
    activePanCleanup?.();
    activePanCleanup = null;
    active = true;
    const status = appState.melomgStatus;
    if (!runtimeSetupTouched) {
      showRuntimeSetup = false;
    }
    const melomgReady = Boolean(appState.melomgAvailable);
    const engineLabel = formatEngineLabel(status, melomgReady);
    const statusPillClass = melomgReady ? "pill-ok" : "pill-warn";
    const defaultOut = outputDir || (appState.activeWorkspaceDir ? `${appState.activeWorkspaceDir}\\assets` : "");
    const figures = Array.isArray(ingestSummary?.figures) ? ingestSummary.figures : [];
    const filteredFigures = getFilteredFigures();
    const showProgress = busy || Boolean(progressText);
    const isFocused = Boolean(getFocusedItem());
    const alreadyScannedSame = Boolean(ingestSummary && normPath(pdfPath) === normPath(scannedPdfPath));
    const confChanged = alreadyScannedSame && scannedConfidence !== null && Math.abs(confidence - scannedConfidence) > 0.001;

    containerEl.innerHTML = `
      <div class="extractor-shell ${isFocused ? "is-focused" : ""}">
        <div class="extractor-main">
          <header class="step-hero">
            <h1 class="step-hero-title">Image Extractor</h1>
            <p class="step-hero-sub">Detect, select, mask, and extract textbook figures from PDFs using <code>melomg</code>.</p>
          </header>

        ${!melomgReady ? `
          <div class="outdated-bar incompatible-bar" style="border-radius:10px;">
            <span><strong>MELOMG executable not detected.</strong> Install MELOMG (or set <code>MELOMG_EXE</code>) and click Re-check in Settings to enable PDF figure extraction.</span>
          </div>
        ` : ""}

        <section class="card row-between wrap gap-8">
          <div class="row gap-8 wrap" style="flex:1 1 auto;">
            <span class="pill ${statusPillClass}">Runtime: ${esc(engineLabel)}</span>
            ${status?.isInstalled ? `<span class="pill">${esc(status.installedProvider || "installed")}</span>` : ""}
            <span id="ext-progress" class="muted ${progressText ? "" : "hidden"}">${esc(progressText)}</span>
            <div id="ext-progress-wrap" class="progress-wrap ${showProgress ? "" : "hidden"}" style="max-width:180px;">
              <div class="progress-bar ${busy && progressPercent === null ? "is-indeterminate" : ""}" style="width:${progressPercent !== null ? `${Math.max(0, Math.min(100, progressPercent))}%` : (busy ? "35%" : "100%")};"></div>
            </div>
          </div>
          <div class="menu-wrap" id="extRuntimeMenuWrap">
            <button class="btn btn-h30 btn-ghost" type="button" id="ext-toggle-setup">Runtime &#9662;</button>
            <div id="ext-runtime-menu" class="dropdown-menu ${showRuntimeSetup ? "" : "hidden"}" style="min-width:270px;padding:10px;gap:8px;">
              <label class="field">
                <span>Inference Provider</span>
                <select id="ext-provider" class="select select-h30 full-width">
                  <option value="directml" ${selectedProvider === "directml" ? "selected" : ""}>DirectML (GPU)</option>
                  <option value="cpu" ${selectedProvider === "cpu" ? "selected" : ""}>CPU</option>
                </select>
              </label>
              <label class="check-label"><input type="checkbox" id="ext-include-model" ${includeModel ? "checked" : ""} /> Include Detection Model</label>
              <button class="btn btn-h30 btn-primary full-width" type="button" id="ext-install-runtime" ${busy || !melomgReady ? "disabled" : ""}>Install / Update Runtime</button>
              ${appState.melomgAvailable ? `
                <div class="menu-divider"></div>
                <div class="row-between gap-6">
                  <span id="ext-cache-summary" class="muted" style="font-size:11.5px;">${esc(formatCacheSummary())}</span>
                  <button class="btn btn-xs btn-ghost" type="button" id="ext-clear-cache" ${busy ? "disabled" : ""}>Clear Cache</button>
                </div>
              ` : ""}
            </div>
          </div>
        </section>

        <div class="form-grid" style="align-items:start;">
          <section class="card" style="display:flex;flex-direction:column;gap:10px;">
            <div class="card-head" style="margin-bottom:0;">
              <h3>1. Source PDF &amp; Figures (${figures.length})</h3>
              ${figures.length > 0 ? `
                <div class="row gap-6">
                  <button class="btn btn-xs btn-ghost" type="button" id="ext-select-all">Select All</button>
                  <button class="btn btn-xs btn-ghost" type="button" id="ext-clear-sel">Clear</button>
                </div>
              ` : ""}
            </div>

            <div class="row gap-6">
              <input class="input" style="flex:1 1 auto" type="text" id="ext-pdf-path" value="${esc(pdfPath)}" placeholder="Choose a PDF file..." />
              <button class="btn btn-h30 btn-ghost" type="button" id="ext-browse-pdf">Browse</button>
            </div>

            ${scanningWorkspacePdfs ? `
              <div class="muted" style="font-size:12px;">Scanning active workspace for PDFs...</div>
            ` : discoveredPdfs.length > 0 ? `
              <div class="row gap-6">
                <select id="ext-pdf-dropdown" class="select select-h30" style="flex:1 1 auto;min-width:0;" aria-label="Workspace PDFs">
                  <option value="">Workspace PDFs (${discoveredPdfs.length} found)...</option>
                  ${discoveredPdfs.map((item) => {
                    const full = item.fullPath || "";
                    const rel = item.relativePath || item.fileName || full;
                    const size = formatBytes(item.sizeBytes);
                    const isSelected = Boolean(pdfPath) && normPath(full) === normPath(pdfPath);
                    return `<option value="${esc(full)}" ${isSelected ? "selected" : ""}>${esc(rel)}${size ? ` (${esc(size)})` : ""}</option>`;
                  }).join("")}
                </select>
                <button class="btn btn-h30 btn-ghost" type="button" id="ext-rescan-pdfs" title="Rescan workspace for PDFs">Rescan</button>
              </div>
            ` : workspaceScanEmpty ? `
              <div class="row-between gap-8" style="font-size:12px;">
                <span class="muted">${appState.activeWorkspaceDir ? "No PDFs found in the active workspace." : "No active workspace selected."} Browse to choose a PDF.</span>
                ${appState.activeWorkspaceDir ? `<button class="btn btn-xs btn-ghost" type="button" id="ext-rescan-pdfs">Rescan</button>` : ""}
              </div>
            ` : ""}

            <div class="row-between gap-8 wrap">
              <div class="menu-wrap" id="extScanOptsWrap">
                <button class="btn btn-h30 btn-ghost" type="button" id="ext-scan-opts-btn">
                  <span id="ext-scan-opts-label">${esc(getScanOptionsSummary())}</span>
                  <span>&#9662;</span>
                </button>
                <div id="ext-scan-opts-menu" class="dropdown-menu dropdown-menu-left ${scanOptsOpen ? "" : "hidden"}" style="min-width:280px;padding:10px;gap:8px;">
                  <label class="field">
                    <span>Confidence Threshold</span>
                    <input class="input input-sm" type="number" id="ext-conf" value="${confidence}" min="0.05" max="0.95" step="0.05" />
                  </label>
                  <label class="field">
                    <span>Selectors (comma-separated, e.g. Figure 12.4, p.3, all)</span>
                    <input class="input input-sm" type="text" id="ext-selectors" value="${esc(customSelectors)}" placeholder="Leave empty for checked figures or all" />
                  </label>
                </div>
              </div>
              <button class="btn btn-h30 btn-ghost" type="button" id="ext-scan" ${busy || !melomgReady || !pdfPath ? "disabled" : ""}>
                ${busy ? "Scanning..." : (confChanged ? "Re-scan" : (alreadyScannedSame ? "Re-scan PDF" : "Scan PDF"))}
              </button>
            </div>

            <details id="ext-select-figures-details" class="notes-disclosure" ${selectFiguresOpen ? "open" : ""}>
              <summary class="notes-disclosure-summary">Select specific figures${figures.length > 0 ? ` (${figures.length} detected)` : ""}</summary>
              <div style="display:flex;flex-direction:column;gap:8px;margin-top:8px;">
                ${figures.length > 0 ? `
                  <input class="input input-sm" type="text" id="ext-fig-filter" value="${esc(figureFilter)}" placeholder="Filter figures by number, page, or caption..." />
                ` : ""}
                <div id="ext-figure-checklist" style="max-height:240px;overflow:auto;display:flex;flex-direction:column;gap:6px;padding:2px;">
                  ${figures.length === 0 ? `<div class="muted">${busy ? "Analyzing PDF for figures..." : (pdfPath ? "Expand to detect and pick specific figures, or click Extract Figures directly." : "Choose a PDF first.")}</div>` : ""}
                  ${figures.length > 0 && filteredFigures.length === 0 ? `<div class="muted">No figures match "${esc(figureFilter)}".</div>` : ""}
                  ${filteredFigures.map(({ fig, key }) => {
                    const checked = selectedFigureIds.has(key);
                    return `
                      <label class="check-label" style="padding:6px 8px;border:1px solid var(--border);border-radius:8px;background:var(--bg);align-items:center;">
                        <input type="checkbox" data-fig-id="${esc(key)}" ${checked ? "checked" : ""} />
                        <div><strong>${esc(fig.figureNumber || fig.figureId)}</strong> <span class="muted">p.${fig.pageNumber ?? "?"} · ${esc(fig.category || "figure")}</span></div>
                      </label>
                    `;
                  }).join("")}
                </div>
              </div>
            </details>
          </section>

          <section class="card" style="display:flex;flex-direction:column;gap:10px;">
            <div class="card-head" style="margin-bottom:0;">
              <h3>2. Extraction &amp; Masking</h3>
            </div>

            <label class="field">
              <span>Output Folder</span>
              <div class="row gap-6">
                <input class="input" style="flex:1 1 auto" type="text" id="ext-out-dir" value="${esc(defaultOut)}" placeholder="Output folder..." />
                <button class="btn btn-h30 btn-ghost" type="button" id="ext-browse-out">Browse</button>
              </div>
            </label>

            <div class="row-between gap-8 wrap">
              <div class="menu-wrap" id="extExportOptsWrap">
                <button class="btn btn-h30 btn-ghost" type="button" id="ext-export-opts-btn">
                  <span id="ext-export-opts-label">${esc(getExportOptionsSummary())}</span>
                  <span>&#9662;</span>
                </button>
                <div id="ext-export-opts-menu" class="dropdown-menu dropdown-menu-left ${exportOptsOpen ? "" : "hidden"}" style="min-width:290px;padding:10px;gap:8px;">
                  <div class="form-grid">
                    <label class="field">
                      <span>Format</span>
                      <select id="ext-format" class="select select-h30 full-width">
                        <option value="png" ${format === "png" ? "selected" : ""}>PNG</option>
                        <option value="jpg" ${format === "jpg" ? "selected" : ""}>JPG</option>
                      </select>
                    </label>
                    <label class="field">
                      <span>DPI</span>
                      <input class="input input-sm" type="number" id="ext-dpi" value="${dpi}" min="72" max="600" />
                    </label>
                  </div>
                  <label class="check-label"><input type="checkbox" id="ext-caption" ${includeCaption ? "checked" : ""} /> Include Caption</label>
                  <div class="menu-divider"></div>
                  <div class="form-grid">
                    <label class="field">
                      <span>Masking Mode</span>
                      <select id="ext-mask-mode" class="select select-h30 full-width">
                        <option value="off" ${maskMode === "off" ? "selected" : ""}>Off</option>
                        <option value="all" ${maskMode === "all" ? "selected" : ""}>Mask All Labels</option>
                        <option value="pattern" ${maskMode === "pattern" ? "selected" : ""}>Match Pattern</option>
                      </select>
                    </label>
                    <label class="field">
                      <span>Mask Style</span>
                      <select id="ext-mask-style" class="select select-h30 full-width">
                        <option value="solid" ${maskStyle === "solid" ? "selected" : ""}>Solid</option>
                        <option value="blur" ${maskStyle === "blur" ? "selected" : ""}>Blur</option>
                        <option value="pixelate" ${maskStyle === "pixelate" ? "selected" : ""}>Pixelate</option>
                        <option value="whiteout" ${maskStyle === "whiteout" ? "selected" : ""}>Whiteout</option>
                      </select>
                    </label>
                  </div>
                  <label class="field ${maskMode === "pattern" ? "" : "hidden"}" id="ext-mask-pattern-wrap">
                    <span>Label Pattern</span>
                    <input class="input input-sm" type="text" id="ext-mask-pattern" value="${esc(maskPattern)}" placeholder="e.g. A,B,C" />
                  </label>
                </div>
              </div>

              <button class="btn btn-h32 btn-primary" type="button" id="ext-run" ${busy || !melomgReady || (!ingestSummary && !pdfPath) ? "disabled" : ""}>
                ${busy ? "Extracting..." : "Extract Figures"}
              </button>
            </div>
          </section>
        </div>

        <section class="card ext-strip-card">
          <div class="card-head" style="margin-bottom:0;">
            <h3>Extracted Figures (${extracted.length})</h3>
            ${extracted.length > 0 ? `<span class="muted" style="font-size:11.5px;">Click any figure to inspect &amp; magnify</span>` : ""}
          </div>

          <div class="ext-strip-track" id="ext-strip-track">
            ${extracted.length === 0 ? `<div class="muted" style="padding:8px 2px;">Extracted figure thumbnails will appear here horizontally.</div>` : ""}
            ${extracted.map((item, idx) => {
              const filePath = item.imagePath || "";
              const imgUrl = previewUrls[filePath];
              const maskCount = maskCounts[item.figureId] ?? (Array.isArray(item.masks) ? item.masks.length : 0);
              const selected = idx === focusedIndex;
              return `
                <button type="button" class="ext-strip-item ${selected ? "is-selected" : ""}" data-focus-idx="${idx}">
                  <div class="ext-strip-thumb">
                    ${imgUrl ? `<img src="${esc(imgUrl)}" alt="${esc(item.figureNumber || item.figureId)}" />` : `<span class="muted">No preview</span>`}
                  </div>
                  <div class="row-between gap-6" style="width:100%;">
                    <strong style="font-size:12px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(item.figureNumber || item.figureId || `Figure ${idx + 1}`)}</strong>
                    ${maskCount > 0 ? `<span class="pill pill-accent">${maskCount}m</span>` : ""}
                  </div>
                  ${item.pageNumber ? `<span class="muted" style="font-size:11px;">Page ${item.pageNumber}</span>` : ""}
                </button>
              `;
            }).join("")}
          </div>
        </section>
        </div>

        <aside class="extractor-focus-panel" id="ext-focus-panel" aria-label="Focused figure preview">
          ${renderFocusPanelInner()}
        </aside>
      </div>

      <div id="ext-caption-modal-host">${renderCaptionModalHtml()}</div>
    `;

    containerEl.querySelector("#ext-toggle-setup")?.addEventListener("click", (e) => {
      e.stopPropagation();
      runtimeSetupTouched = true;
      showRuntimeSetup = !showRuntimeSetup;
      scanOptsOpen = false;
      exportOptsOpen = false;
      containerEl.querySelector("#ext-runtime-menu")?.classList.toggle("hidden", !showRuntimeSetup);
      containerEl.querySelector("#ext-scan-opts-menu")?.classList.add("hidden");
      containerEl.querySelector("#ext-export-opts-menu")?.classList.add("hidden");
      if (showRuntimeSetup) void refreshCacheStatus();
    });

    containerEl.querySelector("#ext-scan-opts-btn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      scanOptsOpen = !scanOptsOpen;
      showRuntimeSetup = false;
      exportOptsOpen = false;
      containerEl.querySelector("#ext-scan-opts-menu")?.classList.toggle("hidden", !scanOptsOpen);
      containerEl.querySelector("#ext-runtime-menu")?.classList.add("hidden");
      containerEl.querySelector("#ext-export-opts-menu")?.classList.add("hidden");
    });

    containerEl.querySelector("#ext-export-opts-btn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      exportOptsOpen = !exportOptsOpen;
      showRuntimeSetup = false;
      scanOptsOpen = false;
      containerEl.querySelector("#ext-export-opts-menu")?.classList.toggle("hidden", !exportOptsOpen);
      containerEl.querySelector("#ext-runtime-menu")?.classList.add("hidden");
      containerEl.querySelector("#ext-scan-opts-menu")?.classList.add("hidden");
    });

    for (const menuId of ["#ext-runtime-menu", "#ext-scan-opts-menu", "#ext-export-opts-menu"]) {
      containerEl.querySelector(menuId)?.addEventListener("click", (e) => e.stopPropagation());
    }

    containerEl.querySelector("#ext-pdf-path")?.addEventListener("input", (e) => {
      pdfPath = e.target.value.trim();
      if (ingestSummary && normPath(pdfPath) !== normPath(scannedPdfPath)) {
        clearIngestState();
        selectFiguresOpen = false;
        const detailsEl = containerEl.querySelector("#ext-select-figures-details");
        if (detailsEl) {
          detailsEl.open = false;
          const summaryEl = detailsEl.querySelector("summary");
          if (summaryEl) summaryEl.textContent = "Select specific figures";
        }
        const listEl = containerEl.querySelector("#ext-figure-checklist");
        if (listEl) {
          listEl.innerHTML = `<div class="muted">Click Scan PDF to detect figures, or click Extract Figures directly.</div>`;
        }
        const filterEl = containerEl.querySelector("#ext-fig-filter");
        if (filterEl) filterEl.remove();
        const selectAllBtn = containerEl.querySelector("#ext-select-all")?.parentElement;
        if (selectAllBtn) selectAllBtn.remove();
        const headTitle = containerEl.querySelector(".form-grid section.card .card-head h3");
        if (headTitle) headTitle.textContent = "1. Source PDF & Figures (0)";
      }
      syncActionButtons();
    });
    containerEl.querySelector("#ext-provider")?.addEventListener("change", (e) => {
      selectedProvider = e.target.value;
    });
    containerEl.querySelector("#ext-include-model")?.addEventListener("change", (e) => {
      includeModel = e.target.checked;
    });
    containerEl.querySelector("#ext-pdf-dropdown")?.addEventListener("change", (e) => {
      const next = e.target.value;
      if (!next) return;
      if (normPath(next) !== normPath(pdfPath)) {
        clearIngestState();
      }
      pdfPath = next;
      const inputEl = containerEl.querySelector("#ext-pdf-path");
      if (inputEl) inputEl.value = next;
      render();
    });
    containerEl.querySelector("#ext-rescan-pdfs")?.addEventListener("click", () => {
      void discoverWorkspacePdfs();
    });
    containerEl.querySelector("#ext-scan")?.addEventListener("click", () => {
      void runIngest({ forceRefresh: true });
    });
    containerEl.querySelector("#ext-conf")?.addEventListener("input", (e) => {
      const val = parseFloat(e.target.value);
      if (Number.isFinite(val)) confidence = val;
      syncOptionBadges();
      syncActionButtons();
    });
    containerEl.querySelector("#ext-selectors")?.addEventListener("input", (e) => {
      customSelectors = e.target.value;
      syncOptionBadges();
    });
    containerEl.querySelector("#ext-out-dir")?.addEventListener("input", (e) => {
      outputDir = e.target.value.trim();
    });
    containerEl.querySelector("#ext-format")?.addEventListener("change", (e) => {
      format = e.target.value;
      userModifiedExportOpts = true;
      syncOptionBadges();
    });
    containerEl.querySelector("#ext-dpi")?.addEventListener("input", (e) => {
      const val = parseInt(e.target.value, 10);
      if (Number.isFinite(val)) dpi = val;
      userModifiedExportOpts = true;
      syncOptionBadges();
    });
    containerEl.querySelector("#ext-caption")?.addEventListener("change", (e) => {
      includeCaption = e.target.checked;
      userModifiedExportOpts = true;
    });
    containerEl.querySelector("#ext-mask-style")?.addEventListener("change", (e) => {
      maskStyle = e.target.value;
      userModifiedExportOpts = true;
    });
    containerEl.querySelector("#ext-mask-pattern")?.addEventListener("input", (e) => {
      maskPattern = e.target.value;
    });

    containerEl.querySelector("#ext-fig-filter")?.addEventListener("input", (e) => {
      figureFilter = e.target.value;
      const listEl = containerEl.querySelector("#ext-figure-checklist");
      if (!listEl) return;
      const nextFiltered = getFilteredFigures();
      listEl.innerHTML = nextFiltered.length === 0
        ? `<div class="muted">No figures match "${esc(figureFilter)}".</div>`
        : nextFiltered.map(({ fig, key }) => {
            const checked = selectedFigureIds.has(key);
            return `
              <label class="check-label" style="padding:6px 8px;border:1px solid var(--border);border-radius:8px;background:var(--bg);align-items:center;">
                <input type="checkbox" data-fig-id="${esc(key)}" ${checked ? "checked" : ""} />
                <div><strong>${esc(fig.figureNumber || fig.figureId)}</strong> <span class="muted">p.${fig.pageNumber ?? "?"} · ${esc(fig.category || "figure")}</span></div>
              </label>
            `;
          }).join("");
      for (const cb of listEl.querySelectorAll("[data-fig-id]")) {
        cb.addEventListener("change", () => {
          if (cb.checked) selectedFigureIds.add(cb.dataset.figId);
          else selectedFigureIds.delete(cb.dataset.figId);
        });
      }
    });

    containerEl.querySelector("#ext-select-all")?.addEventListener("click", () => {
      captureFormValues();
      for (const { key } of getFilteredFigures()) selectedFigureIds.add(key);
      render();
    });

    containerEl.querySelector("#ext-clear-sel")?.addEventListener("click", () => {
      captureFormValues();
      selectedFigureIds.clear();
      render();
    });

    containerEl.querySelector("#ext-install-runtime")?.addEventListener("click", async () => {
      captureFormValues();
      const provider = selectedProvider;
      const withModel = includeModel;
      busy = true;
      render();
      try {
        const nextStatus = await rpc.call("melomg.runtime.install", { provider, includeModel: withModel });
        const cliAvailable = Boolean(
          nextStatus &&
          String(nextStatus.activeInferenceEngine || "").toLowerCase() !== "melomg-cli-missing"
        );
        setState({
          melomgStatus: nextStatus || null,
          melomgAvailable: cliAvailable,
          melomgChecked: true
        }, "melomg-installed");
        await onRefreshToolchain?.();
        toast(nextStatus?.isInstalled ? "MELOMG runtime updated." : "MELOMG runtime check finished.", nextStatus?.isInstalled ? "ok" : "warn");
      } catch (err) {
        toast(err.message, "error");
      } finally {
        busy = false;
        setProgress("");
        if (active) render();
      }
    });

    containerEl.querySelector("#ext-clear-cache")?.addEventListener("click", async () => {
      busy = true;
      render();
      try {
        const res = await rpc.call("melomg.cache.clear");
        clearIngestState();
        const freed = formatBytes(res?.freedBytes) || "0 B";
        const docs = Number(res?.removedDocuments || 0);
        const temps = Number(res?.removedTempDirs || 0);
        await refreshCacheStatus();
        toast(`Cleared ${docs} doc(s), ${temps} temp folder(s) (${freed} freed).`, "ok");
      } catch (err) {
        toast(err.message, "error");
      } finally {
        busy = false;
        setProgress("");
        if (active) render();
      }
    });

    containerEl.querySelector("#ext-browse-pdf")?.addEventListener("click", () => {
      void browseForPdf();
    });

    containerEl.querySelector("#ext-browse-out")?.addEventListener("click", async () => {
      captureFormValues();
      try {
        const res = await rpc.call("shell.dialog.openFolder", { title: "Select Output Folder" });
        if (res?.path) {
          outputDir = res.path;
          render();
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    containerEl.querySelector("#ext-mask-mode")?.addEventListener("change", (e) => {
      captureFormValues();
      maskMode = e.target.value;
      containerEl.querySelector("#ext-mask-pattern-wrap")?.classList.toggle("hidden", maskMode !== "pattern");
      syncOptionBadges();
    });

    for (const cb of containerEl.querySelectorAll("[data-fig-id]")) {
      cb.addEventListener("change", () => {
        if (cb.checked) selectedFigureIds.add(cb.dataset.figId);
        else selectedFigureIds.delete(cb.dataset.figId);
      });
    }

    const selectDetailsEl = containerEl.querySelector("#ext-select-figures-details");
    let ignoreInitialOpenToggle = Boolean(selectDetailsEl?.open);
    selectDetailsEl?.addEventListener("toggle", async (e) => {
      if (ignoreInitialOpenToggle && e.currentTarget.open) {
        ignoreInitialOpenToggle = false;
        return;
      }
      ignoreInitialOpenToggle = false;
      selectFiguresOpen = Boolean(e.currentTarget.open);
      if (!selectFiguresOpen || busy) return;
      await runIngest({ forceRefresh: false });
    });

    containerEl.querySelector("#ext-run")?.addEventListener("click", async () => {
      pdfPath = containerEl.querySelector("#ext-pdf-path")?.value.trim() || pdfPath;
      const confVal = parseFloat(containerEl.querySelector("#ext-conf")?.value);
      if (Number.isFinite(confVal)) confidence = confVal;
      outputDir = containerEl.querySelector("#ext-out-dir").value.trim();
      format = containerEl.querySelector("#ext-format").value;
      dpi = parseInt(containerEl.querySelector("#ext-dpi").value, 10) || 220;
      includeCaption = containerEl.querySelector("#ext-caption").checked;
      maskStyle = containerEl.querySelector("#ext-mask-style").value;
      customSelectors = containerEl.querySelector("#ext-selectors").value.trim();
      if (maskMode === "pattern") {
        maskPattern = containerEl.querySelector("#ext-mask-pattern")?.value.trim() || "";
        if (!maskPattern) {
          toast("Enter at least one label pattern (e.g. A,B,C) or switch Masking Mode.", "warn");
          return;
        }
      }

      const ingestMatchesPdf = Boolean(
        ingestSummary &&
        normPath(pdfPath) === normPath(scannedPdfPath) &&
        (scannedConfidence === null || Math.abs(confidence - scannedConfidence) <= 0.001)
      );
      if (ingestSummary && !ingestMatchesPdf) {
        clearIngestState();
      }

      let selectors = [];
      if (customSelectors) {
        selectors = customSelectors.split(",").map((s) => s.trim()).filter(Boolean);
      } else if (ingestMatchesPdf && selectedFigureIds.size > 0) {
        const allFigs = Array.isArray(ingestSummary?.figures) ? ingestSummary.figures : [];
        selectors = allFigs
          .map((fig, idx) => ({ fig, key: getFigureKey(fig, idx) }))
          .filter(({ key }) => selectedFigureIds.has(key))
          .map(({ fig }) => fig.figureId || fig.figureNumber)
          .filter(Boolean);
      }

      const reqId = ++extractReqId;
      busy = true;
      render();
      try {
        const res = await rpc.call("melomg.pdf.extract", {
          target: ingestMatchesPdf ? (ingestSummary.documentId || pdfPath) : pdfPath,
          sourcePdfPath: pdfPath || undefined,
          selectors: selectors.length ? selectors : ["all"],
          outputDirectory: outputDir || undefined,
          format,
          dpi,
          confidenceThreshold: Number.isFinite(confidence) ? confidence : undefined,
          includeCaption,
          obfuscateAllLabels: maskMode === "all",
          obfuscateLabelPatterns: maskMode === "pattern" ? maskPattern : undefined,
          ignoreSavedMasks: maskMode === "off",
          obfuscateStyle: maskMode !== "off" ? maskStyle : undefined
        });
        if (reqId !== extractReqId) return;

        extracted = Array.isArray(res) ? res : [];
        focusedIndex = -1;
        zoomScale = 1;
        panX = 0;
        panY = 0;
        captionPopupOpen = false;
        previewUrls = {};
        addedRelativePaths = {};
        maskCounts = {};
        maskBoxesByFigureId = {};
        for (const item of extracted) {
          if (item?.figureId && Array.isArray(item.masks) && item.masks.length > 0) {
            maskBoxesByFigureId[item.figureId] = item.masks;
            maskCounts[item.figureId] = item.masks.length;
          }
        }
        const filePaths = extracted.map((x) => x.imagePath).filter(Boolean);
        if (filePaths.length) {
          const mapped = await rpc.call("shell.assets.map", {
            filePaths
          });
          if (reqId !== extractReqId) return;
          previewUrls = mapped?.files || {};
        }
        toast(`Extracted ${extracted.length} figure(s).`, "ok");
      } catch (err) {
        if (reqId !== extractReqId) return;
        toast(err.message, "error");
      } finally {
        if (reqId === extractReqId) {
          busy = false;
          setProgress("");
          if (active) render();
        }
      }
    });

    for (const btn of containerEl.querySelectorAll("[data-focus-idx]")) {
      btn.addEventListener("click", () => {
        const nextIdx = parseInt(btn.dataset.focusIdx, 10);
        if (Number.isNaN(nextIdx)) return;
        if (focusedIndex === nextIdx) {
          focusedIndex = -1;
          captionPopupOpen = false;
        } else {
          focusedIndex = nextIdx;
          zoomScale = 1;
          panX = 0;
          panY = 0;
          captionPopupOpen = false;
        }
        syncFocusPanelInPlace();
      });
    }

    bindFocusPanelEvents();
    bindCaptionModalEvents();
  };

  const closeExtractorDropdowns = () => {
    showRuntimeSetup = false;
    scanOptsOpen = false;
    exportOptsOpen = false;
    containerEl.querySelector("#ext-runtime-menu")?.classList.add("hidden");
    containerEl.querySelector("#ext-scan-opts-menu")?.classList.add("hidden");
    containerEl.querySelector("#ext-export-opts-menu")?.classList.add("hidden");
  };

  document.addEventListener("click", (e) => {
    if (
      !e.target.closest("#extRuntimeMenuWrap") &&
      !e.target.closest("#extScanOptsWrap") &&
      !e.target.closest("#extExportOptsWrap")
    ) {
      closeExtractorDropdowns();
    }
  });

  return {
    render,
    setProgress,
    refreshDefaults: () => void refreshDefaults({ force: true }),
    clearIngestState: () => {
      clearIngestState();
      cacheStatus = null;
      if (active) render();
    },
    onActivate: () => {
      active = true;
      void refreshDefaults();
      void discoverWorkspacePdfs();
    },
    onDeactivate: () => {
      active = false;
      activePanCleanup?.();
      activePanCleanup = null;
      closeExtractorDropdowns();
    },
    onEscape: () => {
      if (captionPopupOpen) {
        captionPopupOpen = false;
        syncFocusPanelInPlace();
        return true;
      }
      if (focusedIndex >= 0) {
        focusedIndex = -1;
        syncFocusPanelInPlace();
        return true;
      }
      const anyOpen = showRuntimeSetup || scanOptsOpen || exportOptsOpen;
      closeExtractorDropdowns();
      return anyOpen;
    },
    onWorkspaceSwitched: (isActive = true) => {
      pdfDiscoveryReqId++;
      ingestReqId++;
      extractReqId++;
      busy = false;
      setProgress("");
      pdfPath = "";
      clearIngestState();
      extracted = [];
      focusedIndex = -1;
      zoomScale = 1;
      panX = 0;
      panY = 0;
      captionPopupOpen = false;
      previewUrls = {};
      addedRelativePaths = {};
      maskCounts = {};
      maskBoxesByFigureId = {};
      outputDir = "";
      discoveredPdfs = [];
      scanningWorkspacePdfs = false;
      workspaceScanEmpty = false;
      if (isActive) {
        render();
        void discoverWorkspacePdfs();
      }
    }
  };
}
