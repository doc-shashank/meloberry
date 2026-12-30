import { rpc, toast, esc } from "../../core/rpc.js";
import { formatBytes } from "../../core/utils.js";
import { appState, setState, subscribe } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { getSpecPdfPreset, hydrateSpecPresets, disallowsBakedObfuscation, defaultSpecTopicForCategory, renderLatexPreviewHtml } from "./spec-presets.js";
import { renderOutlineRailHtml } from "./outline-panel.js";
import { renderBatchTrayHtml } from "./batch-queue.js";
import { renderPageStageHtml, renderPageInspectorHtml, bindPageBoxInteractions } from "./page-stage.js";
import { renderMaskStageHtml, renderMaskInspectorHtml, bindMaskStageInteractions } from "./mask-stage.js";

export { getSpecPdfPreset };

export function createPdfWorkbenchController(containerEl, { onReturn, onOpenSessionForEdit }) {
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
  let pageZoomPct = "fit"; // "fit" | number
  let zoomPct = 100; // "fit" | number
  let labelOverrides = {};
  let activeMaskIndex = -1;
  let busyMessage = "";
  let applying = false;

  // Decluttered shell state
  let leftRailCollapsed = false;
  let rightInspectorCollapsed = false;
  let activePopover = null; // null | "pdfMenu" | "modelMenu" | "qualityMenu" | "optionsMenu" | "pageJump" | "sessionPicker"
  let pageJumpFilter = "all"; // "all" | "figures" | "suspect"

  // Curated layout model catalog state
  let modelCatalog = null;
  let modelSwitching = false;
  let modelChangedPrompt = false;
  let modelProgressMsg = "";

  // Standalone "Send to Session..." picker state
  let sessionPickerMode = "figure"; // "figure" | "batch" | "unpack"
  let sessionList = [];
  let sessionListLoading = false;
  let showNewSessionForm = false;
  let newSessionForm = { title: "", subject: "", topic: "" };
  let creatingSession = false;
  let lastSentSession = null; // { sessionId, title, summary }

  let railTab = "figures"; // "figures" | "outline"
  let outlineState = null;
  let selectedOutlineKeys = new Set();
  let unpackOpts = { includeText: true, includeFigures: true, includeTables: true, includeEquations: true };
  let unpacking = false;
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
  let onDocClickHandler = null;
  let cleanupPageStage = null;
  let cleanupMaskStage = null;
  let docReqSeq = 0;
  let pageRenderSeq = 0;
  let maskStageSeq = 0;
  let outlineReqSeq = 0;
  let sessionPickerSeq = 0;

  const isStandalone = () => !context?.specId;
  const getPageFigures = (pageNum) =>
    (docState?.fullFigures || []).filter((f) => Number(f.pageNumber) === Number(pageNum));
  const getSelectedFigure = () =>
    (docState?.fullFigures || []).find((f) => f.figureId === selectedFigureId) || null;

  const setActivePopover = (name) => {
    activePopover = activePopover === name ? null : name;
    render();
  };

  const closePopovers = () => {
    if (!activePopover) return false;
    activePopover = null;
    render();
    return true;
  };

  const getShortModelLabel = () => {
    const activeMod = modelCatalog?.activeModel || appState.pdfModelInfo;
    const catId = modelCatalog?.activeCatalogModelId || activeMod?.catalogModelId;
    if (catId === "builtin-geometric" || activeMod?.isBuiltIn) return "Built-in Geometric";
    if (catId === "doclayout-yolo-docstructbench") return "DocStructBench";
    if (catId === "doclayout-yolo-doclaynet") return "DocLayNet";
    if (catId === "doclayout-yolo-dynamic") return "Dynamic Aspect";
    if (activeMod?.modelName) return activeMod.modelName.replace(/\.onnx$/i, "");
    return "Layout Model";
  };

  const loadModelCatalog = async () => {
    try {
      const cat = await rpc.call("pdf.model.catalog");
      modelCatalog = cat;
      setState({ pdfModelCatalog: cat, pdfModelInfo: cat?.activeModel || null }, "pdf-catalog-loaded");
    } catch {
      // Non-fatal
    }
  };

  const updateProgressInPlace = (payload) => {
    const stageName = String(payload?.stage || "").toLowerCase();
    const msg = String(payload?.message || "");
    const isTerminal =
      stageName.endsWith(".completed") ||
      stageName.endsWith(".done") ||
      stageName.endsWith(".failed") ||
      stageName === "completed" ||
      stageName === "done";

    if (stageName === "model.download") {
      modelProgressMsg = isTerminal ? "" : msg;
      const modelProgEl = containerEl.querySelector("#wbModelProgress");
      if (modelProgEl) {
        modelProgEl.textContent = modelProgressMsg;
        modelProgEl.classList.toggle("hidden", !modelProgressMsg);
      }
    }

    busyMessage = isTerminal ? "" : msg;
    const bannerEl = containerEl.querySelector("#wbBusyBannerText");
    if (bannerEl) {
      bannerEl.textContent = busyMessage;
      bannerEl.classList.toggle("hidden", !busyMessage);
    }
  };

  subscribe((state, reason) => {
    if (reason === "pdf-model-changed") {
      void loadModelCatalog().then(() => {
        if (docState) {
          modelChangedPrompt = true;
        }
        if (active) render();
      });
    } else if (reason === "pdf-progress" && state.pdfProgress) {
      updateProgressInPlace(state.pdfProgress);
    }
  });

  const applyPresetFromContext = async () => {
    let defaults = null;
    try {
      defaults = await rpc.call("pdf.config.get");
      if (defaults?.specPresets) {
        hydrateSpecPresets(defaults.specPresets);
      }
    } catch { /* ignore */ }
    const preset = getSpecPdfPreset(context?.specTopic);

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

  const loadSessionsForPicker = async () => {
    const seq = ++sessionPickerSeq;
    sessionListLoading = true;
    render();
    try {
      const res = await rpc.call("session.list", { includeAll: true });
      if (seq !== sessionPickerSeq) return;
      sessionList = Array.isArray(res?.sessions) ? res.sessions : [];
      setState({ sessionsCatalog: sessionList }, "sessions-catalog");
    } catch {
      if (seq !== sessionPickerSeq) return;
      sessionList = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    } finally {
      if (seq === sessionPickerSeq) {
        sessionListLoading = false;
        if (active) render();
      }
    }
  };

  const openSessionPicker = (mode = "figure") => {
    sessionPickerMode = mode;
    showNewSessionForm = false;
    activePopover = "sessionPicker";
    void loadSessionsForPicker();
  };

  const loadOutline = async () => {
    if (!docState?.documentId) return;
    const seq = ++outlineReqSeq;
    const targetDocId = docState.documentId;
    outlineState = { source: "", nodes: [], loading: true };
    render();
    try {
      const res = await rpc.call("pdf.doc.outline", { documentId: targetDocId });
      if (seq !== outlineReqSeq || docState?.documentId !== targetDocId) return;
      const nodes = Array.isArray(res?.nodes) ? res.nodes : [];
      outlineState = { source: res?.source || "none", nodes, loading: false };
      selectedOutlineKeys = new Set();
      for (const n of nodes) {
        selectedOutlineKeys.add(`${n.title}::${n.startPage}-${n.endPage}`);
      }
    } catch (err) {
      if (seq !== outlineReqSeq) return;
      outlineState = { source: "none", nodes: [], loading: false };
      toast(err?.message || "Failed to load PDF outline.", "error");
    } finally {
      if (seq === outlineReqSeq && active) render();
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
      activePopover = anomalies.length > 0 ? "qualityMenu" : null;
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

  const buildBatchExtractionPayload = (workspacePath, items) => ({
    workspacePath,
    items,
    format: extractOpts.format,
    dpi: extractOpts.dpi,
    obfuscateLabels: extractOpts.obfuscateLabels,
    emitCoords: extractOpts.emitCoords,
    includeCaption: extractOpts.includeCaption,
    tightLabelMasks: extractOpts.tightLabelMasks,
    maskStyle: extractOpts.maskStyle,
    maskColorHex: extractOpts.maskColorHex,
    splitPanels: extractOpts.splitPanels,
    preserveVectors: extractOpts.preserveVectors,
    tableFormat: extractOpts.tableFormat
  });

  const sendItemsToTargetSession = async (targetSession, mode = sessionPickerMode) => {
    const wsPath = targetSession?.storageDirectory || targetSession?.workspaceDirectory || appState.activeWorkspaceDir;
    const sessionId = targetSession?.id || targetSession?.sessionId || "";
    const sessionTitle = targetSession?.title || "Study Session";
    if (!wsPath) {
      toast("Select or create a target session first.", "warn");
      return;
    }

    if (mode === "unpack") {
      await runUnpackToWorkspace(wsPath, sessionId, sessionTitle);
      return;
    }

    const items = [];
    if (mode === "batch" && batchQueue.size > 0) {
      for (const entry of batchQueue.values()) {
        const eq = equationByFig.get(entry.figureId);
        items.push({
          figureId: entry.figureId,
          specTopic: entry.specTopic,
          equationLatex: (entry.specTopic === "text" || entry.specTopic === "equation" || entry.specTopic === "formula") && eq?.latex ? eq.latex : undefined,
          preferEquationImage: Boolean(eq?.preferImage),
          labelOverrides: entry.figureId === selectedFigureId ? labelOverrides : undefined
        });
      }
    } else {
      const selFig = getSelectedFigure();
      if (!selFig) {
        toast("Select a figure bounding box first.", "warn");
        return;
      }
      const topic = defaultSpecTopicForCategory(selFig.category);
      const eq = equationByFig.get(selFig.figureId);
      items.push({
        figureId: selFig.figureId,
        specTopic: topic,
        equationLatex: eq?.latex || undefined,
        preferEquationImage: Boolean(eq?.preferImage),
        labelOverrides
      });
    }

    batchApplying = true;
    activePopover = null;
    busyMessage = `Sending ${items.length} item(s) to ${sessionTitle}...`;
    render();
    try {
      const res = await rpc.call("pdf.workbench.batchApplyToSpec", buildBatchExtractionPayload(wsPath, items));
      const updated = res?.session || res?.draft;
      if (updated && appState.activeWorkspaceDir && wsPath.toLowerCase() === appState.activeWorkspaceDir.toLowerCase()) {
        setState({ draft: updated }, "pdf-workbench-batch-applied");
      }
      if (mode === "batch") batchQueue.clear();
      const addedCount = res?.addedCount ?? items.length;
      lastSentSession = sessionId
        ? { sessionId, title: sessionTitle, summary: `Added ${addedCount} item(s) to "${sessionTitle}".` }
        : null;
      toast(`Added ${addedCount} item(s) to "${sessionTitle}".`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to send items to session.", "error");
    } finally {
      batchApplying = false;
      busyMessage = "";
      if (active) render();
    }
  };

  const handleBatchSend = async () => {
    if (batchQueue.size === 0 || batchApplying) return;
    if (isStandalone() || !appState.activeWorkspaceDir) {
      openSessionPicker("batch");
      return;
    }
    await sendItemsToTargetSession({
      id: appState.activeSessionId,
      title: appState.activeSession?.title || "Active Session",
      storageDirectory: appState.activeWorkspaceDir
    }, "batch");
  };

  const runUnpackToWorkspace = async (wsPath, sessionId = "", sessionTitle = "Study Session") => {
    if (!docState?.documentId || unpacking) return;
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
    activePopover = null;
    busyMessage = flatNodes.length > 0 ? `Unpacking ${flatNodes.length} section(s)...` : "Unpacking document into session...";
    render();
    try {
      const res = await rpc.call("pdf.workbench.unpackToSession", {
        documentId: docState.documentId,
        workspacePath: wsPath,
        sections: flatNodes.length > 0 ? flatNodes : undefined,
        includeText: unpackOpts.includeText,
        includeFigures: unpackOpts.includeFigures,
        includeTables: unpackOpts.includeTables,
        includeEquations: unpackOpts.includeEquations,
        format: extractOpts.format,
        dpi: extractOpts.dpi
      });
      const updated = res?.session || res?.draft;
      if (updated && appState.activeWorkspaceDir && wsPath.toLowerCase() === appState.activeWorkspaceDir.toLowerCase()) {
        setState({ draft: updated }, "pdf-workbench-unpacked");
      }
      const secCount = res?.sectionsCreated ?? 1;
      const specCount = res?.specsCreated ?? 0;
      lastSentSession = sessionId
        ? { sessionId, title: sessionTitle, summary: `Unpacked ${secCount} section(s) (${specCount} spec(s)) into "${sessionTitle}".` }
        : null;
      toast(`Unpacked ${secCount} section(s) (${specCount} spec(s)) with page citations.`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to unpack sections.", "error");
    } finally {
      unpacking = false;
      busyMessage = "";
      if (active) render();
    }
  };

  const handleUnpackSelected = async () => {
    if (!docState?.documentId || unpacking) return;
    if (isStandalone() || !appState.activeWorkspaceDir) {
      openSessionPicker("unpack");
      return;
    }
    await runUnpackToWorkspace(
      appState.activeWorkspaceDir,
      appState.activeSessionId,
      appState.activeSession?.title || "Active Session"
    );
  };

  const handleSelectCatalogModel = async (catalogModelId) => {
    if (!catalogModelId || modelSwitching) return;
    modelSwitching = true;
    modelProgressMsg = "Activating layout model...";
    render();
    try {
      const updated = await rpc.call("pdf.model.selectCatalog", { catalogModelId });
      setState({ pdfModelInfo: updated }, "pdf-model-changed");
      await loadModelCatalog();
      activePopover = null;
      if (docState) modelChangedPrompt = true;
      toast(`Active layout model: ${updated?.modelName || catalogModelId}.`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to switch layout model.", "error");
    } finally {
      modelSwitching = false;
      modelProgressMsg = "";
      busyMessage = "";
      if (active) render();
    }
  };

  const handlePickCustomModel = async () => {
    if (modelSwitching) return;
    try {
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Select Custom Layout ONNX Model",
        filter: "ONNX Models (*.onnx)|*.onnx"
      });
      if (!picked?.path) return;
      modelSwitching = true;
      modelProgressMsg = "Validating custom ONNX model...";
      render();
      const updated = await rpc.call("pdf.model.set", { modelPath: picked.path });
      setState({ pdfModelInfo: updated }, "pdf-model-changed");
      await loadModelCatalog();
      activePopover = null;
      if (docState) modelChangedPrompt = true;
      toast(`Active layout model: ${updated?.modelName || "Custom ONNX"}.`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to set custom ONNX model.", "error");
    } finally {
      modelSwitching = false;
      modelProgressMsg = "";
      if (active) render();
    }
  };

  const handleResetModel = async () => {
    if (modelSwitching) return;
    modelSwitching = true;
    modelProgressMsg = "Resetting to Built-in Geometric...";
    render();
    try {
      const updated = await rpc.call("pdf.model.reset", {});
      setState({ pdfModelInfo: updated }, "pdf-model-changed");
      await loadModelCatalog();
      activePopover = null;
      if (docState) modelChangedPrompt = true;
      toast("Reset layout model to Built-in Geometric.", "ok");
    } catch (err) {
      toast(err?.message || "Failed to reset layout model.", "error");
    } finally {
      modelSwitching = false;
      modelProgressMsg = "";
      if (active) render();
    }
  };

  const loadDocument = async (pdfPath, { refresh = false, password = undefined, targetPage = null, targetFigureId = "" } = {}) => {
    if (!pdfPath) return;
    const seq = ++docReqSeq;
    selectedPdfPath = pdfPath;
    passwordPrompt = null;
    activePopover = null;
    modelChangedPrompt = false;
    busyMessage = `Indexing ${pdfPath.split(/[\\/]/).pop()}...`;
    render();
    try {
      const res = await rpc.call("pdf.doc.ingest", {
        pdfPath,
        workspaceDirectory: appState.activeWorkspaceDir || undefined,
        refresh,
        password
      });
      if (seq !== docReqSeq) return;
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
      if (seq !== docReqSeq) return;
      const sel = getSelectedFigure();
      if (sel) void ensureEquationLoaded(sel);
    } catch (err) {
      if (seq !== docReqSeq) return;
      const code = String(err?.code || "");
      const msg = String(err?.message || "Failed to index PDF.");
      if (code === "Document.PasswordRequired" || code === "Document.InvalidPassword" || /password/i.test(msg)) {
        docState = null;
        passwordPrompt = { pdfPath, errorMessage: msg };
      } else {
        toast(msg, "error");
      }
    } finally {
      if (seq === docReqSeq) {
        busyMessage = "";
        if (active) render();
      }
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
    const seq = ++pageRenderSeq;
    const targetDocId = docState.documentId;
    const targetPageNum = currentPage;
    busyMessage = `Rendering page ${targetPageNum}...`;
    render();
    try {
      const rendered = await rpc.call("pdf.page.render", {
        documentId: targetDocId,
        pageNumber: targetPageNum,
        dpi: 144,
        overlay: false
      });
      if (seq !== pageRenderSeq || docState?.documentId !== targetDocId) return;
      renderedPage = rendered;
    } catch (err) {
      if (seq !== pageRenderSeq) return;
      toast(err.message || "Failed to render PDF page.", "error");
      renderedPage = null;
    } finally {
      if (seq === pageRenderSeq) {
        busyMessage = "";
        if (active) render();
      }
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
    rightInspectorCollapsed = false;
    await refreshFigureMaskStage();
  };

  const refreshFigureMaskStage = async () => {
    if (!selectedFigureId) return;
    const seq = ++maskStageSeq;
    const targetFigId = selectedFigureId;
    busyMessage = "Rendering cropped figure & masks...";
    render();
    try {
      const [detailRes, extractRes] = await Promise.all([
        rpc.call("pdf.doc.get", { figureId: targetFigId, view: "full" }),
        rpc.call("pdf.figure.extract", {
          figureId: targetFigId,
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
      if (seq !== maskStageSeq || selectedFigureId !== targetFigId) return;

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
      if (seq !== maskStageSeq) return;
      toast(err.message || "Failed to load figure mask editor.", "error");
    } finally {
      if (seq === maskStageSeq) {
        busyMessage = "";
        if (active) render();
      }
    }
  };

  const handleExportAssetStandalone = async () => {
    if (!selectedFigureId) {
      toast("Select a figure bounding box first.", "warn");
      return;
    }
    if (applying) return;
    try {
      const picked = await rpc.call("shell.dialog.openFolder", {
        title: "Choose Export Folder for PDF Figure Asset"
      });
      if (!picked?.path) return;
      applying = true;
      busyMessage = "Exporting figure asset...";
      render();
      const res = await rpc.call("pdf.figure.extract", {
        figureId: selectedFigureId,
        outputDirectory: picked.path,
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
      toast(`Exported ${count} figure asset(s) to ${res?.outputDirectory || picked.path}.`, "ok");
    } catch (err) {
      toast(err.message || "Failed to export figure asset.", "error");
    } finally {
      applying = false;
      busyMessage = "";
      if (active) render();
    }
  };

  const handleApplyOrExport = async () => {
    if (!selectedFigureId) {
      toast("Select a figure bounding box first.", "warn");
      return;
    }
    if (isStandalone()) {
      await handleExportAssetStandalone();
      return;
    }
    if (applying) return;
    applying = true;
    render();
    try {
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

      const updated = res?.session;
      if (updated) {
        setState({ draft: updated }, "pdf-workbench-applied");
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

  const renderPopovers = (preset, anomalyCount, suspectSet, pageCount, pageFigCountMap) => {
    const models = Array.isArray(modelCatalog?.models) ? modelCatalog.models : [];
    const activeCatId = modelCatalog?.activeCatalogModelId || modelCatalog?.activeModel?.catalogModelId || "";

    const pdfPopoverHtml = activePopover === "pdfMenu" ? `
      <div class="pdf-wb-popover pdf-wb-popover-wide" id="wbPopoverPdf">
        <div class="pdf-wb-popover-head">
          <strong>Source PDF</strong>
          ${docState ? `<span class="pill" style="font-size:10px;">${esc(docState.inferenceEngine || "pdfium")}</span>` : ""}
        </div>
        ${discoveredPdfs.length > 0 ? `
          <div class="pdf-wb-popover-list">
            ${discoveredPdfs.map((p) => `
              <button type="button" class="pdf-wb-popover-item ${p.fullPath === selectedPdfPath ? "active" : ""}" data-wb-pick-pdf="${esc(p.fullPath)}">
                <span class="pdf-wb-popover-item-title">${esc(p.fileName)}</span>
                ${p.pdfCacheKey ? '<span class="pill" style="font-size:10px;">Indexed</span>' : ""}
              </button>
            `).join("")}
          </div>
        ` : `<div class="muted" style="font-size:11.5px;">No Vault or workspace PDFs detected yet.</div>`}
        <div class="menu-divider"></div>
        <div class="row gap-6">
          <input id="wbPdfPathInput" type="text" class="input input-sm" style="flex:1 1 auto;" value="${esc(selectedPdfPath)}" placeholder="Direct PDF path..." />
          <button type="button" id="wbBtnIndexPdf" class="btn btn-xs btn-primary" ${!selectedPdfPath ? "disabled" : ""}>${docState ? "Re-index" : "Open"}</button>
        </div>
        <div class="row-between gap-6 mt-6">
          <button type="button" id="wbBtnBrowsePdf" class="btn btn-xs btn-ghost">Browse PDF...</button>
          ${docState ? `<button type="button" id="wbBtnQualityCheck" class="btn btn-xs btn-ghost">Check Quality</button>` : ""}
        </div>
      </div>
    ` : "";

    const modelPopoverHtml = activePopover === "modelMenu" ? `
      <div class="pdf-wb-popover pdf-wb-popover-wide" id="wbPopoverModel">
        <div class="pdf-wb-popover-head">
          <strong>Layout Detection Model</strong>
          <span class="muted" style="font-size:11px;">${modelCatalog?.runtimeInstalled ? "ONNX Ready" : "Fallback"}</span>
        </div>
        <div id="wbModelProgress" class="pdf-wb-model-progress ${modelProgressMsg ? "" : "hidden"}">${esc(modelProgressMsg)}</div>
        <div class="pdf-wb-popover-list">
          ${models.map((m) => {
            const isAct = m.id === activeCatId;
            const badge = m.isBuiltInFallback
              ? "Built-in"
              : (m.isInstalled ? `Installed · ${formatBytes(m.installedBytes)}` : `Download · ${formatBytes(m.estimatedBytes)}`);
            return `
              <button type="button" class="pdf-wb-model-item ${isAct ? "active" : ""}" data-wb-select-model="${esc(m.id)}" ${modelSwitching ? "disabled" : ""}>
                <div class="row-between gap-6">
                  <strong style="font-size:12px;text-align:left;">${esc(m.displayName)}</strong>
                  <span class="pdf-wb-model-meta pill ${isAct ? "pill-accent" : ""}">${esc(badge)}</span>
                </div>
                <div class="muted" style="font-size:11px;text-align:left;">${esc(m.description)}</div>
              </button>
            `;
          }).join("")}
        </div>
        <div class="menu-divider"></div>
        <div class="row-between gap-6">
          <button type="button" id="wbBtnCustomModel" class="btn btn-xs btn-ghost" ${modelSwitching ? "disabled" : ""}>Custom .onnx File...</button>
          <button type="button" id="wbBtnResetModel" class="btn btn-xs btn-ghost" ${modelSwitching ? "disabled" : ""}>Reset to Built-in</button>
        </div>
      </div>
    ` : "";

    const qualityPopoverHtml = activePopover === "qualityMenu" && docState ? `
      <div class="pdf-wb-popover pdf-wb-popover-wide" id="wbPopoverQuality">
        <div class="pdf-wb-popover-head">
          <strong>Quality Check (${anomalyCount})</strong>
          <button type="button" id="wbBtnRescanQuality" class="btn btn-xs btn-ghost">Re-scan</button>
        </div>
        ${(docState.suspectPages || []).length > 0 ? `
          <div class="pdf-wb-suspect-chips mb-6">
            <span class="muted" style="font-size:11px;">Suspect pages:</span>
            ${(docState.suspectPages || []).map((p) => `<button type="button" class="pdf-wb-suspect-chip" data-wb-suspect-page="${p}">p. ${p}</button>`).join("")}
          </div>
        ` : ""}
        ${anomalyCount > 0 ? `
          <div class="pdf-wb-quality-list">
            ${docState.anomalies.slice(0, 8).map((a) => `<div style="font-size:11.5px;">&bull; ${esc(a.message)}</div>`).join("")}
          </div>
        ` : `<div class="muted" style="font-size:11.5px;">No quality notices detected.</div>`}
      </div>
    ` : "";

    const lockUnmasked = disallowsBakedObfuscation(context?.specTopic);
    const optionsPopoverHtml = activePopover === "optionsMenu" ? `
      <div class="pdf-wb-popover pdf-wb-popover-wide pdf-wb-popover-right" id="wbPopoverOptions">
        <div class="pdf-wb-popover-head">
          <strong>Extraction Options</strong>
          ${!isStandalone() ? `<span class="pill pill-accent" style="font-size:10px;">${esc(preset.label)}</span>` : ""}
        </div>
        <div class="muted" style="font-size:11px;line-height:1.35;margin-bottom:8px;">${esc(preset.summary)}</div>
        <div class="row gap-8 mb-8">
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
        <div class="row gap-8 mb-8">
          <label class="field" style="flex:1 1 0;">
            <span>Mask Style</span>
            <select id="wbOptMaskStyle" class="select select-h30">
              ${["solid", "blur", "pixelate", "whiteout"].map((s) => `<option value="${s}" ${extractOpts.maskStyle === s ? "selected" : ""}>${s}</option>`).join("")}
            </select>
          </label>
          <label class="field" style="width:76px;">
            <span>Color</span>
            <input id="wbOptMaskColor" type="color" class="input input-sm" style="padding:2px;height:30px;" value="${esc(extractOpts.maskColorHex || "#18181b")}" />
          </label>
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;">
          <label class="check-label"><input type="checkbox" id="wbPopOptMask" data-wb-opt="obfuscateLabels" ${!lockUnmasked && extractOpts.obfuscateLabels ? "checked" : ""} ${lockUnmasked ? "disabled" : ""} /> Mask detected labels in image</label>
          <label class="check-label"><input type="checkbox" id="wbOptCoords" ${extractOpts.emitCoords ? "checked" : ""} /> Pre-load label coordinates</label>
          <label class="check-label"><input type="checkbox" id="wbOptCaption" ${extractOpts.includeCaption ? "checked" : ""} /> Bake caption into bitmap</label>
          <label class="check-label"><input type="checkbox" id="wbPopOptTightMasks" data-wb-opt="tightLabelMasks" ${extractOpts.tightLabelMasks ? "checked" : ""} /> Tight ink-snapping masks</label>
          <label class="check-label"><input type="checkbox" id="wbOptSplit" ${extractOpts.splitPanels ? "checked" : ""} /> Split multi-panel subfigures (A, B, C)</label>
          <label class="check-label"><input type="checkbox" id="wbOptVectors" ${extractOpts.preserveVectors ? "checked" : ""} /> Preserve crisp vector SVG</label>
        </div>
      </div>
    ` : "";

    const sessionPickerHtml = activePopover === "sessionPicker" ? `
      <div class="pdf-wb-popover pdf-wb-popover-wide pdf-wb-popover-right pdf-wb-session-picker" id="wbPopoverSessionPicker">
        <div class="pdf-wb-popover-head">
          <strong>${sessionPickerMode === "unpack" ? "Unpack Sections to Session" : sessionPickerMode === "batch" ? `Send ${batchQueue.size} Queued Item(s)` : "Send Figure to Session"}</strong>
          <button type="button" id="wbToggleNewSessionBtn" class="btn btn-xs btn-ghost">${showNewSessionForm ? "Existing Sessions" : "+ Create New Session"}</button>
        </div>
        ${showNewSessionForm ? `
          <div style="display:flex;flex-direction:column;gap:7px;">
            <label class="field">
              <span>Session Title</span>
              <input id="wbNewSessTitle" type="text" class="input input-sm" value="${esc(newSessionForm.title)}" placeholder="e.g. Renal Physiology Notes" />
            </label>
            <label class="field">
              <span>Subject (required)</span>
              <input id="wbNewSessSubject" type="text" class="input input-sm" value="${esc(newSessionForm.subject)}" placeholder="e.g. Physiology" />
            </label>
            <label class="field">
              <span>Topic (optional)</span>
              <input id="wbNewSessTopic" type="text" class="input input-sm" value="${esc(newSessionForm.topic)}" placeholder="e.g. Nephron Filtration" />
            </label>
            <button type="button" id="wbCreateAndSendSessionBtn" class="btn btn-xs btn-primary" ${creatingSession ? "disabled" : ""}>
              ${creatingSession ? "Creating..." : "Create Session & Send"}
            </button>
          </div>
        ` : sessionListLoading ? `
          <div class="muted" style="font-size:11.5px;padding:6px 0;">Loading sessions...</div>
        ` : sessionList.length === 0 ? `
          <div class="muted" style="font-size:11.5px;padding:6px 0;">No study sessions yet. Click <strong>+ Create New Session</strong> above.</div>
        ` : `
          <div class="pdf-wb-popover-list">
            ${sessionList.slice(0, 14).map((s) => `
              <button type="button" class="pdf-wb-popover-item" data-wb-target-session="${esc(s.id)}">
                <div style="display:flex;flex-direction:column;align-items:flex-start;min-width:0;flex:1 1 auto;">
                  <span class="pdf-wb-popover-item-title">${esc(s.title || s.id)}</span>
                  <span class="muted" style="font-size:10.5px;">${esc([s.subject, s.topic].filter(Boolean).join(" · ") || "Study Session")}</span>
                </div>
                <span class="pill" style="font-size:10px;">Send</span>
              </button>
            `).join("")}
          </div>
        `}
      </div>
    ` : "";

    const pageJumpHtml = activePopover === "pageJump" && docState ? (() => {
      const filteredPages = [];
      for (let p = 1; p <= pageCount; p++) {
        const count = pageFigCountMap.get(p) || 0;
        if (pageJumpFilter === "figures" && count === 0) continue;
        if (pageJumpFilter === "suspect" && !suspectSet.has(p)) continue;
        filteredPages.push({ p, count, suspect: suspectSet.has(p) });
      }
      return `
        <div class="pdf-wb-popover pdf-wb-pagejump-popover" id="wbPopoverPageJump">
          <div class="row-between gap-6 mb-6">
            <strong style="font-size:12px;">Jump to page</strong>
            <div class="row gap-4">
              <input type="number" id="wbPageJump" class="input input-sm" style="width:58px;height:24px;padding:0 5px;text-align:center;" min="1" max="${Math.max(1, pageCount)}" value="${currentPage}" aria-label="Jump to page number" />
              <span class="muted" style="font-size:11px;">/${pageCount}</span>
            </div>
          </div>
          <div class="row gap-4 mb-8">
            <button type="button" class="btn btn-xs ${pageJumpFilter === "all" ? "btn-primary" : "btn-ghost"}" data-wb-pfilter="all">All (${pageCount})</button>
            <button type="button" class="btn btn-xs ${pageJumpFilter === "figures" ? "btn-primary" : "btn-ghost"}" data-wb-pfilter="figures">With Figures</button>
            <button type="button" class="btn btn-xs ${pageJumpFilter === "suspect" ? "btn-primary" : "btn-ghost"}" data-wb-pfilter="suspect">Suspect</button>
          </div>
          <div class="pdf-wb-page-chips" style="max-height:190px;overflow-y:auto;">
            ${filteredPages.length === 0
              ? `<span class="muted" style="font-size:11px;">No pages match this filter.</span>`
              : filteredPages.slice(0, 120).map(({ p, count, suspect }) => {
                  const cls = [
                    "pdf-wb-page-chip",
                    p === currentPage ? "active" : "",
                    count > 0 ? "has-figs" : "",
                    suspect ? "suspect" : ""
                  ].filter(Boolean).join(" ");
                  return `<button type="button" class="${cls}" data-wb-page="${p}" title="Page ${p}${count ? ` (${count} figure(s))` : ""}">${p}</button>`;
                }).join("")}
          </div>
        </div>
      `;
    })() : "";

    return { pdfPopoverHtml, modelPopoverHtml, qualityPopoverHtml, optionsPopoverHtml, sessionPickerHtml, pageJumpHtml };
  };

  const render = () => {
    const preset = getSpecPdfPreset(context?.specTopic);
    const pageFigs = getPageFigures(currentPage);
    const selFig = getSelectedFigure();
    const anomalyCount = docState?.anomalies?.length || 0;
    const suspectSet = new Set(docState?.suspectPages || []);
    const pageCount = docState?.pageCount || 0;
    const pageFigCountMap = new Map();
    for (const f of docState?.fullFigures || []) {
      pageFigCountMap.set(f.pageNumber, (pageFigCountMap.get(f.pageNumber) || 0) + 1);
    }

    const pdfFileLabel = selectedPdfPath
      ? selectedPdfPath.split(/[\\/]/).pop()
      : "Open PDF";

    const {
      pdfPopoverHtml,
      modelPopoverHtml,
      qualityPopoverHtml,
      optionsPopoverHtml,
      sessionPickerHtml,
      pageJumpHtml
    } = renderPopovers(preset, anomalyCount, suspectSet, pageCount, pageFigCountMap);

    const bodyClasses = [
      "pdf-wb-body",
      leftRailCollapsed ? "left-collapsed" : "",
      rightInspectorCollapsed ? "right-collapsed" : ""
    ].filter(Boolean).join(" ");

    cleanupPageStage?.();
    cleanupPageStage = null;
    cleanupMaskStage?.();
    cleanupMaskStage = null;

    containerEl.innerHTML = `
      <div class="pdf-wb-shell">
        <div class="pdf-wb-topbar">
          <div class="row gap-6 wrap">
            <button type="button" id="wbBtnBack" class="btn btn-h30 btn-ghost" title="Return">
              <span class="ui-icon" data-icon="ui/back"></span>
            </button>
            ${docState ? `
              <button type="button" id="wbToggleLeftRail" class="btn btn-h30 btn-ghost ${leftRailCollapsed ? "" : "is-toggled"}" title="${leftRailCollapsed ? "Show Pages & Figures rail" : "Collapse left rail"}">
                ${leftRailCollapsed ? "Show Rail" : "Rail"}
              </button>
            ` : ""}

            <div class="pdf-wb-popover-anchor">
              <button type="button" id="wbPdfMenuBtn" class="btn btn-h30 btn-ghost pdf-wb-menu-trigger ${activePopover === "pdfMenu" ? "active" : ""}" title="${esc(selectedPdfPath || "Choose or open a PDF")}">
                <span class="ui-icon" data-icon="ui/pdf-file"></span>
                <span class="pdf-wb-trigger-text">${esc(pdfFileLabel)}</span>
                <span class="muted">&#9662;</span>
              </button>
              ${pdfPopoverHtml}
            </div>

            <div class="pdf-wb-popover-anchor">
              <button type="button" id="wbModelMenuBtn" class="btn btn-h30 btn-ghost pdf-wb-menu-trigger ${activePopover === "modelMenu" ? "active" : ""}" title="Select layout detection model">
                <span class="pdf-wb-trigger-text">Model: ${esc(getShortModelLabel())}</span>
                <span class="muted">&#9662;</span>
              </button>
              ${modelPopoverHtml}
            </div>

            ${docState && (anomalyCount > 0 || suspectSet.size > 0) ? `
              <div class="pdf-wb-popover-anchor">
                <button type="button" id="wbQualityMenuBtn" class="pill pill-warn pdf-wb-pill-btn ${activePopover === "qualityMenu" ? "active" : ""}" title="View quality notices">
                  ${anomalyCount} notice${anomalyCount === 1 ? "" : "s"}
                </button>
                ${qualityPopoverHtml}
              </div>
            ` : ""}

            <span id="wbBusyBannerText" class="pill ${busyMessage ? "" : "hidden"}" style="font-size:11px;">${esc(busyMessage)}</span>
          </div>

          <div class="row gap-6 wrap">
            <div class="segmented segmented-inline">
              <button type="button" class="seg-btn ${stage === "page" ? "active" : ""}" id="wbStagePage">1. Page &amp; Boxes</button>
              <button type="button" class="seg-btn ${stage === "masks" ? "active" : ""}" id="wbStageMasks" ${!selectedFigureId ? "disabled" : ""}>2. Figure &amp; Masks</button>
            </div>

            <div class="pdf-wb-popover-anchor">
              <button type="button" id="wbOptionsMenuBtn" class="btn btn-h30 btn-ghost ${activePopover === "optionsMenu" ? "active" : ""}" title="Extraction options & preset">
                <span class="ui-icon" data-icon="ui/nav-settings"></span>
                <span>Options</span>
              </button>
              ${optionsPopoverHtml}
            </div>

            ${docState ? `
              <button type="button" id="wbToggleRightInspector" class="btn btn-h30 btn-ghost ${rightInspectorCollapsed ? "" : "is-toggled"}" title="${rightInspectorCollapsed ? "Show Inspector" : "Collapse Inspector"}">
                Inspector
              </button>
            ` : ""}

            ${isStandalone() ? `
              <button type="button" id="wbBtnExportAsset" class="btn btn-h30 btn-ghost" ${!selectedFigureId || applying ? "disabled" : ""} title="Export figure to a chosen folder">
                Export Asset
              </button>
              <div class="pdf-wb-popover-anchor">
                <button type="button" id="wbBtnSendToSession" class="btn btn-h30 btn-primary" ${!selectedFigureId || batchApplying ? "disabled" : ""} title="Send figure to a study session">
                  Send to Session...
                </button>
                ${sessionPickerHtml}
              </div>
            ` : `
              <button type="button" id="wbBtnApply" class="btn btn-h30 btn-primary" ${!selectedFigureId || applying ? "disabled" : ""} title="Ctrl+Enter">
                ${applying ? "Applying..." : esc(`Apply to ${context.specLabel || context.specTopic}`)}
              </button>
            `}
          </div>
        </div>

        ${docState && modelChangedPrompt ? `
          <div class="pdf-wb-reindex-bar" id="wbReindexBar">
            <span>Model changed &mdash; <strong>Re-index this PDF now?</strong></span>
            <div class="row gap-6">
              <button type="button" id="wbReindexNowBtn" class="btn btn-xs btn-primary">Re-index Now</button>
              <button type="button" id="wbDismissReindexBtn" class="btn btn-xs btn-ghost">Dismiss</button>
            </div>
          </div>
        ` : ""}

        ${lastSentSession ? `
          <div class="pdf-wb-sent-bar" id="wbSentBar">
            <span>${esc(lastSentSession.summary)}</span>
            <div class="row gap-6">
              <button type="button" id="wbOpenSentSessionBtn" class="btn btn-xs btn-primary">Open in Authoring Studio &rarr;</button>
              <button type="button" id="wbDismissSentBtn" class="btn btn-xs btn-ghost">&times;</button>
            </div>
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
              <span class="ui-icon" data-icon="ui/pdf-file" style="width:32px;height:32px;color:var(--accent);"></span>
              <h3 style="margin:0;">Open a PDF to start extracting</h3>
              <p class="muted" style="margin:0;font-size:12.5px;line-height:1.5;">
                Browse any PDF on disk or select one from the <strong>PDF</strong> menu above. Switch layout detection models anytime from the header.
              </p>
              <div class="row gap-8 wrap mt-6">
                <button type="button" id="wbEmptyBrowse" class="btn btn-h30 btn-primary">Browse PDF...</button>
                ${discoveredPdfs[0] ? `<button type="button" id="wbEmptyFirstPdf" class="btn btn-h30 btn-ghost">Open ${esc(discoveredPdfs[0].fileName)}</button>` : ""}
              </div>
            </div>
          </div>
        ` : `
          <div class="${bodyClasses}">
            <aside class="pdf-wb-rail">
              <div class="segmented segmented-inline" style="width:100%;">
                <button type="button" class="seg-btn ${railTab === "figures" ? "active" : ""}" id="wbRailTabFigures" style="flex:1 1 0;">Figures</button>
                <button type="button" class="seg-btn ${railTab === "outline" ? "active" : ""}" id="wbRailTabOutline" style="flex:1 1 0;">Outline</button>
              </div>

              ${railTab === "outline" ? renderOutlineRailHtml({ outlineState, selectedOutlineKeys, unpackOpts, unpacking }) : `
              <div class="pdf-wb-stepper-wrap">
                <div class="pdf-wb-page-stepper">
                  <button type="button" class="btn btn-xs btn-ghost" id="wbPrevPage" ${currentPage <= 1 ? "disabled" : ""} title="Previous page">&larr;</button>
                  <div class="pdf-wb-popover-anchor" style="flex:1 1 auto;">
                    <button type="button" class="btn btn-xs btn-ghost pdf-wb-pagejump-trigger" id="wbPageJumpBtn" title="Filter and jump to page">
                      <span>Page ${currentPage} / ${pageCount}</span>
                      <span class="muted">&#9662;</span>
                    </button>
                    ${pageJumpHtml}
                  </div>
                  <button type="button" class="btn btn-xs btn-ghost" id="wbNextPage" ${currentPage >= pageCount ? "disabled" : ""} title="Next page">&rarr;</button>
                </div>
              </div>

              <div class="menu-divider"></div>

              <div style="flex:1 1 auto;min-height:0;overflow-y:auto;">
                <div class="row-between mb-6">
                  <strong style="font-size:12px;">Figures (${pageFigs.length})</strong>
                  <span class="muted" style="font-size:11px;">${docState.fullFigures?.length || 0} total</span>
                </div>
                <div class="pdf-wb-fig-list">
                  ${pageFigs.length === 0
                    ? `<div class="muted" style="font-size:11.5px;">No boxes on this page yet. Click <strong>+ Draw Box</strong> to outline one manually.</div>`
                    : pageFigs.map((f) => `
                        <div class="pdf-wb-fig-item ${f.figureId === selectedFigureId ? "selected" : ""}" data-wb-fig="${esc(f.figureId)}">
                          <div class="row-between gap-4">
                            <label class="pdf-wb-fig-check-row" style="cursor:pointer;">
                              <input type="checkbox" data-wb-batch-check="${esc(f.figureId)}" ${batchQueue.has(f.figureId) ? "checked" : ""} title="Queue for batch send to session" />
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
                ? renderPageStageHtml({ pageFigs, renderedPage, currentPage, selectedFigureId, pageDrawMode, citationHighlight, pageZoomPct })
                : renderMaskStageHtml({ figureDetail, figurePreview, selectedFigureId, runningOcr, ocrResultByFig, maskDrawMode, polyDraftPts, maskTab, zoomPct, extractOpts, activeMaskIndex, labelOverrides })}
            </main>

            <aside class="pdf-wb-inspector">
              ${stage === "page"
                ? renderPageInspectorHtml({ selFig, context, batchQueue, equationByFig, loadingEquation })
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
    containerEl.querySelector("#wbBtnExportAsset")?.addEventListener("click", () => void handleExportAssetStandalone());

    containerEl.querySelector("#wbToggleLeftRail")?.addEventListener("click", () => {
      leftRailCollapsed = !leftRailCollapsed;
      render();
    });
    containerEl.querySelector("#wbToggleRightInspector")?.addEventListener("click", () => {
      rightInspectorCollapsed = !rightInspectorCollapsed;
      render();
    });

    // Mutually exclusive popovers
    containerEl.querySelector("#wbPdfMenuBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      setActivePopover("pdfMenu");
    });
    containerEl.querySelector("#wbModelMenuBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      if (!modelCatalog) void loadModelCatalog().then(() => render());
      setActivePopover("modelMenu");
    });
    containerEl.querySelector("#wbQualityMenuBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      setActivePopover("qualityMenu");
    });
    containerEl.querySelector("#wbOptionsMenuBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      setActivePopover("optionsMenu");
    });
    containerEl.querySelector("#wbPageJumpBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      setActivePopover("pageJump");
    });
    containerEl.querySelector("#wbBtnSendToSession")?.addEventListener("click", (e) => {
      e.stopPropagation();
      if (activePopover === "sessionPicker") {
        closePopovers();
      } else {
        openSessionPicker("figure");
      }
    });

    // Re-index & Sent-to-session inline bars
    containerEl.querySelector("#wbReindexNowBtn")?.addEventListener("click", () => {
      if (selectedPdfPath) void loadDocument(selectedPdfPath, { refresh: true });
    });
    containerEl.querySelector("#wbDismissReindexBtn")?.addEventListener("click", () => {
      modelChangedPrompt = false;
      render();
    });
    containerEl.querySelector("#wbOpenSentSessionBtn")?.addEventListener("click", () => {
      const targetId = lastSentSession?.sessionId;
      lastSentSession = null;
      if (targetId) onOpenSessionForEdit?.(targetId);
    });
    containerEl.querySelector("#wbDismissSentBtn")?.addEventListener("click", () => {
      lastSentSession = null;
      render();
    });

    // Model selector popover actions
    for (const mBtn of containerEl.querySelectorAll("[data-wb-select-model]")) {
      mBtn.addEventListener("click", () => {
        void handleSelectCatalogModel(mBtn.dataset.wbSelectModel);
      });
    }
    containerEl.querySelector("#wbBtnCustomModel")?.addEventListener("click", () => void handlePickCustomModel());
    containerEl.querySelector("#wbBtnResetModel")?.addEventListener("click", () => void handleResetModel());

    // Session picker popover actions
    containerEl.querySelector("#wbToggleNewSessionBtn")?.addEventListener("click", (e) => {
      e.stopPropagation();
      showNewSessionForm = !showNewSessionForm;
      render();
    });
    containerEl.querySelector("#wbNewSessTitle")?.addEventListener("input", (e) => { newSessionForm.title = e.target.value; });
    containerEl.querySelector("#wbNewSessSubject")?.addEventListener("input", (e) => { newSessionForm.subject = e.target.value; });
    containerEl.querySelector("#wbNewSessTopic")?.addEventListener("input", (e) => { newSessionForm.topic = e.target.value; });
    containerEl.querySelector("#wbCreateAndSendSessionBtn")?.addEventListener("click", async () => {
      const title = (newSessionForm.title || "").trim() || (docState?.title ? `${docState.title} Notes` : "PDF Study Session");
      const subject = (newSessionForm.subject || "").trim();
      const topic = (newSessionForm.topic || "").trim();
      if (!subject) {
        toast("Subject is required to create a study session.", "warn");
        return;
      }
      creatingSession = true;
      render();
      try {
        const created = await rpc.call("session.create", {
          title,
          subject,
          topic: topic || undefined
        });
        const newSession = {
          id: created?.sessionId || created?.session?.id,
          title,
          storageDirectory: created?.storageDirectory || created?.session?.storageDirectory
        };
        newSessionForm = { title: "", subject: "", topic: "" };
        showNewSessionForm = false;
        creatingSession = false;
        await sendItemsToTargetSession(newSession, sessionPickerMode);
      } catch (err) {
        creatingSession = false;
        toast(err?.message || "Failed to create study session.", "error");
        if (active) render();
      }
    });
    for (const sBtn of containerEl.querySelectorAll("[data-wb-target-session]")) {
      sBtn.addEventListener("click", () => {
        const target = sessionList.find((s) => s.id === sBtn.dataset.wbTargetSession);
        if (target) void sendItemsToTargetSession(target, sessionPickerMode);
      });
    }

    // Stage switching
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

    // PDF source picker popover actions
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
    for (const pBtn of containerEl.querySelectorAll("[data-wb-pick-pdf]")) {
      pBtn.addEventListener("click", () => {
        if (pBtn.dataset.wbPickPdf) void loadDocument(pBtn.dataset.wbPickPdf);
      });
    }
    containerEl.querySelector("#wbPdfPathInput")?.addEventListener("input", (e) => {
      selectedPdfPath = e.target.value.trim();
      const idxBtn = containerEl.querySelector("#wbBtnIndexPdf");
      if (idxBtn) idxBtn.disabled = !selectedPdfPath;
    });
    containerEl.querySelector("#wbBtnIndexPdf")?.addEventListener("click", () => {
      const p = containerEl.querySelector("#wbPdfPathInput")?.value.trim() || selectedPdfPath;
      if (p) void loadDocument(p, { refresh: Boolean(docState) });
    });

    // Page stepper & page jump popover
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
    for (const pfBtn of containerEl.querySelectorAll("[data-wb-pfilter]")) {
      pfBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        pageJumpFilter = pfBtn.dataset.wbPfilter || "all";
        render();
      });
    }
    containerEl.querySelector("#wbPageJump")?.addEventListener("change", (e) => {
      if (!docState) return;
      const target = Math.max(1, Math.min(docState.pageCount, parseInt(e.target.value, 10) || 1));
      e.target.value = String(target);
      activePopover = null;
      if (target !== currentPage) {
        currentPage = target;
        stage = "page";
        void renderCurrentPage();
      } else {
        render();
      }
    });
    for (const chip of containerEl.querySelectorAll("[data-wb-page]")) {
      chip.addEventListener("click", () => {
        const p = Number(chip.dataset.wbPage);
        activePopover = null;
        if (p && p !== currentPage) {
          currentPage = p;
          stage = "page";
          void renderCurrentPage();
        } else {
          render();
        }
      });
    }

    // Floating zoom controls for Page stage
    containerEl.querySelector("#wbPageZoomOut")?.addEventListener("click", () => {
      const cur = pageZoomPct === "fit" ? 100 : Number(pageZoomPct);
      pageZoomPct = Math.max(50, cur - 20);
      render();
    });
    containerEl.querySelector("#wbPageZoomIn")?.addEventListener("click", () => {
      const cur = pageZoomPct === "fit" ? 100 : Number(pageZoomPct);
      pageZoomPct = Math.min(240, cur + 20);
      render();
    });
    containerEl.querySelector("#wbPageZoomFit")?.addEventListener("click", () => {
      pageZoomPct = "fit";
      render();
    });

    // Password prompt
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

    // Quality check
    containerEl.querySelector("#wbBtnQualityCheck")?.addEventListener("click", () => void runQualityCheck());
    containerEl.querySelector("#wbBtnRescanQuality")?.addEventListener("click", () => void runQualityCheck());
    for (const sChip of containerEl.querySelectorAll("[data-wb-suspect-page]")) {
      sChip.addEventListener("click", () => {
        const p = Number(sChip.dataset.wbSuspectPage);
        if (!p) return;
        currentPage = p;
        stage = "page";
        pageDrawMode = true;
        activePopover = null;
        void renderCurrentPage();
      });
    }

    // Outline tab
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

    // Batch queue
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

    // Equation KaTeX editor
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

    // Rail figure selection (auto-reveals inspector)
    for (const item of containerEl.querySelectorAll("[data-wb-fig]")) {
      item.addEventListener("click", () => {
        selectedFigureId = item.dataset.wbFig || "";
        rightInspectorCollapsed = false;
        const nextFig = getSelectedFigure();
        if (nextFig) void ensureEquationLoaded(nextFig);
        if (stage === "masks") void refreshFigureMaskStage();
        else render();
      });
    }

    // Extraction options popover bindings + Mask Inspector style bindings
    containerEl.querySelector("#wbOptDpi")?.addEventListener("change", (e) => {
      extractOpts.dpi = Math.max(72, Math.min(600, parseInt(e.target.value, 10) || 220));
    });
    containerEl.querySelector("#wbOptFormat")?.addEventListener("change", (e) => {
      extractOpts.format = e.target.value || "png";
    });
    for (const cb of containerEl.querySelectorAll("[data-wb-opt='obfuscateLabels']")) {
      cb.addEventListener("change", (e) => {
        extractOpts.obfuscateLabels = disallowsBakedObfuscation(context?.specTopic) ? false : e.target.checked;
        for (const other of containerEl.querySelectorAll("[data-wb-opt='obfuscateLabels']")) {
          if (other !== e.target) other.checked = extractOpts.obfuscateLabels;
        }
        if (stage === "masks") render();
      });
    }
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
    for (const cb of containerEl.querySelectorAll("[data-wb-opt='tightLabelMasks']")) {
      cb.addEventListener("change", (e) => {
        extractOpts.tightLabelMasks = e.target.checked;
        for (const other of containerEl.querySelectorAll("[data-wb-opt='tightLabelMasks']")) {
          if (other !== e.target) other.checked = extractOpts.tightLabelMasks;
        }
      });
    }
    const onMaskStyleChange = (e) => {
      extractOpts.maskStyle = e.target.value || "solid";
      if (stage === "masks") render();
    };
    const onMaskColorChange = (e) => {
      extractOpts.maskColorHex = e.target.value || "#18181b";
      if (stage === "masks") render();
    };
    containerEl.querySelector("#wbOptMaskStyle")?.addEventListener("change", onMaskStyleChange);
    containerEl.querySelector("#wbMaskStyle")?.addEventListener("change", onMaskStyleChange);
    containerEl.querySelector("#wbOptMaskColor")?.addEventListener("change", onMaskColorChange);
    containerEl.querySelector("#wbMaskColor")?.addEventListener("change", onMaskColorChange);

    // Figure metadata CRUD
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

    cleanupPageStage = bindPageBoxInteractions(containerEl, {
      pageFigs,
      renderedPage,
      docState,
      currentPage,
      context,
      getPageDrawMode: () => pageDrawMode,
      setPageDrawMode: (v) => { pageDrawMode = v; },
      getSelectedFigureId: () => selectedFigureId,
      setSelectedFigureId: (v) => {
        selectedFigureId = v;
        if (v) rightInspectorCollapsed = false;
      },
      refreshDocFigures,
      render
    });

    cleanupMaskStage = bindMaskStageInteractions(containerEl, {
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
      activePopover = null;
      lastSentSession = null;
      modelChangedPrompt = false;
      await Promise.all([applyPresetFromContext(), discoverPdfs(), loadModelCatalog()]);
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
        if (targetFigureId) {
          selectedFigureId = targetFigureId;
          rightInspectorCollapsed = false;
        }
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
      if (!active || !payload) return;
      updateProgressInPlace(payload);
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
          const target = e.target;
          const tag = target?.tagName || "";
          if (tag === "TEXTAREA" || tag === "INPUT" || tag === "SELECT" || target?.isContentEditable) return;
          if (document.querySelector(".modal-backdrop:not(.hidden)")) return;
          e.preventDefault();
          void handleApplyOrExport();
        }
      };
      onDocClickHandler = (e) => {
        if (!active || !activePopover) return;
        if (e.target.closest(".pdf-wb-popover") || e.target.closest(".pdf-wb-popover-anchor")) return;
        closePopovers();
      };
      window.addEventListener("keydown", onKeyDownHandler);
      document.addEventListener("click", onDocClickHandler);
    },
    onDeactivate: () => {
      active = false;
      activePopover = null;
      cleanupPageStage?.();
      cleanupPageStage = null;
      cleanupMaskStage?.();
      cleanupMaskStage = null;
      if (onKeyDownHandler) {
        window.removeEventListener("keydown", onKeyDownHandler);
        onKeyDownHandler = null;
      }
      if (onDocClickHandler) {
        document.removeEventListener("click", onDocClickHandler);
        onDocClickHandler = null;
      }
    },
    goBack,
    onEscape: () => {
      if (closePopovers()) return true;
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
