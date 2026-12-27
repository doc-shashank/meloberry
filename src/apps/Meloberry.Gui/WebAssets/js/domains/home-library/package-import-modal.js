import { rpc, toast, esc } from "../../core/rpc.js";
import { addNotification } from "../../core/state.js";
import { formatBytes } from "../../core/utils.js";
import { closeDynamicOverlayById } from "../../core/modal.js";

/**
 * Direct-import entry point for Sessions page:
 * Opens the OS file picker immediately, inspects silently, and auto-imports clean packages
 * with zero modal. Opens the compact dialog ONLY on ID conflicts or integrity failures.
 */
export async function importPackageDirect({ onImported, onOpenSessionForEdit, onStudySession } = {}) {
  let picked;
  try {
    picked = await rpc.call("shell.dialog.openFile", {
      title: "Select Meloberry Package (.mbypkg)",
      filter: "Meloberry Package (*.mbypkg)|*.mbypkg|All Files (*.*)|*.*"
    });
  } catch (err) {
    toast(err?.message || "Could not open file picker.", "error");
    return;
  }
  if (!picked?.path) return;

  const packagePath = picked.path;
  let inspected;
  try {
    inspected = await rpc.call("pkg.inspect", {
      packagePath,
      includeCoverThumbnail: true,
      checkConflicts: true
    });
  } catch (err) {
    toast(err?.message || "Could not inspect package.", "error");
    return;
  }

  const ok = Boolean(inspected?.integrityVerified);
  const conflicts = Array.isArray(inspected?.conflictingSessionIds) ? inspected.conflictingSessionIds : [];

  if (ok && conflicts.length === 0) {
    try {
      const res = await rpc.call("pkg.import", {
        packagePath,
        conflictPolicy: "fail",
        applyGlobalLayouts: true
      });
      const count = Array.isArray(res?.sessions) && res.sessions.length > 0 ? res.sessions.length : 1;
      const title = inspected?.preview?.title || res?.importedId || "package";
      const label = count > 1 ? `${count} sessions from '${title}'` : `'${title}'`;
      toast(`Imported ${label}.`, "ok");
      addNotification({ title: "Package Imported", message: label, kind: "ok" });
      await onImported?.(res);
    } catch (err) {
      toast(err?.message || "Package import failed.", "error");
    }
    return;
  }

  openPackageImportModal({
    initialPackagePath: packagePath,
    initialInspection: inspected,
    onImported,
    onOpenSessionForEdit,
    onStudySession
  });
}

