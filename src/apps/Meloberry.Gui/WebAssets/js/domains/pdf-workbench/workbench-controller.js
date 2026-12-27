import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, setState } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { getSpecPdfPreset, disallowsBakedObfuscation, defaultSpecTopicForCategory, renderLatexPreviewHtml } from "./spec-presets.js";
import { renderOutlineRailHtml } from "./outline-panel.js";
import { renderBatchTrayHtml } from "./batch-queue.js";
import { renderPageStageHtml, renderPageInspectorHtml, bindPageBoxInteractions } from "./page-stage.js";
import { renderMaskStageHtml, renderMaskInspectorHtml, bindMaskStageInteractions } from "./mask-stage.js";

export { getSpecPdfPreset };

export function createPdfWorkbenchController(containerEl, { onReturn }) {
  let active = false;
  let context = null;
  let discoveredPdfs = [];
  let selectedPdfPath = "";
  let docState = null;
  let currentPage = 1;
  let renderedPage = null;
  let selectedFigureId = "";
  let stage = "page"; // "page" | "masks"
  let pageDrawMode = false;
  let maskDrawMode = "none"; // "none" | "rect" | "poly"
  let polyDraftPts = [];
  let figurePreview = null;
  let figureDetail = null;
  let maskTab = "canvas"; // "canvas" | "table"
  let zoomPct = 100;
  let labelOverrides = {};
  let activeMaskIndex = -1;
  let busyMessage = "";
  let applying = false;

  let railTab = "figures"; // "figures" | "outline"
  let outlineState = null;
  let selectedOutlineKeys = new Set();
  let unpackOpts = { includeText: true, includeFigures: true, includeTables: true, includeEquations: true };
  let unpacking = false;
  let qualityExpanded = true;
  let qualityDismissed = false;
  let passwordPrompt = null;
  let ocrResultByFig = new Map();
  let runningOcr = false;
  let equationByFig = new Map();
  let loadingEquation = false;
  let batchQueue = new Map();
  let batchApplying = false;
  let citationHighlight = null;
  let citationHighlightTimer = null;

  let extractOpts = {
    dpi: 220,
    format: "png",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    splitPanels: false,
    preserveVectors: false,
    tightLabelMasks: false,
    maskStyle: "solid",
    maskColorHex: "#18181b",
    tableFormat: "image"
  };

  let onKeyDownHandler = null;

  const isStandalone = () => !context?.specId;
  const getPageFigures = (pageNum) =>
    (docState?.fullFigures || []).filter((f) => Number(f.pageNumber) === Number(pageNum));
  const getSelectedFigure = () =>
    (docState?.fullFigures || []).find((f) => f.figureId === selectedFigureId) || null;

  const applyPresetFromContext = async () => {
    const preset = getSpecPdfPreset(context?.specTopic);
    let defaults = null;
    try {
      defaults = await rpc.call("pdf.config.get");
    } catch { /* ignore */ }

    extractOpts = {
      dpi: Number(defaults?.dpi) || 220,
      format: defaults?.format || "png",
      obfuscateLabels: disallowsBakedObfuscation(context?.specTopic) ? false : preset.obfuscateLabels,
      emitCoords: preset.emitCoords,
      includeCaption: preset.includeCaption,
      splitPanels: Boolean(defaults?.splitPanels),
      preserveVectors: Boolean(defaults?.preserveVectors),
      tightLabelMasks: Boolean(defaults?.tightLabelMasks),
      maskStyle: defaults?.maskStyle || "solid",
      maskColorHex: defaults?.maskColorHex || "#18181b",
      tableFormat: preset.tableFormat
    };
  };

  const discoverPdfs = async () => {
    try {
      const res = await rpc.call("workspace.discoverPdfs", {
        directory: appState.activeWorkspaceDir || undefined
      });
      discoveredPdfs = Array.isArray(res?.pdfs) ? res.pdfs : [];
    } catch {
      discoveredPdfs = [];
    }
  };

  const loadOutline = async () => {
    if (!docState?.documentId) return;
    outlineState = { source: "", nodes: [], loading: true };
    render();
    try {
      const res = await rpc.call("pdf.doc.outline", { documentId: docState.documentId });
      const nodes = Array.isArray(res?.nodes) ? res.nodes : [];
      outlineState = { source: res?.source || "none", nodes, loading: false };
      selectedOutlineKeys = new Set();
      for (const n of nodes) {
        selectedOutlineKeys.add(`${n.title}::${n.startPage}-${n.endPage}`);
      }
    } catch (err) {
      outlineState = { source: "none", nodes: [], loading: false };
      toast(err?.message || "Failed to load PDF outline.", "error");
    } finally {
      if (active) render();
    }
  };

  const runQualityCheck = async () => {
    if (!docState?.documentId) return;
    try {
      const res = await rpc.call("pdf.doc.check", { documentId: docState.documentId });
      const issues = Array.isArray(res?.issues) ? res.issues : [];
      const anomalies = issues.map((i) => ({
        code: i.code,
        severity: String(i.severity || "warning").toLowerCase(),
        message: i.message
      }));
      docState = {
        ...docState,
        anomalies,
        suspectPages: Array.isArray(res?.suspectPages) ? res.suspectPages : []
      };
      qualityDismissed = false;
      qualityExpanded = true;
      toast(anomalies.length === 0 ? "Quality check passed: no missing figures detected." : `Found ${anomalies.length} quality notice(s).`, anomalies.length === 0 ? "ok" : "warn");
      render();
    } catch (err) {
      toast(err?.message || "Quality check failed.", "error");
    }
  };

  const ensureEquationLoaded = async (fig) => {
    if (!fig?.figureId) return;
    const isFormula = String(fig.category || "").toLowerCase() === "formula" ||
      String(context?.specTopic || "").toLowerCase() === "equation";
    if (!isFormula) return;
    if (equationByFig.has(fig.figureId) || loadingEquation) return;
    loadingEquation = true;
    render();
    try {
      const res = await rpc.call("pdf.equation.extract", { figureId: fig.figureId, dpi: extractOpts.dpi });
      equationByFig.set(fig.figureId, {
        latex: res?.latex || "",
        confidence: Number(res?.confidence) || 0,
        source: res?.source || "geometry",
        recommendImageFallback: Boolean(res?.recommendImageFallback),
        preferImage: Boolean(res?.recommendImageFallback)
      });
    } catch (err) {
      equationByFig.set(fig.figureId, {
        latex: "",
        confidence: 0,
        source: "fallback",
        recommendImageFallback: true,
        preferImage: true
      });
      toast(err?.message || "Equation recognition fell back to image.", "warn");
    } finally {
      loadingEquation = false;
      if (active) render();
    }
  };

  const runFigureOcr = async () => {
    if (!selectedFigureId || runningOcr) return;
    runningOcr = true;
    busyMessage = "Running local Windows OCR...";
    render();
    try {
      const res = await rpc.call("pdf.figure.ocr", { figureId: selectedFigureId, dpi: Math.max(220, extractOpts.dpi) });
      const boxes = Array.isArray(res?.boxes) ? res.boxes : [];
      ocrResultByFig.set(selectedFigureId, {
        engine: res?.engine || "windows-ocr",
        fullText: res?.fullText || "",
        words: boxes
      });
      toast(boxes.length > 0 ? `Windows OCR detected ${boxes.length} text region(s).` : "Windows OCR found no text inside this crop.", boxes.length > 0 ? "ok" : "warn");
    } catch (err) {
      toast(err?.message || "Windows OCR failed.", "error");
    } finally {
      runningOcr = false;
      busyMessage = "";
      if (active) render();
    }
  };

  const convertOcrToMasks = async () => {
    if (!selectedFigureId) return;
    busyMessage = "Saving OCR detections as label masks...";
    render();
    try {
      const res = await rpc.call("pdf.figure.ocr", {
        figureId: selectedFigureId,
        saveAsMasks: true,
        dpi: Math.max(220, extractOpts.dpi),
        style: extractOpts.maskStyle,
        colorHex: extractOpts.maskColorHex
      });
      await refreshFigureMaskStage();
      toast(`Saved ${res?.savedMaskCount ?? 0} Windows OCR mask(s).`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to save OCR masks.", "error");
    } finally {
      busyMessage = "";
      if (active) render();
    }
  };

  const toggleBatchQueueItem = (fig) => {
    if (!fig?.figureId) return;
    if (batchQueue.has(fig.figureId)) {
      batchQueue.delete(fig.figureId);
    } else {
      batchQueue.set(fig.figureId, {
        figureId: fig.figureId,
        label: fig.label || fig.figureId,
        category: fig.category || "figure",
        pageNumber: fig.pageNumber || currentPage,
        specTopic: defaultSpecTopicForCategory(fig.category)
      });
    }
    render();
  };

  const handleBatchSend = async () => {
    if (batchQueue.size === 0 || batchApplying) return;
    if (!appState.activeWorkspaceDir) {
      toast("Activate a study workspace first to batch-add items.", "warn");
      return;
    }
    batchApplying = true;
    busyMessage = `Adding ${batchQueue.size} PDF item(s) to study session...`;
    render();
    try {
      const items = [];
      for (const entry of batchQueue.values()) {
        const eq = equationByFig.get(entry.figureId);
        items.push({
          figureId: entry.figureId,
          specTopic: entry.specTopic,
          equationLatex: entry.specTopic === "text" && eq?.latex ? eq.latex : undefined,
          preferEquationImage: entry.specTopic === "text" && Boolean(eq?.preferImage)
        });
      }
      const res = await rpc.call("pdf.workbench.batchApplyToSpec", {
        workspacePath: appState.activeWorkspaceDir,
        items,
        format: extractOpts.format,
        dpi: extractOpts.dpi
      });
      const updated = res?.session || res?.draft;
      if (updated) {
        setState({ draft: updated }, "pdf-workbench-batch-applied");
      }
      batchQueue.clear();
      toast(`Added ${res?.addedCount ?? items.length} item(s) to the active study session.`, "ok");
    } catch (err) {
      toast(err?.message || "Batch import failed.", "error");
    } finally {
      batchApplying = false;
      busyMessage = "";
      if (active) render();
    }
  };

  const handleUnpackSelected = async () => {
    if (!docState?.documentId || unpacking) return;
    if (!appState.activeWorkspaceDir) {
      toast("Activate a study workspace first to unpack chapters.", "warn");
      return;
    }
    const flatNodes = [];
    const collectNodes = (list) => {
      for (const n of list || []) {
        const key = `${n.title}::${n.startPage}-${n.endPage}`;
        if (selectedOutlineKeys.has(key)) {
          flatNodes.push({ title: n.title, startPage: n.startPage, endPage: n.endPage });
        }
        if (Array.isArray(n.children) && n.children.length > 0) collectNodes(n.children);
      }
    };
    collectNodes(outlineState?.nodes || []);

    unpacking = true;
    busyMessage = flatNodes.length > 0 ? `Unpacking ${flatNodes.length} section(s)...` : "Unpacking document into session...";
    render();
    try {
      const res = await rpc.call("pdf.workbench.unpackToSession", {
        documentId: docState.documentId,
        workspacePath: appState.activeWorkspaceDir,
        sections: flatNodes.length > 0 ? flatNodes : undefined,
        includeText: unpackOpts.includeText,
        includeFigures: unpackOpts.includeFigures,
        includeTables: unpackOpts.includeTables,
        includeEquations: unpackOpts.includeEquations,
        format: extractOpts.format,
        dpi: extractOpts.dpi
      });
      const updated = res?.session || res?.draft;
      if (updated) {
        setState({ draft: updated }, "pdf-workbench-unpacked");
      }
      toast(`Unpacked ${res?.sectionsCreated ?? 1} section(s) (${res?.specsCreated ?? 0} spec(s)) with page citations.`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to unpack sections.", "error");
    } finally {
      unpacking = false;
      busyMessage = "";
      if (active) render();
    }
  };

  const loadDocument = async (pdfPath, { refresh = false, password = undefined, targetPage = null, targetFigureId = "" } = {}) => {
    if (!pdfPath) return;
    selectedPdfPath = pdfPath;
    passwordPrompt = null;
    busyMessage = `Indexing ${pdfPath.split(/[\\/]/).pop()}...`;
    render();
    try {
      const res = await rpc.call("pdf.doc.ingest", {
        pdfPath,
        workspaceDirectory: appState.activeWorkspaceDir || undefined,
        refresh,
        password
      });
      docState = res;
      stage = "page";
      pageDrawMode = false;
      maskDrawMode = "none";
      polyDraftPts = [];
      figurePreview = null;
      figureDetail = null;
      labelOverrides = {};
      outlineState = null;
      selectedOutlineKeys = new Set();
      ocrResultByFig.clear();
      equationByFig.clear();
      batchQueue.clear();
      qualityDismissed = false;
      qualityExpanded = true;

      const figs = Array.isArray(res?.fullFigures) ? res.fullFigures : [];
      if (targetFigureId && figs.some((f) => f.figureId === targetFigureId)) {
        const hit = figs.find((f) => f.figureId === targetFigureId);
        selectedFigureId = hit.figureId;
        currentPage = targetPage || hit.pageNumber || 1;
      } else if (targetPage && targetPage >= 1 && targetPage <= (res?.pageCount || 1)) {
        currentPage = targetPage;
        const onPage = figs.find((f) => Number(f.pageNumber) === Number(targetPage));
        selectedFigureId = onPage ? onPage.figureId : (figs[0]?.figureId || "");
      } else if (figs.length > 0) {
        const specLow = String(context?.specTopic || "").toLowerCase();
        const preferred = specLow === "table"
          ? figs.find((f) => String(f.category || "").toLowerCase() === "table") || figs[0]
          : specLow === "equation"
            ? figs.find((f) => String(f.category || "").toLowerCase() === "formula") || figs[0]
            : figs[0];
        selectedFigureId = preferred.figureId;
        currentPage = preferred.pageNumber || 1;
      } else {
        selectedFigureId = "";
        currentPage = 1;
      }
      await renderCurrentPage();
      const sel = getSelectedFigure();
      if (sel) void ensureEquationLoaded(sel);
    } catch (err) {
      const code = String(err?.code || "");
      const msg = String(err?.message || "Failed to index PDF.");
      if (code === "Document.PasswordRequired" || code === "Document.InvalidPassword" || /password/i.test(msg)) {
        docState = null;
        passwordPrompt = { pdfPath, errorMessage: msg };
      } else {
        toast(msg, "error");
      }
    } finally {
      busyMessage = "";
      if (active) render();
    }
  };

  const refreshDocFigures = async () => {
    if (!docState?.documentId) return;
    try {
      const res = await rpc.call("pdf.doc.get", { documentId: docState.documentId, view: "full" });
      if (res?.fullFigures) {
        docState = {
          ...docState,
          pages: res.pages || docState.pages,
          fullFigures: res.fullFigures,
          figureCount: res.fullFigures.length
        };
      }
    } catch { /* ignore */ }
  };

  const renderCurrentPage = async () => {
    if (!docState?.documentId) return;
    busyMessage = `Rendering page ${currentPage}...`;
    render();
    try {
      renderedPage = await rpc.call("pdf.page.render", {
        documentId: docState.documentId,
        pageNumber: currentPage,
        dpi: 144,
        overlay: false
      });
    } catch (err) {
      toast(err.message || "Failed to render PDF page.", "error");
      renderedPage = null;
    } finally {
      busyMessage = "";
      if (active) render();
    }
  };

  const enterMaskStage = async () => {
    if (!selectedFigureId) {
      toast("Select or draw a figure bounding box first.", "warn");
      return;
    }
    stage = "masks";
    maskDrawMode = "none";
    polyDraftPts = [];
    maskTab = "canvas";
    zoomPct = 100;
    await refreshFigureMaskStage();
  };

  const refreshFigureMaskStage = async () => {
    if (!selectedFigureId) return;
    busyMessage = "Rendering cropped figure & masks...";
    render();
    try {
      const [detailRes, extractRes] = await Promise.all([
        rpc.call("pdf.doc.get", { figureId: selectedFigureId, view: "full" }),
        rpc.call("pdf.figure.extract", {
          figureId: selectedFigureId,
          useTempOutput: true,
          dpi: extractOpts.dpi,
          format: extractOpts.format,
          includeCaption: extractOpts.includeCaption,
          obfuscateAllLabels: false,
          ignoreSavedMasks: true,
          includeMetadata: true,
          tableFormat: extractOpts.tableFormat,
          tightLabelMasks: extractOpts.tightLabelMasks,
          preserveVectors: extractOpts.preserveVectors
        })
      ]);

      figureDetail = detailRes?.figure || null;
      const firstPrev = extractRes?.previews?.[0] || null;
      figurePreview = firstPrev
        ? {
            previewUrl: firstPrev.previewUrl,
            imagePath: firstPrev.figure?.imagePath || "",
            pixelWidth: firstPrev.figure?.pixelWidth || 0,
            pixelHeight: firstPrev.figure?.pixelHeight || 0,
            markdownContent: firstPrev.markdownContent || "",
            figure: firstPrev.figure
          }
        : null;

      const nextOverrides = { ...labelOverrides };
      for (const m of figureDetail?.labelMasks || []) {
        if (!(m.index in nextOverrides)) {
          nextOverrides[m.index] = m.labelText || "";
        }
      }
      labelOverrides = nextOverrides;
    } catch (err) {
      toast(err.message || "Failed to load figure mask editor.", "error");
    } finally {
      busyMessage = "";
      if (active) render();
    }
  };

  const handleApplyOrExport = async () => {
    if (!selectedFigureId) {
      toast("Select a figure bounding box first.", "warn");
      return;
    }
    if (applying) return;
    applying = true;
    render();
    try {
      if (isStandalone()) {
        const res = await rpc.call("pdf.figure.extract", {
          figureId: selectedFigureId,
          workspacePath: appState.activeWorkspaceDir || undefined,
          outputSubdirectory: appState.activeWorkspaceDir ? "assets" : undefined,
          dpi: extractOpts.dpi,
          format: extractOpts.format,
          includeCaption: extractOpts.includeCaption,
          obfuscateAllLabels: extractOpts.obfuscateLabels,
          obfuscateStyle: extractOpts.maskStyle,
          obfuscateColorHex: extractOpts.maskColorHex,
          emitCoords: extractOpts.emitCoords,
          tightLabelMasks: extractOpts.tightLabelMasks,
          splitPanels: extractOpts.splitPanels,
          preserveVectors: extractOpts.preserveVectors,
          tableFormat: extractOpts.tableFormat
        });
        const count = res?.figures?.length || 0;
        toast(`Saved ${count} figure asset(s) to ${res?.outputDirectory || "workspace assets"}.`, "ok");
        return;
      }

      const res = await rpc.call("pdf.workbench.applyToSpec", {
        figureId: selectedFigureId,
        workspacePath: appState.activeWorkspaceDir || undefined,
        componentId: context.componentId,
        specId: context.specId,
        specTopic: context.specTopic,
        existingData: context.existingData || undefined,
        dpi: extractOpts.dpi,
        format: extractOpts.format,
        obfuscateLabels: extractOpts.obfuscateLabels,
        emitCoords: extractOpts.emitCoords,
        includeCaption: extractOpts.includeCaption,
        tightLabelMasks: extractOpts.tightLabelMasks,
        maskStyle: extractOpts.maskStyle,
        maskColorHex: extractOpts.maskColorHex,
        splitPanels: extractOpts.splitPanels,
        preserveVectors: extractOpts.preserveVectors,
        tableFormat: extractOpts.tableFormat,
        labelOverrides,
        equationLatex: equationByFig.get(selectedFigureId)?.latex || undefined,
        preferEquationImage: Boolean(equationByFig.get(selectedFigureId)?.preferImage)
      });

      if (res?.draft) {
        setState({ draft: res.draft }, "pdf-workbench-applied");
      }
      toast(`Applied extracted figure to ${context.specLabel || context.specTopic}.`, "ok");
      const appliedCallback = context?.onApplied;
      const returnView = context?.returnView || "create";
      onReturn?.(returnView, () => {
        appliedCallback?.(res);
      });
    } catch (err) {
      toast(err.message || "Failed to apply figure to spec.", "error");
    } finally {
      applying = false;
      if (active) render();
    }
  };

  const goBack = () => {
    const returnView = context?.returnView || "landing";
    const onCancel = context?.onCancel;
    onReturn?.(returnView, () => {
      onCancel?.();
    });
    return true;
  };

  const render = () => {
    const preset = getSpecPdfPreset(context?.specTopic);
    const titleLabel = isStandalone()
      ? "PDF Workbench · Asset Export"
      : `PDF Workbench · ${context.specLabel || context.specTopic}`;
    const primaryCta = isStandalone()
      ? (appState.activeWorkspaceDir ? "Save to Workspace Assets" : "Export Figure")
      : `Apply to ${context.specLabel || context.specTopic}`;
    const pageFigs = getPageFigures(currentPage);
    const selFig = getSelectedFigure();
    const anomalyCount = docState?.anomalies?.length || 0;
    const suspectSet = new Set(docState?.suspectPages || []);
    const pageCount = docState?.pageCount || 0;
    const pageFigCountMap = new Map();
    for (const f of docState?.fullFigures || []) {
      pageFigCountMap.set(f.pageNumber, (pageFigCountMap.get(f.pageNumber) || 0) + 1);
    }

    containerEl.innerHTML = `
      <div class="pdf-wb-shell">
        <div class="pdf-wb-topbar">
          <div class="row gap-8 wrap">
            <button type="button" id="wbBtnBack" class="btn btn-h30 btn-ghost">&larr; Back</button>
            <strong style="font-size:14px;">${esc(titleLabel)}</strong>
            ${!isStandalone() ? `<span class="pill pill-accent" title="${esc(preset.summary)}">${esc(preset.label)}</span>` : ""}
            ${busyMessage ? `<span class="pill">${esc(busyMessage)}</span>` : ""}
          </div>
          <div class="row gap-8 wrap">
            <div class="segmented segmented-inline">
              <button type="button" class="seg-btn ${stage === "page" ? "active" : ""}" id="wbStagePage">1. Page &amp; Boxes</button>
              <button type="button" class="seg-btn ${stage === "masks" ? "active" : ""}" id="wbStageMasks" ${!selectedFigureId ? "disabled" : ""}>2. Figure &amp; Masks</button>
            </div>
            <button type="button" id="wbBtnApply" class="btn btn-h30 btn-primary" ${!selectedFigureId || applying ? "disabled" : ""} title="Ctrl+Enter">
              ${applying ? "Applying..." : esc(primaryCta)}
            </button>
          </div>
        </div>

        <div class="pdf-wb-sourcebar">
          <select id="wbPdfSelect" class="select select-h30" style="min-width:220px;max-width:340px;" aria-label="Workspace or Vault PDFs">
            <option value="">Choose a session / Vault PDF...</option>
            ${discoveredPdfs.map((p) => `
              <option value="${esc(p.fullPath)}" ${p.fullPath === selectedPdfPath ? "selected" : ""}>
                ${esc(p.fileName)}${p.pdfCacheKey ? " [Indexed]" : ""}
              </option>
            `).join("")}
          </select>
          <input id="wbPdfPathInput" type="text" class="input input-sm" style="flex:1 1 200px;" value="${esc(selectedPdfPath)}" placeholder="Or browse any PDF file on disk..." />
          <button type="button" id="wbBtnBrowsePdf" class="btn btn-h30 btn-ghost">Browse PDF...</button>
          <button type="button" id="wbBtnIndexPdf" class="btn btn-h30 btn-ghost" ${!selectedPdfPath ? "disabled" : ""}>${docState ? "Re-index" : "Open &amp; Index"}</button>
          ${docState ? `<button type="button" id="wbBtnQualityCheck" class="btn btn-h30 btn-ghost" title="Scan for missing figures or numbering gaps">Check Quality</button>` : ""}
          ${docState ? `<span class="pill">${esc(docState.inferenceEngine || "pdfium")}</span>` : ""}
          ${anomalyCount > 0 ? `<button type="button" id="wbQualityPillBtn" class="pill pill-warn" style="cursor:pointer;border:none;" title="Toggle Quality Check banner">${anomalyCount} quality notice(s)</button>` : ""}
        </div>

        ${docState && !qualityDismissed && (anomalyCount > 0 || (docState.suspectPages?.length || 0) > 0) ? `
          <div class="pdf-wb-quality-banner" id="wbQualityBanner">
            <div class="pdf-wb-quality-head">
              <div class="row gap-8 wrap">
                <strong>Quality Check: ${anomalyCount} notice(s)</strong>
                ${(docState.suspectPages || []).length > 0 ? `
                  <div class="pdf-wb-suspect-chips">
                    <span class="muted">Suspect pages (click to jump &amp; draw):</span>
                    ${(docState.suspectPages || []).map((p) => `<button type="button" class="pdf-wb-suspect-chip" data-wb-suspect-page="${p}">p. ${p}</button>`).join("")}
                  </div>
                ` : ""}
              </div>
              <div class="row gap-6">
                <button type="button" id="wbToggleQuality" class="btn btn-xs btn-ghost">${qualityExpanded ? "Hide Details" : "Show Details"}</button>
                <button type="button" id="wbDismissQuality" class="btn btn-xs btn-ghost" title="Dismiss banner">&times;</button>
              </div>
            </div>
            ${qualityExpanded && anomalyCount > 0 ? `
              <div class="pdf-wb-quality-list">
                ${docState.anomalies.slice(0, 6).map((a) => `<div>&bull; ${esc(a.message)}</div>`).join("")}
              </div>
            ` : ""}
          </div>
        ` : ""}

        ${passwordPrompt ? `
          <div class="pdf-wb-canvas-viewport">
            <div class="pdf-wb-password-card">
              <h3 style="margin:0;">Password-Protected PDF</h3>
              <p class="muted" style="margin:0;font-size:12.5px;line-height:1.45;">
                ${esc(passwordPrompt.errorMessage || "Enter the document password to unlock and index this PDF.")}
              </p>
              <label class="field">
                <span>PDF Password</span>
                <input id="wbPdfPasswordInput" type="password" class="input input-sm" placeholder="Enter password..." autocomplete="off" />
              </label>
              <div class="row gap-8">
                <button type="button" id="wbUnlockPdfBtn" class="btn btn-h30 btn-primary">Unlock &amp; Index</button>
                <button type="button" id="wbCancelPasswordBtn" class="btn btn-h30 btn-ghost">Cancel</button>
              </div>
            </div>
          </div>
        ` : !docState ? `
          <div class="pdf-wb-canvas-viewport">
            <div class="pdf-wb-empty">
              <span class="landing-icon" data-icon="ui/wand"></span>
              <h3 style="margin:0;">Select a PDF to launch the Workbench</h3>
              <p class="muted" style="margin:0;font-size:12.5px;line-height:1.5;">
                ${esc(preset.summary)}
              </p>
              <div class="row gap-8 mt-8">
                <button type="button" id="wbEmptyBrowse" class="btn btn-h30 btn-primary">Browse PDF...</button>
                ${discoveredPdfs.length > 0 ? `<button type="button" id="wbEmptyFirstPdf" class="btn btn-h30 btn-ghost">Open ${esc(discoveredPdfs[0].fileName)}</button>` : ""}
              </div>
            </div>
          </div>
        ` : `
          <div class="pdf-wb-body">
            <aside class="pdf-wb-rail">
              <div class="segmented segmented-inline" style="width:100%;">
                <button type="button" class="seg-btn ${railTab === "figures" ? "active" : ""}" id="wbRailTabFigures" style="flex:1;">Figures</button>
                <button type="button" class="seg-btn ${railTab === "outline" ? "active" : ""}" id="wbRailTabOutline" style="flex:1;">Outline</button>
              </div>

              ${railTab === "outline" ? renderOutlineRailHtml({ outlineState, selectedOutlineKeys, unpackOpts, unpacking }) : `
              <div>
                <div class="row-between mb-6">
                  <strong style="font-size:12px;">Pages (${pageCount})</strong>
                  <div class="row gap-4">
                    <button type="button" class="btn btn-xs btn-ghost" id="wbPrevPage" ${currentPage <= 1 ? "disabled" : ""}>&larr;</button>
                    <input type="number" id="wbPageJump" class="input input-sm" style="width:54px;height:24px;padding:0 4px;text-align:center;" min="1" max="${Math.max(1, pageCount)}" value="${currentPage}" aria-label="Jump to page number" />
                    <span class="muted" style="font-size:11.5px;">/${pageCount}</span>
                    <button type="button" class="btn btn-xs btn-ghost" id="wbNextPage" ${currentPage >= pageCount ? "disabled" : ""}>&rarr;</button>
                  </div>
                </div>
                <div class="pdf-wb-page-chips">
                  ${(() => {
                    const maxChips = 80;
                    const half = Math.floor(maxChips / 2);
                    const start = pageCount <= maxChips ? 1 : Math.max(1, Math.min(pageCount - maxChips + 1, currentPage - half));
                    const end = Math.min(pageCount, start + maxChips - 1);
                    const chips = [];
                    for (let p = start; p <= end; p++) {
                      const c = pageFigCountMap.get(p) || 0;
                      const cls = [
                        "pdf-wb-page-chip",
                        p === currentPage ? "active" : "",
                        c > 0 ? "has-figs" : "",
                        suspectSet.has(p) ? "suspect" : ""
                      ].filter(Boolean).join(" ");
                      chips.push(`<button type="button" class="${cls}" data-wb-page="${p}" title="Page ${p}${c ? ` (${c} figure(s))` : ""}">${p}</button>`);
                    }
                    return chips.join("");
                  })()}
                </div>
              </div>

              <div class="menu-divider"></div>

              <div style="flex:1 1 auto;min-height:0;">
                <div class="row-between mb-6">
                  <strong style="font-size:12px;">Figures on Page ${currentPage} (${pageFigs.length})</strong>
                  <span class="muted" style="font-size:11px;">${docState.fullFigures?.length || 0} total</span>
                </div>
                <div class="pdf-wb-fig-list">
                  ${pageFigs.length === 0
                    ? `<div class="muted" style="font-size:11.5px;">No boxes on this page yet. Click <strong>+ Draw Box</strong> to outline one manually.</div>`
                    : pageFigs.map((f) => `
                        <div class="pdf-wb-fig-item ${f.figureId === selectedFigureId ? "selected" : ""}" data-wb-fig="${esc(f.figureId)}">
                          <div class="row-between gap-4">
                            <label class="pdf-wb-fig-check-row" style="cursor:pointer;">
                              <input type="checkbox" data-wb-batch-check="${esc(f.figureId)}" ${batchQueue.has(f.figureId) ? "checked" : ""} title="Queue for batch send to study draft" />
                              <strong style="font-size:12px;">${esc(f.label || f.figureId)}</strong>
                            </label>
                            <span class="pill" style="font-size:10px;">${esc(f.category)}</span>
                          </div>
                          ${f.caption ? `<div class="muted" style="font-size:11px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(f.caption)}</div>` : ""}
                        </div>
                      `).join("")}
                </div>
              </div>
              `}
            </aside>

            <main class="pdf-wb-stage-wrap">
              ${stage === "page"
                ? renderPageStageHtml({ pageFigs, renderedPage, currentPage, selectedFigureId, pageDrawMode, citationHighlight })
                : renderMaskStageHtml({ figureDetail, figurePreview, selectedFigureId, runningOcr, ocrResultByFig, maskDrawMode, polyDraftPts, maskTab, zoomPct, extractOpts, activeMaskIndex, labelOverrides })}
            </main>

            <aside class="pdf-wb-inspector">
              ${stage === "page"
                ? renderPageInspectorHtml({ selFig, preset, context, batchQueue, equationByFig, loadingEquation, extractOpts })
                : renderMaskInspectorHtml({ figureDetail, context, extractOpts, activeMaskIndex, labelOverrides })}
            </aside>
          </div>
          ${batchQueue.size > 0 ? renderBatchTrayHtml({ batchQueue, batchApplying }) : ""}
        `}
      </div>
    `;

    hydrateIcons(containerEl);
    bindEvents(pageFigs, selFig);
  };

  const bindEvents = (pageFigs, selFig) => {
    containerEl.querySelector("#wbBtnBack")?.addEventListener("click", goBack);
    containerEl.querySelector("#wbBtnApply")?.addEventListener("click", () => void handleApplyOrExport());

    containerEl.querySelector("#wbStagePage")?.addEventListener("click", () => {
      stage = "page";
      render();
    });
    containerEl.querySelector("#wbStageMasks")?.addEventListener("click", () => void enterMaskStage());
    containerEl.querySelector("#wbGoMasksBtn")?.addEventListener("click", () => void enterMaskStage());
    containerEl.querySelector("#wbBackToPageStage")?.addEventListener("click", () => {
      stage = "page";
      render();
    });

    const browsePdf = async () => {
      try {
        const res = await rpc.call("shell.dialog.openFile", {
          title: "Select Source PDF",
          filter: "PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*"
        });
        if (res?.path) {
          await loadDocument(res.path);
        }
      } catch (err) {
        toast(err.message, "error");
      }
    };

    containerEl.querySelector("#wbBtnBrowsePdf")?.addEventListener("click", browsePdf);
    containerEl.querySelector("#wbEmptyBrowse")?.addEventListener("click", browsePdf);
    containerEl.querySelector("#wbEmptyFirstPdf")?.addEventListener("click", () => {
      if (discoveredPdfs[0]?.fullPath) void loadDocument(discoveredPdfs[0].fullPath);
    });
    containerEl.querySelector("#wbPdfSelect")?.addEventListener("change", (e) => {
      const p = e.target.value;
      if (p) void loadDocument(p);
    });
    containerEl.querySelector("#wbPdfPathInput")?.addEventListener("change", (e) => {
      selectedPdfPath = e.target.value.trim();
    });
    containerEl.querySelector("#wbBtnIndexPdf")?.addEventListener("click", () => {
      const p = containerEl.querySelector("#wbPdfPathInput")?.value.trim() || selectedPdfPath;
      if (p) void loadDocument(p, { refresh: Boolean(docState) });
    });

    containerEl.querySelector("#wbPrevPage")?.addEventListener("click", () => {
      if (currentPage > 1) {
        currentPage--;
        void renderCurrentPage();
      }
    });
    containerEl.querySelector("#wbNextPage")?.addEventListener("click", () => {
      if (docState && currentPage < docState.pageCount) {
        currentPage++;
        void renderCurrentPage();
      }
    });
    containerEl.querySelector("#wbPageJump")?.addEventListener("change", (e) => {
      if (!docState) return;
      const target = Math.max(1, Math.min(docState.pageCount, parseInt(e.target.value, 10) || 1));
      e.target.value = String(target);
      if (target !== currentPage) {
        currentPage = target;
        stage = "page";
        void renderCurrentPage();
      }
    });
    for (const chip of containerEl.querySelectorAll("[data-wb-page]")) {
      chip.addEventListener("click", () => {
        const p = Number(chip.dataset.wbPage);
        if (p && p !== currentPage) {
          currentPage = p;
          stage = "page";
          void renderCurrentPage();
        }
      });
    }

    containerEl.querySelector("#wbUnlockPdfBtn")?.addEventListener("click", () => {
      const pw = containerEl.querySelector("#wbPdfPasswordInput")?.value || "";
      if (!pw) { toast("Enter a password first.", "warn"); return; }
      const p = passwordPrompt?.pdfPath || selectedPdfPath;
      void loadDocument(p, { refresh: true, password: pw });
    });
    containerEl.querySelector("#wbPdfPasswordInput")?.addEventListener("keydown", (e) => {
      if (e.key === "Enter") containerEl.querySelector("#wbUnlockPdfBtn")?.click();
    });
    containerEl.querySelector("#wbCancelPasswordBtn")?.addEventListener("click", () => {
      passwordPrompt = null;
      render();
    });

    containerEl.querySelector("#wbBtnQualityCheck")?.addEventListener("click", () => void runQualityCheck());
    containerEl.querySelector("#wbQualityPillBtn")?.addEventListener("click", () => {
      qualityDismissed = false;
      qualityExpanded = !qualityExpanded;
      render();
    });
    containerEl.querySelector("#wbToggleQuality")?.addEventListener("click", () => {
      qualityExpanded = !qualityExpanded;
      render();
    });
    containerEl.querySelector("#wbDismissQuality")?.addEventListener("click", () => {
      qualityDismissed = true;
      render();
    });
    for (const sChip of containerEl.querySelectorAll("[data-wb-suspect-page]")) {
      sChip.addEventListener("click", () => {
        const p = Number(sChip.dataset.wbSuspectPage);
        if (!p) return;
        currentPage = p;
        stage = "page";
        pageDrawMode = true;
        void renderCurrentPage();
      });
    }

    containerEl.querySelector("#wbRailTabFigures")?.addEventListener("click", () => {
      railTab = "figures";
      render();
    });
    containerEl.querySelector("#wbRailTabOutline")?.addEventListener("click", () => {
      railTab = "outline";
      if (!outlineState) void loadOutline();
      else render();
    });
    containerEl.querySelector("#wbOutlineSelectAll")?.addEventListener("click", () => {
      const addAll = (list) => {
        for (const n of list || []) {
          selectedOutlineKeys.add(`${n.title}::${n.startPage}-${n.endPage}`);
          addAll(n.children);
        }
      };
      addAll(outlineState?.nodes || []);
      render();
    });
    containerEl.querySelector("#wbOutlineSelectNone")?.addEventListener("click", () => {
      selectedOutlineKeys.clear();
      render();
    });
    for (const cb of containerEl.querySelectorAll("[data-wb-outline-key]")) {
      cb.addEventListener("change", (e) => {
        const key = cb.dataset.wbOutlineKey;
        if (e.target.checked) selectedOutlineKeys.add(key);
        else selectedOutlineKeys.delete(key);
        render();
      });
    }
    for (const jmp of containerEl.querySelectorAll("[data-wb-outline-jump]")) {
      jmp.addEventListener("click", () => {
        const p = Number(jmp.dataset.wbOutlineJump);
        if (p && p !== currentPage) {
          currentPage = p;
          stage = "page";
          void renderCurrentPage();
        }
      });
    }
    containerEl.querySelector("#wbUnpackText")?.addEventListener("change", (e) => { unpackOpts.includeText = e.target.checked; });
    containerEl.querySelector("#wbUnpackFigs")?.addEventListener("change", (e) => { unpackOpts.includeFigures = e.target.checked; });
    containerEl.querySelector("#wbUnpackTables")?.addEventListener("change", (e) => { unpackOpts.includeTables = e.target.checked; });
    containerEl.querySelector("#wbUnpackEqs")?.addEventListener("change", (e) => { unpackOpts.includeEquations = e.target.checked; });
    containerEl.querySelector("#wbBtnUnpackSelected")?.addEventListener("click", () => void handleUnpackSelected());

    for (const cb of containerEl.querySelectorAll("[data-wb-batch-check]")) {
      cb.addEventListener("click", (e) => e.stopPropagation());
      cb.addEventListener("change", () => {
        const fig = (docState?.fullFigures || []).find((f) => f.figureId === cb.dataset.wbBatchCheck);
        if (fig) toggleBatchQueueItem(fig);
      });
    }
    containerEl.querySelector("#wbToggleBatchCurrent")?.addEventListener("click", () => {
      if (selFig) toggleBatchQueueItem(selFig);
    });
    for (const sel of containerEl.querySelectorAll("[data-wb-batch-topic]")) {
      sel.addEventListener("change", (e) => {
        const entry = batchQueue.get(sel.dataset.wbBatchTopic);
        if (entry) entry.specTopic = e.target.value;
      });
    }
    for (const rm of containerEl.querySelectorAll("[data-wb-batch-rm]")) {
      rm.addEventListener("click", () => {
        batchQueue.delete(rm.dataset.wbBatchRm);
        render();
      });
    }
    containerEl.querySelector("#wbBatchClearBtn")?.addEventListener("click", () => {
      batchQueue.clear();
      render();
    });
    containerEl.querySelector("#wbBatchSendBtn")?.addEventListener("click", () => void handleBatchSend());

    containerEl.querySelector("#wbReExtractEquation")?.addEventListener("click", () => {
      if (!selFig) return;
      equationByFig.delete(selFig.figureId);
      void ensureEquationLoaded(selFig);
    });
    containerEl.querySelector("#wbEquationLatex")?.addEventListener("input", (e) => {
      if (!selFig) return;
      const prev = equationByFig.get(selFig.figureId) || { latex: "", confidence: 1, source: "manual", recommendImageFallback: false, preferImage: false };
      prev.latex = e.target.value;
      equationByFig.set(selFig.figureId, prev);
      const previewEl = containerEl.querySelector("#wbKatexPreview");
      if (previewEl) previewEl.innerHTML = renderLatexPreviewHtml(prev.latex);
    });
    containerEl.querySelector("#wbEquationImgFallback")?.addEventListener("change", (e) => {
      if (!selFig) return;
      const prev = equationByFig.get(selFig.figureId) || { latex: "", confidence: 0, source: "manual", recommendImageFallback: false, preferImage: false };
      prev.preferImage = e.target.checked;
      equationByFig.set(selFig.figureId, prev);
    });

    for (const item of containerEl.querySelectorAll("[data-wb-fig]")) {
      item.addEventListener("click", () => {
        selectedFigureId = item.dataset.wbFig || "";
        const nextFig = getSelectedFigure();
        if (nextFig) void ensureEquationLoaded(nextFig);
        if (stage === "masks") void refreshFigureMaskStage();
        else render();
      });
    }

    containerEl.querySelector("#wbOptDpi")?.addEventListener("change", (e) => {
      extractOpts.dpi = Math.max(72, Math.min(600, parseInt(e.target.value, 10) || 220));
    });
    containerEl.querySelector("#wbOptFormat")?.addEventListener("change", (e) => {
      extractOpts.format = e.target.value || "png";
    });
    containerEl.querySelector("#wbOptMask")?.addEventListener("change", (e) => {
      extractOpts.obfuscateLabels = disallowsBakedObfuscation(context?.specTopic) ? false : e.target.checked;
      if (stage === "masks") render();
    });
    containerEl.querySelector("#wbOptCoords")?.addEventListener("change", (e) => {
      extractOpts.emitCoords = e.target.checked;
    });
    containerEl.querySelector("#wbOptCaption")?.addEventListener("change", (e) => {
      extractOpts.includeCaption = e.target.checked;
    });
    containerEl.querySelector("#wbOptSplit")?.addEventListener("change", (e) => {
      extractOpts.splitPanels = e.target.checked;
    });
    containerEl.querySelector("#wbOptVectors")?.addEventListener("change", (e) => {
      extractOpts.preserveVectors = e.target.checked;
    });
    containerEl.querySelector("#wbOptTightMasks")?.addEventListener("change", (e) => {
      extractOpts.tightLabelMasks = e.target.checked;
    });
    containerEl.querySelector("#wbMaskStyle")?.addEventListener("change", (e) => {
      extractOpts.maskStyle = e.target.value || "solid";
      if (stage === "masks") render();
    });
    containerEl.querySelector("#wbMaskColor")?.addEventListener("change", (e) => {
      extractOpts.maskColorHex = e.target.value || "#18181b";
      if (stage === "masks") render();
    });

    containerEl.querySelector("#wbSaveFigMeta")?.addEventListener("click", async () => {
      if (!selectedFigureId) return;
      try {
        await rpc.call("pdf.figure.patch", {
          figureId: selectedFigureId,
          category: containerEl.querySelector("#wbFigCat")?.value || undefined,
          figureNumber: containerEl.querySelector("#wbFigNum")?.value.trim() || undefined,
          caption: containerEl.querySelector("#wbFigCaption")?.value.trim() || undefined
        });
        await refreshDocFigures();
        toast("Saved figure metadata.", "ok");
        render();
      } catch (err) {
        toast(err.message, "error");
      }
    });

    containerEl.querySelector("#wbDeleteFig")?.addEventListener("click", async () => {
      if (!selectedFigureId) return;
      try {
        await rpc.call("pdf.figure.delete", { figureId: selectedFigureId });
        selectedFigureId = "";
        await refreshDocFigures();
        const nextPageFigs = getPageFigures(currentPage);
        if (nextPageFigs.length > 0) selectedFigureId = nextPageFigs[0].figureId;
        toast("Removed figure bounding box.", "ok");
        render();
      } catch (err) {
        toast(err.message, "error");
      }
    });

    containerEl.querySelector("#wbToggleDrawBox")?.addEventListener("click", () => {
      pageDrawMode = !pageDrawMode;
      render();
    });

    bindPageBoxInteractions(containerEl, {
      pageFigs,
      renderedPage,
      docState,
      currentPage,
      context,
      getPageDrawMode: () => pageDrawMode,
      setPageDrawMode: (v) => { pageDrawMode = v; },
      getSelectedFigureId: () => selectedFigureId,
      setSelectedFigureId: (v) => { selectedFigureId = v; },
      refreshDocFigures,
      render
    });

    bindMaskStageInteractions(containerEl, {
      stage,
      selectedFigureId,
      figureDetail,
      extractOpts,
      labelOverrides,
      getMaskDrawMode: () => maskDrawMode,
      setMaskDrawMode: (v) => { maskDrawMode = v; },
      getPolyDraftPts: () => polyDraftPts,
      setPolyDraftPts: (v) => { polyDraftPts = v; },
      setMaskTab: (v) => { maskTab = v; },
      getZoomPct: () => zoomPct,
      setZoomPct: (v) => { zoomPct = v; },
      setActiveMaskIndex: (v) => { activeMaskIndex = v; },
      clearLabelOverrides: () => { labelOverrides = {}; },
      runFigureOcr,
      convertOcrToMasks,
      refreshFigureMaskStage,
      render
    });
  };

  return {
    openWithContext: async (ctx) => {
      context = ctx || {};
      await applyPresetFromContext();
      await discoverPdfs();
      const targetPdf = context.pdfPath || selectedPdfPath || discoveredPdfs[0]?.fullPath || "";
      const targetPage = Number(context.targetPage) || null;
      const targetFigureId = context.targetFigureId || "";

      if (citationHighlightTimer) {
        clearTimeout(citationHighlightTimer);
        citationHighlightTimer = null;
      }
      if (targetPage && Array.isArray(context.highlightRegion) && context.highlightRegion.length === 4) {
        citationHighlight = { pageNumber: targetPage, region: context.highlightRegion };
        citationHighlightTimer = setTimeout(() => {
          citationHighlight = null;
          if (active) render();
        }, 4500);
      } else {
        citationHighlight = null;
      }

      if (targetPdf && (!docState || targetPdf !== selectedPdfPath)) {
        await loadDocument(targetPdf, { targetPage, targetFigureId });
      } else if (docState && (targetPage || targetFigureId)) {
        stage = "page";
        if (targetFigureId) selectedFigureId = targetFigureId;
        if (targetPage && targetPage !== currentPage) {
          currentPage = Math.max(1, Math.min(docState.pageCount || 1, targetPage));
          await renderCurrentPage();
        } else {
          render();
        }
      } else {
        render();
      }
    },
    getTitleLabel: () => {
      if (!context?.specId) return "PDF Workbench";
      return `PDF Workbench · ${context.specLabel || context.specTopic}`;
    },
    setProgress: (payload) => {
      if (!active || !payload?.message) return;
      busyMessage = payload.message;
      render();
    },
    clearCacheState: () => {
      docState = null;
      renderedPage = null;
      selectedFigureId = "";
      figurePreview = null;
      figureDetail = null;
    },
    render,
    onActivate: () => {
      active = true;
      onKeyDownHandler = (e) => {
        if (!active) return;
        if ((e.ctrlKey || e.metaKey) && e.key === "Enter") {
          e.preventDefault();
          void handleApplyOrExport();
        }
      };
      window.addEventListener("keydown", onKeyDownHandler);
    },
    onDeactivate: () => {
      active = false;
      if (onKeyDownHandler) {
        window.removeEventListener("keydown", onKeyDownHandler);
        onKeyDownHandler = null;
      }
    },
    goBack,
    onEscape: () => {
      if (pageDrawMode || maskDrawMode !== "none") {
        pageDrawMode = false;
        maskDrawMode = "none";
        polyDraftPts = [];
        render();
        return true;
      }
      return goBack();
    }
  };
}
