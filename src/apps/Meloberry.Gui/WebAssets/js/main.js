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

function switchView(viewName) {
  const prevIdx = VIEW_ORDER.indexOf(appState.activeView);
  const nextIdx = VIEW_ORDER.indexOf(viewName);
  if (appState.activeView === "viewer" && viewName !== "viewer") {
    controllers.viewer?.onDeactivate?.();
  }
  appState.activeView = viewName;

  for (const sec of document.querySelectorAll(".view-panel")) {
    const isTarget = sec.id === `view-${viewName}`;
    sec.classList.remove("slide-in-right", "slide-in-left");
    sec.classList.toggle("active", isTarget);
    if (isTarget && prevIdx >= 0 && nextIdx >= 0 && prevIdx !== nextIdx) {
      sec.classList.add(nextIdx > prevIdx ? "slide-in-right" : "slide-in-left");
    }
  }

  const showStrip = viewName === "create" || viewName === "edit" || viewName === "extractor";
  const overlay = $("topChromeOverlay");
  const viewport = $("viewsViewport");
  if (overlay && viewport) {
    overlay.classList.toggle("pulled-up", !showStrip);
    viewport.style.setProperty("--chrome-offset", showStrip ? "42px" : "0px");
  }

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
    const hasAgents = Boolean(appState.activation?.agentsMdPath);
    agentsWrap.classList.toggle("hidden", !hasAgents);
  }

  const versionEl = $("host-version");
  if (versionEl) versionEl.textContent = appState.hostVersion || "v0.1.0";

  document.body.classList.toggle("borderless", Boolean(appState.borderlessChrome));
  const winControls = $("win-controls");
  if (winControls) {
    winControls.classList.toggle("hidden", !appState.borderlessChrome);
  }

  const syncPill = $("liveAgentActivityPill");
  const syncText = $("live-sync-text");
  if (syncPill && syncText) {
    syncPill.classList.toggle("idle", !appState.liveSyncActive);
    syncText.textContent = appState.liveSyncActive ? "Live Sync On" : "Live Sync Off";
  }

  const melomgChip = $("melomg-status-chip");
  if (melomgChip && appState.melomgStatus) {
    melomgChip.classList.remove("hidden");
    melomgChip.textContent = appState.melomgAvailable
      ? `MELOMG: ${appState.melomgStatus.activeInferenceEngine || "Ready"}`
      : "MELOMG: Missing";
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
      <div class="notif-item ${n.unread ? "unread" : ""} kind-${esc(n.kind)}">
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
        ${meta?.productName ? `
          <div class="field field-span2">
            <span>Product</span>
            <span class="muted">${esc(meta.productName)} (${esc(meta.runtimeDescription || ".NET Desktop")})</span>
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
    const res = await rpc.call("prime.generate", {
      container: appState.draft?.container || "session",
      format: "agents-md",
      cliPrefix: ".\\mby-pc.bat",
      workspacePath: appState.activeWorkspaceDir || undefined,
      wrapperShim: true,
      plainText: true
    });
    code.textContent = res?.renderedText || res?.markdown || "No AGENTS.md content returned.";
  } catch (err) {
    code.textContent = `Error: ${err.message}`;
  }
}

function bindShellControls() {
  $("btnBrandHome")?.addEventListener("click", () => switchView("landing"));
  $("btn-win-min")?.addEventListener("click", () => rpc.call("shell.window.minimize"));
  $("btn-win-max")?.addEventListener("click", () => rpc.call("shell.window.maximize"));
  $("btn-win-close")?.addEventListener("click", () => rpc.call("shell.window.close"));

  const titlebar = $("titlebar");
  titlebar?.addEventListener("mousedown", (e) => {
    if (!appState.borderlessChrome) return;
    if (e.target.closest("button, input, select, a, .notif-popover")) return;
    rpc.call("shell.window.drag");
  });
  titlebar?.addEventListener("dblclick", (e) => {
    if (!appState.borderlessChrome) return;
    if (e.target.closest("button, input, select, a, .notif-popover")) return;
    rpc.call("shell.window.maximize");
  });

  $("btnOpenSettings")?.addEventListener("click", openSettingsModal);
  $("btnCloseSettings")?.addEventListener("click", () => $("settingsModal")?.classList.add("hidden"));
  $("settingsModal")?.addEventListener("click", (e) => {
    if (e.target === $("settingsModal")) $("settingsModal")?.classList.add("hidden");
  });

  $("btnNotifications")?.addEventListener("click", (e) => {
    e.stopPropagation();
    $("notificationsPopover")?.classList.toggle("hidden");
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
        try {
          await rpc.call("workspace.directory.set", { directory: item.dataset.recentWs });
          setState({ activeWorkspaceDir: item.dataset.recentWs }, "ws-switched");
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
    $("agentsPillMenu")?.classList.toggle("hidden");
  });
  $("btnMenuInspectAgents")?.addEventListener("click", () => {
    $("agentsPillMenu")?.classList.add("hidden");
    openInspectAgentsModal();
  });
  $("btnMenuOpenAgentsFolder")?.addEventListener("click", async () => {
    $("agentsPillMenu")?.classList.add("hidden");
    if (appState.activeWorkspaceDir) {
      await rpc.call("shell.openPath", { path: appState.activeWorkspaceDir });
    }
  });

  $("liveAgentActivityPill")?.addEventListener("click", (e) => {
    e.stopPropagation();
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

  document.addEventListener("click", (e) => {
    if (!e.target.closest(".notif-wrap")) $("notificationsPopover")?.classList.add("hidden");
    if (!e.target.closest("#wsMenuWrap")) $("wsRecentMenu")?.classList.add("hidden");
    if (!e.target.closest("#agentsPillWrap")) $("agentsPillMenu")?.classList.add("hidden");
    if (!e.target.closest("#agentActivityWrap")) $("agentActivityPopover")?.classList.add("hidden");
  });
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

function bindLiveEvents() {
  rpc.on("workspace.draftUpdated", (payload) => {
    if (!payload) return;
    if (String(payload.source || "").toLowerCase() === "gui") return;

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
    controllers.create?.onDraftExternalUpdate?.();
    controllers.edit?.onDraftExternalUpdate?.();
    toast(payload.summary || "Workspace updated externally.", "info");
  });

  rpc.on("workspace.webappBuilt", (payload) => {
    if (payload?.title) {
      addActivityEntry({ summary: `WebApp built: ${payload.title}`, source: "build", kind: "ok" });
      toast(`WebApp built: ${payload.title}`, "ok");
    }
  });

  rpc.on("melomg.progress", (payload) => {
    const msg = payload?.message || payload?.stage || "";
    controllers.extractor?.setProgress?.(msg);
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
    onStepperUpdate: updateTitlebarCenter
  });
  controllers.edit = createEditFlowController($("view-edit"), {
    onOpenInViewer: openTargetInViewer,
    onStepperUpdate: updateTitlebarCenter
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

  try {
    const [hostInfo, , runtime] = await Promise.all([
      rpc.call("shell.host.info"),
      rpc.call("workspace.list", { includeAll: true }),
      rpc.call("melomg.runtime.status")
    ]);

    setState({
      hostInfo,
      hostVersion: hostInfo?.metadata?.version ? `v${hostInfo.metadata.version}` : "v0.1.0",
      borderlessChrome: Boolean(hostInfo?.borderlessChrome),
      activeWorkspaceDir: hostInfo?.activeWorkspaceDirectory || "",
      watchedDirectory: hostInfo?.watchedDirectory || "",
      liveSyncActive: Boolean(hostInfo?.watchedDirectory),
      melomgAvailable: Boolean(runtime?.available),
      melomgStatus: runtime?.status || null
    }, "boot");

    await ensureSchemaCatalog().catch(() => {});
  } catch (err) {
    toast(err.message, "error");
    addNotification({ title: "Boot Warning", message: err.message, kind: "warn" });
  }

  switchView("landing");
}

boot();
