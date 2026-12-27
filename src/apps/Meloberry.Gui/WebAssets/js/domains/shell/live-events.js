import { rpc, toast } from "../../core/rpc.js";
import { appState, setState, recordRecentWorkspace } from "../../core/state.js";
import { updateMaximizeButton } from "./chrome.js";
import { probeAgentsContract } from "./workspace-menu.js";

export function bindLiveEvents({ controllers, notifyWorkspaceSwitched, openPdfWorkbench }) {
  rpc.on("shell.workspace.switched", async (payload) => {
    const nextDir = payload?.workspacePath;
    if (!nextDir) return;
    let nextDraft = null;
    try {
      const editorRes = await rpc.call("session.editor.get", { workspacePath: nextDir });
      nextDraft = editorRes?.session || null;
    } catch {
      nextDraft = null;
    }
    recordRecentWorkspace(nextDir);
    setState({
      activeWorkspaceDir: nextDir,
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
    setState({ pdfProgress: payload || null }, "pdf-progress");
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
