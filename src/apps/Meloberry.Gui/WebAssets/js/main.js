import { rpc, toast, esc } from "./rpc.js";
import { normalizePath, formatBytes, copyToClipboard } from "./utils.js";
import {
  appState,
  subscribe,
  setState,
  setTheme,
  setDownloadDirectory,
  getEffectiveDownloadDirectory,
  ensureSchemaCatalog,
  loadLastWorkspace,
  recordRecentWorkspace,
  removeRecentWorkspace,
  addNotification,
  addActivityEntry
} from "./state.js";
import { hydrateIcons, preloadCommonIcons } from "./icons.js";
import { transitionViewPanels } from "./nav-transition.js";
import { createLandingController } from "./views/landing.js";
import { createCreateFlowController } from "./views/create-flow.js";
import { createEditFlowController } from "./views/edit-flow.js";
import { createViewerController } from "./views/viewer.js";
import { createExtractorController } from "./views/extractor.js";
import { createLayoutEditorController } from "./views/layout-editor.js";
import { createMelomgSettingsController } from "./views/melomg-settings.js";

const $ = (id) => document.getElementById(id);
const controllers = {};

const VIEW_ORDER = ["landing", "create", "edit", "viewer", "extractor", "layout-editor", "melomg-settings"];

function updateTitlebarCenter(stepperCfg) {
  const centerEl = $("titlebarCenter");
  if (!centerEl) return;

  if (appState.activeView === "landing") {
    centerEl.innerHTML = "";
    return;
  }

  if (
    appState.activeView === "viewer" ||
    appState.activeView === "extractor" ||
    appState.activeView === "layout-editor" ||
    appState.activeView === "melomg-settings"
  ) {
    const label =
      appState.activeView === "viewer"
        ? "Viewer"
        : appState.activeView === "layout-editor"
          ? "Layout Editor"
          : appState.activeView === "melomg-settings"
            ? "Melomg Settings"
            : "Image Extractor";
    centerEl.innerHTML = `<span class="pill pill-accent" style="font-size:12px;padding:3px 12px;">${label}</span>`;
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

const HEADER_POPOVER_IDS = [
  "notificationsPopover",
  "wsUnifiedMenu",
  "wsRecentSubmenu",
  "agentActivityPopover"
];

function closeHeaderPopovers(exceptId = null) {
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

async function activateWorkspaceDirectory(targetDir, { originView = null, reason = "ws-switched", notifyToast = false } = {}) {
  const dirRes = await rpc.call("workspace.directory.set", { directory: targetDir });
  const nextDir = dirRes?.directory || targetDir;
  recordRecentWorkspace(nextDir);

  let nextDraft = null;
  try {
    const draftRes = await rpc.call("draft.get", { workspacePath: nextDir });
    nextDraft = draftRes?.draft || null;
  } catch {
    nextDraft = null;
  }

  setState({
    activeWorkspaceDir: nextDir,
    watchedDirectory: dirRes?.watchedDirectory || "",
    liveSyncActive: Boolean(dirRes?.liveSyncActive),
    draft: nextDraft,
    activation: null,
    lastEditPackagePath: "",
    pendingExternalDraft: null,
    lastPulseIds: new Map()
  }, reason);

  notifyWorkspaceSwitched(originView);
  if (notifyToast) {
    toast("Switched active workspace.", "ok");
  }
  return { directory: nextDir, watchedDirectory: dirRes?.watchedDirectory || "", liveSyncActive: Boolean(dirRes?.liveSyncActive), draft: nextDraft };
}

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

function syncChromeOffset() {
  const showStrip =
    appState.activeView === "create" ||
    appState.activeView === "edit" ||
    appState.activeView === "extractor";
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

function closeOverlayModals() {
  for (const id of [
    "settingsModal",
    "inspectAgentsModal",
    "agentPromptModal",
    "glossaryPopover",
    "addSpecPopover",
    "specInspectorPopover"
  ]) {
    $(id)?.classList.add("hidden");
  }
  const inputPromptModal = $("inputPromptModal");
  if (inputPromptModal && !inputPromptModal.classList.contains("hidden")) {
    $("btnInputModalCancel")?.click();
  }
  if (!layoutSaveInFlight) {
    pendingLayoutExitAction = null;
    $("layoutUnsavedModal")?.classList.add("hidden");
  }
}

let pendingLayoutExitAction = null;
let layoutSaveInFlight = false;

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
  // Freeze the exiting panel's --chrome-offset so hiding the workspace strip does not cause a vertical jump (diagonal exit).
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
    viewName === "viewer" ||
    viewName === "extractor" ||
    viewName === "layout-editor" ||
    viewName === "melomg-settings"
  ) {
    updateTitlebarCenter(null);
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
    // Non-fatal: keep existing badge state
  }
}

function formatWorkspaceLabel(dirPath, emptyLabel = "No Active Workspace") {
  const clean = String(dirPath || "").trim().replace(/[\\/]+$/, "");
  if (!clean) return emptyLabel;
  const parts = clean.split(/[\\/]+/).filter(Boolean);
  return parts.length > 0 ? parts[parts.length - 1] : clean;
}

function updateChrome() {
  const wsDir = appState.activeWorkspaceDir || "";
  const pathEl = $("workspace-path-label");
  const pathSubEl = $("wsMenuCurrentPath");
  const wsStatusBadge = $("wsMenuStatusBadge");
  const wsBtn = $("btnWorkspaceMenu");
  const wsDot = $("wsStatusDot");
  const hasWorkspace = Boolean(wsDir);
  if (pathEl) {
    pathEl.textContent = formatWorkspaceLabel(wsDir);
  }
  if (pathSubEl) {
    pathSubEl.textContent = wsDir;
    pathSubEl.classList.toggle("hidden", !hasWorkspace);
  }
  if (wsStatusBadge) {
    wsStatusBadge.textContent = hasWorkspace ? "Active" : "None";
    wsStatusBadge.className = `pill ${hasWorkspace ? "pill-ok" : ""}`;
  }
  if (wsBtn) {
    wsBtn.title = wsDir ? `Workspace: ${wsDir}` : "Workspace, AGENTS.md & Live Sync";
  }
  if (wsDot) {
    wsDot.classList.toggle("ready", hasWorkspace);
  }

  const hasAgents = Boolean(appState.activation?.agentsMdPath || appState.draft?.agentsMdExists);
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
      ? (appState.activation?.agentsMdPath || (wsDir ? `${wsDir}\\AGENTS.md` : "Preview exported workspace contract"))
      : "Activate an agentic workspace first";
  }

  // Option A: Live Sync is enabled only when AGENTS.md is active AND the watcher is running.
  const liveSyncReady = hasAgents && Boolean(appState.liveSyncActive);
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

  document.body.classList.toggle("borderless", Boolean(appState.borderlessChrome));
  const winControls = $("win-controls");
  if (winControls) {
    winControls.classList.toggle("hidden", !appState.borderlessChrome);
  }

  renderNotifications();
  renderActivityList();
}

function renderNotifications() {
  const badge = $("notifBadge");
  const list = $("notifList");
  const unread = appState.notifications.filter((n) => n.unread).length;
  if (badge) {
    badge.textContent = String(unread);
    badge.classList.toggle("hidden", unread === 0);
  }
  if (!list) return;
  if (!appState.notifications.length) {
    list.innerHTML = `<div class="muted" style="padding:10px">No notifications yet.</div>`;
    return;
  }
  list.innerHTML = appState.notifications
    .map(
      (n) => `
      <div class="notif-item ${n.unread ? "unread" : ""} kind-${esc(n.kind)}" data-notif-id="${esc(n.id)}">
        <div class="notif-item-top">
          <span class="notif-title-wrap">
            <span class="notif-kind-dot kind-${esc(n.kind)}"></span>
            <span>${esc(n.title)}</span>
          </span>
          <span class="notif-time muted">${esc(n.time)}</span>
        </div>
        ${n.message ? `<div class="muted">${esc(n.message)}</div>` : ""}
      </div>
    `
    )
    .join("");

  for (const row of list.querySelectorAll("[data-notif-id]")) {
    row.addEventListener("click", () => {
      const id = row.dataset.notifId;
      let changed = false;
      appState.notifications = appState.notifications.map((n) => {
        if (n.id === id && n.unread) {
          changed = true;
          return { ...n, unread: false };
        }
        return n;
      });
      if (changed) renderNotifications();
    });
  }
}

function renderActivityList() {
  const list = $("agentActivityList");
  if (!list) return;
  if (!appState.activityLog.length) {
    list.innerHTML = `<div class="muted" style="padding:10px">No external workspace events yet.</div>`;
    return;
  }
  list.innerHTML = appState.activityLog
    .map(
      (a) => `
      <div class="notif-item kind-${esc(a.kind)}">
        <div class="notif-item-top">
          <span>${esc(a.summary)}</span>
          <span class="notif-time muted">${esc(a.time)}</span>
        </div>
        <div class="muted">Source: ${esc(a.source)}</div>
      </div>
    `
    )
    .join("");
}

let settingsReqId = 0;
let inspectAgentsReqId = 0;

function openSettingsModal() {
  const modal = $("settingsModal");
  const body = $("settingsModalBody");
  if (!modal || !body) return;
  const myReqId = ++settingsReqId;

  const themes = [
    { id: "berry", name: "Berry", desc: "Warm plum & rose accent (Default)", swatches: ["#fdf6f9", "#ffffff", "#b8295b"] },
    { id: "light", name: "Light", desc: "Crisp neutral daylight", swatches: ["#f6f8fa", "#ffffff", "#2563eb"] },
    { id: "dark", name: "Dark", desc: "Low-glare slate night mode", swatches: ["#0f1117", "#181b24", "#f43f5e"] },
    { id: "paper", name: "Paper", desc: "Warm editorial study paper", swatches: ["#f7f3e9", "#fffdf8", "#9a3412"] }
  ];

  const meta = appState.hostInfo?.metadata;
  const tc = appState.toolchain || {};
  const cliPath = tc.cliPath || "";
  const activeWs = appState.activeWorkspaceDir || "";
  const productMetaText = meta?.productName
    ? `${meta.productName} · ${meta.runtime || meta.runtimeDescription || ".NET Desktop"}`
    : "";

  body.innerHTML = `
    <section class="card settings-block">
      <h3>Appearance Theme</h3>
      <div class="form-grid">
        ${themes
          .map(
            (t) => `
          <button type="button" class="card settings-theme-card ${appState.theme === t.id ? "drop-target-active" : ""}" data-pick-theme="${t.id}">
            <div>
              <strong>${esc(t.name)}</strong>
              <div class="muted">${esc(t.desc)}</div>
            </div>
            <span class="settings-theme-swatches" aria-hidden="true">
              ${t.swatches.map((hex) => `<span class="settings-theme-swatch" style="background:${hex};"></span>`).join("")}
            </span>
          </button>
        `
          )
          .join("")}
      </div>
    </section>

    <section class="card settings-block">
      <div class="row-between gap-8 wrap" style="margin-bottom:10px;">
        <h3 style="margin:0;">Toolchain &amp; Runtime Status</h3>
        <button id="btnRecheckToolchain" class="btn btn-xs btn-ghost" type="button">Re-check Toolchain</button>
      </div>
      <div class="settings-status-list">
        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Host Version</span>
            <div class="row gap-8 wrap">
              <span class="pill pill-accent">${esc(appState.hostVersion)}</span>
              ${productMetaText ? `<span class="muted" style="font-size:12px;">${esc(productMetaText)}</span>` : ""}
            </div>
          </div>
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Meloberry CLI (mby)</span>
            <span class="pill ${tc.cliInstalled ? "pill-ok" : "pill-warn"}">${tc.cliInstalled ? "Installed" : "Not Detected"}</span>
          </div>
          ${tc.cliInstalled && cliPath ? `
            <div class="settings-path-row">
              <span class="settings-path-text" title="${esc(cliPath)}">${esc(cliPath)}</span>
              <button id="btnSettingsCopyCliPath" class="btn btn-xs btn-ghost" type="button">Copy</button>
            </div>
          ` : (!tc.cliInstalled ? `<div class="muted" style="font-size:11.5px;">Agentic Pipeline disabled until <code>mby</code> is installed.</div>` : "")}
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">MELOMG PDF Extractor</span>
            <div class="row gap-6 wrap">
              <span class="pill ${tc.melomgInstalled && tc.melomgRuntimeReady ? "pill-ok" : "pill-warn"}">
                ${tc.melomgInstalled ? (tc.melomgRuntimeReady ? "Ready" : "Runtime Missing") : "Not Detected"}
              </span>
              ${tc.melomgInstalled && tc.melomgRuntimeReady ? `<span class="pill">${esc(tc.melomgEngine || "ONNX")}</span>` : ""}
              ${tc.melomgInstalled && !tc.melomgRuntimeReady ? `<button id="btnSettingsDownloadRuntime" class="btn btn-xs btn-primary" type="button">Download Runtime</button>` : ""}
              ${tc.melomgInstalled ? `<button id="btnSettingsClearMelomgCache" class="btn btn-xs btn-ghost" type="button">Clear Cache</button>` : ""}
            </div>
          </div>
          ${tc.melomgInstalled ? `<div id="settingsMelomgCacheInfo" class="muted" style="font-size:11.5px;">Checking document cache...</div>` : ""}
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Active Workspace</span>
            <div class="row gap-6 wrap">
              <strong style="font-size:12.5px;" title="${esc(activeWs || "None selected")}">${esc(formatWorkspaceLabel(activeWs, "None selected"))}</strong>
              ${activeWs ? `<button id="btnSettingsCopyWsPath" class="btn btn-xs btn-ghost" type="button">Copy</button>` : ""}
              ${activeWs ? `<button id="btnSettingsOpenWsFolder" class="btn btn-xs btn-ghost" type="button">Open Folder</button>` : ""}
            </div>
          </div>
          ${activeWs ? `<div class="settings-path-text" title="${esc(activeWs)}">${esc(activeWs)}</div>` : ""}
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Image Extractor Download Folder</span>
            <div class="row gap-6 wrap">
              <button id="btnSettingsPickDownloadDir" class="btn btn-xs btn-ghost" type="button">Change...</button>
              ${appState.downloadDirectory ? `<button id="btnSettingsResetDownloadDir" class="btn btn-xs btn-ghost" type="button">Reset Default</button>` : ""}
            </div>
          </div>
          <div class="settings-path-text" title="${esc(getEffectiveDownloadDirectory() || "System Downloads")}">${esc(getEffectiveDownloadDirectory() || "System Downloads")}</div>
        </div>
      </div>
    </section>
  `;

  body.querySelector("#btnSettingsCopyCliPath")?.addEventListener("click", async () => {
    if (await copyToClipboard(cliPath)) {
      toast("CLI path copied to clipboard.", "ok");
    } else {
      toast("Could not copy CLI path.", "warn");
    }
  });

  body.querySelector("#btnSettingsCopyWsPath")?.addEventListener("click", async () => {
    if (await copyToClipboard(activeWs)) {
      toast("Workspace path copied to clipboard.", "ok");
    } else {
      toast("Could not copy workspace path.", "warn");
    }
  });

  body.querySelector("#btnSettingsOpenWsFolder")?.addEventListener("click", async () => {
    try {
      await rpc.call("shell.openPath", { path: activeWs });
    } catch (err) {
      toast(`Could not open folder: ${err.message}`, "err");
    }
  });

  body.querySelector("#btnSettingsPickDownloadDir")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("shell.dialog.openFolder", { title: "Select Download Folder" });
      if (res?.path) {
        setDownloadDirectory(res.path);
        toast("Download folder updated.", "ok");
        openSettingsModal();
      }
    } catch (err) {
      toast(err.message, "error");
    }
  });

  body.querySelector("#btnSettingsResetDownloadDir")?.addEventListener("click", () => {
    setDownloadDirectory("");
    toast("Reset download folder to system Downloads.", "ok");
    openSettingsModal();
  });

  for (const btn of body.querySelectorAll("[data-pick-theme]")) {
    btn.addEventListener("click", () => {
      const picked = btn.dataset.pickTheme;
      setTheme(picked);
      for (const card of body.querySelectorAll("[data-pick-theme]")) {
        card.classList.toggle("drop-target-active", card.dataset.pickTheme === appState.theme);
      }
    });
  }

  body.querySelector("#btnRecheckToolchain")?.addEventListener("click", async () => {
    const btn = body.querySelector("#btnRecheckToolchain");
    if (btn?.disabled) return;
    if (btn) {
      btn.disabled = true;
      btn.textContent = "Checking...";
    }
    const prevScrollTop = body.scrollTop;
    try {
      await refreshToolchainStatus();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      openSettingsModal();
      body.scrollTop = prevScrollTop;
      toast("Toolchain status refreshed.", "ok");
    } catch (err) {
      toast(err.message, "error");
      if (btn && myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        btn.disabled = false;
        btn.textContent = "Re-check Toolchain";
      }
    }
  });

  body.querySelector("#btnSettingsDownloadRuntime")?.addEventListener("click", async () => {
    const dlBtn = body.querySelector("#btnSettingsDownloadRuntime");
    if (dlBtn) {
      dlBtn.disabled = true;
      dlBtn.textContent = "Downloading...";
    }
    try {
      await rpc.call("melomg.runtime.install", { provider: "directml", includeModel: true });
      await refreshToolchainStatus();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      openSettingsModal();
      toast("MELOMG ONNX runtime downloaded.", "ok");
    } catch (err) {
      toast(err.message, "error");
      if (dlBtn && myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        dlBtn.disabled = false;
        dlBtn.textContent = "Download Runtime";
      }
    }
  });

  if (tc.melomgInstalled) {
    rpc.call("melomg.cache.status")
      .then((cs) => {
        if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
        const infoEl = body.querySelector("#settingsMelomgCacheInfo");
        if (!infoEl) return;
        const docs = Number(cs?.cachedDocumentCount || 0);
        const temps = Number(cs?.orphanTempCount || 0);
        const sizeLabel = formatBytes(cs?.totalBytes);
        infoEl.textContent = `Document cache: ${docs} doc${docs === 1 ? "" : "s"}${temps > 0 ? `, ${temps} temp` : ""} (${sizeLabel})`;
      })
      .catch(() => {
        if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
        const infoEl = body.querySelector("#settingsMelomgCacheInfo");
        if (infoEl) infoEl.textContent = "";
      });
  }

  body.querySelector("#btnSettingsClearMelomgCache")?.addEventListener("click", async () => {
    const clrBtn = body.querySelector("#btnSettingsClearMelomgCache");
    if (clrBtn) {
      clrBtn.disabled = true;
      clrBtn.textContent = "Clearing...";
    }
    try {
      const res = await rpc.call("melomg.cache.clear");
      controllers.extractor?.clearIngestState?.();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      const sizeLabel = formatBytes(res?.freedBytes);
      toast(`Cleared ${res?.removedDocuments || 0} cached doc(s) (${sizeLabel} freed).`, "ok");
      openSettingsModal();
    } catch (err) {
      toast(err.message, "error");
      if (clrBtn && myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        clrBtn.disabled = false;
        clrBtn.textContent = "Clear Cache";
      }
    }
  });

  modal.classList.remove("hidden");
}

