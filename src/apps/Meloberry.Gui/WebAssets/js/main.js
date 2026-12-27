import { rpc, toast } from "./core/rpc.js";
import { closeAllDynamicModals } from "./core/modal.js";
import {
  appState,
  subscribe,
  setState,
  ensureSchemaCatalog,
  addNotification
} from "./core/state.js";
import { hydrateIcons, preloadCommonIcons } from "./core/icons.js";
import { transitionViewPanels } from "./core/nav-transition.js";
import {
  updateTitlebarCenter,
  closeHeaderPopovers,
  syncChromeOffset,
  updateChrome,
  updateMaximizeButton,
  toggleWindowMaximize,
  bindTitlebarDragAndMaximize
} from "./domains/shell/chrome.js";
import { bindNotificationControls } from "./domains/shell/notifications.js";
import { bindSettingsModalControls, closeSettingsModal, refreshToolchainStatus } from "./domains/shell/settings-modal.js";
import { probeAgentsContract, bindWorkspaceMenuControls } from "./domains/shell/workspace-menu.js";
import { bindLiveEvents } from "./domains/shell/live-events.js";
import { createHomeLibraryController } from "./domains/home-library/home-view.js";
import { createSessionsViewController } from "./domains/home-library/sessions-view.js";
import { createCreateFlowController } from "./domains/home-library/create-flow.js";
import { createViewerController } from "./domains/viewer/viewer.js";
import { createAnalyticsController } from "./domains/analytics/analytics-view.js";
import { createMediaLibraryController } from "./domains/media/media-library.js";
import { createLayoutEditorController } from "./domains/layout-editor/layout-editor.js";
import { createPdfWorkbenchController } from "./domains/pdf-workbench/workbench-controller.js";
import { openAgentPromptModal } from "./domains/authoring/agent-prompt-modal.js";

const $ = (id) => document.getElementById(id);
const controllers = {};

const VIEW_ORDER = ["landing", "sessions", "create", "viewer", "analytics", "media-library", "layout-editor", "pdf-workbench"];

let pendingLayoutExitAction = null;
let layoutSaveInFlight = false;

function notifyWorkspaceSwitched(originView = null) {
  for (const [viewKey, ctrl] of Object.entries(controllers)) {
    if (viewKey === originView) continue;
    const isActive = viewKey === appState.activeView;
    if (ctrl?.onWorkspaceSwitched) {
      ctrl.onWorkspaceSwitched(isActive);
    } else if (isActive) {
      ctrl?.render?.();
    }
  }
}

async function openManagedSessionForEdit(sessionId) {
  if (!sessionId) return false;
  try {
    await ensureSchemaCatalog();
    const res = await rpc.call("session.open", { sessionId });
    const session = res?.session || null;
    const editorSnap = res?.editor || res?.draft || null;
    const storageDir = session?.storageDirectory || editorSnap?.workingDirectory || "";
    setState({
      activeSessionId: res?.sessionId || session?.id || sessionId,
      activeSession: session,
      activeWorkspaceDir: storageDir,
      agentsContract: res?.agentsContract || { exists: false, path: "" },
      draft: editorSnap,
      activation: null,
      lastEditPackagePath: "",
      pendingExternalDraft: null,
      lastPulseIds: new Map()
    }, "session-opened");
    notifyWorkspaceSwitched("create");
    controllers.create?.openExistingSession?.();
    switchView("create");
    return true;
  } catch (err) {
    toast(err?.message || "Failed to open session.", "error");
    return false;
  }
}

async function studyManagedSession(sessionId) {
  if (!sessionId) return;
  switchView("viewer", () => {
    void controllers.viewer?.openSession?.(sessionId);
  });
}

