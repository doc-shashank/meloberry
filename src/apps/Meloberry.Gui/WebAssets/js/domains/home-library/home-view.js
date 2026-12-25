import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, setState, subscribe, getEffectiveExportDirectory, addNotification } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { openInputPromptModal } from "../authoring/agent-prompt-modal.js";
import { openPackageImportModal } from "./package-import-modal.js";

function formatShortUpdated(iso) {
  if (!iso) return "";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "";
  return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

export function createHomeLibraryController(
  containerEl,
  {
    onCreateNew,
    onOpenSessionForEdit,
    onStudySession,
    onCheckoutAiWorkbench,
    onSelectWorkflow,
    onOpenReviewDeck
  }
) {
  let active = false;
  let loading = false;
  let searchQuery = "";
  let statusFilter = "all"; // "all" | "published" | "draft"
  let bundleMode = false;
  let selectedForBundle = new Set();
  let bundleTitle = "";
  let bundleDesc = "";
  let bundlePlatform = "desktop";
  let bundleIncludeLayout = true;
  let bundling = false;
  let loadSeq = 0;

  const refreshSessions = async () => {
    if (!rpc.isAvailable) return;
    const seq = ++loadSeq;
    loading = true;
    if (active) render();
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
      reason === "review-status" ||
      reason === "sessions-catalog" ||
      reason === "session-opened" ||
      reason === "ws-switched"
    ) {
      render();
    }
  });

  const getFilteredSessions = () => {
    const all = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    const q = searchQuery.trim().toLowerCase();
    return all.filter((s) => {
      const status = String(s.status || "Draft").toLowerCase();
      if (statusFilter === "published" && status !== "published") return false;
      if (statusFilter === "draft" && status !== "draft") return false;
      if (!q) return true;
      const hay = `${s.title || ""} ${s.description || ""} ${s.id || ""}`.toLowerCase();
      return hay.includes(q);
    });
  };

  const handleRenameSession = async (session) => {
    const nextTitle = await openInputPromptModal({
      title: "Rename Study Session",
      message: `Enter a new title for "${session.title || session.id}":`,
      placeholder: "Session title",
      initialValue: session.title || ""
    });
    if (!nextTitle || nextTitle === session.title) return;
    try {
      await rpc.call("session.rename", { sessionId: session.id, title: nextTitle });
      toast(`Renamed session to '${nextTitle}'.`, "ok");
      await refreshSessions();
    } catch (err) {
      toast(err?.message || "Failed to rename session.", "error");
    }
  };

  const handleDeleteSession = async (session) => {
    const confirmed = window.confirm(`Delete "${session.title || session.id}" from your Study Library? This removes the session storage folder.`);
    if (!confirmed) return;
    try {
      await rpc.call("session.delete", { sessionId: session.id });
      selectedForBundle.delete(session.id);
      if (appState.activeSessionId === session.id) {
        setState({ activeSessionId: "", activeSession: null, draft: null }, "session-deleted");
      }
      toast(`Deleted '${session.title || session.id}'.`, "ok");
      await refreshSessions();
    } catch (err) {
      toast(err?.message || "Failed to delete session.", "error");
    }
  };

  const handleExportCoursePack = async () => {
    const ids = Array.from(selectedForBundle);
    if (ids.length === 0 || bundling) return;
    const title = bundleTitle.trim() || "Meloberry Course Pack";
    const defaultDir = getEffectiveExportDirectory();
    const safeSlug = title.toLowerCase().replace(/[^a-z0-9_-]+/g, "-").replace(/^-+|-+$/g, "") || "course-pack";
    try {
      const picked = await rpc.call("shell.dialog.saveFile", {
        title: "Save Multi-Session Course Pack (.mbypkg)",
        filter: "Meloberry Package (*.mbypkg)|*.mbypkg",
        defaultFileName: `${safeSlug}.mbypkg`,
        initialDirectory: defaultDir || undefined
      });
      if (!picked?.path) return;
      bundling = true;
      render();
      const res = await rpc.call("pkg.exportCourse", {
        sessionIds: ids,
        title,
        description: bundleDesc.trim() || undefined,
        outputPath: picked.path,
        targetPlatform: bundlePlatform,
        includeLayout: bundleIncludeLayout,
        defaultExportDirectory: defaultDir || undefined
      });
      toast(`Exported Course Pack (${ids.length} sessions) to ${res?.packagePath || picked.path}.`, "ok");
      addNotification({ title: "Course Pack Exported", message: res?.packagePath || picked.path, kind: "ok" });
      bundleMode = false;
      selectedForBundle.clear();
      bundleTitle = "";
      bundleDesc = "";
    } catch (err) {
      toast(err?.message || "Course pack export failed.", "error");
    } finally {
      bundling = false;
      if (active) render();
    }
  };

  const render = () => {
    const allSessions = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    const filtered = getFilteredSessions();
    const dueCount = Number(appState.reviewStatus?.dueCount || 0);
    const publishedCount = allSessions.filter((s) => String(s.status || "").toLowerCase() === "published").length;

    const duePillHtml = dueCount > 0
      ? `
        <button type="button" id="homeDueReviewBtn" class="home-due-pill" title="Open today's spaced-repetition review deck">
          <span class="home-due-dot" aria-hidden="true"></span>
          <span>${dueCount} due for review</span>
          <span>&rarr;</span>
        </button>
      `
      : "";

    containerEl.innerHTML = `
      <div class="home-shell">
        <header class="home-header">
          <div class="home-greeting">
            <h1 class="home-title">Meloberry Study Studio</h1>
            <p class="home-sub">Your local study library, PDF extractor, and spaced-repetition studio.</p>
          </div>
          ${duePillHtml}
        </header>

        <div class="home-split">
          <!-- Left Pane: Managed Study Library -->
          <section class="home-library-pane" aria-label="Study Library">
            <div class="home-lib-topbar">
              <div class="row gap-8">
                <strong style="font-size:15px;">Study Library</strong>
                <span class="pill">${allSessions.length} session${allSessions.length === 1 ? "" : "s"}</span>
              </div>
              <div class="row gap-6 wrap">
                <button type="button" id="homeImportPkgBtn" class="btn btn-xs btn-ghost">
                  <span class="icon-slot" data-icon="ui/package-edit"></span>
                  <span>Import .mbypkg</span>
                </button>
                <button type="button" id="homeToggleBundleBtn" class="btn btn-xs ${bundleMode ? "btn-primary" : "btn-ghost"}" ${publishedCount === 0 && !bundleMode ? "disabled title=\"Finalize at least one session to bundle a Course Pack\"" : ""}>
                  <span>${bundleMode ? "Cancel Course Pack" : "Bundle Course Pack"}</span>
                </button>
              </div>
            </div>

            <div class="home-lib-controls">
              <input id="homeSearchInput" type="search" class="input input-sm home-lib-search" value="${esc(searchQuery)}" placeholder="Search sessions by title or description..." aria-label="Search study sessions" />
              <div class="segmented segmented-inline" role="group" aria-label="Filter by status">
                <button type="button" class="seg-btn ${statusFilter === "all" ? "active" : ""}" data-home-filter="all">All</button>
                <button type="button" class="seg-btn ${statusFilter === "published" ? "active" : ""}" data-home-filter="published">Published</button>
                <button type="button" class="seg-btn ${statusFilter === "draft" ? "active" : ""}" data-home-filter="draft">Drafts</button>
              </div>
            </div>

            ${bundleMode ? `
              <div class="home-course-bar">
                <div class="row-between wrap gap-8">
                  <strong style="font-size:12.5px;">Bundle Course Pack &middot; ${selectedForBundle.size} published session(s) selected</strong>
                  <span class="muted" style="font-size:11.5px;">Only finalized (Published) sessions can be bundled.</span>
                </div>
                <div class="form-grid">
                  <input id="homeBundleTitle" type="text" class="input input-sm" value="${esc(bundleTitle)}" placeholder="Course Pack title (e.g. Cardiology Unit 1)" />
                  <input id="homeBundleDesc" type="text" class="input input-sm" value="${esc(bundleDesc)}" placeholder="Optional short description" />
                </div>
                <div class="row-between wrap gap-8">
                  <div class="row gap-10 wrap">
                    <label class="row gap-6 muted" style="font-size:12px;">
                      <span>Platform</span>
                      <select id="homeBundlePlatform" class="select select-h30">
                        <option value="desktop" ${bundlePlatform === "desktop" ? "selected" : ""}>Desktop</option>
                        <option value="android" ${bundlePlatform === "android" ? "selected" : ""}>Android</option>
                      </select>
                    </label>
                    <label class="check-label" style="font-size:12px;">
                      <input type="checkbox" id="homeBundleLayout" ${bundleIncludeLayout ? "checked" : ""} /> Include global layout
                    </label>
                  </div>
                  <button type="button" id="homeBundleExportBtn" class="btn btn-xs btn-primary" ${selectedForBundle.size === 0 || bundling ? "disabled" : ""}>
                    ${bundling ? "Exporting..." : `Export Course Pack (${selectedForBundle.size})`}
                  </button>
                </div>
              </div>
            ` : ""}

            <div class="home-session-list">
              ${loading && allSessions.length === 0 ? `
                <div class="home-lib-empty"><span class="muted">Loading your Study Library...</span></div>
              ` : filtered.length === 0 ? `
                <div class="home-lib-empty">
                  <strong style="font-size:14px;">${allSessions.length === 0 ? "Your Study Library is empty" : "No matching sessions"}</strong>
                  <span class="muted" style="font-size:12.5px;max-width:360px;">
                    ${allSessions.length === 0
                      ? "Create a new study session or import a .mbypkg archive to get started."
                      : "Try clearing your search or status filter."}
                  </span>
                  ${allSessions.length === 0 ? `
                    <div class="row gap-8 mt-4">
                      <button type="button" id="homeEmptyCreateBtn" class="btn btn-h30 btn-primary">+ Create New Session</button>
                      <button type="button" id="homeEmptyImportBtn" class="btn btn-h30 btn-ghost">Import .mbypkg</button>
                    </div>
                  ` : ""}
                </div>
              ` : filtered.map((s) => {
                const status = String(s.status || "Draft");
                const statusLower = status.toLowerCase();
                const isPublished = statusLower === "published";
                const isDamaged = statusLower === "damaged";
                const isSelected = selectedForBundle.has(s.id);
                const isActive = appState.activeSessionId === s.id;
                const pillClass = isPublished ? "pill-ok" : (isDamaged ? "pill-warn" : "");
                return `
                  <article class="home-session-row ${isActive ? "is-active-session" : ""} ${isSelected ? "is-selected" : ""}" data-session-id="${esc(s.id)}">
                    <div class="home-session-main">
                      ${bundleMode ? `
                        <input type="checkbox" style="margin-top:4px;" data-bundle-check="${esc(s.id)}" ${isSelected ? "checked" : ""} ${!isPublished ? "disabled title=\"Finalize before bundling\"" : ""} />
                      ` : ""}
                      <div class="home-session-info">
                        <div class="home-session-title-row">
                          <span class="home-session-title" title="${esc(s.title || s.id)}">${esc(s.title || s.id)}</span>
                          <span class="pill ${pillClass}">${esc(status)}</span>
                          ${isActive ? `<span class="pill pill-accent">Open</span>` : ""}
                        </div>
                        <div class="home-session-meta">
                          <span>${Number(s.articleCount || 0)} article(s)</span>
                          <span>&middot;</span>
                          <span>${Number(s.questionCount || 0)} question(s)</span>
                          ${s.updatedAtUtc ? `<span>&middot;</span><span>Updated ${esc(formatShortUpdated(s.updatedAtUtc))}</span>` : ""}
                        </div>
                        ${s.description ? `<div class="muted" style="font-size:11.8px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(s.description)}</div>` : ""}
                      </div>
                    </div>
                    <div class="home-session-actions">
                      <button type="button" class="btn btn-xs btn-primary" data-sess-study="${esc(s.id)}" ${!isPublished ? "disabled title=\"Finalize this session before opening in Study Reader\"" : ""}>Study</button>
                      <button type="button" class="btn btn-xs btn-ghost" data-sess-edit="${esc(s.id)}" ${isDamaged ? "disabled" : ""}>Edit</button>
                      <button type="button" class="btn btn-xs btn-ghost" data-sess-ai="${esc(s.id)}" title="Checkout disposable AI Workbench folder" ${isDamaged ? "disabled" : ""}>AI</button>
                      <button type="button" class="btn btn-xs btn-ghost" data-sess-rename="${esc(s.id)}" title="Rename session">&#9998;</button>
                      <button type="button" class="btn btn-xs btn-danger-ghost" data-sess-delete="${esc(s.id)}" title="Delete session">&times;</button>
                    </div>
                  </article>
                `;
              }).join("")}
            </div>
          </section>

          <!-- Right Pane: Compact Action Button Stack -->
          <aside class="home-actions-pane" aria-label="Quick Actions">
            <button type="button" id="homeActCreate" class="home-action-btn is-primary">
              <span class="home-action-icon" data-icon="ui/create"></span>
              <span class="home-action-copy">
                <span class="home-action-title">+ Create New Session</span>
                <span class="home-action-sub">Start a study session from scratch, a preset, or PDFs.</span>
              </span>
            </button>

            <button type="button" id="homeActAnalytics" class="home-action-btn">
              <span class="home-action-icon" data-icon="ui/analytics"></span>
              <span class="home-action-copy">
                <span class="home-action-title">
                  <span>Analytics &amp; Review</span>
                  ${dueCount > 0 ? `<span class="pill pill-accent">${dueCount} due</span>` : ""}
                </span>
                <span class="home-action-sub">Daily queue, leech diagnostics, exam cram &amp; mobile sync.</span>
              </span>
            </button>

            <button type="button" id="homeActMedia" class="home-action-btn">
              <span class="home-action-icon" data-icon="ui/image"></span>
              <span class="home-action-copy">
                <span class="home-action-title">Media Library</span>
                <span class="home-action-sub">Upload PDFs &amp; images to the deduplicated Vault.</span>
              </span>
            </button>

            <button type="button" id="homeActLayout" class="home-action-btn accent-blue">
              <span class="home-action-icon" data-icon="ui/layout-editor"></span>
              <span class="home-action-copy">
                <span class="home-action-title">Layout Editor</span>
                <span class="home-action-sub">Customize typography, spacing &amp; card themes across 19 specs.</span>
              </span>
            </button>

            <button type="button" id="homeActViewer" class="home-action-btn accent-blue">
              <span class="home-action-icon" data-icon="ui/viewer"></span>
              <span class="home-action-copy">
                <span class="home-action-title">Open External File in Reader</span>
                <span class="home-action-sub">Launch a standalone .mbypkg archive or WebApp folder.</span>
              </span>
            </button>
          </aside>
        </div>
      </div>
    `;

    hydrateIcons(containerEl);
    bindEvents(allSessions);
  };

  const openImportModal = () => {
    openPackageImportModal({
      onImported: () => refreshSessions(),
      onOpenSessionForEdit: (id) => onOpenSessionForEdit?.(id),
      onStudySession: (id) => onStudySession?.(id)
    });
  };

  const bindEvents = (allSessions) => {
    const byId = new Map(allSessions.map((s) => [s.id, s]));

    containerEl.querySelector("#homeDueReviewBtn")?.addEventListener("click", () => onOpenReviewDeck?.());
    containerEl.querySelector("#homeImportPkgBtn")?.addEventListener("click", openImportModal);
    containerEl.querySelector("#homeEmptyImportBtn")?.addEventListener("click", openImportModal);
    containerEl.querySelector("#homeEmptyCreateBtn")?.addEventListener("click", () => onCreateNew?.());

    containerEl.querySelector("#homeToggleBundleBtn")?.addEventListener("click", () => {
      bundleMode = !bundleMode;
      if (!bundleMode) selectedForBundle.clear();
      render();
    });

    const searchEl = containerEl.querySelector("#homeSearchInput");
    searchEl?.addEventListener("input", (e) => {
      const pos = e.target.selectionStart;
      searchQuery = e.target.value;
      render();
      const nextInput = containerEl.querySelector("#homeSearchInput");
      if (nextInput) {
        nextInput.focus();
        if (typeof pos === "number") nextInput.setSelectionRange(pos, pos);
      }
    });

    for (const fBtn of containerEl.querySelectorAll("[data-home-filter]")) {
      fBtn.addEventListener("click", () => {
        statusFilter = fBtn.dataset.homeFilter || "all";
        render();
      });
    }

    containerEl.querySelector("#homeBundleTitle")?.addEventListener("input", (e) => { bundleTitle = e.target.value; });
    containerEl.querySelector("#homeBundleDesc")?.addEventListener("input", (e) => { bundleDesc = e.target.value; });
    containerEl.querySelector("#homeBundlePlatform")?.addEventListener("change", (e) => { bundlePlatform = e.target.value; });
    containerEl.querySelector("#homeBundleLayout")?.addEventListener("change", (e) => { bundleIncludeLayout = e.target.checked; });
    containerEl.querySelector("#homeBundleExportBtn")?.addEventListener("click", () => void handleExportCoursePack());

    for (const cb of containerEl.querySelectorAll("[data-bundle-check]")) {
      cb.addEventListener("change", (e) => {
        const id = cb.dataset.bundleCheck;
        if (e.target.checked) selectedForBundle.add(id);
        else selectedForBundle.delete(id);
        render();
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-sess-study]")) {
      btn.addEventListener("click", () => onStudySession?.(btn.dataset.sessStudy));
    }
    for (const btn of containerEl.querySelectorAll("[data-sess-edit]")) {
      btn.addEventListener("click", () => onOpenSessionForEdit?.(btn.dataset.sessEdit));
    }
    for (const btn of containerEl.querySelectorAll("[data-sess-ai]")) {
      btn.addEventListener("click", () => {
        const s = byId.get(btn.dataset.sessAi);
        if (s) onCheckoutAiWorkbench?.(s.id, s.title);
      });
    }
    for (const btn of containerEl.querySelectorAll("[data-sess-rename]")) {
      btn.addEventListener("click", () => {
        const s = byId.get(btn.dataset.sessRename);
        if (s) void handleRenameSession(s);
      });
    }
    for (const btn of containerEl.querySelectorAll("[data-sess-delete]")) {
      btn.addEventListener("click", () => {
        const s = byId.get(btn.dataset.sessDelete);
        if (s) void handleDeleteSession(s);
      });
    }

    containerEl.querySelector("#homeActCreate")?.addEventListener("click", () => onCreateNew?.());
    containerEl.querySelector("#homeActAnalytics")?.addEventListener("click", () => onSelectWorkflow?.("analytics"));
    containerEl.querySelector("#homeActMedia")?.addEventListener("click", () => onSelectWorkflow?.("media-library"));
    containerEl.querySelector("#homeActLayout")?.addEventListener("click", () => onSelectWorkflow?.("layout-editor"));
    containerEl.querySelector("#homeActViewer")?.addEventListener("click", () => onSelectWorkflow?.("viewer"));
  };

  return {
    render,
    refreshSessions,
    onActivate: () => {
      active = true;
      void refreshSessions();
    },
    onDeactivate: () => {
      active = false;
    },
    onWorkspaceSwitched: (isActive = false) => {
      if (isActive) void refreshSessions();
    }
  };
}
