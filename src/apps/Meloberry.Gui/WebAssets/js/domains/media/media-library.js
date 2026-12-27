import { rpc, toast, esc } from "../../core/rpc.js";
import { appState } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { formatBytes } from "../../core/utils.js";
import { openConfirmModal, closeDynamicOverlayById } from "../../core/modal.js";

function openAssetUsageModal(asset) {
  closeDynamicOverlayById("mediaUsageModalOverlay");

  const overlay = document.createElement("div");
  overlay.id = "mediaUsageModalOverlay";
  overlay.className = "modal-backdrop";

  let closed = false;
  const close = () => {
    if (closed) return;
    closed = true;
    window.removeEventListener("keydown", onKey, true);
    overlay.remove();
  };
  const onKey = (e) => {
    if (e.key === "Escape") {
      e.preventDefault();
      e.stopImmediatePropagation();
      close();
    }
  };
  overlay._closeModal = close;
  window.addEventListener("keydown", onKey, true);

  const sessions = Array.isArray(asset?.sessions) ? asset.sessions : [];
  const uniqueNames = [];
  const seen = new Set();
  for (const s of sessions) {
    const label = String(s.sessionTitle || s.sessionId || "").trim();
    if (!label) continue;
    const key = label.toLowerCase();
    if (!seen.has(key)) {
      seen.add(key);
      uniqueNames.push(label);
    }
  }

  overlay.innerHTML = `
    <div class="modal-card" style="max-width:420px;">
      <div class="modal-head">
        <h3>Used In Sessions</h3>
        <button type="button" class="btn btn-xs btn-ghost" id="mlUsageClose">Close</button>
      </div>
      <div class="modal-body" style="gap:8px;">
        ${uniqueNames.length === 0
          ? `<p class="muted" style="margin:0;">Not linked to any session yet.</p>`
          : `<ul class="ml-usage-list">
              ${uniqueNames.map((name) => `<li class="ml-usage-item">${esc(name)}</li>`).join("")}
            </ul>`
        }
      </div>
      <div class="modal-foot">
        <button type="button" class="btn btn-h30 btn-primary" id="mlUsageDone">Done</button>
      </div>
    </div>
  `;

  document.body.appendChild(overlay);
  overlay.addEventListener("click", (e) => { if (e.target === overlay) close(); });
  overlay.querySelector("#mlUsageClose")?.addEventListener("click", close);
  overlay.querySelector("#mlUsageDone")?.addEventListener("click", close);
}

function getDocIconName(asset) {
  const kind = String(asset?.mediaKind || "").toLowerCase();
  const ext = String(asset?.extension || "").toLowerCase();
  if (kind === "pdf" || ext === ".pdf") return "ui/pdf-file";
  if (kind === "markdown" || ext === ".md" || ext === ".markdown") return "ui/markdown-file";
  return "ui/file";
}

function getAssetDisplayName(asset) {
  return asset?.sessions?.[0]?.displayName
    || String(asset?.vaultFilePath || "").split(/[\\/]/).pop()
    || `${String(asset?.sha256 || "").slice(0, 12)}${asset?.extension || ""}`;
}

