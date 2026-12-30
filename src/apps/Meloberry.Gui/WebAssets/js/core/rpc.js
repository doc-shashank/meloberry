const DEFAULT_RPC_TIMEOUT_MS = 30000;
const LONG_RUNNING_RPC_METHODS = new Set([
  "shell.dialog.openfile",
  "shell.dialog.savefile",
  "shell.dialog.openfolder",
  "pdf.runtime.install",
  "pdf.model.selectcatalog",
  "pdf.doc.ingest",
  "pdf.workbench.unpacktosession",
  "pdf.figure.extract",
  "pdf.workbench.batchapplytospec",
  "session.export",
  "pkg.exportcourse",
  "pkg.import",
  "review.opendeck",
  "review.opencramdeck",
  "review.exportdeck",
  "analytics.ingestfolder"
]);

class MeloberryRpcClient {
  constructor() {
    this._nextId = 1;
    this._pending = new Map();
    this._listeners = new Map();

    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.addEventListener("message", (event) => {
        this._handleMessage(event.data);
      });
    }
  }

  get isAvailable() {
    return Boolean(window.chrome && window.chrome.webview);
  }

  call(method, params = {}, options = null) {
    const id = String(this._nextId++);
    const payload = { id, method, params };
    const normalizedMethod = String(method || "").toLowerCase();
    const defaultTimeout = LONG_RUNNING_RPC_METHODS.has(normalizedMethod) ? 0 : DEFAULT_RPC_TIMEOUT_MS;
    const timeoutMs = options && typeof options === "object" && Number.isFinite(options.timeoutMs)
      ? options.timeoutMs
      : defaultTimeout;

    return new Promise((resolve, reject) => {
      if (!this.isAvailable) {
        reject(new Error("WebView2 bridge is not available."));
        return;
      }
      let timer = null;
      if (timeoutMs > 0) {
        timer = setTimeout(() => {
          const pending = this._pending.get(id);
          if (!pending) return;
          this._pending.delete(id);
          const err = new Error(`RPC '${method}' timed out after ${timeoutMs} ms.`);
          err.code = "Rpc.Timeout";
          pending.reject(err);
        }, timeoutMs);
      }
      this._pending.set(id, { resolve, reject, method, timer });
      try {
        window.chrome.webview.postMessage(payload);
      } catch (err) {
        if (timer) clearTimeout(timer);
        this._pending.delete(id);
        reject(err instanceof Error ? err : new Error(String(err)));
      }
    });
  }

  resolveDroppedFile(file) {
    if (!file) return Promise.resolve(null);
    if (this.isAvailable && typeof window.chrome?.webview?.postMessageWithAdditionalObjects === "function") {
      const id = String(this._nextId++);
      const method = "__webview.resolveDroppedFile";
      return new Promise((resolve, reject) => {
        this._pending.set(id, { resolve, reject, method });
        try {
          window.chrome.webview.postMessageWithAdditionalObjects({ id, method, params: {} }, [file]);
        } catch (err) {
          this._pending.delete(id);
          reject(err instanceof Error ? err : new Error(String(err)));
        }
      }).then((res) => res?.path || null);
    }
    return Promise.resolve(file.path || null);
  }

  on(eventName, handler) {
    if (!this._listeners.has(eventName)) {
      this._listeners.set(eventName, new Set());
    }
    this._listeners.get(eventName).add(handler);
    return () => this._listeners.get(eventName)?.delete(handler);
  }

  _handleMessage(raw) {
    let msg;
    try {
      msg = typeof raw === "string" ? JSON.parse(raw) : raw;
    } catch (err) {
      console.error("Failed to parse inbound RPC message:", err);
      return;
    }

    if (msg && msg.type === "event") {
      const handlers = this._listeners.get(msg.event);
      if (handlers) {
        for (const h of handlers) {
          try {
            h(msg.payload);
          } catch (err) {
            console.error(`RPC event handler error (${msg.event}):`, err);
          }
        }
      }
      return;
    }

    if (msg && msg.id && this._pending.has(String(msg.id))) {
      const entry = this._pending.get(String(msg.id));
      this._pending.delete(String(msg.id));
      if (entry.timer) clearTimeout(entry.timer);
      if (msg.ok) {
        entry.resolve(msg.data);
      } else {
        const err = new Error(msg.error?.message || `RPC '${entry.method}' failed.`);
        err.code = msg.error?.code;
        err.details = msg.error;
        entry.reject(err);
      }
    }
  }
}

export const rpc = new MeloberryRpcClient();

export function toast(message, kind = "info", options = null) {
  const stack = document.getElementById("toastContainer");
  if (!stack) return;
  const opts = options && typeof options === "object" ? options : {};
  const durationMs = Number.isFinite(opts.durationMs) ? Math.max(1200, opts.durationMs) : 4200;

  const el = document.createElement("div");
  el.className = `toast ${kind}${opts.actionLabel ? " has-action" : ""}`;

  const textSpan = document.createElement("span");
  textSpan.className = "toast-text";
  textSpan.textContent = message;
  el.appendChild(textSpan);

  let timer = null;
  let remaining = durationMs;
  let startedAt = Date.now();

  const dismiss = () => {
    if (timer) clearTimeout(timer);
    el.remove();
  };

  if (opts.actionLabel && typeof opts.onAction === "function") {
    const actionBtn = document.createElement("button");
    actionBtn.type = "button";
    actionBtn.className = "btn btn-xs btn-primary toast-action-btn";
    actionBtn.textContent = opts.actionLabel;
    actionBtn.addEventListener("click", () => {
      try { opts.onAction(); } finally { dismiss(); }
    });
    el.appendChild(actionBtn);
  }

  const startTimer = () => {
    startedAt = Date.now();
    timer = setTimeout(dismiss, remaining);
  };

  el.addEventListener("mouseenter", () => {
    if (timer) {
      clearTimeout(timer);
      timer = null;
      remaining = Math.max(400, remaining - (Date.now() - startedAt));
    }
  });
  el.addEventListener("mouseleave", () => {
    if (!timer) startTimer();
  });

  stack.appendChild(el);
  startTimer();
}

export function esc(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}