async function openInspectAgentsModal() {
  const modal = $("inspectAgentsModal");
  const code = $("inspectModalCode");
  const desc = $("inspectModalDesc");
  if (!modal || !code) return;
  const myReqId = ++inspectAgentsReqId;

  desc.textContent = appState.activeWorkspaceDir
    ? `Workspace contract for ${appState.activeWorkspaceDir}`
    : "Workspace contract preview";
  code.textContent = "Loading AGENTS.md...";
  modal.classList.remove("hidden");

  try {
    const res = await rpc.call("workspace.agents.read", {
      workspacePath: appState.activeWorkspaceDir || undefined,
      container: appState.draft?.container || "session",
      cliPrefix: "mby"
    });
    if (myReqId !== inspectAgentsReqId || modal.classList.contains("hidden")) return;
    code.textContent = res?.content || "No AGENTS.md content returned.";
  } catch (err) {
    if (myReqId !== inspectAgentsReqId || modal.classList.contains("hidden")) return;
    code.textContent = `Error: ${err.message}`;
  }
}

const MAXIMIZE_ICON_SVG = `<svg width="11" height="11" viewBox="0 0 11 11" fill="none" stroke="currentColor" stroke-width="1.2" aria-hidden="true"><rect x="1.5" y="1.5" width="8" height="8" rx="1"/></svg>`;
const RESTORE_ICON_SVG = `<svg width="11" height="11" viewBox="0 0 11 11" fill="none" stroke="currentColor" stroke-width="1.2" aria-hidden="true"><rect x="1.5" y="3" width="6.5" height="6.5" rx="0.8"/><path d="M3.5 3V2a0.8 0.8 0 0 1 0.8-0.8h4.9a0.8 0.8 0 0 1 0.8 0.8v4.9a0.8 0.8 0 0 1-0.8 0.8H8"/></svg>`;