export function createMediaLibraryController(containerEl, { onOpenPdfWorkbench } = {}) {
  let active = false;
  let loadingLibrary = false;
  let busyKey = "";
  let kindFilter = "all";
  let searchQuery = "";
  let libraryData = null;
  let openMenuSha = "";
  let refreshSeq = 0;

  const refreshLibrary = async () => {
    const seq = ++refreshSeq;
    loadingLibrary = true;
    if (active && !libraryData) render();
    try {
      const res = await rpc.call("media.library.get", {
        mediaKind: kindFilter === "all" ? undefined : kindFilter,
        includeThumbnails: true,
        thumbnailSizePx: 320
      });
      if (seq !== refreshSeq) return;
      libraryData = res;
    } catch (err) {
      if (seq !== refreshSeq) return;
      toast(err.message || "Failed to load Media Library.", "error");
    } finally {
      if (seq === refreshSeq) {
        loadingLibrary = false;
        if (active) render();
      }
    }
  };

  const getFilteredAssets = () => {
    const items = Array.isArray(libraryData?.assets) ? libraryData.assets : [];
    const q = searchQuery.trim().toLowerCase();
    if (!q) return items;
    return items.filter((a) => {
      const names = (a.sessions || [])
        .map((s) => `${s.displayName || ""} ${s.assetAlias || ""} ${s.sessionTitle || ""}`)
        .join(" ")
        .toLowerCase();
      const fileName = String(a.vaultFilePath || "").split(/[\\/]/).pop()?.toLowerCase() || "";
      return names.includes(q) || fileName.includes(q);
    });
  };

  const renderCard = (a) => {
    const isImage = String(a.mediaKind || "").toLowerCase() === "image";
    const isPdf = String(a.mediaKind || "").toLowerCase() === "pdf";
    const displayName = getAssetDisplayName(a);
    const isMenuOpen = openMenuSha === a.sha256;
    const isBusy = busyKey === a.sha256;
    const iconName = getDocIconName(a);

    return `
      <article class="ml-visual-card ${isImage ? "is-image" : "is-doc"} ${isMenuOpen ? "is-menu-open" : ""}" data-ml-card="${esc(a.sha256)}" tabindex="0" title="${esc(displayName)}">
        <div class="ml-visual-stage">
          ${isImage && a.thumbnailUrl
            ? `<img src="${esc(a.thumbnailUrl)}" alt="${esc(displayName)}" loading="lazy" />`
            : `<span class="ml-doc-icon icon-slot" data-icon="${esc(iconName)}"></span>`}
        </div>
        <div class="ml-card-menu-wrap">
          <button type="button" class="ml-card-dots-btn" data-ml-menu-toggle="${esc(a.sha256)}" aria-label="Asset actions" aria-expanded="${isMenuOpen}" ${isBusy ? "disabled" : ""}>
            <span class="icon-slot" data-icon="ui/more-vertical"></span>
          </button>
          <div class="dropdown-menu ml-card-menu ${isMenuOpen ? "" : "hidden"}" role="menu">
            ${isImage && a.fileExistsOnDisk ? `
              <button type="button" class="dropdown-item" data-ml-opt="${esc(a.sha256)}" ${isBusy ? "disabled" : ""}>
                <span>${isBusy ? "Optimizing..." : "Optimize"}</span>
              </button>
            ` : ""}
            ${isPdf && a.fileExistsOnDisk ? `
              <button type="button" class="dropdown-item" data-ml-pdf-wb="${esc(a.vaultFilePath)}">
                <span>Open in PDF Workbench</span>
              </button>
            ` : ""}
            ${a.fileExistsOnDisk ? `
              <button type="button" class="dropdown-item" data-ml-open="${esc(a.vaultFilePath)}">
                <span>Open</span>
              </button>
            ` : ""}
            <div class="menu-divider"></div>
            <button type="button" class="dropdown-item sess-item-danger" data-ml-del="${esc(a.sha256)}" ${isBusy ? "disabled" : ""}>
              <span>Remove</span>
            </button>
          </div>
        </div>
      </article>
    `;
  };

  const buildGalleryHtml = (filtered) => {
    const imageAssets = filtered.filter((a) => String(a.mediaKind || "").toLowerCase() === "image");
    const docAssets = filtered.filter((a) => String(a.mediaKind || "").toLowerCase() !== "image");

    if (loadingLibrary && !libraryData) {
      return `<div class="muted" style="padding:24px;text-align:center;">Loading Vault assets...</div>`;
    }
    if (filtered.length === 0) {
      return `<div class="readiness-empty-state">No media assets match this filter yet. Click Upload to Vault to add images, PDFs, or Markdown files.</div>`;
    }
    if (kindFilter === "all") {
      return `
        ${imageAssets.length > 0 ? `
          <div class="ml-gallery-section">
            <h3 class="ml-section-heading">Images <span class="muted ml-tabular">(${imageAssets.length})</span></h3>
            <div class="ml-visual-grid">${imageAssets.map(renderCard).join("")}</div>
          </div>
        ` : ""}
        ${docAssets.length > 0 ? `
          <div class="ml-gallery-section">
            <h3 class="ml-section-heading">Documents &amp; Files <span class="muted ml-tabular">(${docAssets.length})</span></h3>
            <div class="ml-visual-grid">${docAssets.map(renderCard).join("")}</div>
          </div>
        ` : ""}
      `;
    }
    return `<div class="ml-visual-grid">${filtered.map(renderCard).join("")}</div>`;
  };

  const renderGalleryOnly = () => {
    const galleryEl = containerEl.querySelector(".ml-gallery-body");
    if (!galleryEl) return;
    const filtered = getFilteredAssets();
    const bySha = new Map(filtered.map((a) => [a.sha256, a]));
    galleryEl.innerHTML = buildGalleryHtml(filtered);
    hydrateIcons(galleryEl);
    bindGalleryEvents(galleryEl, bySha);
  };

  const bindGalleryEvents = (galleryEl, bySha) => {
    for (const card of galleryEl.querySelectorAll("[data-ml-card]")) {
      card.addEventListener("click", (e) => {
        if (e.target.closest(".ml-card-menu-wrap")) return;
        const asset = bySha.get(card.dataset.mlCard);
        if (asset) openAssetUsageModal(asset);
      });
      card.addEventListener("keydown", (e) => {
        if (e.key === "Enter" || e.key === " ") {
          if (e.target.closest(".ml-card-menu-wrap")) return;
          e.preventDefault();
          const asset = bySha.get(card.dataset.mlCard);
          if (asset) openAssetUsageModal(asset);
        }
      });
    }

    for (const btn of galleryEl.querySelectorAll("[data-ml-menu-toggle]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        const sha = btn.dataset.mlMenuToggle;
        openMenuSha = openMenuSha === sha ? "" : sha;
        renderGalleryOnly();
      });
    }

    for (const btn of galleryEl.querySelectorAll("[data-ml-pdf-wb]")) {
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        const pdfPath = btn.dataset.mlPdfWb;
        openMenuSha = "";
        if (!pdfPath) return;
        const opener = onOpenPdfWorkbench || appState.openPdfWorkbench;
        opener?.({ returnView: "media-library", pdfPath });
      });
    }

    for (const btn of galleryEl.querySelectorAll("[data-ml-opt]")) {
      btn.addEventListener("click", async (e) => {
        e.stopPropagation();
        const sha = btn.dataset.mlOpt;
        openMenuSha = "";
        if (!sha) return;
        busyKey = sha;
        renderGalleryOnly();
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

    for (const btn of galleryEl.querySelectorAll("[data-ml-open]")) {
      btn.addEventListener("click", async (e) => {
        e.stopPropagation();
        const p = btn.dataset.mlOpen;
        openMenuSha = "";
        renderGalleryOnly();
        if (!p) return;
        try {
          await rpc.call("shell.openFile", { path: p });
        } catch (err) {
          toast(err?.message || "Could not open file.", "error");
        }
      });
    }

    for (const btn of galleryEl.querySelectorAll("[data-ml-del]")) {
      btn.addEventListener("click", async (e) => {
        e.stopPropagation();
        const sha = btn.dataset.mlDel;
        openMenuSha = "";
        if (!sha) return;
        const asset = bySha.get(sha);
        const name = asset ? getAssetDisplayName(asset) : sha.slice(0, 12);
        const refCount = Number(asset?.referenceCount || 0);
        const confirmed = await openConfirmModal({
          title: "Remove Asset from Vault",
          message: `Permanently delete "${name}" from the Media Vault?`,
          detail: refCount > 0
            ? `This asset is currently referenced by ${refCount} session link${refCount === 1 ? "" : "s"}. Deleting it cannot be undone.`
            : "This permanently removes the file from disk and cannot be undone.",
          confirmLabel: "Remove",
          danger: true
        });
        if (!confirmed) {
          renderGalleryOnly();
          return;
        }
        busyKey = sha;
        renderGalleryOnly();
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
  };

  const render = () => {
    const uniqueCount = Number(libraryData?.uniqueAssetCount || 0);
    const orphanCount = Number(libraryData?.orphanAssetCount || 0);
    const storedBytes = Number(libraryData?.storedBytes || 0);
    const vaultDir = libraryData?.vaultDirectory || appState.hostInfo?.uploadsDirectory || "";
    const filtered = getFilteredAssets();
    const bySha = new Map(filtered.map((a) => [a.sha256, a]));
    const galleryHtml = buildGalleryHtml(filtered);

    containerEl.innerHTML = `
      <div class="media-lib-shell">
        <header class="ml-header-row">
          <div class="step-hero" style="padding:0;">
            <h1 class="step-hero-title">Media Library</h1>
            <p class="step-hero-sub">Browse, optimize, and manage visual assets and source documents stored in your Vault.</p>
          </div>
          <div class="row gap-8 wrap">
            <button type="button" class="btn btn-h30 btn-primary" id="ml-upload-vault" ${busyKey === "upload" ? "disabled" : ""}>
              <span class="icon-slot" data-icon="ui/plus"></span>
              <span>${busyKey === "upload" ? "Uploading..." : "Upload to Vault"}</span>
            </button>
            <button type="button" class="btn btn-h30 btn-ghost" id="ml-open-explorer" ${!vaultDir ? "disabled" : ""}>
              <span class="icon-slot" data-icon="ui/folder-open"></span>
              <span>Open in file explorer</span>
            </button>
            <button type="button" class="btn btn-h30 btn-ghost" id="ml-cleanup-orphans" ${busyKey === "cleanup" ? "disabled" : ""}>
              <span>${busyKey === "cleanup" ? "Cleaning..." : `Clean Up Orphans${orphanCount > 0 ? ` (${orphanCount})` : ""}`}</span>
            </button>
          </div>
        </header>

        <div class="ml-inline-stats ml-tabular">
          <span><strong>${uniqueCount}</strong> Unique Vault Assets</span>
          <span class="ml-stat-sep">&middot;</span>
          <span><strong>${esc(formatBytes(storedBytes) || "0 B")}</strong> Stored on Disk</span>
          <span class="ml-stat-sep">&middot;</span>
          <span><strong>${orphanCount}</strong> Orphaned Files</span>
        </div>

        <div class="ml-filter-bar">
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
          <input type="search" id="ml-search" class="input input-sm" style="max-width:280px;" value="${esc(searchQuery)}" placeholder="Filter by filename or session..." />
        </div>

        <div class="ml-gallery-body">
          ${galleryHtml}
        </div>
      </div>
    `;

    hydrateIcons(containerEl);

    containerEl.querySelector("#ml-upload-vault")?.addEventListener("click", async () => {
      try {
        const picked = await rpc.call("shell.dialog.openFile", {
          title: "Upload File to Media Vault",
          filter: "Supported Media (*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md)|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.svg;*.md|All Files (*.*)|*.*"
        });
        if (!picked?.path) return;
        busyKey = "upload";
        render();
        await rpc.call("media.library.upload", { filePath: picked.path });
        const name = picked.path.split(/[\\/]/).pop() || "file";
        toast(`Uploaded '${name}' to Media Vault.`, "ok");
        await refreshLibrary();
      } catch (err) {
        toast(err?.message || "Vault upload failed.", "error");
      } finally {
        busyKey = "";
        if (active) render();
      }
    });

    containerEl.querySelector("#ml-open-explorer")?.addEventListener("click", async () => {
      if (!vaultDir) return;
      try {
        await rpc.call("shell.openPath", { path: vaultDir });
      } catch (err) {
        toast(err?.message || "Could not open Vault folder.", "error");
      }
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
        openMenuSha = "";
        void refreshLibrary();
      });
    }

    containerEl.querySelector("#ml-search")?.addEventListener("input", (e) => {
      searchQuery = e.target.value || "";
      renderGalleryOnly();
    });

    const galleryEl = containerEl.querySelector(".ml-gallery-body");
    if (galleryEl) bindGalleryEvents(galleryEl, bySha);
  };

  document.addEventListener("click", (e) => {
    if (!active || !openMenuSha) return;
    if (!e.target.closest(".ml-card-menu-wrap")) {
      openMenuSha = "";
      renderGalleryOnly();
    }
  });

  return {
    render,
    onActivate: () => {
      active = true;
      void refreshLibrary();
    },
    onDeactivate: () => {
      active = false;
      openMenuSha = "";
      closeDynamicOverlayById("mediaUsageModalOverlay");
    },
    onEscape: () => {
      if (openMenuSha) {
        openMenuSha = "";
        renderGalleryOnly();
        return true;
      }
      return false;
    }
  };
}
