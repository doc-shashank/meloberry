import { rpc, toast, esc } from "../rpc.js";
import { appState, setState } from "../state.js";
import { hydrateIcons } from "../icons.js";

const SPEC_PRESETS = {
  relabel: {
    label: "Relabel Preset",
    summary: "Mask Labels ON · Pre-load Coords ON → imagePath + boxes[]",
    obfuscateLabels: true,
    emitCoords: true,
    includeCaption: false,
    tableFormat: "image"
  },
  "diagram-explore": {
    label: "Diagram Explore Preset",
    summary: "Mask Labels OFF · Pre-load Coords ON → imagePath + hotspots[]",
    obfuscateLabels: false,
    emitCoords: true,
    includeCaption: false,
    tableFormat: "image"
  },
  table: {
    label: "Table Preset",
    summary: "Markdown + Image → title, headers[] & rows[][]",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "both"
  },
  equation: {
    label: "Equation (KaTeX) Preset",
    summary: "Extracts KaTeX LaTeX math block with optional high-DPI image fallback",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "image"
  },
  image: {
    label: "Image Preset",
    summary: "Clean Bitmap · Caption OFF in PNG → imagePath + caption & alt",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "image"
  },
  default: {
    label: "Question Image Preset",
    summary: "Clean Bitmap → attaches imagePath while preserving existing text/options",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "image"
  }
};

export function getSpecPdfPreset(specTopic) {
  const key = String(specTopic || "").trim().toLowerCase();
  if (key === "question-relabel") return SPEC_PRESETS.relabel;
  if (key === "diagram_explore") return SPEC_PRESETS["diagram-explore"];
  if (key === "formula") return SPEC_PRESETS.equation;
  return SPEC_PRESETS[key] || SPEC_PRESETS.default;
}

const CATEGORIES = ["figure", "diagram", "chart", "table", "formula", "box", "algorithm", "region"];

