import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, subscribe } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { createSlidingPager } from "../../core/nav-transition.js";

export function createViewerController(containerEl) {
  let active = false;
  let session = null;
  let discovered = [];
  let busy = false;
  let menuOpen = false;
  let helpOpen = false;
  let skippedBannerDismissed = false;

  let discoveredReqId = 0;
  let openReqId = 0;
  const pager = createSlidingPager(containerEl, { pageClass: "wf-viewer-page" });

  const loadDiscovered = async () => {
    const reqId = ++discoveredReqId;
    try {
      const res = await rpc.call("workspace.discoverWebApps", {
        directory: appState.activeWorkspaceDir || undefined
      });
      if (reqId !== discoveredReqId) return;
      discovered = Array.isArray(res) ? res : [];
    } catch {
      if (reqId !== discoveredReqId) return;
      discovered = [];
    }
    renderDiscoveredSubmenu();
  };

  const getRoot = (pageEl) => pageEl || pager.getActivePage?.() || containerEl;

  const postThemeToFrame = (pageEl = null) => {
    const root = getRoot(pageEl);
    const frame = root?.querySelector("#vw-frame");
    if (!frame?.contentWindow) return;
    try {
      frame.contentWindow.postMessage({ type: "mby-theme-override", theme: appState.theme || "berry" }, "*");
    } catch {
      // Ignore cross-origin timing
    }
  };

  subscribe((_state, reason) => {
    if (reason === "theme" && session) {
      postThemeToFrame();
    }
  });

  const syncBusyOverlay = (pageEl = null) => {
    const root = getRoot(pageEl);
    const overlay = root.querySelector("#vw-loading-overlay");
    if (overlay) {
      overlay.classList.toggle("hidden", !busy);
    }
    const fabMenu = root.querySelector("#vw-fab-menu");
    if (fabMenu) fabMenu.disabled = busy;
    const fabHelp = root.querySelector("#vw-fab-help");
    if (fabHelp) fabHelp.disabled = busy;
  };

  const openSession = async (sessionId) => {
    if (!sessionId) return;
    const hadSession = Boolean(session);
    const reqId = ++openReqId;
    busy = true;
    menuOpen = false;
    helpOpen = false;
    renderFabPopovers();
    if (containerEl.querySelector("#vw-loading-overlay")) {
      syncBusyOverlay();
    } else {
      render();
    }
    let sessionChanged = false;
    try {
      const nextSession = await rpc.call("session.study", {
        sessionId,
        themeOverride: appState.theme || undefined
      });
      if (reqId !== openReqId) return;
      session = nextSession;
      skippedBannerDismissed = false;
      sessionChanged = true;
      const skippedCount = Array.isArray(session?.skippedItems) ? session.skippedItems.length : 0;
      if (skippedCount > 0) {
        toast(`Opened '${session.title}' (${skippedCount} incomplete item${skippedCount === 1 ? "" : "s"} omitted).`, "warn");
      } else {
        toast(`Opened '${session.title}'.`, "ok");
      }
    } catch (err) {
      if (reqId !== openReqId) return;
      toast(err.message, "error");
    } finally {
      if (reqId === openReqId) {
        busy = false;
        if (sessionChanged || !containerEl.querySelector("#vw-loading-overlay")) {
          render(sessionChanged, sessionChanged && !hadSession ? "forward" : "none");
        } else {
          syncBusyOverlay();
        }
      }
    }
  };

  const openTarget = async (targetPath) => {
    if (!targetPath) return;
    const hadSession = Boolean(session);
    const reqId = ++openReqId;
    busy = true;
    menuOpen = false;
    helpOpen = false;
    renderFabPopovers();
    if (containerEl.querySelector("#vw-loading-overlay")) {
      syncBusyOverlay();
    } else {
      render();
    }
    let sessionChanged = false;
    try {
      const nextSession = await rpc.call("viewer.open", { targetPath });
      if (reqId !== openReqId) return;
      session = nextSession;
      sessionChanged = true;
      toast(`Opened '${session.title}'.`, "ok");
    } catch (err) {
      if (reqId !== openReqId) return;
      toast(err.message, "error");
    } finally {
      if (reqId === openReqId) {
        busy = false;
        if (sessionChanged || !containerEl.querySelector("#vw-loading-overlay")) {
          render(sessionChanged, sessionChanged && !hadSession ? "forward" : "none");
        } else {
          syncBusyOverlay();
        }
      }
    }
  };

  const openReviewDeck = async (options = {}) => {
    const hadSession = Boolean(session);
    const reqId = ++openReqId;
    busy = true;
    menuOpen = false;
    helpOpen = false;
    renderFabPopovers();
    if (containerEl.querySelector("#vw-loading-overlay")) {
      syncBusyOverlay();
    } else {
      render();
    }
    let sessionChanged = false;
    try {
      const nextSession = await rpc.call("review.openDeck", options);
      if (reqId !== openReqId) return;
      session = nextSession;
      sessionChanged = true;
      toast(`Opened '${session.title}' (${nextSession.includedCount ?? 0} due item(s)).`, "ok");
    } catch (err) {
      if (reqId !== openReqId) return;
      toast(err.message, "error");
    } finally {
      if (reqId === openReqId) {
        busy = false;
        if (sessionChanged || !containerEl.querySelector("#vw-loading-overlay")) {
          render(sessionChanged, sessionChanged && !hadSession ? "forward" : "none");
        } else {
          syncBusyOverlay();
        }
      }
    }
  };

  const openCramDeck = async (options = {}) => {
    const hadSession = Boolean(session);
    const reqId = ++openReqId;
    busy = true;
    menuOpen = false;
    helpOpen = false;
    renderFabPopovers();
    if (containerEl.querySelector("#vw-loading-overlay")) {
      syncBusyOverlay();
    } else {
      render();
    }
    let sessionChanged = false;
    try {
      const nextSession = await rpc.call("review.openCramDeck", options);
      if (reqId !== openReqId) return;
      session = nextSession;
      sessionChanged = true;
      toast(`Opened '${session.title}' (${nextSession.includedCount ?? 0} cram item(s), practice mode).`, "ok");
    } catch (err) {
      if (reqId !== openReqId) return;
      toast(err.message, "error");
    } finally {
      if (reqId === openReqId) {
        busy = false;
        if (sessionChanged || !containerEl.querySelector("#vw-loading-overlay")) {
          render(sessionChanged, sessionChanged && !hadSession ? "forward" : "none");
        } else {
          syncBusyOverlay();
        }
      }
    }
  };

  const closeTarget = async () => {
    openReqId++;
    busy = false;
    try {
      menuOpen = false;
      await rpc.call("viewer.close");
      const hadSession = Boolean(session);
      session = null;
      render(false, hadSession ? "back" : "none");
    } catch (err) {
      toast(err.message, "error");
    }
  };

  const closeFabPopovers = () => {
    if (menuOpen || helpOpen) {
      menuOpen = false;
      helpOpen = false;
      renderFabPopovers();
    }
  };

  const onDocClick = (e) => {
    if (!e.target.closest(".viewer-fab-wrap")) {
      closeFabPopovers();
    }
  };
  document.addEventListener("click", onDocClick);

  // Clicking inside <iframe id="vw-frame"> shifts focus out of the host document without bubbling click.
  window.addEventListener("blur", closeFabPopovers);

  const renderFabPopovers = (pageEl = null) => {
    const root = getRoot(pageEl);
    root.querySelector("#vw-up-menu")?.classList.toggle("hidden", !menuOpen);
    root.querySelector("#vw-help-pop")?.classList.toggle("hidden", !helpOpen);
  };

  const renderDiscoveredSubmenu = (pageEl = null) => {
    const root = getRoot(pageEl);
    const host = root.querySelector("#vw-disc-wrap");
    if (!host) return;
    if (!discovered.length) {
      host.innerHTML = "";
      return;
    }

    host.innerHTML = `
      <div class="up-menu-subwrap">
        <button class="up-menu-item" type="button" id="vw-sub-toggle">
          <span>Workspace Builds (${discovered.length})</span>
          <span class="icon-slot" data-icon="ui/chevron-right"></span>
        </button>
        <div class="chained-submenu hidden" id="vw-sub-list">
          <div class="submenu-label">Discovered WebApps</div>
          <div class="chained-submenu-scroll">
            ${discovered.map((d) => `
              <div class="submenu-item-row">
                <button type="button" class="submenu-link" data-vw-disc="${esc(d.path)}">
                  ${esc(d.name || d.path)}
                </button>
              </div>
            `).join("")}
          </div>
        </div>
      </div>
    `;

    hydrateIcons(host);

    const subWrap = host.querySelector(".up-menu-subwrap");
    const subList = host.querySelector("#vw-sub-list");
    if (subWrap && subList) {
      subWrap.addEventListener("mouseenter", () => subList.classList.remove("hidden"));
      subWrap.addEventListener("mouseleave", () => subList.classList.add("hidden"));
      host.querySelector("#vw-sub-toggle")?.addEventListener("click", (e) => {
        e.stopPropagation();
        subList.classList.toggle("hidden");
      });
    }

    for (const btn of host.querySelectorAll("[data-vw-disc]")) {
      btn.addEventListener("click", () => openTarget(btn.dataset.vwDisc));
    }
  };

  const render = (forceReload = false, slideDirection = "none") => {
    const activeRoot = getRoot(null);
    const existingShell = activeRoot.querySelector(".viewer-full");
    const existingFrame = activeRoot.querySelector("#vw-frame");
    if (
      !forceReload &&
      slideDirection === "none" &&
      existingShell &&
      session &&
      existingFrame &&
      existingFrame.dataset.sessionUrl === session.url
    ) {
      existingFrame.title = session.title || "";
      syncBusyOverlay(activeRoot);
      renderFabPopovers(activeRoot);
      renderDiscoveredSubmenu(activeRoot);
      return;
    }

    pager.transitionTo((pageHost) => renderIntoPage(pageHost), slideDirection);
  };

  const renderIntoPage = (pageHost) => {
    const skippedItems = Array.isArray(session?.skippedItems) ? session.skippedItems : [];
    const showSkippedPill = Boolean(session && skippedItems.length > 0 && !skippedBannerDismissed);
    pageHost.innerHTML = `
      <div class="viewer-full">
        <div id="vw-loading-overlay" class="viewer-loading-overlay ${busy ? "" : "hidden"}">
          <div class="viewer-spinner"></div>
          <span class="muted">Loading reader...</span>
        </div>

        ${showSkippedPill ? `
          <div id="vw-skipped-pill" class="pill pill-warn" style="position:absolute;top:12px;left:50%;transform:translateX(-50%);z-index:20;display:inline-flex;align-items:center;gap:8px;padding:6px 12px;box-shadow:0 4px 14px rgba(0,0,0,0.22);">
            <span>${skippedItems.length} incomplete item${skippedItems.length === 1 ? "" : "s"} omitted from preview</span>
            <button type="button" id="vw-dismiss-skipped" class="btn btn-xs btn-ghost" style="padding:0 4px;line-height:1;" aria-label="Dismiss">&times;</button>
          </div>
        ` : ""}

        ${session ? `
          <iframe class="webapp-frame" id="vw-frame" data-session-url="${esc(session.url)}" src="${esc(session.url)}" title="${esc(session.title)}"></iframe>
        ` : `
          <div class="viewer-empty">
            <svg class="stylized-q-svg" width="54" height="54" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <circle cx="12" cy="12" r="10"/>
              <path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/>
              <line x1="12" y1="17" x2="12.01" y2="17"/>
            </svg>
            <h2 style="margin:0 0 6px;font-size:18px">Meloberry Reader</h2>
            <p class="muted" style="margin:0 0 14px;line-height:1.5;">
              Open a built WebApp directory (containing <code>index.html</code>) or any <code>.mbypkg</code> archive to read and practice directly inside Meloberry.
            </p>
            <div class="row gap-8 wrap" style="justify-content:center;">
              <button class="btn btn-h32 btn-primary" type="button" id="vw-empty-folder">Open WebApp Folder</button>
              <button class="btn btn-h32 btn-ghost" type="button" id="vw-empty-pkg">Open .mbypkg</button>
            </div>
          </div>
        `}

        <div class="viewer-fab-wrap row gap-8">
          <div style="position:relative;">
            <button class="fab-btn" type="button" id="vw-fab-menu" title="Viewer Actions" ${busy ? "disabled" : ""}>
              <span class="icon-slot" data-icon="ui/chevron-up"></span>
            </button>

            <div id="vw-up-menu" class="up-menu ${menuOpen ? "" : "hidden"}">
              <button class="up-menu-item" type="button" id="vw-menu-folder">
                <span>Open WebApp Folder</span>
                <span class="icon-slot" data-icon="ui/folder-open"></span>
              </button>
              <button class="up-menu-item" type="button" id="vw-menu-pkg">
                <span>Open .mbypkg</span>
                <span class="icon-slot" data-icon="ui/file"></span>
              </button>

              <div id="vw-disc-wrap"></div>

              ${session ? `
                <div class="menu-divider"></div>
                <button class="up-menu-item" type="button" id="vw-menu-reload">
                  <span>Reload Reader</span>
                  <span class="icon-slot" data-icon="ui/refresh"></span>
                </button>
                <button class="up-menu-item" type="button" id="vw-menu-close" style="color:var(--bad);">
                  <span>Close Reader</span>
                  <span class="icon-slot" data-icon="ui/close"></span>
                </button>
              ` : ""}
            </div>
          </div>

          <div style="position:relative;">
            <button class="fab-btn" type="button" id="vw-fab-help" title="Viewer Help" ${busy ? "disabled" : ""}>?</button>
            <div id="vw-help-pop" class="help-popover-fab ${helpOpen ? "" : "hidden"}">
              <strong>Meloberry Full-Bleed Viewer</strong>
              <p>Use the bottom-left menu to open any built WebApp folder or <code>.mbypkg</code> archive. Ephemeral package builds are cleaned up automatically when closed.</p>
            </div>
          </div>
        </div>
      </div>
    `;

    hydrateIcons(pageHost);
    syncBusyOverlay(pageHost);
    renderFabPopovers(pageHost);
    renderDiscoveredSubmenu(pageHost);
    pageHost.querySelector("#vw-frame")?.addEventListener("load", () => {
      postThemeToFrame(pageHost);
    });
    pageHost.querySelector("#vw-dismiss-skipped")?.addEventListener("click", () => {
      skippedBannerDismissed = true;
      pageHost.querySelector("#vw-skipped-pill")?.remove();
    });

    const pickFolder = async () => {
      menuOpen = false;
      renderFabPopovers();
      try {
        const res = await rpc.call("shell.dialog.openFolder", { title: "Select WebApp Folder" });
        if (active && res?.path) await openTarget(res.path);
      } catch (err) {
        if (active) toast(err.message, "error");
      }
    };

    const pickPkg = async () => {
      menuOpen = false;
      renderFabPopovers();
      try {
        const res = await rpc.call("shell.dialog.openFile", {
          title: "Open Meloberry Package (.mbypkg)",
          filter: "Meloberry Package (*.mbypkg)|*.mbypkg"
        });
        if (active && res?.path) await openTarget(res.path);
      } catch (err) {
        if (active) toast(err.message, "error");
      }
    };

    pageHost.querySelector("#vw-empty-folder")?.addEventListener("click", pickFolder);
    pageHost.querySelector("#vw-empty-pkg")?.addEventListener("click", pickPkg);
    pageHost.querySelector("#vw-menu-folder")?.addEventListener("click", pickFolder);
    pageHost.querySelector("#vw-menu-pkg")?.addEventListener("click", pickPkg);
    pageHost.querySelector("#vw-menu-close")?.addEventListener("click", closeTarget);
    pageHost.querySelector("#vw-menu-reload")?.addEventListener("click", () => {
      menuOpen = false;
      renderFabPopovers();
      const frame = pageHost.querySelector("#vw-frame");
      if (!frame) return;
      const baseUrl = session?.url || frame.src;
      try {
        const u = new URL(baseUrl);
        u.searchParams.set("_mby_reload", String(Date.now()));
        frame.src = u.toString();
      } catch {
        try {
          frame.contentWindow?.location?.reload();
        } catch {
          frame.src = baseUrl;
        }
      }
    });

    pageHost.querySelector("#vw-fab-menu")?.addEventListener("click", (e) => {
      e.stopPropagation();
      menuOpen = !menuOpen;
      helpOpen = false;
      renderFabPopovers();
    });

    pageHost.querySelector("#vw-fab-help")?.addEventListener("click", (e) => {
      e.stopPropagation();
      helpOpen = !helpOpen;
      menuOpen = false;
      renderFabPopovers();
    });
  };

  return {
    render: () => {
      render();
      void loadDiscovered();
    },
    openSession,
    openTarget,
    openReviewDeck,
    openCramDeck,
    goBack: () => {
      if (!session) return false;
      void closeTarget();
      return true;
    },
    refreshDiscovered: () => {
      void loadDiscovered();
    },
    onWorkspaceSwitched: (isActive = false) => {
      void loadDiscovered();
      if (isActive && !containerEl.querySelector(".viewer-full")) render();
    },
    onActivate: () => {
      active = true;
    },
    onDeactivate: () => {
      active = false;
      menuOpen = false;
      helpOpen = false;
      renderFabPopovers();
    },
    onEscape: () => {
      if (menuOpen || helpOpen) {
        closeFabPopovers();
        return true;
      }
      return false;
    }
  };
}
