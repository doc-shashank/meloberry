import { rpc, toast, esc } from "../rpc.js";
import { appState, subscribe } from "../state.js";

export function createMelomgSettingsController(containerEl, { onSettingsClosed } = {}) {
  let active = false;
  let activationToken = 0;
  let opQueue = Promise.resolve();
  let loaded = false;
  let loading = false;
  let errorMsg = "";

  subscribe((state, reason) => {
    if (reason !== "theme" || !active || !loaded) return;
    const frame = containerEl.querySelector("#melomgSettingsFrame");
    try {
      frame?.contentWindow?.postMessage({ type: "mby-host-theme", theme: state.theme || "berry" }, "*");
    } catch {
      // Ignore if iframe is not ready
    }
  });

  const enqueue = (fn) => {
    opQueue = opQueue.then(fn, fn);
    return opQueue;
  };

  const syncShellState = () => {
    const loadEl = containerEl.querySelector("#ms-loading-overlay");
    if (loadEl) loadEl.classList.toggle("hidden", !loading);

    const errEl = containerEl.querySelector("#ms-error-box");
    const errText = containerEl.querySelector("#ms-error-text");
    if (errEl) errEl.classList.toggle("hidden", !errorMsg);
    if (errText) errText.textContent = errorMsg;

    const frame = containerEl.querySelector("#melomgSettingsFrame");
    if (frame) frame.classList.toggle("hidden", Boolean(errorMsg));
  };

  const render = () => {
    if (containerEl.querySelector(".layout-editor-page")) {
      syncShellState();
      return;
    }

    containerEl.innerHTML = `
      <div class="layout-editor-page">
        <div id="ms-loading-overlay" class="viewer-loading-overlay ${loading ? "" : "hidden"}">
          <div class="viewer-spinner"></div>
          <span class="muted">Starting Melomg Settings Control Panel...</span>
        </div>

        <div id="ms-error-box" class="viewer-empty ${errorMsg ? "" : "hidden"}">
          <h2 style="margin:0 0 6px;font-size:18px;">Melomg Settings Unavailable</h2>
          <p id="ms-error-text" class="muted" style="margin:0 0 14px;line-height:1.5;">${esc(errorMsg)}</p>
          <button id="ms-retry-btn" class="btn btn-h32 btn-primary" type="button">Retry</button>
        </div>

        <iframe
          id="melomgSettingsFrame"
          class="layout-editor-iframe ${errorMsg ? "hidden" : ""}"
          title="Melomg Settings Control Panel">
        </iframe>
      </div>
    `;

    const frame = containerEl.querySelector("#melomgSettingsFrame");
    frame?.addEventListener("load", () => {
      if (loaded) {
        loading = false;
        syncShellState();
        try {
          frame.contentWindow?.postMessage({ type: "mby-host-theme", theme: appState.theme || "berry" }, "*");
        } catch {
          // Ignore cross-origin timing
        }
      }
    });

    containerEl.querySelector("#ms-retry-btn")?.addEventListener("click", () => {
      void startPanel();
    });
  };

  const startPanel = () => {
    const myToken = ++activationToken;
    active = true;
    loaded = false;
    loading = true;
    errorMsg = "";
    render();

    return enqueue(async () => {
      if (!active || myToken !== activationToken) return;
      try {
        const res = await rpc.call("melomg.settings.open");
        if (!active || myToken !== activationToken) return;

        const baseUrl = res?.url;
        if (!baseUrl) {
          loading = false;
          errorMsg = "Melomg Control Panel did not return a valid URL.";
          syncShellState();
          toast(errorMsg, "error");
          return;
        }

        let targetUrl = baseUrl;
        try {
          const u = new URL(baseUrl);
          u.searchParams.set("theme", appState.theme || "berry");
          u.searchParams.set("gui", "1");
          targetUrl = u.toString();
        } catch {
          // Keep raw baseUrl if URL parsing fails
        }

        const frame = containerEl.querySelector("#melomgSettingsFrame");
        loaded = true;
        if (frame) frame.src = targetUrl;
        setTimeout(() => {
          if (active && myToken === activationToken && loading) {
            loading = false;
            syncShellState();
          }
        }, 1200);
      } catch (err) {
        if (!active || myToken !== activationToken) return;
        loading = false;
        errorMsg = err?.message || "Failed to start Melomg Settings Control Panel.";
        syncShellState();
        toast(errorMsg, "error");
      }
    });
  };

  const stopPanel = () => {
    const wasActive = active;
    active = false;
    loaded = false;
    activationToken++;
    loading = false;
    errorMsg = "";

    const frame = containerEl.querySelector("#melomgSettingsFrame");
    if (frame) frame.src = "about:blank";
    syncShellState();

    if (wasActive) {
      void enqueue(async () => {
        try {
          await rpc.call("melomg.settings.close");
        } catch {
          // Ignore shutdown errors
        }
        onSettingsClosed?.();
      });
    }
  };

  return {
    render,
    onActivate: () => {
      void startPanel();
    },
    onDeactivate: () => {
      stopPanel();
    },
    onEscape: () => false
  };
}
