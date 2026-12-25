import { rpc, toast } from "../../core/rpc.js";

/**
 * Shared toolchain status banner & ONNX runtime download binding for Create New and Edit Existing flows.
 */
export function renderToolchainBannerHtml(tc, { effectiveManual = false, idPrefix = "tc", cliMissingMessage = "" } = {}) {
  const status = tc || {};
  if (status.checked && !status.cliInstalled) {
    const msg = cliMissingMessage
      || "<strong>Meloberry CLI (mby) not detected.</strong> Agentic Pipeline is disabled and Manual Studio mode is locked (no <code>AGENTS.md</code> will be written).";
    return `
      <div class="outdated-bar incompatible-bar mt-8 row-between gap-8 wrap" style="border-radius:8px;">
        <span>${msg}</span>
        <button class="btn btn-xs btn-ghost" type="button" id="${idPrefix}-recheck-tc">Re-check</button>
      </div>`;
  }
  if (status.checked && !status.pdfRuntimeReady && !effectiveManual) {
    return `
      <div class="outdated-bar mt-8 row-between gap-8 wrap" style="border-radius:8px;">
        <span><strong>PDF ONNX runtime/model is not downloaded yet.</strong> Download it once for neural figure &amp; label mask detection.</span>
        <button class="btn btn-xs btn-primary" type="button" id="${idPrefix}-download-runtime">Download Runtime</button>
      </div>`;
  }
  return "";
}

export function bindToolchainBannerEvents(host, { idPrefix = "tc", onRefreshToolchain, isStillCurrent, onRerender }) {
  host.querySelector(`#${idPrefix}-recheck-tc`)?.addEventListener("click", async () => {
    await onRefreshToolchain?.();
    if (!isStillCurrent?.()) return;
    onRerender?.();
  });

  host.querySelector(`#${idPrefix}-download-runtime`)?.addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    btn.disabled = true;
    btn.textContent = "Downloading...";
    try {
      await rpc.call("pdf.runtime.install", { provider: "directml", includeModel: true });
      await onRefreshToolchain?.();
      toast("PDF ONNX runtime and model downloaded.", "ok");
    } catch (err) {
      toast(err.message, "error");
    } finally {
      if (isStillCurrent?.()) {
        onRerender?.();
      }
    }
  });
}