async function checkoutAiWorkbenchForSession(sessionId, sessionTitle = "") {
  if (!sessionId) return;
  const tc = appState.toolchain || {};
  if (tc.checked && !tc.cliInstalled) {
    toast("Meloberry CLI (mby) is required to checkout an AI Workbench.", "warn");
    return;
  }
  try {
    const picked = await rpc.call("shell.dialog.openFolder", {
      title: `Select Disposable Folder for AI Workbench (${sessionTitle || sessionId})`
    });
    if (!picked?.path) return;
    const res = await rpc.call("session.workbench.checkout", {
      sessionId,
      targetDirectory: picked.path,
      copyUploads: true,
      copySessionJson: true
    });
    setState({
      activation: { agentsMdPath: res.agentsMdPath, workspacePath: res.targetDirectory },
      agentsContract: { exists: true, path: res.agentsMdPath }
    }, "workflow-activated");
    toast(`AI Workbench checked out to ${res.targetDirectory}.`, "ok");
    void openAgentPromptModal({
      workspacePath: res.targetDirectory,
      onOpenOrganize: () => {
        if (appState.activeSessionId === sessionId && appState.draft) {
          controllers.create?.openExistingSession?.();
          switchView("create");
        } else {
          void openManagedSessionForEdit(sessionId);
        }
      }
    });
  } catch (err) {
    toast(err?.message || "Failed to checkout AI Workbench.", "error");
  }
}

function closeOverlayModals() {
  closeSettingsModal();
  for (const id of [
    "inspectAgentsModal",
    "agentPromptModal",
    "glossaryPopover",
    "addSpecPopover",
    "specInspectorPopover"
  ]) {
    $(id)?.classList.add("hidden");
  }
  closeAllDynamicModals();
  const inputPromptModal = $("inputPromptModal");
  if (inputPromptModal && !inputPromptModal.classList.contains("hidden")) {
    $("btnInputModalCancel")?.click();
  }
  if (!layoutSaveInFlight) {
    pendingLayoutExitAction = null;
    $("layoutUnsavedModal")?.classList.add("hidden");
  }
}

function confirmLeaveLayoutEditorIfDirty(onProceed) {
  if (appState.activeView !== "layout-editor" || !controllers["layout-editor"]?.isDirty?.()) {
    onProceed();
    return;
  }
  pendingLayoutExitAction = onProceed;
  const saveBtn = $("btnLayoutUnsavedSave");
  const discardBtn = $("btnLayoutUnsavedDiscard");
  const cancelBtn = $("btnLayoutUnsavedCancel");
  if (saveBtn) {
    saveBtn.disabled = false;
    saveBtn.textContent = "Save & Exit";
  }
  if (discardBtn) discardBtn.disabled = false;
  if (cancelBtn) cancelBtn.disabled = false;
  $("layoutUnsavedModal")?.classList.remove("hidden");
}

function switchViewImmediate(viewName) {
  const prevView = appState.activeView;
  const prevIdx = VIEW_ORDER.indexOf(prevView);
  const nextIdx = VIEW_ORDER.indexOf(viewName);
  closeHeaderPopovers();
  closeOverlayModals();

  if (prevView && prevView !== viewName) {
    controllers[prevView]?.onDeactivate?.();
  }
  appState.activeView = viewName;
  document.body.classList.toggle("in-workflow", viewName !== "landing");

  let direction = "none";
  if (prevView && prevView !== viewName) {
    if (viewName === "landing") direction = "back";
    else if (prevView === "landing") direction = "forward";
    else if (prevIdx >= 0 && nextIdx >= 0) direction = nextIdx > prevIdx ? "forward" : "back";
  }

  const viewport = $("viewsViewport");
  const prevPanel = prevView ? $(`view-${prevView}`) : null;
  const nextPanel = $(`view-${viewName}`);
  if (prevPanel && prevPanel !== nextPanel && viewport) {
    const prevOffset = viewport.style.getPropertyValue("--chrome-offset") || getComputedStyle(viewport).getPropertyValue("--chrome-offset") || "0px";
    prevPanel.style.setProperty("--chrome-offset", prevOffset.trim() || "0px");
  }
  transitionViewPanels(viewport, prevPanel, nextPanel, direction);

  syncChromeOffset();

  controllers[viewName]?.render?.();
  if (prevView !== viewName) {
    controllers[viewName]?.onActivate?.();
  }
  if (viewName === "landing") {
    void refreshReviewStatus();
  }
  if (
    viewName === "landing" ||
    viewName === "sessions" ||
    viewName === "viewer" ||
    viewName === "analytics" ||
    viewName === "media-library" ||
    viewName === "layout-editor" ||
    viewName === "pdf-workbench"
  ) {
    updateTitlebarCenter(null, controllers);
  }
}

