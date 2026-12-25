import { rpc, toast, esc } from "../../core/rpc.js";
import { addNotification } from "../../core/state.js";
import { formatBytes } from "../../core/utils.js";

export function openPackageImportModal({ onImported, onOpenSessionForEdit, onStudySession } = {}) {
  const existing = document.getElementById("pkgImportModalOverlay");
  if (existing) existing.remove();

  const overlay = document.createElement("div");
  overlay.id = "pkgImportModalOverlay";
  overlay.className = "modal-backdrop";
  document.body.appendChild(overlay);

  let packagePath = "";
  let inspecting = false;
  let importing = false;
  let inspectedPkg = null;
  let importedResult = null;
  let errorMsg = "";
  let closed = false;

  const close = () => {
    if (closed) return;
    closed = true;
    window.removeEventListener("keydown", onKeyDown, true);
    overlay.remove();
  };

  const onKeyDown = (e) => {
    if (e.key === "Escape") {
      e.preventDefault();
      e.stopImmediatePropagation();
      close();
    }
  };
  window.addEventListener("keydown", onKeyDown, true);

  const inspectPackage = async (pathToInspect) => {
    packagePath = pathToInspect || "";
    inspectedPkg = null;
    importedResult = null;
    errorMsg = "";
    if (!packagePath) {
      render();
      return;
    }
    inspecting = true;
    render();
    try {
      const info = await rpc.call("pkg.inspect", {
        packagePath,
        includeCoverThumbnail: true,
        checkConflicts: true
      });
      if (closed) return;
      inspectedPkg = info;
    } catch (err) {
      if (closed) return;
      errorMsg = err?.message || "Failed to inspect package.";
    } finally {
      if (!closed) {
        inspecting = false;
        render();
      }
    }
  };

  const runImport = async (conflictPolicy) => {
    if (!packagePath || importing) return;
    importing = true;
    errorMsg = "";
    render();
    try {
      const res = await rpc.call("pkg.import", {
        packagePath,
        conflictPolicy,
        applyGlobalLayouts: true
      });
      if (closed) return;
      importedResult = res;
      const count = Array.isArray(res?.sessions) && res.sessions.length > 0 ? res.sessions.length : 1;
      const label = count > 1 ? `${count} sessions from course pack` : `session '${res.importedId}'`;
      toast(`Imported ${label} into Study Library.`, "ok");
      addNotification({ title: "Package Imported", message: label, kind: "ok" });
      await onImported?.(res);
    } catch (err) {
      if (closed) return;
      errorMsg = err?.message || "Import failed.";
      toast(errorMsg, "error");
    } finally {
      if (!closed) {
        importing = false;
        render();
      }
    }
  };

  const browseFile = async () => {
    try {
      const res = await rpc.call("shell.dialog.openFile", {
        title: "Select Meloberry Package (.mbypkg)",
        filter: "Meloberry Package (*.mbypkg)|*.mbypkg|All Files (*.*)|*.*"
      });
      if (!closed && res?.path) {
        await inspectPackage(res.path);
      }
    } catch (err) {
      if (!closed) toast(err?.message || "Could not open file picker.", "error");
    }
  };

  const render = () => {
    const prev = inspectedPkg?.preview || {};
    const ok = Boolean(inspectedPkg?.integrityVerified);
    const isCourse = inspectedPkg?.kind === "course";
    const conflicts = Array.isArray(inspectedPkg?.conflictingSessionIds) ? inspectedPkg.conflictingSessionIds : [];
    const primaryImportedId = importedResult?.importedId || importedResult?.sessions?.[0]?.importedId || "";

    overlay.innerHTML = `
      <div class="modal-card" style="max-width:560px;width:100%;">
        <div class="modal-head">
          <h3>Import <code>.mbypkg</code> Package</h3>
          <button type="button" class="btn btn-xs btn-ghost" id="pkgImpClose">Close</button>
        </div>
        <div class="modal-body" style="display:flex;flex-direction:column;gap:12px;">
          <div class="row gap-8">
            <input id="pkgImpPath" type="text" class="input" style="flex:1 1 auto;" value="${esc(packagePath)}" placeholder="Select a .mbypkg session or course pack..." readonly />
            <button type="button" class="btn btn-h30 btn-primary" id="pkgImpBrowse" ${inspecting || importing ? "disabled" : ""}>Browse...</button>
          </div>

          ${inspecting ? `<div class="muted" style="font-size:12.5px;">Inspecting manifest &amp; verifying SHA-256 checksums...</div>` : ""}
          ${errorMsg ? `<div class="outdated-bar incompatible-bar" style="border-radius:8px;">${esc(errorMsg)}</div>` : ""}

          ${inspectedPkg ? `
            <div class="pkg-inspect-card">
              ${inspectedPkg.coverThumbnailDataUri ? `<img src="${esc(inspectedPkg.coverThumbnailDataUri)}" alt="Cover" class="pkg-inspect-cover" />` : ""}
              <div style="flex:1 1 auto;min-width:0;display:flex;flex-direction:column;gap:6px;">
                <div class="row-between wrap gap-6">
                  <strong style="font-size:14.5px;">${esc(prev.title || inspectedPkg.id)}</strong>
                  <div class="row gap-6 wrap">
                    <span class="pill ${isCourse ? "pill-accent" : ""}">${isCourse ? `Course Pack (${prev.sessionCount || 1} sessions)` : "Single Session"}</span>
                    <span class="pill ${ok ? "pill-ok" : "pill-warn"}">${ok ? "SHA-256 Verified" : `Integrity ${esc(inspectedPkg.integrityStatus || "Failed")}`}</span>
                  </div>
                </div>
                ${prev.description ? `<p class="muted" style="margin:0;font-size:12.5px;line-height:1.4;">${esc(prev.description)}</p>` : ""}
                <div class="row wrap gap-8 muted" style="font-size:12px;">
                  <span>${prev.articleCount ?? 0} article(s)</span>
                  <span>&middot;</span>
                  <span>${prev.questionCount ?? 0} question(s)</span>
                  <span>&middot;</span>
                  <span>${prev.assetCount ?? 0} asset(s)</span>
                  <span>&middot;</span>
                  <span>${esc(formatBytes(prev.totalContentBytes))}</span>
                  ${inspectedPkg.includedLayout ? `<span>&middot; Includes Layout</span>` : ""}
                </div>
                ${!ok && inspectedPkg.integrityError ? `<div class="outdated-bar incompatible-bar" style="border-radius:8px;">${esc(inspectedPkg.integrityError)}</div>` : ""}
                ${conflicts.length > 0 && !importedResult ? `
                  <div class="outdated-bar" style="border-radius:8px;">
                    Already in library: <code>${esc(conflicts.join(", "))}</code>. Choose how to handle the conflict below.
                  </div>
                ` : ""}
              </div>
            </div>
          ` : ""}

          ${importedResult ? `
            <div class="card" style="padding:12px 14px;border-color:color-mix(in srgb, var(--good) 45%, var(--border));">
              <div class="row-between wrap gap-8">
                <strong style="color:var(--good);font-size:13px;">Imported into Study Library</strong>
                <div class="row gap-6">
                  ${primaryImportedId && onStudySession ? `<button type="button" class="btn btn-xs btn-primary" id="pkgImpStudyNow">Study Now</button>` : ""}
                  ${primaryImportedId && onOpenSessionForEdit ? `<button type="button" class="btn btn-xs btn-ghost" id="pkgImpEditNow">Open in Studio</button>` : ""}
                </div>
              </div>
            </div>
          ` : ""}
        </div>

        <div class="modal-foot" style="justify-content:space-between;">
          <button type="button" class="btn btn-h30 btn-ghost" id="pkgImpCancel">Close</button>
          <div class="row gap-8 wrap">
            ${inspectedPkg && ok && !importedResult ? (
              conflicts.length > 0 ? `
                <button type="button" class="btn btn-h30 btn-ghost" id="pkgImpOverwrite" ${importing ? "disabled" : ""}>${importing ? "Importing..." : "Update Existing"}</button>
                <button type="button" class="btn btn-h30 btn-primary" id="pkgImpCopy" ${importing ? "disabled" : ""}>${importing ? "Importing..." : "Import as New Copy"}</button>
              ` : `
                <button type="button" class="btn btn-h30 btn-primary" id="pkgImpClean" ${importing ? "disabled" : ""}>${importing ? "Importing..." : "Import into Library"}</button>
              `
            ) : ""}
          </div>
        </div>
      </div>
    `;

    overlay.onclick = (e) => {
      if (e.target === overlay) close();
    };
    overlay.querySelector("#pkgImpClose")?.addEventListener("click", close);
    overlay.querySelector("#pkgImpCancel")?.addEventListener("click", close);
    overlay.querySelector("#pkgImpBrowse")?.addEventListener("click", () => void browseFile());
    overlay.querySelector("#pkgImpClean")?.addEventListener("click", () => void runImport("fail"));
    overlay.querySelector("#pkgImpCopy")?.addEventListener("click", () => void runImport("copy"));
    overlay.querySelector("#pkgImpOverwrite")?.addEventListener("click", () => void runImport("overwrite"));
    overlay.querySelector("#pkgImpStudyNow")?.addEventListener("click", () => {
      close();
      if (primaryImportedId) onStudySession?.(primaryImportedId);
    });
    overlay.querySelector("#pkgImpEditNow")?.addEventListener("click", () => {
      close();
      if (primaryImportedId) onOpenSessionForEdit?.(primaryImportedId);
    });
  };

  render();
  void browseFile();
  return close;
}
