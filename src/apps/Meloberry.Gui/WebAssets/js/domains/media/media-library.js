import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, subscribe } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { formatBytes } from "../../core/utils.js";

export function createMediaLibraryController(containerEl, { onOpenPdfWorkbench } = {}) {
  let active = false;
  let loadingLibrary = false;
  let loadingHygiene = false;
  let busyKey = "";
  let kindFilter = "all";
  let searchQuery = "";
  let libraryData = null;
  let hygieneReport = null;
  let uploadTargetSessionId = "";
  let sessionsList = [];

  subscribe((_state, reason) => {
    if (!active) return;
    if (reason === "ws-switched" || reason === "boot-workspace" || reason === "dir-picked" || reason === "session-opened") {
      if (appState.activeSessionId) uploadTargetSessionId = appState.activeSessionId;
      void refreshHygiene();
    }
  });

  const refreshSessionsForUpload = async () => {
    try {
      const res = await rpc.call("session.list", { includeAll: true });
      sessionsList = Array.isArray(res?.sessions) ? res.sessions : [];
      if (!uploadTargetSessionId || !sessionsList.some((s) => s.id === uploadTargetSessionId)) {
        uploadTargetSessionId = (appState.activeSessionId && sessionsList.some((s) => s.id === appState.activeSessionId))
          ? appState.activeSessionId
          : (sessionsList[0]?.id || "");
      }
    } catch {
      sessionsList = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    }
  };

  const refreshLibrary = async () => {
    loadingLibrary = true;
    render();
    try {
      libraryData = await rpc.call("media.library.get", {
        mediaKind: kindFilter === "all" ? undefined : kindFilter,
        includeThumbnails: true,
        thumbnailSizePx: 240
      });
    } catch (err) {
      toast(err.message || "Failed to load Media Library.", "error");
    } finally {
      loadingLibrary = false;
      if (active) render();
    }
  };

  const refreshHygiene = async () => {
    const wsDir = appState.activeWorkspaceDir || "";
    if (!wsDir) {
      hygieneReport = null;
      if (active) render();
      return;
    }
    loadingHygiene = true;
    render();
    try {
      hygieneReport = await rpc.call("media.session.assets.scan", {
        workspaceDirectory: wsDir
      });
    } catch {
      hygieneReport = null;
    } finally {
      loadingHygiene = false;
      if (active) render();
    }
  };

  const refreshAll = async () => {
    await Promise.all([refreshSessionsForUpload(), refreshLibrary(), refreshHygiene()]);
  };

  const getFilteredAssets = () => {
    const items = Array.isArray(libraryData?.assets) ? libraryData.assets : [];
    const q = searchQuery.trim().toLowerCase();
    if (!q) return items;
    return items.filter((a) => {
      const sha = String(a.sha256 || "").toLowerCase();
      const kind = String(a.mediaKind || "").toLowerCase();
      const cacheKey = String(a.pdfCacheKey || "").toLowerCase();
      const names = (a.sessions || [])
        .map((s) => `${s.displayName || ""} ${s.assetAlias || ""} ${s.sessionTitle || ""} ${s.sessionId || ""}`)
        .join(" ")
        .toLowerCase();
      return sha.includes(q) || kind.includes(q) || cacheKey.includes(q) || names.includes(q);
    });
  };

  const render = () => {
    const uniqueCount = Number(libraryData?.uniqueAssetCount || 0);
    const totalLinks = Number(libraryData?.totalLinkCount || 0);
    const orphanCount = Number(libraryData?.orphanAssetCount || 0);
    const storedBytes = Number(libraryData?.storedBytes || 0);
    const savedBytes = Number(libraryData?.savedBytes || 0);
    const filtered = getFilteredAssets();
    const unusedAssets = Array.isArray(hygieneReport?.unusedAssets) ? hygieneReport.unusedAssets : [];

    containerEl.innerHTML = `
      <div class="media-lib-shell">
        <header class="step-hero row-between wrap gap-8">
          <div>
            <h1 class="step-hero-title">Media Library</h1>
            <p class="step-hero-sub">Inspect deduplicated Vault uploads, optimize large images, and tidy unused session assets.</p>
          </div>
          <div class="row gap-8 wrap">
            ${sessionsList.length > 0 ? `
              <select id="ml-upload-session" class="select select-h30" style="max-width:210px;" title="Session to link uploaded Vault files to" aria-label="Target session for upload">
                ${sessionsList.map((s) => `<option value="${esc(s.id)}" ${s.id === uploadTargetSessionId ? "selected" : ""}>Link to: ${esc(s.title || s.id)}</option>`).join("")}
              </select>
            ` : ""}
            <button type="button" class="btn btn-h30 btn-primary" id="ml-upload-vault" ${busyKey === "upload" || sessionsList.length === 0 ? "disabled" : ""} title="${sessionsList.length === 0 ? "Create a study session first so uploaded files can be linked" : "Upload PDF, image, or Markdown into the deduplicated Vault"}">
              <span class="icon-slot" data-icon="ui/plus"></span>
              <span>${busyKey === "upload" ? "Uploading..." : "Upload to Vault"}</span>
            </button>
            <button type="button" class="btn btn-h30 btn-ghost" id="ml-refresh" ${loadingLibrary ? "disabled" : ""}>
              <span class="icon-slot" data-icon="ui/refresh"></span>
              <span>Refresh</span>
            </button>
            <button type="button" class="btn btn-h30 btn-ghost" id="ml-cleanup-orphans" ${busyKey === "cleanup" ? "disabled" : ""}>
              <span>${busyKey === "cleanup" ? "Cleaning..." : `Clean Up Orphans${orphanCount > 0 ? ` (${orphanCount})` : ""}`}</span>
            </button>
          </div>
        </header>

        <section class="media-lib-stats">
          <div class="media-stat-card">
            <span class="media-stat-label">Unique Vault Assets</span>
            <strong class="media-stat-val">${uniqueCount}</strong>
            <span class="muted" style="font-size:11.5px;">${totalLinks} session link(s)</span>
          </div>
          <div class="media-stat-card">
            <span class="media-stat-label">Stored on Disk</span>
            <strong class="media-stat-val">${esc(formatBytes(storedBytes) || "0 B")}</strong>
            <span class="muted" style="font-size:11.5px;">Content-addressed SHA-256</span>
          </div>
          <div class="media-stat-card media-stat-accent">
            <span class="media-stat-label">Deduplication Saved</span>
            <strong class="media-stat-val">${esc(formatBytes(savedBytes) || "0 B")}</strong>
            <span class="muted" style="font-size:11.5px;">Shared across sessions</span>
          </div>
          <div class="media-stat-card">
            <span class="media-stat-label">Orphaned Files</span>
            <strong class="media-stat-val">${orphanCount}</strong>
            <span class="muted" style="font-size:11.5px;">Unreferenced in Vault</span>
          </div>
        </section>

        <section class="card" style="display:flex;flex-direction:column;gap:10px;">
          <div class="row-between wrap gap-8">
            <div class="segmented segmented-inline" id="ml-kind-tabs">
              ${[
                ["all", "All"],
                ["image", "Images"],
                ["pdf", "PDFs"],
                ["markdown", "Markdown"]
              ].map(([val, label]) => `
                <button type="button" class="seg-btn ${kindFilter === val ? "active" : ""}" data-ml-kind="${val}">${label}</button>
              `).join("")}
            </div>
            <input type="text" id="ml-search" class="input input-sm" style="max-width:260px;" value="${esc(searchQuery)}" placeholder="Filter by filename, session, or hash..." />
          </div>

          ${loadingLibrary ? `
            <div class="muted" style="padding:18px;text-align:center;">Loading Vault assets...</div>
          ` : filtered.length === 0 ? `
            <div class="readiness-empty-state">No media assets match this filter yet. Upload PDFs or images into a study session to see them here.</div>
          ` : `
            <div class="media-lib-grid">
              ${filtered.map((a) => {
                const isImage = String(a.mediaKind || "").toLowerCase() === "image";
                const isPdf = String(a.mediaKind || "").toLowerCase() === "pdf";
                const primaryName = a.sessions?.[0]?.displayName || `${String(a.sha256 || "").slice(0, 12)}${a.extension || ""}`;
                const sessions = Array.isArray(a.sessions) ? a.sessions : [];
                const isBusy = busyKey === a.sha256;
                return `
                  <article class="media-asset-card">
                    <div class="media-asset-thumb">
                      ${isImage && a.thumbnailUrl
                        ? `<img src="${esc(a.thumbnailUrl)}" alt="${esc(primaryName)}" loading="lazy" />`
                        : `<div class="media-asset-placeholder">${isPdf ? "PDF" : esc(String(a.extension || a.mediaKind || "FILE").toUpperCase())}</div>`}
                      <span class="media-kind-badge">${esc(a.mediaKind || "file")}</span>
                      ${a.pdfCacheKey ? `<span class="media-cache-badge" title="Cached PDF index: ${esc(a.pdfCacheKey)}">Indexed</span>` : ""}
                    </div>
                    <div class="media-asset-meta">
                      <strong class="media-asset-title" title="${esc(primaryName)}">${esc(primaryName)}</strong>
                      <div class="muted" style="font-size:11.5px;">
                        ${esc(formatBytes(a.byteLength) || "0 B")} &middot; ${sessions.length} session(s) &middot; <code>${esc(String(a.sha256 || "").slice(0, 8))}</code>
                      </div>
                      ${sessions.length > 0 ? `
                        <div class="media-session-pills">
                          ${sessions.slice(0, 3).map((s) => `<span class="pill" title="${esc(s.sessionId)}">${esc(s.sessionTitle || s.sessionId)}</span>`).join("")}
                          ${sessions.length > 3 ? `<span class="pill">+${sessions.length - 3}</span>` : ""}
                        </div>
                      ` : `<div class="muted" style="font-size:11px;">Orphaned (0 sessions)</div>`}
                    </div>
                    <div class="media-asset-actions">
                      ${isPdf && a.fileExistsOnDisk ? `
                        <button type="button" class="btn btn-xs btn-primary" data-ml-pdf-wb="${esc(a.vaultFilePath)}" title="Open this PDF in the full-page PDF Workbench">
                          Open in PDF Workbench
                        </button>
                      ` : ""}
                      ${isImage && a.fileExistsOnDisk ? `
                        <button type="button" class="btn btn-xs btn-ghost" data-ml-opt="${esc(a.sha256)}" ${isBusy ? "disabled" : ""} title="Downscale large images (&gt;1920px) and compress">
                          ${isBusy ? "Working..." : "Optimize"}
                        </button>
                      ` : ""}
                      ${a.fileExistsOnDisk ? `
                        <button type="button" class="btn btn-xs btn-ghost" data-ml-open="${esc(a.vaultFilePath)}" title="Reveal file in Explorer">Open</button>
                      ` : ""}
                      <button type="button" class="btn btn-xs btn-danger-ghost" data-ml-del="${esc(a.sha256)}" ${isBusy ? "disabled" : ""} title="Delete from Vault">Remove</button>
                    </div>
                  </article>
                `;
              }).join("")}
            </div>
          `}
        </section>

        <section class="card" style="display:flex;flex-direction:column;gap:10px;">
          <div class="row-between wrap gap-8">
            <div>
              <h3 style="margin:0;font-size:14.5px;">Active Session Asset Hygiene</h3>
              <p class="muted" style="margin:2px 0 0;font-size:12px;">
                ${appState.activeWorkspaceDir
                  ? `Scanning <code>${esc(appState.activeWorkspaceDir)}</code> for unreferenced files inside <code>assets/</code>.`
                  : "Open or activate a study session to scan for unused assets."}
              </p>
            </div>
            ${unusedAssets.length > 0 ? `
              <button type="button" class="btn btn-h30 btn-danger-ghost" id="ml-prune-all-unused" ${busyKey === "prune-all" ? "disabled" : ""}>
                ${busyKey === "prune-all" ? "Pruning..." : `Prune ${unusedAssets.length} Unused (${esc(formatBytes(hygieneReport.unusedAssetBytes) || "0 B")})`}
              </button>
            ` : ""}
          </div>

          ${!appState.activeWorkspaceDir ? "" : loadingHygiene ? `
            <div class="muted" style="font-size:12px;">Scanning active session assets...</div>
          ` : hygieneReport ? `
            <div class="row gap-8 wrap" style="font-size:12px;">
              <span class="pill">Total: ${hygieneReport.totalAssetFileCount}</span>
              <span class="pill pill-ok">Referenced: ${hygieneReport.referencedAssetCount}</span>
              <span class="pill ${unusedAssets.length > 0 ? "pill-warn" : ""}">Unused: ${unusedAssets.length}</span>
            </div>
            ${unusedAssets.length === 0 ? `
              <div class="muted" style="font-size:12.5px;">All assets in this session are actively referenced by your draft or published slides.</div>
            ` : `
              <div class="media-unused-list">
                ${unusedAssets.map((u) => `
                  <div class="media-unused-row">
                    <div class="row gap-8" style="min-width:0;flex:1 1 auto;">
                      ${u.previewUrl ? `<img class="media-unused-thumb" src="${esc(u.previewUrl)}" alt="${esc(u.relativePath)}" />` : ""}
                      <div style="min-width:0;">
                        <div style="font-family:var(--font-mono);font-size:12px;word-break:break-all;">${esc(u.relativePath)}</div>
                        <div class="muted" style="font-size:11px;">
                          ${esc(formatBytes(u.byteLength) || "0 B")}${u.companionPaths?.length ? ` &middot; +${u.companionPaths.length} companion sidecar(s)` : ""}
                        </div>
                      </div>
                    </div>
                    <button type="button" class="btn btn-xs btn-danger-ghost" data-ml-prune-one="${esc(u.relativePath)}" ${busyKey === u.relativePath ? "disabled" : ""}>
                      ${busyKey === u.relativePath ? "Pruning..." : "Delete"}
                    </button>
                  </div>
                `).join("")}
              </div>
            `}
          ` : ""}
        </section>
      </div>
    `;

    hydrateIcons(containerEl);

    containerEl.querySelector("#ml-upload-session")?.addEventListener("change", (e) => {
      uploadTargetSessionId = e.target.value || "";
    });

    containerEl.querySelector("#ml-upload-vault")?.addEventListener("click", async () => {
      const targetId = uploadTargetSessionId || appState.activeSessionId || sessionsList[0]?.id || "";
      if (!targetId) {
        toast("Create a study session first before uploading to the Vault.", "warn");
        return;
      }
      try {
        const picked = await rpc.call("shell.dialog.openFile", {
          title: "Upload File to Meloberry Media Vault",
          filter: "Supported Media (*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md)|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md|All Files (*.*)|*.*"
        });
        if (!picked?.path) return;
        busyKey = "upload";
        render();
        const res = await rpc.call("session.upload", {
          sessionId: targetId,
          sourceFilePath: picked.path,
          role: "source"
        });
        toast(
          res?.wasDeduplicated
            ? `Linked existing Vault asset (${res.assetAlias || res.displayName || "deduplicated"}).`
            : `Uploaded '${res?.displayName || picked.path.split(/[\\/]/).pop()}' to Media Vault.`,
          "ok"
        );
        await refreshLibrary();
      } catch (err) {
        toast(err?.message || "Vault upload failed.", "error");
      } finally {
        busyKey = "";
        if (active) render();
      }
    });

    containerEl.querySelector("#ml-refresh")?.addEventListener("click", () => {
      void refreshAll();
    });

    containerEl.querySelector("#ml-cleanup-orphans")?.addEventListener("click", async () => {
      busyKey = "cleanup";
      render();
      try {
        const res = await rpc.call("media.vault.cleanup");
        toast(`Cleaned ${res?.removedAssetCount ?? 0} orphaned file(s) (${formatBytes(res?.reclaimedBytes || 0) || "0 B"} freed).`, "ok");
        await refreshLibrary();
      } catch (err) {
        toast(err.message, "error");
      } finally {
        busyKey = "";
        if (active) render();
      }
    });

    for (const tab of containerEl.querySelectorAll("[data-ml-kind]")) {
      tab.addEventListener("click", () => {
        kindFilter = tab.dataset.mlKind || "all";
        void refreshLibrary();
      });
    }

    containerEl.querySelector("#ml-search")?.addEventListener("input", (e) => {
      searchQuery = e.target.value || "";
      render();
      const input = containerEl.querySelector("#ml-search");
      if (input) {
        input.focus();
        input.setSelectionRange(searchQuery.length, searchQuery.length);
      }
    });

    for (const btn of containerEl.querySelectorAll("[data-ml-pdf-wb]")) {
      btn.addEventListener("click", () => {
        const pdfPath = btn.dataset.mlPdfWb;
        if (!pdfPath) return;
        const opener = onOpenPdfWorkbench || appState.openPdfWorkbench;
        opener?.({
          returnView: "media-library",
          pdfPath
        });
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-ml-opt]")) {
      btn.addEventListener("click", async () => {
        const sha = btn.dataset.mlOpt;
        if (!sha) return;
        busyKey = sha;
        render();
        try {
          const res = await rpc.call("media.asset.optimize", {
            sha256: sha,
            maxDimensionPx: 1920,
            jpegQuality: 85,
            convertOpaquePngToJpeg: false
          });
          if (res?.modified) {
            toast(`Optimized: saved ${formatBytes(res.savedBytes) || `${res.savedBytes} B`} (${res.optimizedWidth}x${res.optimizedHeight}).`, "ok");
            await refreshLibrary();
          } else {
            toast(res?.message || "Image is already optimal.", "info");
          }
        } catch (err) {
          toast(err.message, "error");
        } finally {
          busyKey = "";
          if (active) render();
        }
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-ml-open]")) {
      btn.addEventListener("click", async () => {
        const p = btn.dataset.mlOpen;
        if (!p) return;
        try {
          await rpc.call("shell.openPath", { path: p });
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-ml-del]")) {
      btn.addEventListener("click", async () => {
        const sha = btn.dataset.mlDel;
        if (!sha) return;
        busyKey = sha;
        render();
        try {
          await rpc.call("media.asset.delete", { sha256: sha });
          toast("Removed asset from Vault.", "ok");
          await refreshLibrary();
        } catch (err) {
          toast(err.message, "error");
        } finally {
          busyKey = "";
          if (active) render();
        }
      });
    }

    containerEl.querySelector("#ml-prune-all-unused")?.addEventListener("click", async () => {
      busyKey = "prune-all";
      render();
      try {
        const res = await rpc.call("media.session.assets.prune", {
          workspaceDirectory: appState.activeWorkspaceDir,
          pruneVaultOrphans: true
        });
        toast(`Pruned ${res?.removedFileCount ?? 0} unused file(s) (${formatBytes(res?.reclaimedBytes || 0) || "0 B"} freed).`, "ok");
        await refreshAll();
      } catch (err) {
        toast(err.message, "error");
      } finally {
        busyKey = "";
        if (active) render();
      }
    });

    for (const btn of containerEl.querySelectorAll("[data-ml-prune-one]")) {
      btn.addEventListener("click", async () => {
        const rel = btn.dataset.mlPruneOne;
        if (!rel) return;
        busyKey = rel;
        render();
        try {
          const res = await rpc.call("media.session.assets.prune", {
            workspaceDirectory: appState.activeWorkspaceDir,
            relativePaths: [rel],
            pruneVaultOrphans: true
          });
          toast(`Deleted ${res?.removedFileCount ?? 1} file(s).`, "ok");
          await refreshAll();
        } catch (err) {
          toast(err.message, "error");
        } finally {
          busyKey = "";
          if (active) render();
        }
      });
    }
  };

  return {
    render,
    onActivate: () => {
      active = true;
      void refreshAll();
    },
    onDeactivate: () => {
      active = false;
    },
    onEscape: () => false
  };
}