function switchView(viewName, onSwitched = null) {
  const proceed = () => {
    switchViewImmediate(viewName);
    onSwitched?.();
  };
  if (appState.activeView === "layout-editor" && viewName !== "layout-editor") {
    confirmLeaveLayoutEditorIfDirty(proceed);
    return;
  }
  proceed();
}

function openPdfWorkbench(ctx = {}) {
  const origin = ctx.returnView || appState.activeView || "landing";
  const nextCtx = { ...ctx, returnView: origin };
  setState({ pdfWorkbenchContext: nextCtx }, "pdf-workbench-open");
  switchView("pdf-workbench", () => {
    void controllers["pdf-workbench"]?.openWithContext?.(nextCtx);
    updateTitlebarCenter(null, controllers);
  });
}

function openTargetInViewer(targetPath) {
  switchView("viewer", () => {
    controllers.viewer?.openTarget?.(targetPath);
  });
}

function openReviewDeckInViewer(options = {}) {
  switchView("viewer", () => {
    controllers.viewer?.openReviewDeck?.(options);
  });
}

function openCramDeckInViewer(options = {}) {
  switchView("viewer", () => {
    controllers.viewer?.openCramDeck?.(options);
  });
}

async function refreshReviewStatus() {
  if (!rpc.isAvailable) return;
  try {
    const res = await rpc.call("review.status", { limit: 30 });
    setState({
      reviewStatus: {
        loaded: true,
        dueCount: Number(res?.dueCount || 0),
        totalTrackedCards: Number(res?.totalTrackedCards || 0),
        nextDueAtUtc: res?.nextDueAtUtc || null
      }
    }, "review-status");
  } catch {
    // Non-fatal
  }
}

