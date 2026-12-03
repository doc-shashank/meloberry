import { rpc, toast, esc } from "./rpc.js";
import {
  appState,
  subscribe,
  setState,
  setTheme,
  ensureSchemaCatalog,
  addNotification,
  addActivityEntry
} from "./state.js";
import { hydrateIcons, preloadCommonIcons } from "./icons.js";
import { createLandingController } from "./views/landing.js";
import { createCreateFlowController } from "./views/create-flow.js";
import { createEditFlowController } from "./views/edit-flow.js";
import { createViewerController } from "./views/viewer.js";
import { createExtractorController } from "./views/extractor.js";

const $ = (id) => document.getElementById(id);
const controllers = {};

const VIEW_ORDER = ["landing", "create", "edit", "viewer", "extractor"];

function updateTitlebarCenter(stepperCfg) {
  const centerEl = $("titlebarCenter");
  if (!centerEl) return;

  if (appState.activeView === "landing") {
    centerEl.innerHTML = "";
    return;
  }

  if (appState.activeView === "viewer" || appState.activeView === "extractor") {
    const label = appState.activeView === "viewer" ? "Viewer" : "Image Extractor";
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
  "wsRecentMenu",
  "agentsPillMenu",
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
  return closedAny;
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

function switchView(viewName) {
  const prevIdx = VIEW_ORDER.indexOf(appState.activeView);
  const nextIdx = VIEW_ORDER.indexOf(viewName);
  closeHeaderPopovers();
  $("glossaryPopover")?.classList.add("hidden");
  if (appState.activeView && appState.activeView !== viewName) {
    controllers[appState.activeView]?.onDeactivate?.();
  }
  appState.activeView = viewName;
  document.body.classList.toggle("in-workflow", viewName !== "landing");

  for (const sec of document.querySelectorAll(".view-panel")) {
    const isTarget = sec.id === `view-${viewName}`;
    sec.classList.remove("slide-in-right", "slide-in-left");
    sec.classList.toggle("active", isTarget);
    if (isTarget && prevIdx >= 0 && nextIdx >= 0 && prevIdx !== nextIdx) {
      sec.classList.add(nextIdx > prevIdx ? "slide-in-right" : "slide-in-left");
    }
  }

  syncChromeOffset();

  controllers[viewName]?.render?.();
  if (viewName === "landing" || viewName === "viewer" || viewName === "extractor") {
    updateTitlebarCenter(null);
  }
}

function openTargetInViewer(targetPath) {
  switchView("viewer");
  controllers.viewer?.openTarget?.(targetPath);
}

function updateChrome() {
  const pathEl = $("workspace-path-label");
  const wsDot = $("wsStatusDot");
  if (pathEl) {
    pathEl.textContent = appState.activeWorkspaceDir || "No Active Workspace";
  }
  if (wsDot) {
    wsDot.classList.toggle("ready", Boolean(appState.activeWorkspaceDir));
  }

  const agentsWrap = $("agentsPillWrap");
  if (agentsWrap) {
    const hasAgents = Boolean(appState.activation?.agentsMdPath || appState.draft?.agentsMdExists);
    agentsWrap.classList.toggle("hidden", !hasAgents);
  }

  const versionEl = $("host-version");
  if (versionEl) versionEl.textContent = appState.hostVersion || "v0.1.0";

  document.body.classList.toggle("borderless", Boolean(appState.borderlessChrome));
  const winControls = $("win-controls");
  if (winControls) {
    winControls.classList.toggle("hidden", !appState.borderlessChrome);
  }

  const activityWrap = $("agentActivityWrap");
  if (activityWrap) {
    activityWrap.classList.toggle("hidden", !appState.liveSyncActive);
  }
  const syncPill = $("liveAgentActivityPill");
  const syncText = $("live-sync-text");
  if (syncPill && syncText) {
    syncPill.classList.toggle("idle", !appState.liveSyncActive);
    syncText.textContent = appState.liveSyncActive ? "Live Sync On" : "Live Sync Off";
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

function openSettingsModal() {
  const modal = $("settingsModal");
  const body = $("settingsModalBody");
  if (!modal || !body) return;

  const themes = [
    { id: "berry", name: "Berry", desc: "Warm plum & rose accent (Default)" },
    { id: "light", name: "Light", desc: "Crisp neutral daylight" },
    { id: "dark", name: "Dark", desc: "Low-glare slate night mode" },
    { id: "paper", name: "Paper", desc: "Warm editorial study paper" }
  ];

  const meta = appState.hostInfo?.metadata;
  const engine = appState.melomgAvailable
    ? appState.melomgStatus?.activeInferenceEngine || "Ready"
    : "Not Detected";

  body.innerHTML = `
    <section class="card settings-block">
      <h3>Appearance Theme</h3>
      <div class="form-grid">
        ${themes
          .map(
            (t) => `
          <button type="button" class="card ${appState.theme === t.id ? "drop-target-active" : ""}" style="text-align:left;cursor:pointer;" data-pick-theme="${t.id}">
            <strong>${esc(t.name)}</strong>
            <div class="muted">${esc(t.desc)}</div>
          </button>
        `
          )
          .join("")}
      </div>
    </section>

    <section class="card settings-block">
      <h3>Host &amp; Runtime Information</h3>
      <div class="form-grid">
        <div class="field">
          <span>Host Version</span>
          <code>${esc(appState.hostVersion)}</code>
        </div>
        <div class="field">
          <span>MELOMG Runtime</span>
          <code>${esc(engine)}</code>
        </div>
        <div class="field field-span2">
          <span>Active Workspace</span>
          <code>${esc(appState.activeWorkspaceDir || "None selected")}</code>
        </div>
        <div class="field field-span2">
          <span>MCP Server</span>
          <div class="row-between gap-8 wrap">
            <code>${esc(appState.mcpStatus?.running ? appState.mcpStatus.url : (appState.mcpStatus?.error || "Not running"))}</code>
            ${appState.mcpStatus?.clientConfigJson ? `<button id="btnCopySettingsMcpConfig" class="btn btn-xs btn-ghost" type="button">Copy MCP Config</button>` : ""}
          </div>
        </div>
        ${meta?.productName ? `
          <div class="field field-span2">
            <span>Product</span>
            <span class="muted">${esc(meta.productName)} (${esc(meta.runtime || meta.runtimeDescription || ".NET Desktop")})</span>
          </div>
        ` : ""}
      </div>
    </section>
  `;

  for (const btn of body.querySelectorAll("[data-pick-theme]")) {
    btn.addEventListener("click", () => {
      setTheme(btn.dataset.pickTheme);
      openSettingsModal();
    });
  }

  body.querySelector("#btnCopySettingsMcpConfig")?.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(appState.mcpStatus?.clientConfigJson || "");
      toast("Copied MCP config JSON.", "ok");
    } catch {
      toast("Clipboard unavailable.", "warn");
    }
  });

  modal.classList.remove("hidden");
}

async function openInspectAgentsModal() {
  const modal = $("inspectAgentsModal");
  const code = $("inspectModalCode");
  const desc = $("inspectModalDesc");
  if (!modal || !code) return;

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
    code.textContent = res?.content || "No AGENTS.md content returned.";
  } catch (err) {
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
  $("btn-win-close")?.addEventListener("click", () => rpc.call("shell.window.close"));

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

  $("activeWsBtn")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("wsRecentMenu");
    const menu = $("wsRecentMenu");
    if (!menu) return;
    const isHidden = menu.classList.contains("hidden");
    menu.innerHTML = appState.recentWorkspaces.length
      ? appState.recentWorkspaces
          .map((p) => `<button type="button" class="dropdown-item" data-recent-ws="${esc(p)}"><span>${esc(p.split(/[\\/]/).pop() || p)}</span><small>${esc(p)}</small></button>`)
          .join("")
      : `<div class="muted" style="padding:8px 10px;">No recent workspaces</div>`;
    for (const item of menu.querySelectorAll("[data-recent-ws]")) {
      item.addEventListener("click", async () => {
        menu.classList.add("hidden");
        const targetDir = item.dataset.recentWs;
        try {
          const dirRes = await rpc.call("workspace.directory.set", { directory: targetDir });
          const nextDir = dirRes?.directory || targetDir;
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
            lastPulseIds: new Set()
          }, "ws-switched");

          notifyWorkspaceSwitched();
          toast("Switched active workspace.", "ok");
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }
    menu.classList.toggle("hidden", !isHidden);
  });

  $("agentsReadyPill")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("agentsPillMenu");
    $("agentsPillMenu")?.classList.toggle("hidden");
  });
  $("btnMenuInspectAgents")?.addEventListener("click", () => {
    $("agentsPillMenu")?.classList.add("hidden");
    openInspectAgentsModal();
  });
  $("btnMenuOpenAgentsFolder")?.addEventListener("click", async () => {
    $("agentsPillMenu")?.classList.add("hidden");
    if (appState.activeWorkspaceDir) {
      try {
        await rpc.call("shell.openPath", { path: appState.activeWorkspaceDir });
      } catch (err) {
        toast(err.message, "error");
      }
    }
  });

  $("liveAgentActivityPill")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("agentActivityPopover");
    $("agentActivityPopover")?.classList.toggle("hidden");
  });
  $("btnAgentActivityClear")?.addEventListener("click", () => {
    appState.activityLog = [];
    renderActivityList();
  });

  $("btnCloseInspectModal")?.addEventListener("click", () => $("inspectAgentsModal")?.classList.add("hidden"));
  $("btnDoneInspectModal")?.addEventListener("click", () => $("inspectAgentsModal")?.classList.add("hidden"));
  $("btnCopyInspectModal")?.addEventListener("click", async () => {
    const text = $("inspectModalCode")?.textContent || "";
    try {
      await navigator.clipboard.writeText(text);
      toast("Copied AGENTS.md.", "ok");
    } catch {
      toast("Clipboard unavailable.", "warn");
    }
  });
  $("inspectAgentsModal")?.addEventListener("click", (e) => {
    if (e.target === $("inspectAgentsModal")) $("inspectAgentsModal")?.classList.add("hidden");
  });

  window.addEventListener("keydown", (e) => {
    if (e.key !== "Escape") return;
    const inputPromptModal = $("inputPromptModal");
    if (inputPromptModal && !inputPromptModal.classList.contains("hidden")) {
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
    if (!e.target.closest("#wsMenuWrap")) $("wsRecentMenu")?.classList.add("hidden");
    if (!e.target.closest("#agentsPillWrap")) $("agentsPillMenu")?.classList.add("hidden");
    if (!e.target.closest("#agentActivityWrap")) $("agentActivityPopover")?.classList.add("hidden");
  });

  window.addEventListener("resize", syncChromeOffset);
  const overlayEl = $("topChromeOverlay");
  if (overlayEl && typeof ResizeObserver === "function") {
    const ro = new ResizeObserver(() => syncChromeOffset());
    ro.observe(overlayEl);
  }
}

