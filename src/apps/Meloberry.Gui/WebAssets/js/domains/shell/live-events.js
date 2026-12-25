import { rpc, toast } from "../../core/rpc.js";
import { normalizePath } from "../../core/utils.js";
import { appState, setState, recordRecentWorkspace, addActivityEntry } from "../../core/state.js";
import { updateMaximizeButton } from "./chrome.js";
import { probeAgentsContract } from "./workspace-menu.js";

export function diffChangedDraftIds(prevDraft, nextDraft) {
  const changed = new Map();
  let idx = 0;
  const mark = (id) => {
    if (id && !changed.has(id)) {
      changed.set(id, idx++);
    }
  };
  const specSignature = (s) => {
    const c = s?.content || {};
    return JSON.stringify([
      s?.topic || "",
      s?.subtype || "",
      s?.notes || "",
      c.mode || "",
      c.bodyFile || "",
      c.data || null
    ]);
  };

  const prevComps = new Map((prevDraft?.components || []).map((c) => [c.id, c]));
  for (const comp of nextDraft?.components || []) {
    const prevComp = prevComps.get(comp.id);
    if (!prevComp) {
      mark(comp.id);
      for (const s of comp.orderedItems || []) mark(s.id);
      continue;
    }
    const prevSpecs = new Map((prevComp.orderedItems || []).map((s) => [s.id, s]));
    for (const s of comp.orderedItems || []) {
      const prevSpec = prevSpecs.get(s.id);
      if (!prevSpec || specSignature(prevSpec) !== specSignature(s)) {
        mark(s.id);
      }
    }
  }
  return changed;
}

export function bindLiveEvents({ controllers, notifyWorkspaceSwitched, openPdfWorkbench }) {
  rpc.on("workspace.draftUpdated", (payload) => {
    if (!payload) return;
    if (String(payload.source || "").toLowerCase() === "gui") return;

    if (
      payload.workspacePath &&
      appState.activeWorkspaceDir &&
      normalizePath(payload.workspacePath) !== normalizePath(appState.activeWorkspaceDir)
    ) {
      return;
    }

    const nextDraft = payload.draft;
    if (!nextDraft) return;

    const pulseIds = diffChangedDraftIds(appState.draft, nextDraft);
    let nextIdx = pulseIds.size;
    if (payload.targetComponentId && !pulseIds.has(payload.targetComponentId)) {
      pulseIds.set(payload.targetComponentId, nextIdx++);
    }
    if (payload.targetSpecId && !pulseIds.has(payload.targetSpecId)) {
      pulseIds.set(payload.targetSpecId, nextIdx++);
    }

    addActivityEntry({
      summary: payload.summary || "External draft mutation",
      source: payload.source || "cli",
      kind: "info"
    });

    if (appState.isDragging) {
      appState.pendingExternalDraft = nextDraft;
      appState.lastPulseIds = pulseIds;
      return;
    }

    setState({ draft: nextDraft, lastPulseIds: pulseIds }, "draft-external");
    controllers[appState.activeView]?.onDraftExternalUpdate?.();
  });

  rpc.on("workspace.webappBuilt", (payload) => {
    if (payload?.title) {
      const isGui = String(payload.source || "").toLowerCase() === "gui";
      addActivityEntry({ summary: `WebApp built: ${payload.title}`, source: payload.source || "build", kind: "ok" });
      if (!isGui) {
        toast(`WebApp built: ${payload.title}`, "ok");
      }
    }
    controllers.viewer?.refreshDiscovered?.();
  });

  rpc.on("workspace.assetsUpdated", (payload) => {
    if (!payload) return;
    if (
      payload.workspacePath &&
      appState.activeWorkspaceDir &&
      normalizePath(payload.workspacePath) !== normalizePath(appState.activeWorkspaceDir)
    ) {
      return;
    }
    const count = Array.isArray(payload.changedPaths) ? payload.changedPaths.length : 0;
    addActivityEntry({
      summary: count > 0 ? `Updated ${count} asset(s) in ./assets/` : "Updated workspace assets",
      source: payload.source || "assets",
      kind: "ok"
    });
    controllers[appState.activeView]?.onAssetsExternalUpdate?.(payload);
  });

  rpc.on("shell.workspace.switched", async (payload) => {
    const nextDir = payload?.workspacePath;
    if (!nextDir) return;
    let nextDraft = null;
    try {
      const draftRes = await rpc.call("draft.get", { workspacePath: nextDir });
      nextDraft = draftRes?.draft || null;
    } catch {
      nextDraft = null;
    }
    recordRecentWorkspace(nextDir);
    setState({
      activeWorkspaceDir: nextDir,
      watchedDirectory: nextDir,
      liveSyncActive: Boolean(payload?.liveSyncActive ?? true),
      agentsContract: { exists: false, path: "" },
      draft: nextDraft,
      activation: null,
      lastEditPackagePath: "",
      pendingExternalDraft: null,
      lastPulseIds: new Map()
    }, "ws-switched");
    void probeAgentsContract(nextDir);
    notifyWorkspaceSwitched();
    toast(`Switched workspace: ${nextDir}`, "ok");
  });

  rpc.on("pdf.progress", (payload) => {
    controllers["pdf-workbench"]?.setProgress?.(payload);
  });

  rpc.on("shell.window.stateChanged", (payload) => {
    if (payload && typeof payload.maximized === "boolean") {
      updateMaximizeButton(payload.maximized);
    }
  });

  window.addEventListener("message", async (ev) => {
    const msg = ev?.data;
    if (!msg || typeof msg !== "object" || msg.type !== "meloberry.openCitation" || !msg.citation) return;
    const cite = msg.citation;
    try {
      const resolved = await rpc.call("pdf.citation.open", {
        pageNumber: Number(cite.pageNumber) || 1,
        documentId: cite.documentId || undefined,
        sourcePath: cite.sourcePath || undefined,
        figureId: cite.figureId || undefined,
        region: Array.isArray(cite.region) && cite.region.length === 4 ? cite.region : undefined
      });
      if (!resolved?.sourcePdfPath && !resolved?.documentId) {
        toast("Source PDF for this citation could not be located.", "warn");
        return;
      }
      openPdfWorkbench({
        pdfPath: resolved.sourcePdfPath || cite.sourcePath || "",
        documentId: resolved.documentId || cite.documentId || "",
        targetPage: resolved.pageNumber || Number(cite.pageNumber) || 1,
        targetFigureId: resolved.figureId || cite.figureId || "",
        highlightRegion: resolved.region || cite.region || null,
        returnView: appState.activeView || "create"
      });
    } catch (err) {
      toast(err?.message || "Could not jump to PDF citation.", "warn");
    }
  });
}
