(() => {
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

    call(method, params = {}) {
      const id = String(this._nextId++);
      const payload = { id, method, params };

      return new Promise((resolve, reject) => {
        if (!window.chrome || !window.chrome.webview) {
          reject(new Error("WebView2 bridge is not available."));
          return;
        }
        this._pending.set(id, { resolve, reject, method });
        window.chrome.webview.postMessage(payload);
      });
    }

    on(eventName, handler) {
      if (!this._listeners.has(eventName)) {
        this._listeners.set(eventName, new Set());
      }
      this._listeners.get(eventName).add(handler);
      return () => this._listeners.get(eventName)?.delete(handler);
    }

    _handleMessage(raw) {
      const msg = typeof raw === "string" ? JSON.parse(raw) : raw;
      if (msg && msg.type === "event") {
        const handlers = this._listeners.get(msg.event);
        if (handlers) {
          for (const h of handlers) h(msg.payload);
        }
        const wildcard = this._listeners.get("*");
        if (wildcard) {
          for (const h of wildcard) h(msg);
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

  const rpc = new MeloberryRpcClient();
  window.meloberryRpc = rpc;

  const logEl = document.getElementById("event-log");
  const rpcStateEl = document.getElementById("rpc-state");
  const versionEl = document.getElementById("host-version");
  const wsDirEl = document.getElementById("workspace-dir");
  const wsListEl = document.getElementById("workspace-list");
  const melomgBadgeEl = document.getElementById("melomg-status-badge");
  const melomgDetailsEl = document.getElementById("melomg-details");

  function appendLog(line) {
    const ts = new Date().toISOString().slice(11, 19);
    logEl.textContent += `[${ts}] ${line}\n`;
    logEl.scrollTop = logEl.scrollHeight;
  }

  rpc.on("*", (evt) => {
    appendLog(`event:${evt.event} ${JSON.stringify(evt.payload)}`);
  });

  async function refreshAll() {
    try {
      const [hostInfo, workspaces, runtime] = await Promise.all([
        rpc.call("shell.host.info"),
        rpc.call("workspace.list", { includeAll: true }),
        rpc.call("melomg.runtime.status")
      ]);

      rpcStateEl.textContent = "Connected";
      versionEl.textContent = `v${hostInfo.metadata?.version || "2.2"}`;
      wsDirEl.textContent = hostInfo.activeWorkspaceDirectory || "";

      wsListEl.innerHTML = "";
      if (!workspaces || workspaces.length === 0) {
        const li = document.createElement("li");
        li.className = "muted";
        li.textContent = "No workspaces found in current directory.";
        wsListEl.appendChild(li);
      } else {
        for (const ws of workspaces) {
          const li = document.createElement("li");
          li.textContent = `${ws.id} (${ws.kind} · ${ws.itemCount} items)`;
          wsListEl.appendChild(li);
        }
      }

      const st = runtime.status;
      melomgBadgeEl.textContent = st?.isInstalled ? st.activeInferenceEngine : "Fallback Ready";
      melomgDetailsEl.innerHTML = "";
      const rows = [
        ["Available", String(runtime.available)],
        ["Installed", String(st?.isInstalled ?? false)],
        ["Provider", st?.installedProvider || "none"],
        ["Engine", st?.activeInferenceEngine || "managed-fallback"],
        ["Active Model", st?.activeModelName || "none"]
      ];
      for (const [k, v] of rows) {
        const keyEl = document.createElement("div");
        keyEl.className = "kv-key";
        keyEl.textContent = k;
        const valEl = document.createElement("div");
        valEl.textContent = v;
        melomgDetailsEl.append(keyEl, valEl);
      }

      appendLog(`boot ok: ${workspaces.length} workspace(s), melomg available=${runtime.available}`);
    } catch (err) {
      rpcStateEl.textContent = "Error";
      appendLog(`error: ${err.message}`);
    }
  }

  document.getElementById("btn-refresh")?.addEventListener("click", refreshAll);
  document.getElementById("btn-open-folder")?.addEventListener("click", async () => {
    try {
      const picked = await rpc.call("shell.dialog.openFolder", { title: "Select Meloberry Workspace Folder" });
      if (picked && picked.path) {
        await rpc.call("workspace.directory.set", { directory: picked.path });
        await refreshAll();
      }
    } catch (err) {
      appendLog(`openFolder error: ${err.message}`);
    }
  });

  refreshAll();
})();
