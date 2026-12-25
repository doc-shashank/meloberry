import { rpc, esc } from "../../core/rpc.js";
import { appState } from "../../core/state.js";
import { renderNotifications, renderActivityList } from "./notifications.js";

const $ = (id) => document.getElementById(id);

const HEADER_POPOVER_IDS = [
  "notificationsPopover",
  "wsUnifiedMenu",
  "wsRecentSubmenu",
  "agentActivityPopover"
];

const MAXIMIZE_ICON_SVG = `<svg width="11" height="11" viewBox="0 0 11 11" fill="none" stroke="currentColor" stroke-width="1.2" aria-hidden="true"><rect x="1.5" y="1.5" width="8" height="8" rx="1"/></svg>`;
const RESTORE_ICON_SVG = `<svg width="11" height="11" viewBox="0 0 11 11" fill="none" stroke="currentColor" stroke-width="1.2" aria-hidden="true"><rect x="1.5" y="3" width="6.5" height="6.5" rx="0.8"/><path d="M3.5 3V2a0.8 0.8 0 0 1 0.8-0.8h4.9a0.8 0.8 0 0 1 0.8 0.8v4.9a0.8 0.8 0 0 1-0.8 0.8H8"/></svg>`;

export function formatWorkspaceLabel(dirPath, emptyLabel = "No Active Workspace") {
  const clean = String(dirPath || "").trim().replace(/[\\/]+$/, "");
  if (!clean) return emptyLabel;
  const parts = clean.split(/[\\/]/).filter(Boolean);
  return parts.length > 0 ? parts[parts.length - 1] : clean;
}

export function closeHeaderPopovers(exceptId = null) {
  let closedAny = false;
  for (const id of HEADER_POPOVER_IDS) {
    if (id === exceptId) continue;
    const el = $(id);
    if (el && !el.classList.contains("hidden")) {
      el.classList.add("hidden");
      closedAny = true;
    }
  }
  const wsMenu = $("wsUnifiedMenu");
  const wsBtn = $("btnWorkspaceMenu");
  if (wsBtn && wsMenu) {
    wsBtn.setAttribute("aria-expanded", String(!wsMenu.classList.contains("hidden")));
  }
  const recentSub = $("wsRecentSubmenu");
  const recentBtn = $("btnMenuRecentWorkspaces");
  if (recentBtn && recentSub) {
    recentBtn.setAttribute("aria-expanded", String(!recentSub.classList.contains("hidden")));
  }
  return closedAny;
}

export function syncChromeOffset() {
  const showStrip = appState.activeView === "create";
  const overlay = $("topChromeOverlay");
  const viewport = $("viewsViewport");
  if (!overlay || !viewport) return;

  overlay.classList.toggle("pulled-up", !showStrip);
  if (!showStrip) {
    viewport.style.setProperty("--chrome-offset", "0px");
    return;
  }

  const stripHeight = Math.ceil(overlay.getBoundingClientRect().height || 42);
  viewport.style.setProperty("--chrome-offset", `${Math.max(42, stripHeight)}px`);
}

export function updateMaximizeButton(maximized) {
  const btn = $("btn-win-max");
  if (!btn) return;
  const isMax = Boolean(maximized);
  btn.innerHTML = isMax ? RESTORE_ICON_SVG : MAXIMIZE_ICON_SVG;
  btn.title = isMax ? "Restore" : "Maximize";
  btn.setAttribute("aria-label", isMax ? "Restore" : "Maximize");
  btn.classList.toggle("is-maximized", isMax);
}

export function toggleWindowMaximize() {
  return rpc.call("shell.window.maximize")
    .then((res) => {
      if (res && typeof res.maximized === "boolean") {
        updateMaximizeButton(res.maximized);
      }
    })
    .catch(() => {});
}