export function createPdfWorkbenchController(containerEl, { onReturn }) {
  let active = false;
  let context = null; // { returnView, componentId, specId, specTopic, specLabel, existingData, pdfPath, onApplied }
  let discoveredPdfs = [];
  let selectedPdfPath = "";
  let docState = null; // { documentId, title, pageCount, pages, fullFigures, anomalies, suspectPages, ... }
  let currentPage = 1;
  let renderedPage = null; // { pageNumber, previewUrl, pixelWidth, pixelHeight, pageWidthPts, pageHeightPts }
  let selectedFigureId = "";
  let stage = "page"; // "page" | "masks"
  let pageDrawMode = false;
  let maskDrawMode = "none"; // "none" | "rect" | "poly"
  let polyDraftPts = [];
  let figurePreview = null; // { previewUrl, imagePath, pixelWidth, pixelHeight, markdownContent, figure }
  let figureDetail = null; // savedMasks, detectedLabels, boundingBoxPts, pageWidthPts, pageHeightPts
  let maskTab = "canvas"; // "canvas" | "table"
  let zoomPct = 100;
  let labelOverrides = {}; // maskIndex -> proofread label text
  let activeMaskIndex = -1;
  let busyMessage = "";
  let applying = false;

  // Parity feature state: quality check, outline unpack, password unlock, Windows OCR, KaTeX equations, batch queue, citation pulse
  let railTab = "figures"; // "figures" | "outline"
  let outlineState = null; // { source, nodes, loading }
  let selectedOutlineKeys = new Set();
  let unpackOpts = { includeText: true, includeFigures: true, includeTables: true, includeEquations: true };
  let unpacking = false;
  let qualityExpanded = true;
  let qualityDismissed = false;
  let passwordPrompt = null; // { pdfPath, errorMessage }
  let ocrResultByFig = new Map(); // figureId -> { engine, languageTag, fullText, words }
  let runningOcr = false;
  let equationByFig = new Map(); // figureId -> { latex, confidence, source, recommendImageFallback, preferImage }
  let loadingEquation = false;
  let batchQueue = new Map(); // figureId -> { figureId, label, category, pageNumber, specTopic }
  let batchApplying = false;
  let citationHighlight = null; // { pageNumber, region }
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
      obfuscateLabels: preset.obfuscateLabels,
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

  const defaultSpecTopicForCategory = (cat) => {
    const c = String(cat || "").toLowerCase();
    if (c === "table") return "table";
    if (c === "formula") return "equation";
    return "image";
  };

  const renderLatexPreviewHtml = (latex) => {
    const clean = String(latex || "").trim().replace(/^\$\$\s*/, "").replace(/\s*\$\$$/, "");
    if (!clean) return '<span class="muted" style="font-size:11.5px;">No LaTeX extracted yet.</span>';
    if (window.katex?.renderToString) {
      try {
        return window.katex.renderToString(clean, { displayMode: true, throwOnError: false });
      } catch { /* fall back */ }
    }
    return `<code style="font-family:var(--font-mono);font-size:12px;">${esc(clean)}</code>`;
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
    busyMessage = `Adding ${batchQueue.size} PDF item(s) to study draft...`;
    render();
    try {
      const items = [];
      for (const entry of batchQueue.values()) {
        const eq = equationByFig.get(entry.figureId);
        items.push({
          figureId: entry.figureId,
          specTopic: entry.specTopic,
          equationLatex: entry.specTopic === "equation" && eq?.latex ? eq.latex : undefined,
          preferEquationImage: entry.specTopic === "equation" && Boolean(eq?.preferImage)
        });
      }
      const res = await rpc.call("pdf.workbench.batchApplyToSpec", {
        workspacePath: appState.activeWorkspaceDir,
        items,
        format: extractOpts.format,
        dpi: extractOpts.dpi
      });
      if (res?.draft) {
        setState({ draft: res.draft }, "pdf-workbench-batch-applied");
      }
      batchQueue.clear();
      toast(`Added ${res?.addedCount ?? items.length} item(s) to the active study draft.`, "ok");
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
    busyMessage = flatNodes.length > 0 ? `Unpacking ${flatNodes.length} section(s)...` : "Unpacking document into draft...";
    render();
    try {
      const res = await rpc.call("pdf.workbench.unpackToDraft", {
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
      if (res?.draft) {
        setState({ draft: res.draft }, "pdf-workbench-unpacked");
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

      // Seed inline label-text editor with saved mask texts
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
          tableFormat: extractOpts.tableFormat,
          emitSignal: Boolean(appState.activeWorkspaceDir)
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
            <!-- Left Rail: Figures or Outline & Chapters -->
            <aside class="pdf-wb-rail">
              <div class="segmented segmented-inline" style="width:100%;">
                <button type="button" class="seg-btn ${railTab === "figures" ? "active" : ""}" id="wbRailTabFigures" style="flex:1;">Figures</button>
                <button type="button" class="seg-btn ${railTab === "outline" ? "active" : ""}" id="wbRailTabOutline" style="flex:1;">Outline</button>
              </div>

              ${railTab === "outline" ? renderOutlineRailHtml() : `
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

            <!-- Center Interactive Stage -->
            <main class="pdf-wb-stage-wrap">
              ${stage === "page" ? renderPageStageHtml(pageFigs) : renderMaskStageHtml()}
            </main>

            <!-- Right Inspector -->
            <aside class="pdf-wb-inspector">
              ${stage === "page" ? renderPageInspectorHtml(selFig, preset) : renderMaskInspectorHtml(selFig, preset)}
            </aside>
          </div>
          ${batchQueue.size > 0 ? renderBatchTrayHtml() : ""}
        `}
      </div>
    `;

    hydrateIcons(containerEl);
    bindEvents(pageFigs, selFig);
  };

  const renderOutlineNodeHtml = (node, depth = 0) => {
    const key = `${node.title}::${node.startPage}-${node.endPage}`;
    const checked = selectedOutlineKeys.has(key);
    const counts = [];
    if (node.figureCount > 0) counts.push(`${node.figureCount} fig`);
    if (node.tableCount > 0) counts.push(`${node.tableCount} tbl`);
    if (node.equationCount > 0) counts.push(`${node.equationCount} eq`);
    return `
      <div class="pdf-wb-outline-item" style="margin-left:${Math.min(depth, 3) * 10}px;">
        <input type="checkbox" data-wb-outline-key="${esc(key)}" ${checked ? "checked" : ""} style="margin-top:2px;" />
        <div style="flex:1 1 auto;min-width:0;cursor:pointer;" data-wb-outline-jump="${node.startPage}">
          <div style="font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;" title="${esc(node.title)}">${esc(node.title)}</div>
          <div class="pdf-wb-outline-meta">
            <span>p. ${node.startPage}${node.endPage > node.startPage ? `–${node.endPage}` : ""}</span>
            ${counts.length > 0 ? `<span>&middot; ${counts.join(", ")}</span>` : ""}
          </div>
        </div>
      </div>
      ${(node.children || []).map((c) => renderOutlineNodeHtml(c, depth + 1)).join("")}
    `;
  };

  const renderOutlineRailHtml = () => {
    if (!outlineState || outlineState.loading) {
      return '<div class="muted" style="font-size:12px;">Loading document outline...</div>';
    }
    const nodes = outlineState.nodes || [];
    return `
      <div class="row-between">
        <strong style="font-size:12px;">Chapters &amp; Sections (${nodes.length})</strong>
        <div class="row gap-4">
          <button type="button" class="btn btn-xs btn-ghost" id="wbOutlineSelectAll">All</button>
          <button type="button" class="btn btn-xs btn-ghost" id="wbOutlineSelectNone">None</button>
        </div>
      </div>
      <div class="pdf-wb-outline-list" style="flex:1 1 auto;min-height:0;">
        ${nodes.length === 0
          ? '<div class="muted" style="font-size:11.5px;line-height:1.45;">No bookmarks or headings detected. You can still unpack the entire PDF below.</div>'
          : nodes.map((n) => renderOutlineNodeHtml(n, 0)).join("")}
      </div>
      <div class="pdf-wb-unpack-panel">
        <strong style="font-size:11.5px;">Include in Study Draft</strong>
        <div class="row gap-8 wrap" style="font-size:11.5px;">
          <label class="check-label"><input type="checkbox" id="wbUnpackText" ${unpackOpts.includeText ? "checked" : ""} /> Text</label>
          <label class="check-label"><input type="checkbox" id="wbUnpackFigs" ${unpackOpts.includeFigures ? "checked" : ""} /> Figures</label>
          <label class="check-label"><input type="checkbox" id="wbUnpackTables" ${unpackOpts.includeTables ? "checked" : ""} /> Tables</label>
          <label class="check-label"><input type="checkbox" id="wbUnpackEqs" ${unpackOpts.includeEquations ? "checked" : ""} /> Equations</label>
        </div>
        <button type="button" id="wbBtnUnpackSelected" class="btn btn-xs btn-primary" ${unpacking ? "disabled" : ""}>
          ${unpacking ? "Unpacking..." : (selectedOutlineKeys.size > 0 ? `Unpack ${selectedOutlineKeys.size} Section(s) to Draft` : "Unpack Full PDF to Draft")}
        </button>
      </div>
    `;
  };

  const renderBatchTrayHtml = () => {
    const entries = Array.from(batchQueue.values());
    const topicOptions = [
      ["image", "Image"],
      ["table", "Table"],
      ["equation", "Equation"],
      ["relabel", "Relabel"],
      ["diagram-explore", "Diagram"],
      ["question-image", "Q-Image"]
    ];
    return `
      <div class="pdf-wb-batch-tray" id="wbBatchTray">
        <div class="pdf-wb-batch-chips">
          <strong style="font-size:12px;">Batch Queue (${entries.length}):</strong>
          ${entries.map((item) => `
            <span class="pdf-wb-batch-chip">
              <span>${esc(item.label)} (p.${item.pageNumber})</span>
              <select data-wb-batch-topic="${esc(item.figureId)}" aria-label="Spec type for ${esc(item.label)}">
                ${topicOptions.map(([val, lbl]) => `<option value="${val}" ${item.specTopic === val ? "selected" : ""}>${lbl}</option>`).join("")}
              </select>
              <button type="button" class="btn btn-xs btn-ghost" style="padding:0 4px;height:20px;" data-wb-batch-rm="${esc(item.figureId)}" title="Remove from queue">&times;</button>
            </span>
          `).join("")}
        </div>
        <div class="row gap-6">
          <button type="button" id="wbBatchClearBtn" class="btn btn-xs btn-ghost">Clear</button>
          <button type="button" id="wbBatchSendBtn" class="btn btn-xs btn-primary" ${batchApplying ? "disabled" : ""}>
            ${batchApplying ? "Adding..." : `Add ${entries.length} Item(s) to Session`}
          </button>
        </div>
      </div>
    `;
  };

  const renderPageStageHtml = (pageFigs) => {
    const pw = renderedPage?.pageWidthPts || 612;
    const ph = renderedPage?.pageHeightPts || 792;
    return `
      <div class="pdf-wb-canvas-toolbar">
        <div class="row gap-6 wrap">
          <button type="button" id="wbToggleDrawBox" class="btn btn-xs ${pageDrawMode ? "btn-primary" : "btn-ghost"}">
            ${pageDrawMode ? "Drawing Box... (Drag on Page)" : "+ Draw Box"}
          </button>
          <button type="button" id="wbGoMasksBtn" class="btn btn-xs btn-ghost" ${!selectedFigureId ? "disabled" : ""}>
            Edit Label Masks &rarr;
          </button>
        </div>
        <div class="row gap-6">
          <span class="muted" style="font-size:11.5px;">Drag boxes to reposition or drag corners to resize.</span>
        </div>
      </div>
      <div class="pdf-wb-canvas-viewport" id="wbPageViewport">
        ${renderedPage?.previewUrl ? `
          <div class="pdf-wb-page-frame ${pageDrawMode ? "mode-draw" : ""}" id="wbPageFrame" data-pw="${pw}" data-ph="${ph}">
            <img class="pdf-wb-page-img" src="${esc(renderedPage.previewUrl)}" alt="PDF Page ${currentPage}" draggable="false" />
            <div class="pdf-wb-overlay-layer ${pageDrawMode ? "interactive" : ""}" id="wbPageOverlay">
              ${pageFigs.map((f) => {
                const b = f.boundingBoxPts;
                const leftPct = (b.x / pw) * 100;
                const topPct = (b.y / ph) * 100;
                const wPct = (b.width / pw) * 100;
                const hPct = (b.height / ph) * 100;
                const isSel = f.figureId === selectedFigureId;
                return `
                  <div class="pdf-wb-box ${isSel ? "selected" : ""}" data-box-fig="${esc(f.figureId)}"
                       style="left:${leftPct.toFixed(3)}%;top:${topPct.toFixed(3)}%;width:${wPct.toFixed(3)}%;height:${hPct.toFixed(3)}%;">
                    <span class="pdf-wb-box-badge">${esc(f.label || f.category)}</span>
                    ${isSel ? `
                      <span class="pdf-wb-resize-handle nw" data-resize="nw"></span>
                      <span class="pdf-wb-resize-handle ne" data-resize="ne"></span>
                      <span class="pdf-wb-resize-handle sw" data-resize="sw"></span>
                      <span class="pdf-wb-resize-handle se" data-resize="se"></span>
                    ` : ""}
                  </div>
                `;
              }).join("")}
              ${citationHighlight && Number(citationHighlight.pageNumber) === Number(currentPage) && Array.isArray(citationHighlight.region) && citationHighlight.region.length === 4 ? `
                <div class="pdf-wb-citation-highlight"
                     style="left:${(citationHighlight.region[0] * 100).toFixed(2)}%;top:${(citationHighlight.region[1] * 100).toFixed(2)}%;width:${(citationHighlight.region[2] * 100).toFixed(2)}%;height:${(citationHighlight.region[3] * 100).toFixed(2)}%;"></div>
              ` : ""}
            </div>
          </div>
        ` : `<div class="muted" style="margin:auto;">Rendering page preview...</div>`}
      </div>
    `;
  };

  const renderMaskStageHtml = () => {
    const masks = figureDetail?.labelMasks || [];
    const figBox = figureDetail?.boundingBoxPts || { x: 0, y: 0, width: 100, height: 100 };
    const hasTableMd = Boolean(figurePreview?.markdownContent);

    return `
      <div class="pdf-wb-canvas-toolbar">
        <div class="row gap-6 wrap">
          <button type="button" id="wbAutoMaskBtn" class="btn btn-xs btn-primary">Auto-Detect Labels</button>
          <button type="button" id="wbRunOcrBtn" class="btn btn-xs btn-ghost" ${runningOcr ? "disabled" : ""} title="Run local Windows 10/11 OCR on this cropped figure">${runningOcr ? "Running OCR..." : "Run Windows OCR"}</button>
          ${(ocrResultByFig.get(selectedFigureId)?.words?.length || 0) > 0 ? `<button type="button" id="wbOcrToMasksBtn" class="btn btn-xs btn-ghost">Save OCR as Masks (${ocrResultByFig.get(selectedFigureId).words.length})</button>` : ""}
          <button type="button" id="wbMaskRectBtn" class="btn btn-xs ${maskDrawMode === "rect" ? "btn-primary" : "btn-ghost"}">+ Draw Rect Mask</button>
          <button type="button" id="wbMaskPolyBtn" class="btn btn-xs ${maskDrawMode === "poly" ? "btn-primary" : "btn-ghost"}">
            ${maskDrawMode === "poly" ? `Polygon (${polyDraftPts.length} pts · DblClick or Finish)` : "+ Draw Polygon Mask"}
          </button>
          ${maskDrawMode === "poly" ? `<button type="button" id="wbFinishPolyBtn" class="btn btn-xs btn-primary" ${polyDraftPts.length < 3 ? "disabled" : ""}>Finish Polygon</button>` : ""}
          <button type="button" id="wbClearMasksBtn" class="btn btn-xs btn-danger-ghost" ${masks.length === 0 ? "disabled" : ""}>Clear Masks</button>
        </div>
        <div class="row gap-6">
          ${hasTableMd ? `
            <div class="segmented segmented-inline">
              <button type="button" class="seg-btn ${maskTab === "canvas" ? "active" : ""}" id="wbTabCanvas">Crop &amp; Masks</button>
              <button type="button" class="seg-btn ${maskTab === "table" ? "active" : ""}" id="wbTabTable">GFM Table</button>
            </div>
          ` : ""}
          <button type="button" class="btn btn-xs btn-ghost" id="wbZoomOut">-</button>
          <span class="muted" style="font-size:11.5px;min-width:38px;text-align:center;">${zoomPct}%</span>
          <button type="button" class="btn btn-xs btn-ghost" id="wbZoomIn">+</button>
        </div>
      </div>
      <div class="pdf-wb-canvas-viewport" id="wbMaskViewport">
        ${maskTab === "table" && hasTableMd ? `
          <div class="pdf-wb-table-preview">
            <h4 style="margin:0 0 8px;">Extracted GFM Markdown Table</h4>
            <pre>${esc(figurePreview.markdownContent)}</pre>
          </div>
        ` : figurePreview?.previewUrl ? `
          <div class="pdf-wb-page-frame ${maskDrawMode !== "none" ? "mode-draw" : ""}" id="wbMaskFrame"
               style="width:${Math.round((figurePreview.pixelWidth || 500) * (zoomPct / 100))}px;max-width:none;">
            <img class="pdf-wb-page-img" style="width:100%;" src="${esc(figurePreview.previewUrl)}" alt="Cropped Figure" draggable="false" />
            <div class="pdf-wb-overlay-layer interactive" id="wbMaskOverlay">
              ${masks.map((m) => {
                const mb = m.boundingBoxPts;
                const lx = ((mb.x - figBox.x) / Math.max(1, figBox.width)) * 100;
                const ty = ((mb.y - figBox.y) / Math.max(1, figBox.height)) * 100;
                const rw = (mb.width / Math.max(1, figBox.width)) * 100;
                const rh = (mb.height / Math.max(1, figBox.height)) * 100;
                const liveStyle = extractOpts.obfuscateLabels
                  ? (extractOpts.maskStyle === "whiteout"
                    ? "background:rgba(255,255,255,0.92);"
                    : extractOpts.maskStyle === "blur"
                      ? "background:rgba(148,163,184,0.35);backdrop-filter:blur(5px);"
                      : extractOpts.maskStyle === "pixelate"
                        ? "background:repeating-conic-gradient(rgba(100,116,139,0.55) 0% 25%, rgba(226,232,240,0.55) 0% 50%) 50% / 8px 8px;"
                        : `background:${esc(extractOpts.maskColorHex || "#18181b")};opacity:0.86;`)
                  : "";
                return `
                  <div class="pdf-wb-mask-rect ${m.index === activeMaskIndex ? "active" : ""}" data-mask-idx="${m.index}"
                       style="left:${lx.toFixed(3)}%;top:${ty.toFixed(3)}%;width:${rw.toFixed(3)}%;height:${rh.toFixed(3)}%;${liveStyle}"
                       title="${esc(labelOverrides[m.index] ?? m.labelText ?? `Mask #${m.index}`)}"></div>
                `;
              }).join("")}
              ${(ocrResultByFig.get(selectedFigureId)?.words || []).map((w) => {
                const wb = w.boundingBoxPts;
                if (!wb) return "";
                const olx = ((wb.x - figBox.x) / Math.max(1, figBox.width)) * 100;
                const oty = ((wb.y - figBox.y) / Math.max(1, figBox.height)) * 100;
                const orw = (wb.width / Math.max(1, figBox.width)) * 100;
                const orh = (wb.height / Math.max(1, figBox.height)) * 100;
                return `<div class="pdf-wb-ocr-word-box" style="left:${olx.toFixed(2)}%;top:${oty.toFixed(2)}%;width:${orw.toFixed(2)}%;height:${orh.toFixed(2)}%;" title="OCR: ${esc(w.text || "")}"></div>`;
              }).join("")}
              <svg class="pdf-wb-mask-svg" id="wbMaskSvg" viewBox="0 0 100 100" preserveAspectRatio="none">
                ${masks.filter((m) => Array.isArray(m.polygon) && m.polygon.length >= 3).map((m) => {
                  const pts = m.polygon
                    .map((p) => `${(((p.x - figBox.x) / Math.max(1, figBox.width)) * 100).toFixed(2)},${(((p.y - figBox.y) / Math.max(1, figBox.height)) * 100).toFixed(2)}`)
                    .join(" ");
                  const polyFill = extractOpts.obfuscateLabels
                    ? (extractOpts.maskStyle === "whiteout" ? "rgba(255,255,255,0.92)" : esc(extractOpts.maskColorHex || "#18181b"))
                    : "rgba(245,158,11,0.34)";
                  return `<polygon points="${pts}" fill="${polyFill}" fill-opacity="${extractOpts.obfuscateLabels ? "0.86" : "0.34"}" stroke="#f59e0b" stroke-width="0.6" />`;
                }).join("")}
                <polyline id="wbPolyDraftLine"
                          points="${polyDraftPts.map((p) => `${p.nx.toFixed(2)},${p.ny.toFixed(2)}`).join(" ")}"
                          fill="rgba(184,41,91,0.18)" stroke="var(--accent)" stroke-width="0.7" stroke-dasharray="1.5 1" />
              </svg>
            </div>
          </div>
        ` : `<div class="muted" style="margin:auto;">Loading figure crop...</div>`}
      </div>
    `;
  };

  const renderPageInspectorHtml = (selFig, preset) => `
    <div style="display:flex;flex-direction:column;gap:10px;">
      <strong style="font-size:13px;">Figure Properties</strong>
      ${!selFig ? `<div class="muted" style="font-size:12px;">Click a bounding box on the page or draw a new one.</div>` : `
        <label class="field">
          <span>Category</span>
          <select id="wbFigCat" class="select select-h30">
            ${CATEGORIES.map((c) => `<option value="${c}" ${String(selFig.category || "").toLowerCase() === c ? "selected" : ""}>${c}</option>`).join("")}
          </select>
        </label>
        <label class="field">
          <span>Label / Number</span>
          <input id="wbFigNum" type="text" class="input input-sm" value="${esc(selFig.figureNumber || "")}" placeholder="e.g. 1.2" />
        </label>
        <label class="field">
          <span>Caption</span>
          <textarea id="wbFigCaption" class="textarea" rows="3" placeholder="Optional caption...">${esc(selFig.caption || "")}</textarea>
        </label>
        <div class="row-between gap-6 wrap">
          <button type="button" id="wbSaveFigMeta" class="btn btn-xs btn-primary">Save Metadata</button>
          <button type="button" id="wbToggleBatchCurrent" class="btn btn-xs btn-ghost">${batchQueue.has(selFig.figureId) ? "Remove from Batch" : "+ Batch Queue"}</button>
          <button type="button" id="wbDeleteFig" class="btn btn-xs btn-danger-ghost">Delete Box</button>
        </div>
        ${(String(selFig.category || "").toLowerCase() === "formula" || String(context?.specTopic || "").toLowerCase() === "equation") ? (() => {
          const eq = equationByFig.get(selFig.figureId);
          return `
            <div class="pdf-wb-equation-card">
              <div class="row-between gap-4">
                <strong style="font-size:12px;">Equation (KaTeX)</strong>
                <div class="row gap-4">
                  ${eq ? `<span class="pill" style="font-size:10px;">${Math.round((eq.confidence || 0) * 100)}% &middot; ${esc(eq.source)}</span>` : ""}
                  <button type="button" id="wbReExtractEquation" class="btn btn-xs btn-ghost" ${loadingEquation ? "disabled" : ""}>${loadingEquation ? "..." : "Re-scan"}</button>
                </div>
              </div>
              <div class="pdf-wb-katex-preview" id="wbKatexPreview">${renderLatexPreviewHtml(eq?.latex || "")}</div>
              <label class="field">
                <span>LaTeX Source</span>
                <textarea id="wbEquationLatex" class="textarea" rows="2" style="font-family:var(--font-mono);font-size:11.5px;" placeholder="e.g. \\frac{a+b}{c}">${esc(eq?.latex || "")}</textarea>
              </label>
              <label class="check-label">
                <input type="checkbox" id="wbEquationImgFallback" ${eq?.preferImage ? "checked" : ""} />
                Use High-DPI Image Fallback${eq?.recommendImageFallback ? " (recommended)" : ""}
              </label>
            </div>
          `;
        })() : ""}
      `}
    </div>

    <div class="menu-divider"></div>

    <div style="display:flex;flex-direction:column;gap:8px;">
      <strong style="font-size:13px;">Extraction Preset &amp; Options</strong>
      <div class="muted" style="font-size:11.5px;line-height:1.4;">${esc(preset.summary)}</div>
      <div class="row gap-8">
        <label class="field" style="flex:1 1 0;">
          <span>DPI</span>
          <input id="wbOptDpi" type="number" class="input input-sm" min="72" max="600" value="${extractOpts.dpi}" />
        </label>
        <label class="field" style="flex:1 1 0;">
          <span>Format</span>
          <select id="wbOptFormat" class="select select-h30">
            <option value="png" ${extractOpts.format === "png" ? "selected" : ""}>PNG</option>
            <option value="jpg" ${extractOpts.format === "jpg" ? "selected" : ""}>JPG</option>
          </select>
        </label>
      </div>
      <label class="check-label"><input type="checkbox" id="wbOptMask" ${extractOpts.obfuscateLabels ? "checked" : ""} /> Mask detected labels in image</label>
      <label class="check-label"><input type="checkbox" id="wbOptCoords" ${extractOpts.emitCoords ? "checked" : ""} /> Pre-load label coordinates</label>
      <label class="check-label"><input type="checkbox" id="wbOptCaption" ${extractOpts.includeCaption ? "checked" : ""} /> Bake caption into bitmap</label>
      <label class="check-label"><input type="checkbox" id="wbOptSplit" ${extractOpts.splitPanels ? "checked" : ""} /> Split multi-panel subfigures (A, B, C)</label>
      <label class="check-label"><input type="checkbox" id="wbOptVectors" ${extractOpts.preserveVectors ? "checked" : ""} /> Preserve crisp vector SVG</label>
    </div>
  `;

  const renderMaskInspectorHtml = (selFig, preset) => {
    const masks = figureDetail?.labelMasks || [];
    return `
      <div style="display:flex;flex-direction:column;gap:8px;">
        <div class="row-between">
          <strong style="font-size:13px;">Mask Styling</strong>
          <button type="button" id="wbBackToPageStage" class="btn btn-xs btn-ghost">&larr; Page</button>
        </div>
        <div class="row gap-8">
          <label class="field" style="flex:1 1 0;">
            <span>Style</span>
            <select id="wbMaskStyle" class="select select-h30">
              ${["solid", "blur", "pixelate", "whiteout"].map((s) => `<option value="${s}" ${extractOpts.maskStyle === s ? "selected" : ""}>${s}</option>`).join("")}
            </select>
          </label>
          <label class="field" style="width:92px;">
            <span>Color</span>
            <input id="wbMaskColor" type="color" class="input input-sm" style="padding:2px;height:30px;" value="${esc(extractOpts.maskColorHex || "#18181b")}" />
          </label>
        </div>
        <label class="check-label"><input type="checkbox" id="wbOptMask" ${extractOpts.obfuscateLabels ? "checked" : ""} /> Apply masks to exported image</label>
        <label class="check-label"><input type="checkbox" id="wbOptTightMasks" ${extractOpts.tightLabelMasks ? "checked" : ""} /> Tight ink-snapping masks</label>
      </div>

      <div class="menu-divider"></div>

      <div style="display:flex;flex-direction:column;gap:8px;flex:1 1 auto;min-height:0;">
        <div class="row-between">
          <strong style="font-size:13px;">Label Masks (${masks.length})</strong>
          <span class="muted" style="font-size:11px;">Proofread OCR text</span>
        </div>
        ${masks.length === 0 ? `
          <div class="muted" style="font-size:12px;line-height:1.45;">
            No masks saved yet. Click <strong>Auto-Detect Labels</strong> or draw rectangle/polygon masks directly on the cropped diagram.
          </div>
        ` : `
          <div style="display:flex;flex-direction:column;gap:6px;overflow-y:auto;">
            ${masks.map((m) => `
              <div class="pdf-wb-mask-row ${m.index === activeMaskIndex ? "active" : ""}">
                <span class="pill" style="font-size:10px;">#${m.index}</span>
                <input type="text" class="input input-sm" style="flex:1 1 auto;" data-wb-mask-label="${m.index}"
                       value="${esc(labelOverrides[m.index] ?? m.labelText ?? "")}" placeholder="Label text..." />
                <button type="button" class="btn btn-xs btn-danger-ghost" data-wb-mask-rm="${m.index}" title="Delete mask">&times;</button>
              </div>
            `).join("")}
          </div>
        `}
      </div>
    `;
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

    // Password unlock card events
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

    // Quality check banner events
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

    // Left rail tabs (Figures | Outline)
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

    // Batch queue checkboxes & tray controls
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

    // Live KaTeX equation inspector bindings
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

    // Extraction option bindings
    containerEl.querySelector("#wbOptDpi")?.addEventListener("change", (e) => {
      extractOpts.dpi = Math.max(72, Math.min(600, parseInt(e.target.value, 10) || 220));
    });
    containerEl.querySelector("#wbOptFormat")?.addEventListener("change", (e) => {
      extractOpts.format = e.target.value || "png";
    });
    containerEl.querySelector("#wbOptMask")?.addEventListener("change", (e) => {
      extractOpts.obfuscateLabels = e.target.checked;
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

    // Page Stage Metadata & Drawing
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

    bindPageBoxInteractions(pageFigs);
    bindMaskStageInteractions();
  };

  const bindPageBoxInteractions = (pageFigs) => {
    const frame = containerEl.querySelector("#wbPageFrame");
    const overlay = containerEl.querySelector("#wbPageOverlay");
    if (!frame || !overlay || !renderedPage) return;

    const pw = Number(frame.dataset.pw) || renderedPage.pageWidthPts || 612;
    const ph = Number(frame.dataset.ph) || renderedPage.pageHeightPts || 792;

    // 1. Draw new bounding box on page
    if (pageDrawMode) {
      overlay.addEventListener("mousedown", (e) => {
        if (e.button !== 0) return;
        e.preventDefault();
        const rect = frame.getBoundingClientRect();
        const startX = Math.max(0, Math.min(rect.width, e.clientX - rect.left));
        const startY = Math.max(0, Math.min(rect.height, e.clientY - rect.top));
        const ghost = document.createElement("div");
        ghost.className = "pdf-wb-draw-ghost";
        ghost.style.left = `${startX}px`;
        ghost.style.top = `${startY}px`;
        overlay.appendChild(ghost);

        let curX = startX;
        let curY = startY;
        const onMove = (mv) => {
          curX = Math.max(0, Math.min(rect.width, mv.clientX - rect.left));
          curY = Math.max(0, Math.min(rect.height, mv.clientY - rect.top));
          ghost.style.left = `${Math.min(startX, curX)}px`;
          ghost.style.top = `${Math.min(startY, curY)}px`;
          ghost.style.width = `${Math.abs(curX - startX)}px`;
          ghost.style.height = `${Math.abs(curY - startY)}px`;
        };
        const onUp = async () => {
          window.removeEventListener("mousemove", onMove);
          window.removeEventListener("mouseup", onUp);
          ghost.remove();
          const wPx = Math.abs(curX - startX);
          const hPx = Math.abs(curY - startY);
          if (wPx < 8 || hPx < 8) return;
          const xPts = (Math.min(startX, curX) / rect.width) * pw;
          const yPts = (Math.min(startY, curY) / rect.height) * ph;
          const wPts = (wPx / rect.width) * pw;
          const hPts = (hPx / rect.height) * ph;
          pageDrawMode = false;
          try {
            const added = await rpc.call("pdf.figure.add", {
              documentId: docState.documentId,
              pageNumber: currentPage,
              x: Number(xPts.toFixed(2)),
              y: Number(yPts.toFixed(2)),
              width: Number(wPts.toFixed(2)),
              height: Number(hPts.toFixed(2)),
              category: String(context?.specTopic || "").toLowerCase() === "table" ? "table" : "figure"
            });
            await refreshDocFigures();
            if (added?.figureId) selectedFigureId = added.figureId;
            toast("Added figure bounding box.", "ok");
          } catch (err) {
            toast(err.message, "error");
          }
          render();
        };
        window.addEventListener("mousemove", onMove);
        window.addEventListener("mouseup", onUp);
      });
      return;
    }

    // 2. Select, drag, and resize existing figure boxes
    for (const boxEl of overlay.querySelectorAll("[data-box-fig]")) {
      boxEl.addEventListener("mousedown", (e) => {
        if (e.button !== 0) return;
        e.stopPropagation();
        const figId = boxEl.dataset.boxFig;
        const fig = pageFigs.find((f) => f.figureId === figId);
        if (!fig) return;
        const handleDir = e.target.closest("[data-resize]")?.dataset.resize || "";

        if (selectedFigureId !== figId) {
          selectedFigureId = figId;
          if (!handleDir) {
            render();
            return;
          }
        }

        const rect = frame.getBoundingClientRect();
        const startClientX = e.clientX;
        const startClientY = e.clientY;
        const orig = { ...fig.boundingBoxPts };
        let nextBox = { ...orig };
        let moved = false;

        const onMove = (mv) => {
          const dxPts = ((mv.clientX - startClientX) / rect.width) * pw;
          const dyPts = ((mv.clientY - startClientY) / rect.height) * ph;
          if (Math.hypot(mv.clientX - startClientX, mv.clientY - startClientY) > 2) moved = true;

          let { x, y, width, height } = orig;
          if (!handleDir) {
            x = Math.max(0, Math.min(pw - width, orig.x + dxPts));
            y = Math.max(0, Math.min(ph - height, orig.y + dyPts));
          } else {
            if (handleDir.includes("e")) width = Math.max(12, Math.min(pw - x, orig.width + dxPts));
            if (handleDir.includes("s")) height = Math.max(12, Math.min(ph - y, orig.height + dyPts));
            if (handleDir.includes("w")) {
              const newX = Math.max(0, Math.min(orig.x + orig.width - 12, orig.x + dxPts));
              width = orig.width + (orig.x - newX);
              x = newX;
            }
            if (handleDir.includes("n")) {
              const newY = Math.max(0, Math.min(orig.y + orig.height - 12, orig.y + dyPts));
              height = orig.height + (orig.y - newY);
              y = newY;
            }
          }

          nextBox = { x, y, width, height };
          boxEl.style.left = `${(x / pw) * 100}%`;
          boxEl.style.top = `${(y / ph) * 100}%`;
          boxEl.style.width = `${(width / pw) * 100}%`;
          boxEl.style.height = `${(height / ph) * 100}%`;
        };

        const onUp = async () => {
          window.removeEventListener("mousemove", onMove);
          window.removeEventListener("mouseup", onUp);
          if (!moved) return;
          try {
            await rpc.call("pdf.figure.patch", {
              figureId: figId,
              x: Number(nextBox.x.toFixed(2)),
              y: Number(nextBox.y.toFixed(2)),
              width: Number(nextBox.width.toFixed(2)),
              height: Number(nextBox.height.toFixed(2))
            });
            await refreshDocFigures();
          } catch (err) {
            toast(err.message, "error");
          }
          render();
        };

        window.addEventListener("mousemove", onMove);
        window.addEventListener("mouseup", onUp);
      });
    }
  };

  const bindMaskStageInteractions = () => {
    if (stage !== "masks") return;

    containerEl.querySelector("#wbTabCanvas")?.addEventListener("click", () => {
      maskTab = "canvas";
      render();
    });
    containerEl.querySelector("#wbTabTable")?.addEventListener("click", () => {
      maskTab = "table";
      render();
    });
    containerEl.querySelector("#wbZoomOut")?.addEventListener("click", () => {
      zoomPct = Math.max(40, zoomPct - 20);
      render();
    });
    containerEl.querySelector("#wbZoomIn")?.addEventListener("click", () => {
      zoomPct = Math.min(240, zoomPct + 20);
      render();
    });

    containerEl.querySelector("#wbRunOcrBtn")?.addEventListener("click", () => void runFigureOcr());
    containerEl.querySelector("#wbOcrToMasksBtn")?.addEventListener("click", () => void convertOcrToMasks());

    containerEl.querySelector("#wbAutoMaskBtn")?.addEventListener("click", async () => {
      if (!selectedFigureId) return;
      try {
        const res = await rpc.call("pdf.mask.auto", {
          figureId: selectedFigureId,
          style: extractOpts.maskStyle,
          colorHex: extractOpts.maskColorHex
        });
        toast(`Detected ${res?.addedCount ?? 0} label mask(s).`, "ok");
        await refreshFigureMaskStage();
      } catch (err) {
        toast(err.message, "error");
      }
    });

    containerEl.querySelector("#wbMaskRectBtn")?.addEventListener("click", () => {
      maskDrawMode = maskDrawMode === "rect" ? "none" : "rect";
      polyDraftPts = [];
      render();
    });

    containerEl.querySelector("#wbMaskPolyBtn")?.addEventListener("click", () => {
      maskDrawMode = maskDrawMode === "poly" ? "none" : "poly";
      polyDraftPts = [];
      render();
    });

    containerEl.querySelector("#wbClearMasksBtn")?.addEventListener("click", async () => {
      if (!selectedFigureId) return;
      try {
        await rpc.call("pdf.mask.clear", { figureId: selectedFigureId });
        labelOverrides = {};
        activeMaskIndex = -1;
        await refreshFigureMaskStage();
        toast("Cleared all masks.", "ok");
      } catch (err) {
        toast(err.message, "error");
      }
    });

    for (const input of containerEl.querySelectorAll("[data-wb-mask-label]")) {
      input.addEventListener("input", (e) => {
        const idx = Number(input.dataset.wbMaskLabel);
        labelOverrides[idx] = e.target.value;
      });
      input.addEventListener("focus", () => {
        activeMaskIndex = Number(input.dataset.wbMaskLabel);
      });
    }

    for (const delBtn of containerEl.querySelectorAll("[data-wb-mask-rm]")) {
      delBtn.addEventListener("click", async () => {
        const idx = Number(delBtn.dataset.wbMaskRm);
        if (!selectedFigureId || !idx) return;
        try {
          await rpc.call("pdf.mask.remove", { figureId: selectedFigureId, maskIndex: idx });
          delete labelOverrides[idx];
          await refreshFigureMaskStage();
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }

    const frame = containerEl.querySelector("#wbMaskFrame");
    const overlay = containerEl.querySelector("#wbMaskOverlay");
    const figBox = figureDetail?.boundingBoxPts;
    if (!frame || !overlay || !figBox) return;

    if (maskDrawMode === "rect") {
      overlay.addEventListener("mousedown", (e) => {
        if (e.button !== 0) return;
        e.preventDefault();
        const rect = frame.getBoundingClientRect();
        const sx = Math.max(0, Math.min(rect.width, e.clientX - rect.left));
        const sy = Math.max(0, Math.min(rect.height, e.clientY - rect.top));
        const ghost = document.createElement("div");
        ghost.className = "pdf-wb-draw-ghost";
        ghost.style.left = `${sx}px`;
        ghost.style.top = `${sy}px`;
        overlay.appendChild(ghost);
        let cx = sx;
        let cy = sy;
        const onMove = (mv) => {
          cx = Math.max(0, Math.min(rect.width, mv.clientX - rect.left));
          cy = Math.max(0, Math.min(rect.height, mv.clientY - rect.top));
          ghost.style.left = `${Math.min(sx, cx)}px`;
          ghost.style.top = `${Math.min(sy, cy)}px`;
          ghost.style.width = `${Math.abs(cx - sx)}px`;
          ghost.style.height = `${Math.abs(cy - sy)}px`;
        };
        const onUp = async () => {
          window.removeEventListener("mousemove", onMove);
          window.removeEventListener("mouseup", onUp);
          ghost.remove();
          if (Math.abs(cx - sx) < 4 || Math.abs(cy - sy) < 4) return;
          const xPts = figBox.x + (Math.min(sx, cx) / rect.width) * figBox.width;
          const yPts = figBox.y + (Math.min(sy, cy) / rect.height) * figBox.height;
          const wPts = (Math.abs(cx - sx) / rect.width) * figBox.width;
          const hPts = (Math.abs(cy - sy) / rect.height) * figBox.height;
          maskDrawMode = "none";
          try {
            await rpc.call("pdf.mask.add", {
              figureId: selectedFigureId,
              x: Number(xPts.toFixed(2)),
              y: Number(yPts.toFixed(2)),
              width: Number(wPts.toFixed(2)),
              height: Number(hPts.toFixed(2)),
              labelText: `Label ${(figureDetail?.labelMasks?.length || 0) + 1}`,
              style: extractOpts.maskStyle,
              colorHex: extractOpts.maskColorHex
            });
            await refreshFigureMaskStage();
          } catch (err) {
            toast(err.message, "error");
          }
        };
        window.addEventListener("mousemove", onMove);
        window.addEventListener("mouseup", onUp);
      });
    } else if (maskDrawMode === "poly") {
      const updatePolyDraftInPlace = () => {
        const polyLine = containerEl.querySelector("#wbPolyDraftLine");
        if (polyLine) {
          polyLine.setAttribute(
            "points",
            polyDraftPts.map((p) => `${p.nx.toFixed(2)},${p.ny.toFixed(2)}`).join(" ")
          );
        }
        const polyBtn = containerEl.querySelector("#wbMaskPolyBtn");
        if (polyBtn) {
          polyBtn.textContent = `Polygon (${polyDraftPts.length} pts · DblClick or Finish)`;
        }
        const finishBtn = containerEl.querySelector("#wbFinishPolyBtn");
        if (finishBtn) {
          finishBtn.disabled = polyDraftPts.length < 3;
        }
      };

      const commitPolygonMask = async () => {
        if (polyDraftPts.length < 3) return;
        const pts = polyDraftPts.map((p) => [
          Number((figBox.x + (p.nx / 100) * figBox.width).toFixed(2)),
          Number((figBox.y + (p.ny / 100) * figBox.height).toFixed(2))
        ]);
        polyDraftPts = [];
        maskDrawMode = "none";
        try {
          await rpc.call("pdf.mask.add", {
            figureId: selectedFigureId,
            polygon: pts,
            labelText: `Region ${(figureDetail?.labelMasks?.length || 0) + 1}`,
            style: extractOpts.maskStyle,
            colorHex: extractOpts.maskColorHex
          });
          await refreshFigureMaskStage();
        } catch (err) {
          toast(err.message, "error");
          render();
        }
      };

      containerEl.querySelector("#wbFinishPolyBtn")?.addEventListener("click", () => {
        void commitPolygonMask();
      });

      overlay.addEventListener("click", (e) => {
        // Ignore the second click of a double-click so it doesn't append a duplicate closing vertex
        if (e.detail >= 2) return;
        const rect = frame.getBoundingClientRect();
        const nx = Math.max(0, Math.min(100, ((e.clientX - rect.left) / rect.width) * 100));
        const ny = Math.max(0, Math.min(100, ((e.clientY - rect.top) / rect.height) * 100));
        polyDraftPts.push({ nx, ny });
        updatePolyDraftInPlace();
      });
      overlay.addEventListener("dblclick", (e) => {
        e.preventDefault();
        void commitPolygonMask();
      });
    }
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