export function openPackageImportModal({
  initialPackagePath = "",
  initialInspection = null,
  onImported,
  onOpenSessionForEdit,
  onStudySession
} = {}) {
  closeDynamicOverlayById("pkgImportModalOverlay");

  const overlay = document.createElement("div");
  overlay.id = "pkgImportModalOverlay";
  overlay.className = "modal-backdrop";
  document.body.appendChild(overlay);

  let packagePath = initialPackagePath || "";
  let inspecting = false;
  let importing = false;
  let inspectedPkg = initialInspection || null;
  let errorMsg = "";
  let closed = false;

  const close = () => {
    if (closed) return;
    closed = true;
    window.removeEventListener("keydown", onKeyDown, true);
    overlay.remove();
  };
  overlay._closeModal = close;

  const onKeyDown = (e) => {
    if (e.key === "Escape") {
      e.preventDefault();
      e.stopImmediatePropagation();
      close();
    }
  };
  window.addEventListener("keydown", onKeyDown, true);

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
      const count = Array.isArray(res?.sessions) && res.sessions.length > 0 ? res.sessions.length : 1;
      const label = count > 1 ? `${count} sessions from course pack` : `session '${res.importedId}'`;
      toast(`Imported ${label}.`, "ok");
      addNotification({ title: "Package Imported", message: label, kind: "ok" });
      await onImported?.(res);
      close();
    } catch (err) {
      if (closed) return;
      errorMsg = err?.message || "Import failed.";
      toast(errorMsg, "error");
      importing = false;
      render();
    }
  };

  const render = () => {
    const prev = inspectedPkg?.preview || {};
    const ok = Boolean(inspectedPkg?.integrityVerified);
    const isCourse = inspectedPkg?.kind === "course";
    const conflicts = Array.isArray(inspectedPkg?.conflictingSessionIds) ? inspectedPkg.conflictingSessionIds : [];

    overlay.innerHTML = `
      <div class="modal-card" style="max-width:520px;width:100%;">
        <div class="modal-head">
          <h3>${!ok ? "Package Verification Failed" : "Session Conflict Detected"}</h3>
          <button type="button" class="btn btn-xs btn-ghost" id="pkgImpClose">Close</button>
        </div>
        <div class="modal-body" style="display:flex;flex-direction:column;gap:12px;">
          ${inspecting ? `<div class="muted" style="font-size:12.5px;">Inspecting manifest &amp; verifying SHA-256 checksums...</div>` : ""}
          ${errorMsg ? `<div class="outdated-bar incompatible-bar" style="border-radius:8px;">${esc(errorMsg)}</div>` : ""}

          ${inspectedPkg ? `
            <div class="pkg-inspect-card">
              ${inspectedPkg.coverThumbnailDataUri ? `<img src="${esc(inspectedPkg.coverThumbnailDataUri)}" alt="Cover" class="pkg-inspect-cover" />` : ""}
              <div style="flex:1 1 auto;min-width:0;display:flex;flex-direction:column;gap:6px;">
                <div class="row-between wrap gap-6">
                  <strong style="font-size:14px;">${esc(prev.title || inspectedPkg.id)}</strong>
                  <div class="row gap-6 wrap">
                    <span class="pill ${isCourse ? "pill-accent" : ""}">${isCourse ? `Course Pack (${prev.sessionCount || 1})` : "Single Session"}</span>
                    <span class="pill ${ok ? "pill-ok" : "pill-warn"}">${ok ? "Verified" : esc(inspectedPkg.integrityStatus || "Failed")}</span>
                  </div>
                </div>
                <div class="row wrap gap-8 muted" style="font-size:12px;">
                  <span>${prev.articleCount ?? 0} article(s)</span>
                  <span>&middot;</span>
                  <span>${prev.questionCount ?? 0} question(s)</span>
                  <span>&middot;</span>
                  <span>${esc(formatBytes(prev.totalContentBytes))}</span>
                </div>
                ${!ok && inspectedPkg.integrityError ? `<div class="outdated-bar incompatible-bar" style="border-radius:8px;">${esc(inspectedPkg.integrityError)}</div>` : ""}
                ${ok && conflicts.length > 0 ? `
                  <div class="outdated-bar" style="border-radius:8px;">
                    A session with ID <code>${esc(conflicts.join(", "))}</code> already exists. Update the existing session or import as a new copy?
                  </div>
                ` : ""}
              </div>
            </div>
          ` : ""}
        </div>

        <div class="modal-foot" style="justify-content:space-between;">
          <button type="button" class="btn btn-h30 btn-ghost" id="pkgImpCancel">Cancel</button>
          <div class="row gap-8 wrap">
            ${inspectedPkg && ok && conflicts.length > 0 ? `
              <button type="button" class="btn btn-h30 btn-ghost" id="pkgImpOverwrite" ${importing ? "disabled" : ""}>${importing ? "Importing..." : "Update"}</button>
              <button type="button" class="btn btn-h30 btn-primary" id="pkgImpCopy" ${importing ? "disabled" : ""}>${importing ? "Importing..." : "Copy"}</button>
            ` : ""}
          </div>
        </div>
      </div>
    `;

    overlay.onclick = (e) => {
      if (e.target === overlay) close();
    };
    overlay.querySelector("#pkgImpClose")?.addEventListener("click", close);
    overlay.querySelector("#pkgImpCancel")?.addEventListener("click", close);
    overlay.querySelector("#pkgImpCopy")?.addEventListener("click", () => void runImport("copy"));
    overlay.querySelector("#pkgImpOverwrite")?.addEventListener("click", () => void runImport("overwrite"));
  };

  render();
  return close;
}