export function updateTitlebarCenter(stepperCfg, controllers) {
  const centerEl = $("titlebarCenter");
  if (!centerEl) return;

  if (appState.activeView === "landing") {
    centerEl.innerHTML = "";
    return;
  }

  if (
    appState.activeView === "viewer" ||
    appState.activeView === "analytics" ||
    appState.activeView === "media-library" ||
    appState.activeView === "layout-editor" ||
    appState.activeView === "pdf-workbench"
  ) {
    const label =
      appState.activeView === "viewer"
        ? "Viewer"
        : appState.activeView === "analytics"
          ? "Analytics"
          : appState.activeView === "media-library"
            ? "Media Library"
            : appState.activeView === "layout-editor"
              ? "Layout Editor"
              : (controllers["pdf-workbench"]?.getTitleLabel?.() || "PDF Workbench");
    centerEl.innerHTML = `<span class="pill pill-accent" style="font-size:12px;padding:3px 12px;">${esc(label)}</span>`;
    return;
  }

  const steps = stepperCfg?.steps || [];
  const activeIdx = Math.max(0, steps.findIndex((s) => s.id === stepperCfg?.activeStepId));
  if (!steps.length) {
    centerEl.innerHTML = "";
    return;
  }

  centerEl.innerHTML = `
    <nav class="workflow-stepper" aria-label="Workflow steps">
      ${steps
        .map((step, idx) => {
          const isCompleted = idx < activeIdx;
          const isActive = idx === activeIdx;
          const cls = isActive ? "active" : isCompleted ? "completed" : "";
          const connector =
            idx < steps.length - 1
              ? `<span class="step-connector ${idx < activeIdx ? "reached" : ""}" aria-hidden="true"></span>`
              : "";
          return `
            <button type="button" class="step-node ${cls}" data-tb-step="${esc(step.id)}" ${step.enabled ? "" : "disabled"}>
              <span class="step-dot-wrap" aria-hidden="true"><span class="step-dot"></span></span>
              <span class="step-label">${esc(step.label)}</span>
            </button>
            ${connector}
          `;
        })
        .join("")}
    </nav>
  `;

  for (const btn of centerEl.querySelectorAll("[data-tb-step]")) {
    btn.addEventListener("click", () => {
      controllers[appState.activeView]?.setStage?.(btn.dataset.tbStep);
    });
  }
}

