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

  call(method, params = {}) {
    const id = String(this._nextId++);
    const payload = { id, method, params };

    return new Promise((resolve, reject) => {
      if (!this.isAvailable) {
        reject(new Error("WebView2 bridge is not available."));
        return;
      }
      this._pending.set(id, { resolve, reject, method });
      try {
        window.chrome.webview.postMessage(payload);
      } catch (err) {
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
      const wildcard = this._listeners.get("*");
      if (wildcard) {
        for (const h of wildcard) {
          try {
            h(msg);
          } catch (err) {
            console.error("RPC wildcard handler error:", err);
          }
        }
      }
      return;
    }

    if (msg && msg.id && this._pending.has(String(msg.id))) {
      const entry = this._pending.get(String(msg.id));
      this._pending.delete(String(msg.id));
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
window.meloberryRpc = rpc;

export function toast(message, kind = "info") {
  const stack = document.getElementById("toastContainer") || document.getElementById("toast-stack");
  if (!stack) return;
  const el = document.createElement("div");
  const mappedKind = kind === "error" || kind === "bad" ? "err" : kind;
  el.className = `toast ${mappedKind}`;
  el.textContent = message;
  stack.appendChild(el);
  setTimeout(() => el.remove(), 4200);
}

export function esc(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}