function bindShellControls() {
  $("btnBrandHome")?.addEventListener("click", () => switchView("landing"));
  $("btn-win-min")?.addEventListener("click", () => rpc.call("shell.window.minimize"));
  $("btn-win-max")?.addEventListener("click", () => toggleWindowMaximize());
  $("btn-win-close")?.addEventListener("click", () => {
    confirmLeaveLayoutEditorIfDirty(() => {
      rpc.call("shell.window.close");
    });
  });

  $("btnLayoutUnsavedCancel")?.addEventListener("click", () => {
    if (layoutSaveInFlight) return;
    pendingLayoutExitAction = null;
    $("layoutUnsavedModal")?.classList.add("hidden");
  });
  $("btnLayoutUnsavedDiscard")?.addEventListener("click", () => {
    if (layoutSaveInFlight) return;
    const action = pendingLayoutExitAction;
    pendingLayoutExitAction = null;
    $("layoutUnsavedModal")?.classList.add("hidden");
    action?.();
  });
  $("btnLayoutUnsavedSave")?.addEventListener("click", async () => {
    if (layoutSaveInFlight) return;
    const saveBtn = $("btnLayoutUnsavedSave");
    const discardBtn = $("btnLayoutUnsavedDiscard");
    const cancelBtn = $("btnLayoutUnsavedCancel");
    layoutSaveInFlight = true;
    if (saveBtn) {
      saveBtn.disabled = true;
      saveBtn.textContent = "Saving...";
    }
    if (discardBtn) discardBtn.disabled = true;
    if (cancelBtn) cancelBtn.disabled = true;
    let res = null;
    try {
      res = await controllers["layout-editor"]?.saveAndWait?.();
    } finally {
      layoutSaveInFlight = false;
    }
    if (res?.ok) {
      const action = pendingLayoutExitAction;
      pendingLayoutExitAction = null;
      $("layoutUnsavedModal")?.classList.add("hidden");
      action?.();
    } else {
      toast(res?.error || "Failed to save layout changes.", "error");
      if (saveBtn) {
        saveBtn.disabled = false;
        saveBtn.textContent = "Save & Exit";
      }
      if (discardBtn) discardBtn.disabled = false;
      if (cancelBtn) cancelBtn.disabled = false;
    }
  });
  $("layoutUnsavedModal")?.addEventListener("click", (e) => {
    if (e.target === $("layoutUnsavedModal") && !layoutSaveInFlight) {
      pendingLayoutExitAction = null;
      $("layoutUnsavedModal")?.classList.add("hidden");
    }
  });

  bindTitlebarDragAndMaximize();

  $("btnTopbarAnalytics")?.addEventListener("click", () => {
    closeHeaderPopovers();
    switchView("analytics");
  });

  bindSettingsModalControls({
    closeHeaderPopovers,
    onClearPdfCache: () => controllers["pdf-workbench"]?.clearCacheState?.()
  });
  bindNotificationControls({ closeHeaderPopovers });
  bindWorkspaceMenuControls({
    closeHeaderPopovers,
    onOpenSessionForEdit: (id) => openManagedSessionForEdit(id),
    onCheckoutAiWorkbench: (id, title) => void checkoutAiWorkbenchForSession(id, title)
  });

  window.addEventListener("keydown", (e) => {
    if (e.altKey && e.key === "ArrowLeft") {
      const blockingModals = [
        "inputPromptModal",
        "layoutUnsavedModal",
        "settingsModal",
        "inspectAgentsModal",
        "agentPromptModal",
        "specContentModal",
        "pkgImportModalOverlay"
      ];
      if (blockingModals.some((id) => {
        const el = $(id);
        return el && !el.classList.contains("hidden");
      })) {
        return;
      }
      e.preventDefault();
      if (!controllers[appState.activeView]?.goBack?.() && appState.activeView !== "landing") {
        switchView("landing");
      }
      return;
    }
    if (e.key !== "Escape") return;
    const inputPromptModal = $("inputPromptModal");
    if (inputPromptModal && !inputPromptModal.classList.contains("hidden")) return;
    const layoutUnsavedModal = $("layoutUnsavedModal");
    if (layoutUnsavedModal && !layoutUnsavedModal.classList.contains("hidden")) {
      if (!layoutSaveInFlight) {
        pendingLayoutExitAction = null;
        layoutUnsavedModal.classList.add("hidden");
      }
      e.stopImmediatePropagation();
      return;
    }
    const settingsModal = $("settingsModal");
    if (settingsModal && !settingsModal.classList.contains("hidden")) {
      closeSettingsModal();
      e.stopImmediatePropagation();
      return;
    }
    for (const id of ["inspectAgentsModal", "agentPromptModal", "glossaryPopover"]) {
      const el = $(id);
      if (el && !el.classList.contains("hidden")) {
        el.classList.add("hidden");
        e.stopImmediatePropagation();
        return;
      }
    }
    const specModal = $("specContentModal");
    if (specModal && !specModal.classList.contains("hidden")) return;
    if (closeHeaderPopovers()) {
      e.stopImmediatePropagation();
      return;
    }
    controllers[appState.activeView]?.onEscape?.();
  });

  document.addEventListener("click", (e) => {
    if (!e.target.closest(".notif-wrap")) $("notificationsPopover")?.classList.add("hidden");
    if (!e.target.closest("#wsMenuWrap")) {
      $("wsUnifiedMenu")?.classList.add("hidden");
      $("wsRecentSubmenu")?.classList.add("hidden");
      $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
      $("btnMenuRecentWorkspaces")?.setAttribute("aria-expanded", "false");
    }
  });

  window.addEventListener("blur", () => closeHeaderPopovers());
  window.addEventListener("resize", syncChromeOffset);
  const overlayEl = $("topChromeOverlay");
  if (overlayEl && typeof ResizeObserver === "function") {
    const ro = new ResizeObserver(() => syncChromeOffset());
    ro.observe(overlayEl);
  }
}

