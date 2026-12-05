import { rpc, toast, esc } from "../rpc.js";

export function createLayoutEditorController(containerEl) {
  let active = false;
  let activationToken = 0;
  let opQueue = Promise.resolve();
  let currentTarget = "text";
  let currentUrl = "";
  let loading = false;
  let errorMsg = "";

  const enqueue = (fn) => {
    opQueue = opQueue.then(fn, fn);
    return opQueue;
  };

  const syncShellState = () => {
    const loadEl = containerEl.querySelector("#le-loading-overlay");
    if (loadEl) loadEl.classList.toggle("hidden", !loading);

    const errEl = containerEl.querySelector("#le-error-box");
    const errText = containerEl.querySelector("#le-error-text");
    if (errEl) errEl.classList.toggle("hidden", !errorMsg);
    if (errText) errText.textContent = errorMsg;

    const frame = containerEl.querySelector("#layoutEditorFrame");
    if (frame) frame.classList.toggle("hidden", Boolean(errorMsg));
  };

  const render = () => {
    if (containerEl.querySelector(".layout-editor-page")) {
      syncShellState();
      return;
    }

    containerEl.innerHTML = `
      <div class="layout-editor-page">
        <div id="le-loading-overlay" class="viewer-loading-overlay ${loading ? "" : "hidden"}">
          <div class="viewer-spinner"></div>
          <span class="muted">Starting 19-Spec Layout Editor...</span>
        </div>

        <div id="le-error-box" class="viewer-empty ${errorMsg ? "" : "hidden"}">
          <h2 style="margin:0 0 6px;font-size:18px;">Layout Editor Unavailable</h2>
          <p id="le-error-text" class="muted" style="margin:0 0 14px;line-height:1.5;">${esc(errorMsg)}</p>
          <button id="le-retry-btn" class="btn btn-h32 btn-primary" type="button">Retry</button>
        </div>

        <iframe
          id="layoutEditorFrame"
          class="layout-editor-iframe ${errorMsg ? "hidden" : ""}"
          title="Meloberry 19-Spec Layout Editor"
          src="${esc(currentUrl || "about:blank")}">
        </iframe>
      </div>
    `;

    const frame = containerEl.querySelector("#layoutEditorFrame");
    frame?.addEventListener("load", () => {
      if (currentUrl && frame.getAttribute("src") !== "about:blank") {
        loading = false;
        syncShellState();
      }
    });

    containerEl.querySelector("#le-retry-btn")?.addEventListener("click", () => {
      void startEditor(currentTarget);
    });
  };

  const startEditor = (target = "text") => {
    currentTarget = target || "text";
    const myToken = ++activationToken;
    active = true;
    loading = true;
    errorMsg = "";
    render();

    return enqueue(async () => {
      if (!active || myToken !== activationToken) return;
      try {
        const res = await rpc.call("layout.editor.start", { targetComponent: currentTarget });
        if (!active || myToken !== activationToken) {
          try { await rpc.call("layout.editor.stop"); } catch { /* best-effort */ }
          return;
        }
        const url = res?.url;
        if (!url) {
          loading = false;
          errorMsg = "Layout Editor did not return a valid URL.";
          syncShellState();
          toast(errorMsg, "error");
          return;
        }
        currentUrl = url;
        const frame = containerEl.querySelector("#layoutEditorFrame");
        if (frame) frame.src = url;
        setTimeout(() => {
          if (active && myToken === activationToken && loading) {
            loading = false;
            syncShellState();
          }
        }, 1200);
      } catch (err) {
        if (!active || myToken !== activationToken) return;
        loading = false;
        errorMsg = err?.message || "Failed to start Layout Editor.";
        syncShellState();
        toast(errorMsg, "error");
      }
    });
  };

  const stopEditor = () => {
    active = false;
    activationToken++;
    loading = false;
    errorMsg = "";
    currentUrl = "";

    const frame = containerEl.querySelector("#layoutEditorFrame");
    if (frame) frame.src = "about:blank";
    syncShellState();

    return enqueue(async () => {
      try {
        await rpc.call("layout.editor.stop");
      } catch {
        // Best-effort cleanup
      }
    });
  };

  return {
    render,
    onActivate: (target = "text") => {
      void startEditor(target);
    },
    onDeactivate: () => {
      void stopEditor();
    },
    onEscape: () => false
  };
}