function updateMaximizeButton(maximized) {
  const btn = $("btn-win-max");
  if (!btn) return;
  const isMax = Boolean(maximized);
  btn.innerHTML = isMax ? RESTORE_ICON_SVG : MAXIMIZE_ICON_SVG;
  btn.title = isMax ? "Restore" : "Maximize";
  btn.setAttribute("aria-label", isMax ? "Restore" : "Maximize");
  btn.classList.toggle("is-maximized", isMax);
}

function toggleWindowMaximize() {
  return rpc.call("shell.window.maximize")
    .then((res) => {
      if (res && typeof res.maximized === "boolean") {
        updateMaximizeButton(res.maximized);
      }
    })
    .catch(() => {});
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

  const titlebar = $("titlebar");
  titlebar?.addEventListener("mousedown", (e) => {
    if (!appState.borderlessChrome) return;
    if (e.button !== 0 || e.detail > 1) return;
    if (e.target.closest("button, input, select, a, .notif-popover")) return;

    // Require a small drag movement before initiating Win32 HTCAPTION drag so double-click
    // maximize works reliably and quick clicks never race with mouse button release.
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

  $("btnOpenSettings")?.addEventListener("click", () => {
    closeHeaderPopovers();
    openSettingsModal();
  });
  $("btnCloseSettings")?.addEventListener("click", () => $("settingsModal")?.classList.add("hidden"));
  $("settingsModal")?.addEventListener("click", (e) => {
    if (e.target === $("settingsModal")) $("settingsModal")?.classList.add("hidden");
  });

  $("btnNotifications")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("notificationsPopover");
    const pop = $("notificationsPopover");
    if (!pop) return;
    const willOpen = pop.classList.contains("hidden");
    pop.classList.toggle("hidden");
    if (willOpen && appState.notifications.some((n) => n.unread)) {
      appState.notifications = appState.notifications.map((n) => (n.unread ? { ...n, unread: false } : n));
      renderNotifications();
    }
  });
  $("btnNotifReadAll")?.addEventListener("click", () => {
    appState.notifications = appState.notifications.map((n) => ({ ...n, unread: false }));
    renderNotifications();
  });
  $("btnNotifClear")?.addEventListener("click", () => {
    appState.notifications = [];
    renderNotifications();
  });

  const renderRecentWsMenu = (menu) => {
    const recents = appState.recentWorkspaces;
    menu.innerHTML = recents.length
      ? `<div class="dropdown-heading">Recent Workspaces</div>` + recents
          .map((p) => {
            const isCurrent = normalizePath(p) === normalizePath(appState.activeWorkspaceDir);
            return `
            <div class="dropdown-item dropdown-item-row ${isCurrent ? "active" : ""}" role="button" tabindex="0" data-recent-ws="${esc(p)}">
              <div style="display:flex;flex-direction:column;min-width:0;flex:1 1 auto;">
                <span>${esc(p.split(/[\\/]/).pop() || p)}</span>
                <small style="overflow:hidden;text-overflow:ellipsis;">${esc(p)}</small>
              </div>
              <button type="button" class="preset-del-btn" data-remove-recent-ws="${esc(p)}" title="Remove from recent">&times;</button>
            </div>
          `;
          })
          .join("")
      : `<div class="muted" style="padding:8px 10px;font-size:12px;">No recent workspaces yet.</div>`;
    for (const delBtn of menu.querySelectorAll("[data-remove-recent-ws]")) {
      delBtn.addEventListener("click", (ev) => {
        ev.stopPropagation();
        removeRecentWorkspace(delBtn.dataset.removeRecentWs);
        renderRecentWsMenu(menu);
      });
    }
    for (const item of menu.querySelectorAll("[data-recent-ws]")) {
      const selectRecentWs = async () => {
        $("wsUnifiedMenu")?.classList.add("hidden");
        $("wsRecentSubmenu")?.classList.add("hidden");
        $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
        $("btnMenuRecentWorkspaces")?.setAttribute("aria-expanded", "false");
        const targetDir = item.dataset.recentWs;
        try {
          await activateWorkspaceDirectory(targetDir, { notifyToast: true });
        } catch (err) {
          toast(err.message, "error");
        }
      };
      item.addEventListener("click", selectRecentWs);
      item.addEventListener("keydown", (ev) => {
        if ((ev.key === "Enter" || ev.key === " ") && !ev.target.closest("[data-remove-recent-ws]")) {
          ev.preventDefault();
          void selectRecentWs();
        }
      });
    }
  };

  $("btnWorkspaceMenu")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("wsUnifiedMenu");
    const menu = $("wsUnifiedMenu");
    if (!menu) return;
    const willOpen = menu.classList.contains("hidden");
    menu.classList.toggle("hidden", !willOpen);
    $("wsRecentSubmenu")?.classList.add("hidden");
    $("btnMenuRecentWorkspaces")?.setAttribute("aria-expanded", "false");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", String(willOpen));
  });

  $("btnMenuRecentWorkspaces")?.addEventListener("click", (e) => {
    e.stopPropagation();
    const sub = $("wsRecentSubmenu");
    const mainMenu = $("wsUnifiedMenu");
    if (!sub || !mainMenu) return;
    const willOpen = sub.classList.contains("hidden");
    if (willOpen) {
      renderRecentWsMenu(sub);
      const mainRect = mainMenu.getBoundingClientRect();
      const wrapRect = $("wsMenuWrap")?.getBoundingClientRect();
      if (wrapRect) {
        sub.style.left = `${Math.round(mainRect.width + 6)}px`;
        sub.style.top = `${Math.round(e.currentTarget.offsetTop)}px`;
      }
    }
    sub.classList.toggle("hidden", !willOpen);
    $("btnMenuRecentWorkspaces")?.setAttribute("aria-expanded", String(willOpen));
  });

  $("btnMenuInspectAgents")?.addEventListener("click", () => {
    if ($("btnMenuInspectAgents")?.disabled) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    openInspectAgentsModal();
  });
  $("btnMenuOpenAgentsFolder")?.addEventListener("click", async () => {
    if ($("btnMenuOpenAgentsFolder")?.disabled) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    if (appState.activeWorkspaceDir) {
      try {
        await rpc.call("shell.openPath", { path: appState.activeWorkspaceDir });
      } catch (err) {
        toast(err.message, "error");
      }
    }
  });

  $("btnMenuLiveSync")?.addEventListener("click", (e) => {
    e.stopPropagation();
    if ($("btnMenuLiveSync")?.disabled) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    $("agentActivityPopover")?.classList.remove("hidden");
  });
  $("btnAgentActivityClose")?.addEventListener("click", () => {
    $("agentActivityPopover")?.classList.add("hidden");
  });
  $("btnAgentActivityClear")?.addEventListener("click", () => {
    appState.activityLog = [];
    renderActivityList();
    updateChrome();
  });

  $("btnCloseInspectModal")?.addEventListener("click", () => $("inspectAgentsModal")?.classList.add("hidden"));
  $("btnDoneInspectModal")?.addEventListener("click", () => $("inspectAgentsModal")?.classList.add("hidden"));
  $("btnCopyInspectModal")?.addEventListener("click", async () => {
    const text = $("inspectModalCode")?.textContent || "";
    if (await copyToClipboard(text)) {
      toast("Copied AGENTS.md.", "ok");
    } else {
      toast("Clipboard unavailable.", "warn");
    }
  });
  $("inspectAgentsModal")?.addEventListener("click", (e) => {
    if (e.target === $("inspectAgentsModal")) $("inspectAgentsModal")?.classList.add("hidden");
  });

  window.addEventListener("keydown", (e) => {
    if (e.altKey && e.key === "ArrowLeft") {
      const blockingModals = [
        "inputPromptModal",
        "layoutUnsavedModal",
        "settingsModal",
        "inspectAgentsModal",
        "agentPromptModal",
        "specContentModal"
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
    if (inputPromptModal && !inputPromptModal.classList.contains("hidden")) {
      return;
    }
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
      settingsModal.classList.add("hidden");
      e.stopImmediatePropagation();
      return;
    }
    const inspectModal = $("inspectAgentsModal");
    if (inspectModal && !inspectModal.classList.contains("hidden")) {
      inspectModal.classList.add("hidden");
      e.stopImmediatePropagation();
      return;
    }
    const agentPromptModal = $("agentPromptModal");
    if (agentPromptModal && !agentPromptModal.classList.contains("hidden")) {
      agentPromptModal.classList.add("hidden");
      e.stopImmediatePropagation();
      return;
    }
    const glossaryPop = $("glossaryPopover");
    if (glossaryPop && !glossaryPop.classList.contains("hidden")) {
      glossaryPop.classList.add("hidden");
      e.stopImmediatePropagation();
      return;
    }
    const specModal = $("specContentModal");
    if (specModal && !specModal.classList.contains("hidden")) {
      return;
    }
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
      $("agentActivityPopover")?.classList.add("hidden");
      $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
      $("btnMenuRecentWorkspaces")?.setAttribute("aria-expanded", "false");
    }
  });

  // Clicking inside embedded iframes shifts focus out of the host document without bubbling click.
  window.addEventListener("blur", () => {
    closeHeaderPopovers();
  });

  window.addEventListener("resize", syncChromeOffset);
  const overlayEl = $("topChromeOverlay");
  if (overlayEl && typeof ResizeObserver === "function") {
    const ro = new ResizeObserver(() => syncChromeOffset());
    ro.observe(overlayEl);
  }
}