async function boot() {
  document.documentElement.dataset.theme = appState.theme;
  appState.openPdfWorkbench = openPdfWorkbench;
  appState.openSpecEditor = (compId, specId) => {
    controllers.create?.openSpec?.(compId, specId);
  };

  controllers.landing = createHomeLibraryController($("view-landing"), {
    onCreateNew: () => {
      controllers.create?.startNewSession?.();
      switchView("create");
    },
    onOpenAllSessions: () => switchView("sessions"),
    onSelectWorkflow: (wfId) => {
      if (wfId === "pdf-workbench") {
        openPdfWorkbench({ returnView: "landing" });
      } else {
        switchView(wfId);
      }
    }
  });
  controllers.sessions = createSessionsViewController($("view-sessions"), {
    onCreateNew: () => {
      controllers.create?.startNewSession?.();
      switchView("create");
    },
    onOpenSessionForEdit: (id) => void openManagedSessionForEdit(id),
    onStudySession: (id) => void studyManagedSession(id),
    onCheckoutAiWorkbench: (id, title) => void checkoutAiWorkbenchForSession(id, title)
  });
  controllers.create = createCreateFlowController($("view-create"), {
    onOpenInViewer: openTargetInViewer,
    onStudySession: (id) => void studyManagedSession(id),
    onStepperUpdate: (cfg) => updateTitlebarCenter(cfg, controllers),
    onWorkspaceChanged: () => notifyWorkspaceSwitched("create"),
    onCheckoutAiWorkbench: (id, title) => void checkoutAiWorkbenchForSession(id, title)
  });
  controllers.viewer = createViewerController($("view-viewer"));
  controllers.analytics = createAnalyticsController($("view-analytics"), {
    onOpenReviewDeck: (opts) => openReviewDeckInViewer(opts || { limit: 30 }),
    onOpenCramDeck: (opts) => openCramDeckInViewer(opts || { limit: 30 }),
    onOpenViewer: () => switchView("viewer"),
    onRefreshReviewStatus: () => void refreshReviewStatus()
  });
  controllers["media-library"] = createMediaLibraryController($("view-media-library"), {
    onOpenPdfWorkbench: openPdfWorkbench
  });
  controllers["layout-editor"] = createLayoutEditorController($("view-layout-editor"));
  controllers["pdf-workbench"] = createPdfWorkbenchController($("view-pdf-workbench"), {
    onReturn: (targetView, afterReturn) => {
      switchView(targetView || "landing", afterReturn);
    },
    onOpenSessionForEdit: (id) => void openManagedSessionForEdit(id)
  });

  subscribe(updateChrome);
  bindShellControls();
  bindLiveEvents({ controllers, notifyWorkspaceSwitched, openPdfWorkbench });
  window.addEventListener("focus", () => {
    if (appState.activeView === "sessions") {
      void controllers.sessions?.refreshSessions?.();
    }
  });

  updateChrome();
  switchView("landing");
  void hydrateIcons(document);
  void preloadCommonIcons();

  if (!rpc.isAvailable) return;

  rpc.call("shell.window.setTheme", { theme: appState.theme }).catch(() => {});

  const hostInfoPromise = rpc.call("shell.host.info");
  const sessionsListPromise = rpc.call("session.list", { includeAll: true });
  const workspaceListPromise = rpc.call("workspace.list", { includeAll: true });
  const runtimePromise = rpc.call("pdf.runtime.status");
  const toolchainPromise = rpc.call("shell.toolchain.status");
  void refreshReviewStatus();
  void ensureSchemaCatalog().catch(() => {});

  hostInfoPromise
    .then(async (hostInfo) => {
      updateMaximizeButton(Boolean(hostInfo?.isMaximized));
      setState({
        hostInfo,
        hostVersion: hostInfo?.metadata?.version ? `v${hostInfo.metadata.version}` : "",
        borderlessChrome: hostInfo ? Boolean(hostInfo.borderlessChrome) : appState.borderlessChrome,
        defaultExportDirectory: hostInfo?.defaultExportDirectory || ""
      }, "host-info");

      const initialWorkspaceDir = hostInfo?.activeWorkspaceDirectory || "";
      if (hostInfo?.workspaceSpecifiedByCli && initialWorkspaceDir) {
        let initialDraft = null;
        let initialSessionId = "";
        try {
          const editorRes = await rpc.call("session.editor.get", { workspacePath: initialWorkspaceDir });
          initialDraft = editorRes?.session || null;
          initialSessionId = editorRes?.sessionId || initialDraft?.sessionId || "";
        } catch {
          initialDraft = null;
          initialSessionId = "";
        }
        const matchedSession = initialSessionId
          ? (appState.sessionsCatalog || []).find((s) => s.id === initialSessionId) || null
          : null;
        setState({
          activeSessionId: initialSessionId,
          activeSession: matchedSession,
          activeWorkspaceDir: initialWorkspaceDir,
          draft: initialDraft
        }, "boot-workspace");
        void probeAgentsContract(initialWorkspaceDir);
        notifyWorkspaceSwitched();
      }
    })
    .catch((err) => {
      const msg = err?.message || "Failed to load host info.";
      toast(msg, "error");
      addNotification({ title: "Boot Warning", message: msg, kind: "warn" });
    });

  sessionsListPromise
    .then((res) => {
      const list = Array.isArray(res?.sessions) ? res.sessions : [];
      const matchedActive = appState.activeSessionId
        ? list.find((s) => s.id === appState.activeSessionId) || null
        : appState.activeSession;
      setState({ sessionsCatalog: list, activeSession: matchedActive }, "sessions-catalog");
    })
    .catch(() => {});

  workspaceListPromise
    .then((res) => {
      const list = Array.isArray(res?.workspaces) ? res.workspaces : (Array.isArray(res) ? res : []);
      setState({ workspaceCatalog: list }, "workspace-catalog");
    })
    .catch((err) => {
      const msg = err?.message || "Failed to list workspaces.";
      addNotification({ title: "Boot Warning", message: msg, kind: "warn" });
    });

  Promise.allSettled([runtimePromise, toolchainPromise]).then(([runtimeRes, toolchainRes]) => {
    const runtime = runtimeRes.status === "fulfilled" ? runtimeRes.value : null;
    const tc = toolchainRes.status === "fulfilled" ? toolchainRes.value : null;

    if (runtimeRes.status === "rejected") {
      const msg = runtimeRes.reason?.message || "PDF engine status unavailable.";
      addNotification({ title: "PDF Engine Notice", message: msg, kind: "warn" });
    }

    const pdfReady = Boolean(tc?.pdfRuntimeReady ?? (runtime?.status?.isInstalled && runtime?.status?.pretrainedModelInstalled));
    setState({
      pdfEngineAvailable: true,
      pdfRuntimeReady: pdfReady,
      pdfStatus: runtime?.status || tc?.pdfStatus || null,
      toolchain: {
        checked: toolchainRes.status === "fulfilled",
        cliInstalled: Boolean(tc?.cliInstalled),
        cliPath: tc?.cliPath || null,
        pdfEngineAvailable: true,
        pdfRuntimeReady: pdfReady,
        pdfEngine: tc?.pdfEngine || runtime?.status?.activeInferenceEngine || "",
        pdfDiagnostic: tc?.pdfDiagnostic || runtime?.status?.diagnosticMessage || ""
      }
    }, "toolchain");
  });
}

boot();
