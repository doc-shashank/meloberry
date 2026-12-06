import { rpc, toast, esc } from "../rpc.js";

export function createLayoutEditorController(containerEl) {
  let active = false;
  let activationToken = 0;
  let opQueue = Promise.resolve();
  let currentTarget = "text";
  let loaded = false;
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

  const handleFrameBridgeMessage = async (event) => {
    const frame = containerEl.querySelector("#layoutEditorFrame");
    if (!active || !frame || event.source !== frame.contentWindow) return;

    const msg = event.data;
    if (!msg || msg.type !== "mby-layout-rpc" || typeof msg.id !== "number") return;

    const reply = (result, error = null) => {
      try {
        frame.contentWindow?.postMessage(
          { type: "mby-layout-rpc-res", id: msg.id, result, error },
          "*"
        );
      } catch {
        // Ignore if iframe already unloaded
      }
    };

    try {
      const payload = msg.payload || {};
      if (msg.action === "loadAll") {
        const res = await rpc.call("layout.get", { includeAllSpecs: true });
        const profiles = {};
        for (const prop of res?.properties || []) {
          const target = prop?.targetType;
          if (!target) continue;
          if (!profiles[target]) profiles[target] = [];
          profiles[target].push(prop);
        }
        reply({ profiles });
      } else if (msg.action === "saveAll") {
        const res = await rpc.call("layout.save", { profiles: payload.profiles || {} });
        reply(res);
      } else if (msg.action === "resetTarget") {
        const res = await rpc.call("layout.reset", {
          targetType: payload.targetType,
          keys: payload.keys || null
        });
        reply({ reset: true, targetType: payload.targetType, profile: res });
      } else {
        reply(null, `Unsupported layout bridge action '${msg.action}'.`);
      }
    } catch (err) {
      reply(null, err?.message || "Layout RPC error.");
    }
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
          <span class="muted">Loading 19-Spec Layout Editor...</span>
        </div>

        <div id="le-error-box" class="viewer-empty ${errorMsg ? "" : "hidden"}">
          <h2 style="margin:0 0 6px;font-size:18px;">Layout Editor Unavailable</h2>
          <p id="le-error-text" class="muted" style="margin:0 0 14px;line-height:1.5;">${esc(errorMsg)}</p>
          <button id="le-retry-btn" class="btn btn-h32 btn-primary" type="button">Retry</button>
        </div>

        <iframe
          id="layoutEditorFrame"
          class="layout-editor-iframe ${errorMsg ? "hidden" : ""}"
          title="Meloberry 19-Spec Layout Editor">
        </iframe>
      </div>
    `;

    const frame = containerEl.querySelector("#layoutEditorFrame");
    frame?.addEventListener("load", () => {
      if (loaded) {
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
    loaded = false;
    loading = true;
    errorMsg = "";
    render();

    window.removeEventListener("message", handleFrameBridgeMessage);
    window.addEventListener("message", handleFrameBridgeMessage);

    return enqueue(async () => {
      if (!active || myToken !== activationToken) return;
      try {
        const res = await rpc.call("layout.editor.html", { targetComponent: currentTarget });
        if (!active || myToken !== activationToken) return;

        const html = res?.html;
        if (!html) {
          loading = false;
          errorMsg = "Layout Editor did not return valid HTML.";
          syncShellState();
          toast(errorMsg, "error");
          return;
        }

        const frame = containerEl.querySelector("#layoutEditorFrame");
        loaded = true;
        if (frame) frame.srcdoc = html;
        setTimeout(() => {
          if (active && myToken === activationToken && loading) {
            loading = false;
            syncShellState();
          }
        }, 800);
      } catch (err) {
        if (!active || myToken !== activationToken) return;
        loading = false;
        errorMsg = err?.message || "Failed to load Layout Editor.";
        syncShellState();
        toast(errorMsg, "error");
      }
    });
  };

  const stopEditor = () => {
    active = false;
    loaded = false;
    activationToken++;
    loading = false;
    errorMsg = "";
    window.removeEventListener("message", handleFrameBridgeMessage);

    const frame = containerEl.querySelector("#layoutEditorFrame");
    if (frame) frame.removeAttribute("srcdoc");
    syncShellState();
  };

  return {
    render,
    onActivate: (target = "text") => {
      void startEditor(target);
    },
    onDeactivate: () => {
      stopEditor();
    },
    onEscape: () => false
  };
}