function diffChangedDraftIds(prevDraft, nextDraft) {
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
      c.rawText || "",
      c.markdownFilePath || "",
      c.imagePath || "",
      c.caption || "",
      c.altText || ""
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
    const prevSelSig = JSON.stringify(prevComp.selections || []);
    const nextSelSig = JSON.stringify(comp.selections || []);
    if (prevSelSig !== nextSelSig) {
      mark(comp.id);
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

async function refreshToolchainStatus() {
  if (!rpc.isAvailable) return appState.toolchain;
  try {
    const tc = await rpc.call("shell.toolchain.status");
    const nextToolchain = {
      checked: true,
      cliInstalled: Boolean(tc?.cliInstalled),
      cliPath: tc?.cliPath || null,
      melomgInstalled: Boolean(tc?.melomgInstalled),
      melomgRuntimeReady: Boolean(tc?.melomgRuntimeReady),
      melomgEngine: tc?.melomgEngine || "",
      melomgDiagnostic: tc?.melomgDiagnostic || ""
    };
    const patch = { toolchain: nextToolchain };
    if (tc?.melomgStatus) {
      patch.melomgStatus = tc.melomgStatus;
      patch.melomgAvailable = Boolean(tc.melomgInstalled);
      patch.melomgChecked = true;
    }
    setState(patch, "toolchain");
    return nextToolchain;
  } catch {
    return appState.toolchain;
  }
}

function bindLiveEvents() {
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
      draft: nextDraft,
      activation: null,
      lastEditPackagePath: "",
      pendingExternalDraft: null,
      lastPulseIds: new Map()
    }, "ws-switched");
    notifyWorkspaceSwitched();
    toast(`Switched workspace: ${nextDir}`, "ok");
  });

  rpc.on("melomg.progress", (payload) => {
    if (typeof appState.inlineMelomgProgressHandler === "function") {
      appState.inlineMelomgProgressHandler(payload);
    } else {
      controllers.extractor?.setProgress?.(payload);
    }
  });

  rpc.on("shell.window.stateChanged", (payload) => {
    if (payload && typeof payload.maximized === "boolean") {
      updateMaximizeButton(payload.maximized);
    }
  });
}