export function updateChrome() {
  const wsDir = appState.activeWorkspaceDir || "";
  const activeSession = appState.activeSession || null;
  const sessionTitle = activeSession?.title || appState.draft?.title || "";
  const pathEl = $("workspace-path-label");
  const pathSubEl = $("wsMenuCurrentPath");
  const wsStatusBadge = $("wsMenuStatusBadge");
  const wsBtn = $("btnWorkspaceMenu");
  const wsDot = $("wsStatusDot");
  const hasWorkspace = Boolean(wsDir || appState.activeSessionId);
  if (pathEl) {
    pathEl.textContent = sessionTitle || formatWorkspaceLabel(wsDir, "No Active Session");
  }
  if (pathSubEl) {
    pathSubEl.textContent = appState.activeSessionId
      ? `Session ID: ${appState.activeSessionId}`
      : wsDir;
    pathSubEl.classList.toggle("hidden", !hasWorkspace);
  }
  if (wsStatusBadge) {
    wsStatusBadge.textContent = hasWorkspace ? "Active" : "None";
    wsStatusBadge.className = `pill ${hasWorkspace ? "pill-ok" : ""}`;
  }
  if (wsBtn) {
    wsBtn.title = sessionTitle ? `Active Session: ${sessionTitle}` : (wsDir ? `Workspace: ${wsDir}` : "Active Session, AI Workbench & Live Sync");
  }
  if (wsDot) {
    wsDot.classList.toggle("ready", hasWorkspace);
  }

  const checkoutBtn = $("btnMenuCheckoutAi");
  const pullBtn = $("btnMenuPullSession");
  if (checkoutBtn) checkoutBtn.disabled = !appState.activeSessionId;
  if (pullBtn) pullBtn.disabled = !appState.activeSessionId;

  const agentsMdPath = appState.activation?.agentsMdPath || appState.agentsContract?.path || "";
  const hasAgents = Boolean(appState.activation?.agentsMdPath || appState.agentsContract?.exists);
  const agentsBadge = $("wsAgentsBadge");
  const inspectAgentsBtn = $("btnMenuInspectAgents");
  const openAgentsFolderBtn = $("btnMenuOpenAgentsFolder");
  const metricsEl = $("agentsMenuMetrics");
  if (agentsBadge) {
    agentsBadge.textContent = hasAgents ? "Ready" : "Unavailable";
    agentsBadge.className = `pill ${hasAgents ? "pill-ok" : ""}`;
  }
  if (inspectAgentsBtn) inspectAgentsBtn.disabled = !hasAgents;
  if (openAgentsFolderBtn) openAgentsFolderBtn.disabled = !hasAgents || !hasWorkspace;
  if (metricsEl) {
    metricsEl.textContent = hasAgents
      ? agentsMdPath
      : "No AGENTS.md in active workspace";
  }

  const liveSyncReady = Boolean(appState.liveSyncActive);
  const liveSyncBadge = $("wsLiveSyncBadge");
  const liveSyncBtn = $("btnMenuLiveSync");
  const syncDot = $("live-sync-dot");
  const syncText = $("live-sync-text");
  const syncCount = $("wsLiveSyncCount");
  if (liveSyncBadge) {
    liveSyncBadge.textContent = liveSyncReady ? "On" : "Off";
    liveSyncBadge.className = `pill ${liveSyncReady ? "pill-ok" : ""}`;
  }
  if (liveSyncBtn) liveSyncBtn.disabled = !liveSyncReady;
  if (syncDot) {
    syncDot.classList.toggle("is-active", liveSyncReady);
  }
  if (syncText) {
    syncText.textContent = liveSyncReady ? "View Live Sync Activity" : "Live Sync Inactive";
  }
  if (syncCount) {
    const count = appState.activityLog.length;
    syncCount.textContent = String(count);
    syncCount.classList.toggle("hidden", !liveSyncReady || count === 0);
  }
  if (!liveSyncReady) {
    $("agentActivityPopover")?.classList.add("hidden");
  }

  const versionEl = $("host-version");
  if (versionEl) {
    const versionText = appState.hostVersion || "";
    versionEl.textContent = versionText;
    versionEl.classList.toggle("hidden", !versionText);
  }

  const analyticsBadge = $("topbarAnalyticsBadge");
  if (analyticsBadge) {
    const due = Number(appState.reviewStatus?.dueCount || 0);
    analyticsBadge.textContent = due > 99 ? "99+" : String(due);
    analyticsBadge.classList.toggle("hidden", due <= 0);
  }

  renderNotifications();
  renderActivityList();
}

export function bindTitlebarDragAndMaximize() {
  const titlebar = $("titlebar");
  titlebar?.addEventListener("mousedown", (e) => {
    if (!appState.borderlessChrome) return;
    if (e.button !== 0 || e.detail > 1) return;
    if (e.target.closest("button, input, select, a, .notif-popover")) return;

    const startX = e.screenX;
    const startY = e.screenY;
    const cleanupDragWatch = () => {
      window.removeEventListener("mousemove", onDragMove);
      window.removeEventListener("mouseup", cleanupDragWatch);
      window.removeEventListener("blur", cleanupDragWatch);
    };
    const onDragMove = (mv) => {
      if ((mv.buttons & 1) === 0) {
        cleanupDragWatch();
        return;
      }
      if (Math.hypot(mv.screenX - startX, mv.screenY - startY) >= 4) {
        cleanupDragWatch();
        rpc.call("shell.window.drag").catch(() => {});
      }
    };
    window.addEventListener("mousemove", onDragMove);
    window.addEventListener("mouseup", cleanupDragWatch);
    window.addEventListener("blur", cleanupDragWatch);
  });
  titlebar?.addEventListener("dblclick", (e) => {
    if (!appState.borderlessChrome) return;
    if (e.button !== 0) return;
    if (e.target.closest("button, input, select, a, .notif-popover")) return;
    toggleWindowMaximize();
  });
}
