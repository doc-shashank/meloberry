import { esc } from "./rpc.js";

export const CLOSE_OVERLAYS_EVENT = "meloberry:close-overlays";

const DYNAMIC_OVERLAY_IDS = [
  "specContentModal",
  "pkgImportModalOverlay",
  "sessionsBundleModalOverlay",
  "mediaUsageModalOverlay",
  "finReadinessModalOverlay",
  "confirmDialogOverlay"
];

export function closeDynamicOverlayById(id) {
  const existing = document.getElementById(id);
  if (!existing) return false;
  if (typeof existing._closeModal === "function") {
    existing._closeModal();
    return true;
  }
  if (id === "specContentModal") {
    existing.classList.add("hidden");
  } else {
    existing.remove();
  }
  return true;
}

export function closeAllDynamicModals() {
  for (const id of DYNAMIC_OVERLAY_IDS) {
    closeDynamicOverlayById(id);
  }
  window.dispatchEvent(new CustomEvent(CLOSE_OVERLAYS_EVENT));
}

export function openConfirmModal({
  title = "Confirm Action",
  message = "Are you sure you want to continue?",
  detail = "",
  confirmLabel = "Confirm",
  cancelLabel = "Cancel",
  danger = false
} = {}) {
  closeDynamicOverlayById("confirmDialogOverlay");

  return new Promise((resolve) => {
    const overlay = document.createElement("div");
    overlay.id = "confirmDialogOverlay";
    overlay.className = "modal-backdrop";
    overlay.innerHTML = `
      <div class="modal-card" role="dialog" aria-modal="true" style="max-width:440px;">
        <div class="modal-header">
          <div class="modal-title">${esc(title)}</div>
          <button type="button" class="btn-icon-only" id="btnConfirmModalClose" title="Close">✕</button>
        </div>
        <div class="modal-body" style="padding:14px 16px;">
          <p style="margin:0; font-size:0.9rem; line-height:1.5;">${esc(message)}</p>
          ${detail ? `<p class="hint" style="margin:8px 0 0; font-size:0.82rem; line-height:1.45;">${esc(detail)}</p>` : ""}
        </div>
        <div class="modal-footer" style="display:flex; justify-content:flex-end; gap:8px;">
          <button type="button" class="btn btn-sm btn-ghost" id="btnConfirmModalCancel">${esc(cancelLabel)}</button>
          <button type="button" class="btn btn-sm ${danger ? "btn-danger" : "btn-primary"}" id="btnConfirmModalOk">${esc(confirmLabel)}</button>
        </div>
      </div>
    `;

    let settled = false;
    const finish = (confirmed) => {
      if (settled) return;
      settled = true;
      window.removeEventListener("keydown", onKey, true);
      overlay.remove();
      resolve(Boolean(confirmed));
    };

    const onKey = (e) => {
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopImmediatePropagation();
        finish(false);
      }
    };

    overlay._closeModal = () => finish(false);
    window.addEventListener("keydown", onKey, true);

    overlay.addEventListener("click", (e) => {
      if (e.target === overlay) finish(false);
    });
    overlay.querySelector("#btnConfirmModalClose")?.addEventListener("click", () => finish(false));
    overlay.querySelector("#btnConfirmModalCancel")?.addEventListener("click", () => finish(false));
    overlay.querySelector("#btnConfirmModalOk")?.addEventListener("click", () => finish(true));

    document.body.appendChild(overlay);
    overlay.querySelector("#btnConfirmModalOk")?.focus();
  });
}