async function boot() {
  document.documentElement.dataset.theme = appState.theme;

  controllers.landing = createLandingController($("view-landing"), {
    onSelectWorkflow: (wfId) => switchView(wfId),
    onOpenReviewDeck: () => openReviewDeckInViewer({ limit: 30 })
  });
  controllers.create = createCreateFlowController($("view-create"), {
    onOpenInViewer: openTargetInViewer,
    onStepperUpdate: updateTitlebarCenter,
    onWorkspaceChanged: () => notifyWorkspaceSwitched("create"),
    onSwitchWorkspaceDirectory: (dir) => activateWorkspaceDirectory(dir, { originView: "create", reason: "dir-picked" }),
    onRefreshToolchain: refreshToolchainStatus
  });
  controllers.edit = createEditFlowController($("view-edit"), {
    onOpenInViewer: openTargetInViewer,
    onStepperUpdate: updateTitlebarCenter,
    onWorkspaceChanged: () => notifyWorkspaceSwitched("edit"),
    onRefreshToolchain: refreshToolchainStatus
  });
  controllers.viewer = createViewerController($("view-viewer"));
  controllers.extractor = createExtractorController($("view-extractor"), {
    onRefreshToolchain: refreshToolchainStatus,
    onOpenMelomgSettings: () => switchView("melomg-settings")
  });
  controllers["layout-editor"] = createLayoutEditorController($("view-layout-editor"));
  controllers["melomg-settings"] = createMelomgSettingsController($("view-melomg-settings"), {
    onSettingsClosed: () => {
      void refreshToolchainStatus();
      controllers.extractor?.refreshDefaults?.();
    }
  });

  subscribe(updateChrome);
  bindShellControls();
  bindLiveEvents();

  // First-paint immediately so the user sees the Landing Page without waiting on subprocesses or disk scans.
  updateMaximizeButton(true);
  updateChrome();
  switchView("landing");
  void hydrateIcons(document);
  void preloadCommonIcons();

  if (!rpc.isAvailable) {
    return;
  }

  rpc.call("shell.window.setTheme", { theme: appState.theme }).catch(() => {});

  // Kick off all boot RPCs in parallel; fast host info hydrates immediately while slower toolchain/melomg checks resolve in background.
  const hostInfoPromise = rpc.call("shell.host.info");
  const workspaceListPromise = rpc.call("workspace.list", { includeAll: true });
  const runtimePromise = rpc.call("melomg.runtime.status");
  const toolchainPromise = rpc.call("shell.toolchain.status");
  void refreshReviewStatus();
  void ensureSchemaCatalog().catch(() => {});

  // 1. Fast path: host metadata, window maximize state, and active workspace/draft hydration.
  hostInfoPromise
    .then(async (hostInfo) => {
      updateMaximizeButton(Boolean(hostInfo?.isMaximized));
      setState({
        hostInfo,
        hostVersion: hostInfo?.metadata?.version ? `v${hostInfo.metadata.version}` : "",
        borderlessChrome: hostInfo ? Boolean(hostInfo.borderlessChrome) : appState.borderlessChrome,
        defaultDownloadsDirectory: hostInfo?.defaultDownloadsDirectory || ""
      }, "host-info");

      let initialWorkspaceDir = hostInfo?.activeWorkspaceDirectory || "";
      let initialWatchedDir = hostInfo?.watchedDirectory || "";
      if (hostInfo && !hostInfo.workspaceSpecifiedByCli) {
        const savedLastWs = loadLastWorkspace();
        if (savedLastWs && savedLastWs.toLowerCase() !== initialWorkspaceDir.toLowerCase()) {
          try {
            const dirRes = await rpc.call("workspace.directory.set", { directory: savedLastWs });
            initialWorkspaceDir = dirRes?.directory || savedLastWs;
            initialWatchedDir = dirRes?.watchedDirectory || initialWatchedDir;
          } catch {
            removeRecentWorkspace(savedLastWs);
          }
        }
      }
      if (initialWorkspaceDir && !initialWatchedDir) {
        try {
          const dirRes = await rpc.call("workspace.directory.set", { directory: initialWorkspaceDir });
          initialWorkspaceDir = dirRes?.directory || initialWorkspaceDir;
          initialWatchedDir = dirRes?.watchedDirectory || initialWatchedDir;
        } catch {
          // Non-fatal: keep hostInfo fallback
        }
      }

      let initialDraft = null;
      if (initialWorkspaceDir) {
        try {
          const draftRes = await rpc.call("draft.get", { workspacePath: initialWorkspaceDir });
          initialDraft = draftRes?.draft || null;
        } catch {
          initialDraft = null;
        }
      }

      setState({
        activeWorkspaceDir: initialWorkspaceDir,
        watchedDirectory: initialWatchedDir,
        liveSyncActive: Boolean(initialWatchedDir),
        draft: initialDraft
      }, "boot-workspace");

      if (initialWorkspaceDir) {
        notifyWorkspaceSwitched();
      }
    })
    .catch((err) => {
      const msg = err?.message || "Failed to load host info.";
      toast(msg, "error");
      addNotification({ title: "Boot Warning", message: msg, kind: "warn" });
    });

  workspaceListPromise.catch((err) => {
    const msg = err?.message || "Failed to list workspaces.";
    addNotification({ title: "Boot Warning", message: msg, kind: "warn" });
  });

  // 2. Background path: single-flight MELOMG runtime & toolchain status.
  Promise.allSettled([runtimePromise, toolchainPromise]).then(([runtimeRes, toolchainRes]) => {
    const runtime = runtimeRes.status === "fulfilled" ? runtimeRes.value : null;
    const tc = toolchainRes.status === "fulfilled" ? toolchainRes.value : null;

    if (runtimeRes.status === "rejected") {
      const msg = runtimeRes.reason?.message || "MELOMG runtime unavailable.";
      addNotification({ title: "MELOMG Unavailable", message: msg, kind: "warn" });
    }

    setState({
      melomgAvailable: Boolean(runtime?.available ?? tc?.melomgInstalled),
      melomgChecked: true,
      melomgStatus: runtime?.status || tc?.melomgStatus || null,
      toolchain: {
        checked: toolchainRes.status === "fulfilled",
        cliInstalled: Boolean(tc?.cliInstalled),
        cliPath: tc?.cliPath || null,
        melomgInstalled: Boolean(tc?.melomgInstalled),
        melomgRuntimeReady: Boolean(tc?.melomgRuntimeReady),
        melomgEngine: tc?.melomgEngine || "",
        melomgDiagnostic: tc?.melomgDiagnostic || ""
      }
    }, "toolchain");
  });
}

boot();