function diffAddedDraftIds(prevDraft, nextDraft) {
  const added = new Set();
  const prevComps = new Map((prevDraft?.components || []).map((c) => [c.id, c]));
  for (const comp of nextDraft?.components || []) {
    const prevComp = prevComps.get(comp.id);
    if (!prevComp) {
      added.add(comp.id);
      for (const s of comp.orderedItems || []) added.add(s.id);
      continue;
    }
    const prevSpecs = new Set((prevComp.orderedItems || []).map((s) => s.id));
    for (const s of comp.orderedItems || []) {
      if (!prevSpecs.has(s.id)) added.add(s.id);
    }
  }
  return added;
}

function normalizeWorkspacePath(p) {
  return String(p || "").trim().replace(/[\\/]+/g, "\\").replace(/\\+$/, "").toLowerCase();
}

function bindLiveEvents() {
  rpc.on("workspace.draftUpdated", (payload) => {
    if (!payload) return;
    if (String(payload.source || "").toLowerCase() === "gui") return;

    if (
      payload.workspacePath &&
      appState.activeWorkspaceDir &&
      normalizeWorkspacePath(payload.workspacePath) !== normalizeWorkspacePath(appState.activeWorkspaceDir)
    ) {
      return;
    }

    const nextDraft = payload.draft;
    if (!nextDraft) return;

    const pulseIds = diffAddedDraftIds(appState.draft, nextDraft);
    if (payload.targetComponentId) pulseIds.add(payload.targetComponentId);
    if (payload.targetSpecId) pulseIds.add(payload.targetSpecId);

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

  rpc.on("melomg.progress", (payload) => {
    const msg = payload?.message || payload?.stage || "";
    controllers.extractor?.setProgress?.(msg);
  });

  rpc.on("shell.window.stateChanged", (payload) => {
    if (payload && typeof payload.maximized === "boolean") {
      updateMaximizeButton(payload.maximized);
    }
  });
}

async function boot() {
  document.documentElement.dataset.theme = appState.theme;
  await preloadCommonIcons();
  await hydrateIcons(document);

  controllers.landing = createLandingController($("view-landing"), {
    onSelectWorkflow: (wfId) => switchView(wfId)
  });
  controllers.create = createCreateFlowController($("view-create"), {
    onOpenInViewer: openTargetInViewer,
    onStepperUpdate: updateTitlebarCenter,
    onWorkspaceChanged: () => notifyWorkspaceSwitched("create")
  });
  controllers.edit = createEditFlowController($("view-edit"), {
    onOpenInViewer: openTargetInViewer,
    onStepperUpdate: updateTitlebarCenter,
    onWorkspaceChanged: () => notifyWorkspaceSwitched("edit")
  });
  controllers.viewer = createViewerController($("view-viewer"));
  controllers.extractor = createExtractorController($("view-extractor"));

  subscribe(updateChrome);
  bindShellControls();
  bindLiveEvents();

  if (!rpc.isAvailable) {
    updateChrome();
    switchView("landing");
    return;
  }

  const [hostInfoRes, workspaceListRes, runtimeRes, mcpRes] = await Promise.allSettled([
    rpc.call("shell.host.info"),
    rpc.call("workspace.list", { includeAll: true }),
    rpc.call("melomg.runtime.status"),
    rpc.call("mcp.status")
  ]);

  const hostInfo = hostInfoRes.status === "fulfilled" ? hostInfoRes.value : null;
  const runtime = runtimeRes.status === "fulfilled" ? runtimeRes.value : null;
  const mcpStatus = mcpRes.status === "fulfilled" ? mcpRes.value : null;

  if (hostInfoRes.status === "rejected") {
    const msg = hostInfoRes.reason?.message || "Failed to load host info.";
    toast(msg, "error");
    addNotification({ title: "Boot Warning", message: msg, kind: "warn" });
  }
  if (workspaceListRes.status === "rejected") {
    const msg = workspaceListRes.reason?.message || "Failed to list workspaces.";
    addNotification({ title: "Boot Warning", message: msg, kind: "warn" });
  }
  if (runtimeRes.status === "rejected") {
    const msg = runtimeRes.reason?.message || "MELOMG runtime unavailable.";
    addNotification({ title: "MELOMG Unavailable", message: msg, kind: "warn" });
  }

  const initialWorkspaceDir = hostInfo?.activeWorkspaceDirectory || "";
  let initialDraft = null;
  if (initialWorkspaceDir) {
    try {
      const draftRes = await rpc.call("draft.get", { workspacePath: initialWorkspaceDir });
      initialDraft = draftRes?.draft || null;
    } catch {
      initialDraft = null;
    }
  }

  updateMaximizeButton(Boolean(hostInfo?.isMaximized));

  setState({
    hostInfo,
    hostVersion: hostInfo?.metadata?.version ? `v${hostInfo.metadata.version}` : "v0.1.0",
    borderlessChrome: hostInfo ? Boolean(hostInfo.borderlessChrome) : appState.borderlessChrome,
    activeWorkspaceDir: initialWorkspaceDir,
    watchedDirectory: hostInfo?.watchedDirectory || "",
    liveSyncActive: Boolean(hostInfo?.watchedDirectory),
    draft: initialDraft,
    melomgAvailable: Boolean(runtime?.available),
    melomgChecked: true,
    melomgStatus: runtime?.status || null,
    mcpStatus
  }, "boot");

  if (initialWorkspaceDir) {
    controllers.create?.onWorkspaceSwitched?.(false);
    controllers.edit?.onWorkspaceSwitched?.(false);
  }

  await ensureSchemaCatalog().catch(() => {});

  switchView("landing");
}

boot();
