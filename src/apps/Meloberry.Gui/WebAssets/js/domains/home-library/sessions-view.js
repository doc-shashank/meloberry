import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, setState, subscribe, getEffectiveExportDirectory, addNotification } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { mountCustomSelect } from "../../core/dropdown.js";
import { closeDynamicOverlayById, openConfirmModal } from "../../core/modal.js";
import { importPackageDirect } from "./package-import-modal.js";

const LONG_PRESS_MS = 450;

export function createSessionsViewController(
  containerEl,
  {
    onCreateNew,
    onOpenSessionForEdit,
    onStudySession,
    onCheckoutAiWorkbench
  }
) {
  let active = false;
  let loading = false;
  let searchQuery = "";
  let filterTab = "all"; // "all" | "complete" | "incomplete"
  let selectionMode = false;
  let selectedSessionIds = new Set();
  let editingSessionId = "";
  let editingValue = "";
  let openMenuSessionId = "";
  let loadSeq = 0;
  let marqueeObserver = null;

  const disconnectMarqueeObserver = () => {
    if (marqueeObserver) {
      marqueeObserver.disconnect();
      marqueeObserver = null;
    }
  };

  const refreshSessions = async () => {
    if (!rpc.isAvailable) return;
    const seq = ++loadSeq;
    loading = true;
    if (active && (!appState.sessionsCatalog || appState.sessionsCatalog.length === 0)) render();
    try {
      const res = await rpc.call("session.list", { includeAll: true });
      if (seq !== loadSeq) return;
      const list = Array.isArray(res?.sessions) ? res.sessions : [];
      setState({ sessionsCatalog: list }, "sessions-catalog");
    } catch {
      // Keep prior catalog if transient failure
    } finally {
      if (seq === loadSeq) {
        loading = false;
        if (active) render();
      }
    }
  };

  subscribe((_state, reason) => {
    if (!active) return;
    if (
      reason === "sessions-catalog" ||
      reason === "session-opened" ||
      reason === "session-deleted" ||
      reason === "ws-switched"
    ) {
      render();
    }
  });

  const getFilteredSessions = () => {
    const all = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    const q = searchQuery.trim().toLowerCase();
    return all.filter((s) => {
      const pending = Number(s.pendingSpecCount || 0);
      if (filterTab === "complete" && pending > 0) return false;
      if (filterTab === "incomplete" && pending === 0) return false;
      if (!q) return true;
      const hay = `${s.title || ""} ${s.subject || ""} ${s.topic || ""} ${s.description || ""} ${s.id || ""}`.toLowerCase();
      return hay.includes(q);
    });
  };

  const exitSelectionMode = () => {
    if (!selectionMode && selectedSessionIds.size === 0) return false;
    selectionMode = false;
    selectedSessionIds.clear();
    render();
    return true;
  };

  const commitInlineRename = async (session, rawTitle) => {
    const nextTitle = String(rawTitle || "").trim();
    const prevTitle = session.title || session.id;
    editingSessionId = "";
    editingValue = "";
    if (!nextTitle || nextTitle === prevTitle) {
      render();
      return;
    }
    try {
      await rpc.call("session.rename", { sessionId: session.id, title: nextTitle });
      toast(`Renamed to '${nextTitle}'.`, "ok");
      await refreshSessions();
    } catch (err) {
      toast(err?.message || "Failed to rename session.", "error");
      render();
    }
  };

  const handleDeleteSession = async (session) => {
    const confirmed = await openConfirmModal({
      title: "Delete Study Session",
      message: `Delete "${session.title || session.id}"?`,
      detail: "This permanently removes its local session folder and database.",
      confirmLabel: "Delete Session",
      danger: true
    });
    if (!confirmed) return;
    try {
      await rpc.call("session.delete", { sessionId: session.id });
      selectedSessionIds.delete(session.id);
      if (selectionMode && selectedSessionIds.size === 0) selectionMode = false;
      if (appState.activeSessionId === session.id) {
        setState({
          activeSessionId: "",
          activeSession: null,
          activeWorkspaceDir: "",
          agentsContract: { exists: false, path: "" },
          activation: null,
          draft: null,
          pendingExternalDraft: null
        }, "session-deleted");
      }
      toast(`Deleted '${session.title || session.id}'.`, "ok");
      await refreshSessions();
    } catch (err) {
      toast(err?.message || "Failed to delete session.", "error");
    }
  };

  const openBundleModal = () => {
    const ids = Array.from(selectedSessionIds);
    if (ids.length === 0) return;

    closeDynamicOverlayById("sessionsBundleModalOverlay");

    const overlay = document.createElement("div");
    overlay.id = "sessionsBundleModalOverlay";
    overlay.className = "modal-backdrop";
    document.body.appendChild(overlay);

    let bundleTitle = "";
    let bundleDesc = "";
    let bundlePlatform = "desktop";
    let bundleIncludeLayout = true;
    let bundling = false;
    let platformCtrl = null;
    let closed = false;

    const close = () => {
      if (closed) return;
      closed = true;
      platformCtrl?.destroy?.();
      window.removeEventListener("keydown", onKey, true);
      overlay.remove();
    };
    overlay._closeModal = close;
    const onKey = (e) => {
      if (e.key === "Escape" && !bundling) {
        e.preventDefault();
        e.stopImmediatePropagation();
        close();
      }
    };
    window.addEventListener("keydown", onKey, true);

    const runExport = async () => {
      if (bundling) return;
      bundleTitle = overlay.querySelector("#bundleModalTitle")?.value.trim() || "";
      bundleDesc = overlay.querySelector("#bundleModalDesc")?.value.trim() || "";
      bundleIncludeLayout = Boolean(overlay.querySelector("#bundleModalLayout")?.checked);

      const title = bundleTitle || "Meloberry Course Pack";
      const defaultDir = getEffectiveExportDirectory();
      const safeSlug = title.toLowerCase().replace(/[^a-z0-9_-]+/g, "-").replace(/^-+|-+$/g, "") || "course-pack";
      try {
        const picked = await rpc.call("shell.dialog.saveFile", {
          title: "Save Course Pack (.mbypkg)",
          filter: "Meloberry Package (*.mbypkg)|*.mbypkg",
          defaultFileName: `${safeSlug}.mbypkg`,
          initialDirectory: defaultDir || undefined
        });
        if (!picked?.path || closed) return;
        bundling = true;
        renderModal();
        const res = await rpc.call("pkg.exportCourse", {
          sessionIds: ids,
          title,
          description: bundleDesc || undefined,
          outputPath: picked.path,
          targetPlatform: bundlePlatform,
          includeLayout: bundleIncludeLayout,
          defaultExportDirectory: defaultDir || undefined
        });
        toast(`Course Pack exported (${ids.length} session${ids.length === 1 ? "" : "s"}).`, "ok", { durationMs: 5000 });
        addNotification({ title: "Course Pack Exported", message: res?.packagePath || picked.path, kind: "ok" });
        selectionMode = false;
        selectedSessionIds.clear();
        close();
        if (active) render();
      } catch (err) {
        toast(err?.message || "Course pack export failed.", "error");
        bundling = false;
        if (!closed) renderModal();
      }
    };

    const renderModal = () => {
      platformCtrl?.destroy?.();
      overlay.innerHTML = `
        <div class="modal-card" style="max-width:480px;">
          <div class="modal-head">
            <h3>Bundle Course Pack <span class="pill pill-accent">${ids.length}</span></h3>
            <button type="button" class="btn btn-xs btn-ghost" id="bundleModalClose" ${bundling ? "disabled" : ""}>Close</button>
          </div>
          <div class="modal-body" style="gap:10px;">
            <label class="field">
              <span>Course Pack Title</span>
              <input id="bundleModalTitle" type="text" class="input" value="${esc(bundleTitle)}" placeholder="e.g. Cardiology Unit 1" ${bundling ? "disabled" : ""} />
            </label>
            <label class="field">
              <span>Description (optional)</span>
              <input id="bundleModalDesc" type="text" class="input" value="${esc(bundleDesc)}" placeholder="Short overview" ${bundling ? "disabled" : ""} />
            </label>
            <div class="field">
              <span>Platform</span>
              <div id="bundleModalPlatformHost"></div>
            </div>
            <label class="check-label">
              <input type="checkbox" id="bundleModalLayout" ${bundleIncludeLayout ? "checked" : ""} ${bundling ? "disabled" : ""} /> Include global layout
            </label>
          </div>
          <div class="modal-foot">
            <button type="button" class="btn btn-h30 btn-ghost" id="bundleModalCancel" ${bundling ? "disabled" : ""}>Cancel</button>
            <button type="button" class="btn btn-h30 btn-primary" id="bundleModalExport" ${bundling ? "disabled" : ""}>${bundling ? "Exporting..." : "Export Course Pack"}</button>
          </div>
        </div>
      `;

      platformCtrl = mountCustomSelect(overlay.querySelector("#bundleModalPlatformHost"), {
        id: "bundleModalPlatform",
        value: bundlePlatform,
        options: [
          { value: "desktop", label: "Desktop" },
          { value: "android", label: "Android" }
        ],
        ariaLabel: "Course Pack Platform",
        compact: true,
        disabled: bundling,
        onChange: (val) => { bundlePlatform = val; }
      });

      overlay.onclick = (e) => { if (e.target === overlay && !bundling) close(); };
      overlay.querySelector("#bundleModalClose")?.addEventListener("click", close);
      overlay.querySelector("#bundleModalCancel")?.addEventListener("click", close);
      overlay.querySelector("#bundleModalTitle")?.addEventListener("input", (e) => { bundleTitle = e.target.value; });
      overlay.querySelector("#bundleModalDesc")?.addEventListener("input", (e) => { bundleDesc = e.target.value; });
      overlay.querySelector("#bundleModalLayout")?.addEventListener("change", (e) => { bundleIncludeLayout = e.target.checked; });
      overlay.querySelector("#bundleModalExport")?.addEventListener("click", () => void runExport());
    };

    renderModal();
  };

  const syncTitleMarquees = () => {
    disconnectMarqueeObserver();
    const updateOne = (clip) => {
      const span = clip.querySelector(".sess-title-text");
      if (!span) return;
      const overflow = Math.ceil(span.scrollWidth - clip.clientWidth);
      if (overflow > 6) {
        const durSec = Math.max(4.5, Math.min(14, 3.2 + overflow / 34));
        clip.style.setProperty("--marquee-shift", `-${overflow}px`);
        clip.style.setProperty("--marquee-duration", `${durSec.toFixed(2)}s`);
        clip.classList.add("is-overflowing");
      } else {
        clip.style.removeProperty("--marquee-shift");
        clip.style.removeProperty("--marquee-duration");
        clip.classList.remove("is-overflowing");
      }
    };

    const clips = Array.from(containerEl.querySelectorAll(".sess-title-clip"));
    if (clips.length === 0) return;
    requestAnimationFrame(() => clips.forEach(updateOne));

    if (typeof ResizeObserver === "function") {
      marqueeObserver = new ResizeObserver((entries) => {
        for (const entry of entries) updateOne(entry.target);
      });
      for (const clip of clips) marqueeObserver.observe(clip);
    }
  };

  const buildSessionsListHtml = (allSessions) => {
    const filtered = getFilteredSessions();
    if (loading && allSessions.length === 0) {
      return `<div class="home-lib-empty"><span class="muted">Loading sessions...</span></div>`;
    }
    if (filtered.length === 0) {
      return `
        <div class="home-lib-empty">
          <strong style="font-size:14px;">${allSessions.length === 0 ? "No sessions yet" : "No matching sessions"}</strong>
          <span class="muted" style="font-size:12.5px;max-width:360px;">
            ${allSessions.length === 0
              ? "Create a new study session or import a .mbypkg archive to get started."
              : "Try clearing your search query."}
          </span>
          ${allSessions.length === 0 ? `
            <div class="row gap-8 mt-4">
              <button type="button" id="sessionsEmptyCreateBtn" class="btn btn-h30 btn-primary">+ Create New Session</button>
              <button type="button" id="sessionsEmptyImportBtn" class="btn btn-h30 btn-ghost">Import .mbypkg</button>
            </div>
          ` : ""}
        </div>
      `;
    }
    return filtered.map((s) => {
      const statusLower = String(s.status || "Active").toLowerCase();
      const pendingCount = Number(s.pendingSpecCount || 0);
      const hasIncomplete = pendingCount > 0;
      const isDamaged = statusLower === "damaged";
      const canStudy = !isDamaged && (Number(s.articleCount || 0) > 0 || Number(s.questionCount || 0) > 0 || Number(s.itemCount || 0) > 0);
      const isSelected = selectedSessionIds.has(s.id);
      const isEditing = editingSessionId === s.id;
      const isMenuOpen = openMenuSessionId === s.id;
      const displayTitle = s.title || s.id;
      const taxonomySubtitle = s.subject
        ? `${s.subject}${s.topic ? ` · ${s.topic}` : ""}`
        : "";
      return `
        <article class="sess-row ${isSelected ? "is-selected" : ""} ${isEditing ? "is-editing" : ""}" data-session-id="${esc(s.id)}">
          <div class="sess-row-left">
            <label class="sess-check-slot" aria-label="Select ${esc(displayTitle)}">
              <input type="checkbox" class="sess-checkbox" data-sess-check="${esc(s.id)}" ${isSelected ? "checked" : ""} ${hasIncomplete || isDamaged ? "disabled title=\"Complete all items before bundling\"" : ""} />
            </label>
            <div class="sess-title-block">
              ${isEditing ? `
                <input type="text" class="sess-title-input" id="sessInlineInput" value="${esc(editingValue)}" aria-label="Rename session" />
              ` : `
                <div class="sess-title-clip" data-sess-title-btn="${esc(s.id)}" title="${esc(displayTitle)}">
                  <span class="sess-title-text">${esc(displayTitle)}</span>
                </div>
              `}
              ${taxonomySubtitle ? `<div class="sess-taxonomy-sub">${esc(taxonomySubtitle)}</div>` : ""}
            </div>
          </div>
          <div class="sess-row-right">
            ${hasIncomplete ? `<span class="pill sess-draft-pill">${pendingCount} incomplete</span>` : ""}
            ${isDamaged ? `<span class="pill pill-warn">Damaged</span>` : ""}
            <button type="button" class="btn btn-h30 btn-primary" data-sess-view="${esc(s.id)}" ${canStudy ? "" : "disabled"}>Study</button>
            <div class="menu-wrap sess-overflow-wrap">
              <button type="button" class="btn btn-h30 btn-ghost icon-only-btn sess-overflow-btn" data-sess-menu-toggle="${esc(s.id)}" aria-label="More actions" aria-expanded="${isMenuOpen}">
                <span class="icon-slot" data-icon="ui/more-vertical"></span>
              </button>
              <div class="dropdown-menu sess-overflow-menu ${isMenuOpen ? "" : "hidden"}" role="menu">
                <button type="button" class="dropdown-item" data-sess-edit="${esc(s.id)}" ${isDamaged ? "disabled" : ""}>
                  <span>Edit</span>
                </button>
                <button type="button" class="dropdown-item" data-sess-ai="${esc(s.id)}" ${isDamaged ? "disabled" : ""}>
                  <span>AI Export</span>
                </button>
                <div class="menu-divider"></div>
                <button type="button" class="dropdown-item sess-item-danger" data-sess-delete="${esc(s.id)}">
                  <span>Delete</span>
                </button>
              </div>
            </div>
          </div>
        </article>
      `;
    }).join("");
  };

  const renderSessionsListOnly = () => {
    const listHost = containerEl.querySelector("#sessionsListHost");
    if (!listHost) {
      render();
      return;
    }
    const allSessions = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    listHost.innerHTML = buildSessionsListHtml(allSessions);
    hydrateIcons(listHost);
    bindListEvents(listHost, allSessions);
    syncTitleMarquees();
  };

  const render = () => {
    const allSessions = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];

    containerEl.innerHTML = `
      <div class="sessions-shell sessions-flat ${selectionMode ? "is-selecting" : ""}">
        <header class="sessions-flat-header">
          <div class="step-hero" style="padding:0;">
            <h1 class="step-hero-title">Sessions</h1>
          </div>
          <div class="row gap-8 wrap">
            <button type="button" id="sessionsBundleBtn" class="btn btn-h30 btn-accent-soft sess-bundle-btn ${selectionMode && selectedSessionIds.size > 0 ? "is-visible" : ""}" ${!selectionMode || selectedSessionIds.size === 0 ? "tabindex=\"-1\" aria-hidden=\"true\"" : ""}>
              Bundle${selectedSessionIds.size > 0 ? ` (${selectedSessionIds.size})` : ""}
            </button>
            <button type="button" id="sessionsImportPkgBtn" class="btn btn-h30 btn-ghost">
              <span class="icon-slot" data-icon="ui/package-edit"></span>
              <span>Import .mbypkg</span>
            </button>
            <button type="button" id="sessionsCreateBtn" class="btn btn-h30 btn-primary">
              <span>+ New Session</span>
            </button>
          </div>
        </header>

        <div class="sessions-flat-controls row-between wrap gap-8">
          <div class="segmented segmented-inline" role="tablist" aria-label="Filter sessions">
            <button type="button" class="seg-btn ${filterTab === "all" ? "active" : ""}" data-sess-filter="all" role="tab" aria-selected="${filterTab === "all"}">All</button>
            <button type="button" class="seg-btn ${filterTab === "complete" ? "active" : ""}" data-sess-filter="complete" role="tab" aria-selected="${filterTab === "complete"}">Complete</button>
            <button type="button" class="seg-btn ${filterTab === "incomplete" ? "active" : ""}" data-sess-filter="incomplete" role="tab" aria-selected="${filterTab === "incomplete"}">Incomplete</button>
          </div>
          <input id="sessionsSearchInput" type="search" class="input input-sm home-lib-search" value="${esc(searchQuery)}" placeholder="Search sessions by title, subject, or topic..." aria-label="Search study sessions" />
        </div>

        <div id="sessionsListHost" class="sessions-flat-list">
          ${buildSessionsListHtml(allSessions)}
        </div>
      </div>
    `;

    hydrateIcons(containerEl);
    bindEvents(allSessions);
    syncTitleMarquees();

    if (editingSessionId) {
      const inp = containerEl.querySelector("#sessInlineInput");
      if (inp) {
        inp.focus();
        inp.select();
      }
    }
  };

  const triggerImport = () => {
    void importPackageDirect({
      onImported: () => refreshSessions(),
      onOpenSessionForEdit: (id) => onOpenSessionForEdit?.(id),
      onStudySession: (id) => onStudySession?.(id)
    });
  };

  const toggleRowSelection = (session) => {
    if (!session) return;
    const st = String(session.status || "").toLowerCase();
    if (st === "damaged" || Number(session.pendingSpecCount || 0) > 0) {
      toast("Complete all pending items before bundling this session into a Course Pack.", "warn");
      return;
    }
    if (selectedSessionIds.has(session.id)) {
      selectedSessionIds.delete(session.id);
      if (selectedSessionIds.size === 0) {
        selectionMode = false;
      }
    } else {
      selectedSessionIds.add(session.id);
    }
    render();
  };

  const bindListEvents = (listHost, allSessions) => {
    const byId = new Map(allSessions.map((s) => [s.id, s]));

    listHost.querySelector("#sessionsEmptyImportBtn")?.addEventListener("click", triggerImport);
    listHost.querySelector("#sessionsEmptyCreateBtn")?.addEventListener("click", () => onCreateNew?.());

    // Inline title editing input
    const inlineInput = listHost.querySelector("#sessInlineInput");
    if (inlineInput && editingSessionId) {
      const sess = byId.get(editingSessionId);
      let settled = false;
      const finish = (save) => {
        if (settled) return;
        settled = true;
        if (save && sess) void commitInlineRename(sess, inlineInput.value);
        else {
          editingSessionId = "";
          editingValue = "";
          render();
        }
      };
      inlineInput.addEventListener("input", (e) => { editingValue = e.target.value; });
      inlineInput.addEventListener("keydown", (e) => {
        if (e.key === "Enter") {
          e.preventDefault();
          finish(true);
        } else if (e.key === "Escape") {
          e.preventDefault();
          e.stopPropagation();
          finish(false);
        }
      });
      inlineInput.addEventListener("blur", () => finish(true));
    }

    // Long-press selection mode + short click handling per row
    for (const row of listHost.querySelectorAll(".sess-row")) {
      const sid = row.dataset.sessionId;
      const session = byId.get(sid);
      if (!session) continue;

      let pressTimer = null;
      let longPressTriggered = false;
      let startX = 0;
      let startY = 0;
      let startTime = 0;

      const cancelPress = () => {
        if (pressTimer) {
          clearTimeout(pressTimer);
          pressTimer = null;
        }
      };

      row.addEventListener("pointerdown", (e) => {
        if (e.button !== 0) return;
        if (e.target.closest("button, input, .sess-overflow-menu")) return;
        longPressTriggered = false;
        startX = e.clientX;
        startY = e.clientY;
        startTime = Date.now();

        if (!selectionMode) {
          pressTimer = setTimeout(() => {
            pressTimer = null;
            const st = String(session.status || "").toLowerCase();
            if (st === "damaged" || Number(session.pendingSpecCount || 0) > 0) {
              toast("Only complete sessions can be bundled into a Course Pack.", "warn");
              return;
            }
            longPressTriggered = true;
            openMenuSessionId = "";
            editingSessionId = "";
            selectionMode = true;
            selectedSessionIds.clear();
            selectedSessionIds.add(session.id);
            render();
          }, LONG_PRESS_MS);
        }
      });

      row.addEventListener("pointermove", (e) => {
        if (!pressTimer) return;
        if (Math.hypot(e.clientX - startX, e.clientY - startY) > 6) {
          cancelPress();
        }
      });

      row.addEventListener("pointerup", (e) => {
        cancelPress();
        if (longPressTriggered) {
          longPressTriggered = false;
          e.preventDefault();
          e.stopPropagation();
          return;
        }
        if (e.target.closest("button, input, .sess-overflow-menu")) return;

        const moved = Math.hypot(e.clientX - startX, e.clientY - startY);
        const elapsed = Date.now() - startTime;
        if (selectionMode) {
          if (moved < 6) toggleRowSelection(session);
          return;
        }
        if (e.target.closest("[data-sess-title-btn]") && moved < 5 && elapsed < 250) {
          openMenuSessionId = "";
          editingSessionId = session.id;
          editingValue = session.title || session.id;
          render();
        }
      });

      row.addEventListener("pointercancel", cancelPress);
      row.addEventListener("pointerleave", cancelPress);
    }

    for (const cb of listHost.querySelectorAll("[data-sess-check]")) {
      cb.addEventListener("change", (e) => {
        e.stopPropagation();
        const session = byId.get(cb.dataset.sessCheck);
        if (session) toggleRowSelection(session);
      });
    }

    for (const btn of listHost.querySelectorAll("[data-sess-view]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        onStudySession?.(btn.dataset.sessView);
      });
    }

    for (const btn of listHost.querySelectorAll("[data-sess-menu-toggle]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        const sid = btn.dataset.sessMenuToggle;
        openMenuSessionId = openMenuSessionId === sid ? "" : sid;
        renderSessionsListOnly();
      });
    }

    for (const btn of listHost.querySelectorAll("[data-sess-edit]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        openMenuSessionId = "";
        onOpenSessionForEdit?.(btn.dataset.sessEdit);
      });
    }

    for (const btn of listHost.querySelectorAll("[data-sess-ai]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        openMenuSessionId = "";
        const s = byId.get(btn.dataset.sessAi);
        if (s) onCheckoutAiWorkbench?.(s.id, s.title);
      });
    }

    for (const btn of listHost.querySelectorAll("[data-sess-delete]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        openMenuSessionId = "";
        const s = byId.get(btn.dataset.sessDelete);
        if (s) void handleDeleteSession(s);
      });
    }
  };

  const bindEvents = (allSessions) => {
    containerEl.querySelector("#sessionsImportPkgBtn")?.addEventListener("click", triggerImport);
    containerEl.querySelector("#sessionsCreateBtn")?.addEventListener("click", () => onCreateNew?.());
    containerEl.querySelector("#sessionsBundleBtn")?.addEventListener("click", () => openBundleModal());

    for (const tabBtn of containerEl.querySelectorAll("[data-sess-filter]")) {
      tabBtn.addEventListener("click", () => {
        filterTab = tabBtn.dataset.sessFilter || "all";
        render();
      });
    }

    const searchEl = containerEl.querySelector("#sessionsSearchInput");
    searchEl?.addEventListener("input", (e) => {
      searchQuery = e.target.value;
      renderSessionsListOnly();
    });

    const listHost = containerEl.querySelector("#sessionsListHost");
    if (listHost) bindListEvents(listHost, allSessions);
  };

  const onDocumentClick = (e) => {
    if (!active || !openMenuSessionId) return;
    if (!e.target.closest(".sess-overflow-wrap")) {
      openMenuSessionId = "";
      renderSessionsListOnly();
    }
  };
  document.addEventListener("click", onDocumentClick);

  return {
    render,
    refreshSessions,
    onActivate: () => {
      active = true;
      void refreshSessions();
    },
    onDeactivate: () => {
      active = false;
      openMenuSessionId = "";
      editingSessionId = "";
      disconnectMarqueeObserver();
      closeDynamicOverlayById("sessionsBundleModalOverlay");
    },
    onEscape: () => {
      if (openMenuSessionId) {
        openMenuSessionId = "";
        render();
        return true;
      }
      if (editingSessionId) {
        editingSessionId = "";
        editingValue = "";
        render();
        return true;
      }
      if (selectionMode) {
        return exitSelectionMode();
      }
      return false;
    },
    onWorkspaceSwitched: (isActive = false) => {
      if (isActive) void refreshSessions();
    }
  };
}
