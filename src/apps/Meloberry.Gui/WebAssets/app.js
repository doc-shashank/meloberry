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

  const SPEC_TOPICS = [
    "@content", "@other",
    "session", "article", "quiz", "text", "image", "mcq", "flashcard",
    "layouts", "callout", "link", "markdown", "analyze", "pkg", "build",
    "batch", "patch", "table", "fill-blank", "assertion-reason", "spot-error",
    "diff", "mechanism", "relabel", "diagram-explore", "reveal", "case",
    "classify", "match", "numeric"
  ];

  const state = {
    activeWorkspaceDir: "",
    selectedAddress: "",
    workspaces: [],
    eventCount: 0,
    layoutProperties: []
  };

  const $ = (id) => document.getElementById(id);

  function fmtJson(value) {
    if (typeof value === "string") return value;
    try {
      return JSON.stringify(value, null, 2);
    } catch {
      return String(value);
    }
  }

  function toast(message, kind = "info") {
    const stack = $("toast-stack");
    if (!stack) return;
    const el = document.createElement("div");
    el.className = `toast ${kind}`;
    el.textContent = message;
    stack.appendChild(el);
    setTimeout(() => el.remove(), 4200);
  }

  function appendLog(line) {
    const logEl = $("event-log");
    const ts = new Date().toISOString().slice(11, 19);
    if (logEl) {
      logEl.textContent += `[${ts}] ${line}\n`;
      logEl.scrollTop = logEl.scrollHeight;
    }
    state.eventCount += 1;
    const countEl = $("event-count");
    if (countEl) countEl.textContent = String(state.eventCount);
  }

  function setSelectedAddress(address) {
    state.selectedAddress = address || "";
    $("active-entity-badge").textContent = state.selectedAddress || "No entity selected";
    if (state.selectedAddress) {
      if (!$("ws-address").value || $("ws-address").dataset.auto === "1") {
        $("ws-address").value = state.selectedAddress;
        $("ws-address").dataset.auto = "1";
      }
      if (!$("build-address").value || $("build-address").dataset.auto === "1") {
        $("build-address").value = state.selectedAddress;
        $("build-address").dataset.auto = "1";
      }
    }
    for (const li of document.querySelectorAll("#workspace-list li[data-id]")) {
      li.classList.toggle("selected", li.dataset.id === state.selectedAddress);
    }
  }

  // Event Subscriptions
  rpc.on("*", (evt) => {
    appendLog(`event:${evt.event} ${JSON.stringify(evt.payload)}`);
  });

  rpc.on("melomg.progress", (payload) => {
    const banner = $("melomg-progress-banner");
    if (banner) {
      const msg = payload?.message || `${payload?.stage || "progress"} (${payload?.figureCount ?? 0} figures)`;
      banner.textContent = msg;
    }
  });

  rpc.on("analysis.captured", (payload) => {
    toast(`Analysis captured for ${payload?.workspaceId || "WebApp"}`, "ok");
    const out = $("build-output");
    if (out) out.textContent = fmtJson({ event: "analysis.captured", ...payload });
  });

  rpc.on("workspace.draftUpdated", () => {
    toast("Workspace draft updated", "info");
  });

  rpc.on("workspace.webappBuilt", (payload) => {
    toast("WebApp build completed", "ok");
    if (payload?.webAppDirectory) {
      $("preview-dir").value = payload.webAppDirectory;
      $("analyze-path").value = payload.webAppDirectory;
    }
  });

  // Navigation & Tabs
  for (const btn of document.querySelectorAll(".nav-item[data-view]")) {
    btn.addEventListener("click", () => {
      const target = btn.dataset.view;
      for (const b of document.querySelectorAll(".nav-item")) {
        b.classList.toggle("active", b === btn);
      }
      for (const v of document.querySelectorAll(".view")) {
        v.classList.toggle("active", v.id === `view-${target}`);
      }
      if (target === "drafts") {
        loadDraft().catch(() => {});
        loadPresets().catch(() => {});
      } else if (target === "layouts") {
        loadLayoutBounds().catch(() => {});
      } else if (target === "build") {
        discoverWebApps().catch(() => {});
      }
    });
  }

  for (const btn of document.querySelectorAll(".tab-btn[data-tab]")) {
    btn.addEventListener("click", () => {
      const group = btn.closest(".tabs");
      const panel = btn.closest(".panel");
      for (const b of group.querySelectorAll(".tab-btn")) {
        b.classList.toggle("active", b === btn);
      }
      for (const pane of panel.querySelectorAll(".tab-pane")) {
        pane.classList.toggle("active", pane.id === `tab-${btn.dataset.tab}`);
      }
    });
  }

  // Event drawer toggle
  $("btn-toggle-drawer")?.addEventListener("click", () => {
    $("event-drawer")?.classList.toggle("collapsed");
  });
  $("btn-close-drawer")?.addEventListener("click", () => {
    $("event-drawer")?.classList.add("collapsed");
  });
  $("btn-clear-events")?.addEventListener("click", () => {
    $("event-log").textContent = "";
    state.eventCount = 0;
    $("event-count").textContent = "0";
  });

  // Window Chrome Actions
  $("btn-win-min")?.addEventListener("click", () => rpc.call("shell.window.minimize").catch(() => {}));
  $("btn-win-max")?.addEventListener("click", () => rpc.call("shell.window.maximize").catch(() => {}));
  $("btn-win-close")?.addEventListener("click", () => rpc.call("shell.window.close").catch(() => {}));
  $("drag-region")?.addEventListener("mousedown", (e) => {
    if (e.button === 0) rpc.call("shell.window.drag").catch(() => {});
  });

  // Boot & Core Refresh (preserves workspace.list + melomg.runtime.status for --smoke-report)
  async function refreshAll() {
    try {
      const includeAll = $("ws-include-all")?.checked ?? true;
      const [hostInfo, workspaces, runtime] = await Promise.all([
        rpc.call("shell.host.info"),
        rpc.call("workspace.list", { includeAll }),
        rpc.call("melomg.runtime.status")
      ]);

      $("rpc-state").textContent = "Connected";
      $("rpc-dot").className = "status-dot ok";
      $("host-version").textContent = `v${hostInfo.metadata?.version || "0.1.0"}`;
      state.activeWorkspaceDir = hostInfo.activeWorkspaceDirectory || "";
      $("workspace-dir").textContent = state.activeWorkspaceDir;
      $("workspace-dir").title = state.activeWorkspaceDir;

      renderWorkspaceList(workspaces || []);
      renderMelomgRuntime(runtime);

      appendLog(`boot ok: ${(workspaces || []).length} workspace(s), melomg available=${runtime?.available}`);
    } catch (err) {
      $("rpc-state").textContent = "Error";
      $("rpc-dot").className = "status-dot err";
      appendLog(`error: ${err.message}`);
      toast(err.message, "err");
    }
  }

  function renderWorkspaceList(workspaces) {
    state.workspaces = workspaces;
    const listEl = $("workspace-list");
    listEl.innerHTML = "";
    if (!workspaces.length) {
      const li = document.createElement("li");
      li.className = "muted";
      li.textContent = "No workspaces found in current directory.";
      listEl.appendChild(li);
      return;
    }

    for (const ws of workspaces) {
      const li = document.createElement("li");
      li.className = "clickable";
      li.dataset.id = ws.id;
      if (ws.id === state.selectedAddress) li.classList.add("selected");

      const meta = document.createElement("div");
      meta.className = "item-meta";
      const title = document.createElement("span");
      title.className = "item-title";
      title.textContent = ws.name || ws.title || ws.id;
      const sub = document.createElement("span");
      sub.className = "item-sub";
      sub.textContent = `${ws.id} · ${ws.kind} · ${ws.itemCount ?? 0} items`;
      meta.append(title, sub);

      const badge = document.createElement("span");
      badge.className = "badge badge-muted";
      badge.textContent = ws.kind || "workspace";

      li.append(meta, badge);
      li.addEventListener("click", () => {
        $("ws-address").dataset.auto = "1";
        $("build-address").dataset.auto = "1";
        setSelectedAddress(ws.id);
        inspectEntity().catch(() => {});
      });
      listEl.appendChild(li);
    }

    if (!state.selectedAddress && workspaces[0]?.id) {
      $("ws-address").dataset.auto = "1";
      $("build-address").dataset.auto = "1";
      setSelectedAddress(workspaces[0].id);
    }
  }

  function renderMelomgRuntime(runtime) {
    const st = runtime?.status;
    const badgeText = st?.isInstalled
      ? st.activeInferenceEngine
      : (runtime?.available ? "Fallback Ready" : "CLI Missing");
    $("melomg-status-badge").textContent = badgeText;
    $("melomg-topbar-badge").textContent = `MELOMG: ${badgeText}`;

    const detailsEl = $("melomg-details");
    detailsEl.innerHTML = "";
    const rows = [
      ["Available", String(Boolean(runtime?.available))],
      ["Installed", String(Boolean(st?.isInstalled))],
      ["Provider", st?.installedProvider || "none"],
      ["Engine", st?.activeInferenceEngine || "managed-fallback"],
      ["Active Model", st?.activeModelName || "none"],
      ["Runtime Dir", st?.runtimeDirectory || "-"],
      ["Diagnostics", st?.diagnosticMessage || "OK"]
    ];
    for (const [k, v] of rows) {
      const kEl = document.createElement("div");
      kEl.className = "kv-key";
      kEl.textContent = k;
      const vEl = document.createElement("div");
      vEl.textContent = v;
      detailsEl.append(kEl, vEl);
    }
  }

  // Topbar Buttons
  $("btn-refresh")?.addEventListener("click", refreshAll);
  $("btn-ws-reload")?.addEventListener("click", refreshAll);
  $("ws-include-all")?.addEventListener("change", refreshAll);

  $("btn-open-folder")?.addEventListener("click", async () => {
    try {
      const picked = await rpc.call("shell.dialog.openFolder", { title: "Select Meloberry Workspace Folder" });
      if (picked?.path) {
        await rpc.call("workspace.directory.set", { directory: picked.path });
        toast(`Switched folder to ${picked.path}`, "ok");
        await refreshAll();
      }
    } catch (err) {
      toast(err.message, "err");
    }
  });

  // View 1: Workspaces & Inspector Handlers
  $("ws-address")?.addEventListener("input", () => {
    $("ws-address").dataset.auto = "0";
  });
  $("build-address")?.addEventListener("input", () => {
    $("build-address").dataset.auto = "0";
  });

  async function inspectEntity() {
    const address = $("ws-address").value.trim();
    if (!address) return toast("Enter a workspace or entity address first.", "err");
    const view = $("ws-view-mode").value;
    const res = await rpc.call("workspace.get", { address, view });
    $("ws-inspector-out").textContent = fmtJson(res);
  }

  $("btn-ws-inspect")?.addEventListener("click", () => inspectEntity().catch((e) => toast(e.message, "err")));

  $("btn-ws-check")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      if (!address) return toast("Enter an address to lint.", "err");
      const res = await rpc.call("workspace.check", { address, verbose: true });
      $("ws-inspector-out").textContent = fmtJson(res);
      toast(res.isClean ? "Lint clean" : `Lint found issues`, res.isClean ? "ok" : "info");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-ws-clone")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      if (!address) return toast("Enter an address to clone.", "err");
      const res = await rpc.call("workspace.clone", {
        address,
        targetContainerAddress: $("ws-clone-target").value.trim() || undefined,
        newRef: $("ws-clone-ref").value.trim() || undefined
      });
      $("ws-inspector-out").textContent = fmtJson(res);
      toast("Entity cloned", "ok");
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-ws-delete")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      if (!address) return toast("Enter an address to delete.", "err");
      if (!window.confirm(`Delete '${address}'?`)) return;
      const res = await rpc.call("workspace.delete", { address });
      $("ws-inspector-out").textContent = fmtJson(res);
      toast(`Deleted ${address}`, "ok");
      state.selectedAddress = "";
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-ws-assets")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      if (!address) return toast("Enter a workspace address.", "err");
      const res = await rpc.call("workspace.assets.list", { address });
      $("ws-inspector-out").textContent = fmtJson(res);
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-ws-asset-add")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Select Asset File",
        filter: "Images & Media (*.png;*.jpg;*.jpeg;*.webp;*.svg)|*.png;*.jpg;*.jpeg;*.webp;*.svg|All Files (*.*)|*.*"
      });
      if (!picked?.path) return;
      const res = await rpc.call("workspace.assets.add", {
        address: address || undefined,
        sourceFilePath: picked.path
      });
      $("ws-inspector-out").textContent = fmtJson(res);
      toast("Asset added", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-ws-asset-prune")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      if (!address) return toast("Enter a workspace address.", "err");
      const res = await rpc.call("workspace.assets.prune", { address, dryRun: false });
      $("ws-inspector-out").textContent = fmtJson(res);
      toast("Assets pruned", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-apply-pick-file")?.addEventListener("click", async () => {
    const picked = await rpc.call("shell.dialog.openFile", {
      title: "Select Spec File",
      filter: "Specs (*.json;*.md)|*.json;*.md|All Files (*.*)|*.*"
    }).catch(() => null);
    if (picked?.path) $("apply-file-path").value = picked.path;
  });

  $("btn-apply-run")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("workspace.apply", {
        targetAddress: $("apply-target").value.trim() || undefined,
        filePath: $("apply-file-path").value.trim() || undefined,
        spec: $("apply-inline-json").value.trim() || undefined,
        dryRun: $("apply-dry-run").checked,
        includeAllThemes: $("apply-all-themes").checked
      });
      $("ws-inspector-out").textContent = fmtJson(res);
      document.querySelector('[data-tab="ws-output"]')?.click();
      toast("Spec applied", "ok");
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-patch-run")?.addEventListener("click", async () => {
    try {
      const address = $("ws-address").value.trim();
      if (!address) return toast("Enter an entity address to patch.", "err");
      const setPairs = $("patch-set-lines").value
        .split(/\r?\n/)
        .map((s) => s.trim())
        .filter(Boolean);
      const res = await rpc.call("workspace.patch", {
        address,
        set: setPairs.length ? setPairs : undefined,
        move: $("patch-move").value.trim() || undefined,
        moveTo: $("patch-move-to").value.trim() || undefined,
        patch: $("patch-inline-json").value.trim() || undefined
      });
      $("ws-inspector-out").textContent = fmtJson(res);
      document.querySelector('[data-tab="ws-output"]')?.click();
      toast("Patch applied", "ok");
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-batch-pick-file")?.addEventListener("click", async () => {
    const picked = await rpc.call("shell.dialog.openFile", {
      title: "Select Batch JSON File",
      filter: "JSON (*.json)|*.json|All Files (*.*)|*.*"
    }).catch(() => null);
    if (picked?.path) $("batch-file-path").value = picked.path;
  });

  $("btn-batch-run")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("workspace.batch", {
        filePath: $("batch-file-path").value.trim() || undefined,
        operations: $("batch-inline-json").value.trim() || undefined
      });
      $("ws-inspector-out").textContent = fmtJson(res);
      document.querySelector('[data-tab="ws-output"]')?.click();
      toast("Batch completed", "ok");
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  // View 2: Draft & Presets Studio
  async function loadDraft() {
    const res = await rpc.call("draft.get", {});
    const draft = res?.draft || res;
    $("draft-title").value = draft?.title || "";
    $("draft-desc").value = draft?.description || "";
    $("draft-json").value = fmtJson(draft);
    $("draft-output").textContent = fmtJson({ workspacePath: res?.workspacePath, components: draft?.components?.length ?? 0 });
  }

  async function loadPresets() {
    const res = await rpc.call("preset.list", {});
    const presets = res?.presets || [];
    const listEl = $("preset-list");
    listEl.innerHTML = "";
    if (!presets.length) {
      listEl.innerHTML = `<li class="muted">No presets found.</li>`;
      return;
    }
    for (const p of presets) {
      const li = document.createElement("li");
      const meta = document.createElement("div");
      meta.className = "item-meta";
      const t = document.createElement("span");
      t.className = "item-title";
      t.textContent = p.name || p.id;
      const s = document.createElement("span");
      s.className = "item-sub";
      s.textContent = `${p.id} · ${p.isBuiltIn ? "built-in" : "custom"}`;
      meta.append(t, s);

      const actions = document.createElement("div");
      actions.className = "inline-controls";
      const applyBtn = document.createElement("button");
      applyBtn.className = "btn-primary btn-sm";
      applyBtn.textContent = "Apply";
      applyBtn.addEventListener("click", async () => {
        try {
          const applied = await rpc.call("preset.apply", { presetIdOrFilePath: p.id });
          $("draft-json").value = fmtJson(applied?.draft || applied);
          $("draft-output").textContent = fmtJson(applied);
          toast(`Applied preset '${p.name || p.id}'`, "ok");
        } catch (e) { toast(e.message, "err"); }
      });
      actions.appendChild(applyBtn);

      if (!p.isBuiltIn) {
        const delBtn = document.createElement("button");
        delBtn.className = "btn-danger btn-sm";
        delBtn.textContent = "Del";
        delBtn.addEventListener("click", async () => {
          try {
            await rpc.call("preset.delete", { presetId: p.id });
            toast(`Deleted preset '${p.id}'`, "ok");
            await loadPresets();
          } catch (e) { toast(e.message, "err"); }
        });
        actions.appendChild(delBtn);
      }

      li.append(meta, actions);
      listEl.appendChild(li);
    }
  }

  $("btn-draft-load")?.addEventListener("click", () => loadDraft().catch((e) => toast(e.message, "err")));
  $("btn-preset-reload")?.addEventListener("click", () => loadPresets().catch((e) => toast(e.message, "err")));

  $("btn-draft-patch-meta")?.addEventListener("click", async () => {
    try {
      const payload = {
        op: "patch-meta",
        title: $("draft-title").value,
        description: $("draft-desc").value
      };
      if ($("draft-container").value) payload.container = $("draft-container").value;
      if ($("draft-format").value) payload.authoringFormat = $("draft-format").value;
      if ($("draft-workflow").value) payload.workflowMode = $("draft-workflow").value;
      const res = await rpc.call("draft.mutate", payload);
      $("draft-json").value = fmtJson(res?.draft || res);
      $("draft-output").textContent = fmtJson(res);
      toast("Draft metadata saved", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-draft-replace")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("draft.replace", { draft: $("draft-json").value });
      $("draft-output").textContent = fmtJson(res);
      toast("Draft replaced", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-draft-readiness")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("draft.readiness", {});
      $("draft-output").textContent = fmtJson(res);
      toast("Readiness check complete", "info");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-draft-scaffold")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("workspace.scaffold", {
        blueprint: $("draft-json").value.trim() || undefined,
        format: "md",
        allowPlaceholders: $("fin-placeholders").checked
      });
      $("draft-output").textContent = fmtJson(res);
      toast("Scaffold generated", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-draft-finalize")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("draft.finalize", {
        allowPlaceholders: $("fin-placeholders").checked,
        includeAllThemes: $("fin-all-themes").checked,
        verifyWeb: $("fin-verify").checked,
        staticVerifyOnly: $("fin-static-only").checked
      });
      $("draft-output").textContent = fmtJson(res);
      if (res?.webAppDirectory) {
        $("preview-dir").value = res.webAppDirectory;
        $("analyze-path").value = res.webAppDirectory;
      }
      toast("Draft finalized into WebApp", "ok");
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-preset-import")?.addEventListener("click", async () => {
    try {
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Import Preset",
        filter: "Meloberry Preset (*.mbypreset;*.json)|*.mbypreset;*.json|All Files (*.*)|*.*"
      });
      if (!picked?.path) return;
      const res = await rpc.call("preset.import", { filePath: picked.path });
      $("draft-output").textContent = fmtJson(res);
      toast("Preset imported", "ok");
      await loadPresets();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-preset-export")?.addEventListener("click", async () => {
    try {
      const picked = await rpc.call("shell.dialog.saveFile", {
        title: "Export Draft as Preset",
        filter: "Meloberry Preset (*.mbypreset)|*.mbypreset|JSON (*.json)|*.json",
        defaultFileName: "custom.mbypreset"
      });
      if (!picked?.path) return;
      const res = await rpc.call("preset.export", {
        outputFilePath: picked.path,
        name: $("draft-title").value.trim() || "Exported Preset",
        saveToLibrary: true
      });
      $("draft-output").textContent = fmtJson(res);
      toast("Preset exported", "ok");
      await loadPresets();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-preset-save")?.addEventListener("click", async () => {
    try {
      const raw = $("preset-save-json").value.trim();
      if (!raw) return toast("Paste preset JSON first.", "err");
      const res = await rpc.call("preset.save", { preset: raw });
      $("draft-output").textContent = fmtJson(res);
      toast("Preset saved", "ok");
      await loadPresets();
    } catch (e) { toast(e.message, "err"); }
  });

  // View 3: Build, Preview, Packages & Telemetry
  async function discoverWebApps() {
    const apps = await rpc.call("workspace.discoverWebApps", {});
    const sel = $("discovered-webapps");
    sel.innerHTML = `<option value="">Discovered WebApps (${(apps || []).length})...</option>`;
    for (const app of apps || []) {
      const opt = document.createElement("option");
      const dir = app.directoryPath || app.webAppDirectory || app.path || String(app);
      opt.value = dir;
      opt.textContent = app.title ? `${app.title} — ${dir}` : dir;
      sel.appendChild(opt);
    }
  }

  $("btn-discover-webapps")?.addEventListener("click", () => discoverWebApps().catch((e) => toast(e.message, "err")));
  $("discovered-webapps")?.addEventListener("change", () => {
    const val = $("discovered-webapps").value;
    if (val) {
      $("preview-dir").value = val;
      $("analyze-path").value = val;
    }
  });

  $("btn-build-pick-dir")?.addEventListener("click", async () => {
    const picked = await rpc.call("shell.dialog.openFolder", { title: "Select Build Output Folder" }).catch(() => null);
    if (picked?.path) $("build-out-dir").value = picked.path;
  });

  $("btn-analyze-pick-dir")?.addEventListener("click", async () => {
    const picked = await rpc.call("shell.dialog.openFolder", { title: "Select Built WebApp Folder" }).catch(() => null);
    if (picked?.path) {
      $("analyze-path").value = picked.path;
      $("preview-dir").value = picked.path;
    }
  });

  $("btn-build-run")?.addEventListener("click", async () => {
    try {
      const address = $("build-address").value.trim();
      if (!address) return toast("Enter a workspace address to build.", "err");
      const res = await rpc.call("build.webapp", {
        address,
        outputDirectory: $("build-out-dir").value.trim() || undefined,
        includeAllThemes: $("build-all-themes").checked,
        verify: $("build-verify").checked,
        staticVerifyOnly: $("build-static-only").checked
      });
      $("build-output").textContent = fmtJson(res);
      const outDir = res?.outputDirectory || res?.webAppDirectory;
      if (outDir) {
        $("preview-dir").value = outDir;
        $("analyze-path").value = outDir;
      }
      toast("WebApp built successfully", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-preview-start")?.addEventListener("click", async () => {
    try {
      const directoryPath = $("preview-dir").value.trim();
      if (!directoryPath) return toast("Select or enter a built WebApp directory.", "err");
      const res = await rpc.call("build.preview.start", { directoryPath });
      $("preview-url-bar").textContent = `Serving ${res.url}`;
      $("preview-frame").src = res.url;
      toast("Preview server started", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-preview-stop")?.addEventListener("click", async () => {
    try {
      await rpc.call("build.preview.stop", {});
      $("preview-url-bar").textContent = "Preview server stopped";
      $("preview-frame").src = "about:blank";
      toast("Preview server stopped", "info");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-pkg-export")?.addEventListener("click", async () => {
    try {
      const address = $("build-address").value.trim();
      if (!address) return toast("Enter a workspace address to export.", "err");
      const picked = await rpc.call("shell.dialog.saveFile", {
        title: "Export Meloberry Package",
        filter: "Meloberry Package (*.mbypkg)|*.mbypkg",
        defaultFileName: `${address}.mbypkg`
      });
      if (!picked?.path) return;
      const res = await rpc.call("pkg.export", {
        address,
        outputPath: picked.path,
        targetPlatform: $("pkg-platform").value,
        includeLayout: $("pkg-include-layout").checked
      });
      $("build-output").textContent = fmtJson(res);
      toast("Package exported", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-pkg-import")?.addEventListener("click", async () => {
    try {
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Import Meloberry Package",
        filter: "Meloberry Package (*.mbypkg)|*.mbypkg|All Files (*.*)|*.*"
      });
      if (!picked?.path) return;
      const res = await rpc.call("pkg.import", { packagePath: picked.path });
      $("build-output").textContent = fmtJson(res);
      toast("Package imported", "ok");
      await refreshAll();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-analyze-verify")?.addEventListener("click", async () => {
    try {
      const webDirectory = $("analyze-path").value.trim();
      if (!webDirectory) return toast("Enter a built WebApp directory.", "err");
      const res = await rpc.call("analyze.verify", {
        webDirectory,
        staticOnly: $("verify-static-only").checked
      });
      $("build-output").textContent = fmtJson(res);
      toast(res?.passed ? "WebApp verification passed" : "Verification reported issues", res?.passed ? "ok" : "info");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-analyze-query")?.addEventListener("click", async () => {
    try {
      const path = $("analyze-path").value.trim();
      if (!path) return toast("Enter a WebApp or report path.", "err");
      const res = await rpc.call("analyze.query", { path, includeAllRuns: true });
      $("build-output").textContent = fmtJson(res);
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-analyze-ingest")?.addEventListener("click", async () => {
    try {
      const webAppDirectory = $("analyze-path").value.trim();
      if (!webAppDirectory) return toast("Enter a WebApp directory first.", "err");
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Select Analysis JSON Report",
        filter: "JSON (*.json)|*.json|All Files (*.*)|*.*"
      });
      if (!picked?.path) return;
      const res = await rpc.call("analyze.ingest", { webAppDirectory, sourceFilePath: picked.path });
      $("build-output").textContent = fmtJson(res);
      toast("Analysis report ingested", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  // View 4: Layout Profiles & Live Editor
  async function loadLayoutBounds() {
    const targetType = $("layout-target").value;
    const res = await rpc.call("layout.get", { targetType });
    const props = res?.properties || [];
    state.layoutProperties = props;
    const tbody = $("layout-tbody");
    tbody.innerHTML = "";
    if (!props.length) {
      tbody.innerHTML = `<tr><td colspan="5" class="muted">No properties returned.</td></tr>`;
      return;
    }
    for (const p of props) {
      const tr = document.createElement("tr");
      const nameTd = document.createElement("td");
      nameTd.innerHTML = `<strong>${p.property}</strong><div class="item-sub">${p.description || ""}</div>`;

      const valTd = document.createElement("td");
      const inp = document.createElement("input");
      inp.type = "text";
      inp.value = p.currentValue ?? "";
      inp.dataset.prop = p.property;
      valTd.appendChild(inp);

      const boundsTd = document.createElement("td");
      boundsTd.className = "item-sub";
      boundsTd.textContent = p.allowedBounds || "";

      const defTd = document.createElement("td");
      defTd.className = "item-sub";
      defTd.textContent = p.defaultValue ?? "";

      const actTd = document.createElement("td");
      const setBtn = document.createElement("button");
      setBtn.className = "btn-subtle btn-sm";
      setBtn.textContent = "Set";
      setBtn.addEventListener("click", async () => {
        try {
          const updated = await rpc.call("layout.set", {
            targetType,
            property: p.property,
            value: inp.value
          });
          inp.value = updated.normalizedValue;
          toast(`Updated ${p.property} = ${updated.normalizedValue}`, "ok");
        } catch (e) { toast(e.message, "err"); }
      });
      actTd.appendChild(setBtn);

      tr.append(nameTd, valTd, boundsTd, defTd, actTd);
      tbody.appendChild(tr);
    }
  }

  $("btn-layout-load")?.addEventListener("click", () => loadLayoutBounds().catch((e) => toast(e.message, "err")));
  $("layout-target")?.addEventListener("change", () => loadLayoutBounds().catch(() => {}));

  $("btn-layout-save")?.addEventListener("click", async () => {
    try {
      const targetType = $("layout-target").value;
      const map = {};
      for (const inp of document.querySelectorAll("#layout-tbody input[data-prop]")) {
        map[inp.dataset.prop] = inp.value;
      }
      const res = await rpc.call("layout.save", { profiles: { [targetType]: map } });
      toast(res?.saved ? `Saved ${targetType} profile` : "Save reported errors", res?.saved ? "ok" : "err");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-layout-reset")?.addEventListener("click", async () => {
    try {
      const targetType = $("layout-target").value;
      await rpc.call("layout.reset", { targetType });
      toast(`Reset ${targetType} profile to defaults`, "ok");
      await loadLayoutBounds();
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-layout-editor-start")?.addEventListener("click", async () => {
    try {
      const targetComponent = $("layout-target").value;
      const res = await rpc.call("layout.editor.start", { targetComponent });
      $("layout-editor-url-bar").textContent = `Live Editor (${res.targetComponent}): ${res.url}`;
      $("layout-editor-frame").src = res.url;
      toast("Live layout editor started", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-layout-editor-stop")?.addEventListener("click", async () => {
    try {
      await rpc.call("layout.editor.stop", {});
      $("layout-editor-url-bar").textContent = "Layout editor stopped";
      $("layout-editor-frame").src = "about:blank";
      toast("Layout editor stopped", "info");
    } catch (e) { toast(e.message, "err"); }
  });

  // View 5: MELOMG PDF Figure Studio
  $("btn-melomg-refresh")?.addEventListener("click", async () => {
    try {
      const runtime = await rpc.call("melomg.runtime.status");
      renderMelomgRuntime(runtime);
      toast("MELOMG runtime status refreshed", "info");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-melomg-install")?.addEventListener("click", async () => {
    try {
      $("melomg-progress-banner").textContent = "Installing ONNX runtime...";
      const res = await rpc.call("melomg.runtime.install", {
        provider: $("melomg-provider").value,
        includeModel: $("melomg-include-model").checked
      });
      $("melomg-output").textContent = fmtJson(res);
      toast("MELOMG runtime installation completed", "ok");
      const status = await rpc.call("melomg.runtime.status");
      renderMelomgRuntime(status);
    } catch (e) {
      $("melomg-progress-banner").textContent = `Install failed: ${e.message}`;
      toast(e.message, "err");
    }
  });

  $("btn-melomg-pick-pdf")?.addEventListener("click", async () => {
    const picked = await rpc.call("shell.dialog.openFile", {
      title: "Select PDF Document",
      filter: "PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*"
    }).catch(() => null);
    if (picked?.path) {
      $("melomg-pdf-path").value = picked.path;
      if (!$("melomg-extract-target").value) $("melomg-extract-target").value = picked.path;
    }
  });

  $("btn-melomg-pick-out")?.addEventListener("click", async () => {
    const picked = await rpc.call("shell.dialog.openFolder", { title: "Select Figure Output Folder" }).catch(() => null);
    if (picked?.path) $("melomg-extract-out").value = picked.path;
  });

  $("btn-melomg-ingest")?.addEventListener("click", async () => {
    try {
      const pdfPath = $("melomg-pdf-path").value.trim();
      if (!pdfPath) return toast("Select a PDF file first.", "err");
      const confVal = $("melomg-confidence").value.trim();
      const res = await rpc.call("melomg.pdf.ingest", {
        pdfPath,
        confidenceOverride: confVal ? Number(confVal) : undefined
      });
      $("melomg-output").textContent = fmtJson(res);
      if (res?.documentId) $("melomg-extract-target").value = res.documentId;

      const listEl = $("melomg-figures-list");
      listEl.innerHTML = "";
      const figs = res?.figures || [];
      if (!figs.length) {
        listEl.innerHTML = `<li class="muted">No figures detected in document.</li>`;
      } else {
        for (const f of figs) {
          const li = document.createElement("li");
          li.className = "clickable";
          li.innerHTML = `<div class="item-meta"><span class="item-title">${f.figureNumber ? `Fig. ${f.figureNumber}` : `#${f.index}`} · p${f.pageNumber} (${f.category})</span><span class="item-sub">${f.figureId} ${f.caption ? "— " + f.caption : ""}</span></div>`;
          li.addEventListener("click", () => {
            $("melomg-figure-id").value = f.figureId;
            if (f.figureNumber) $("melomg-extract-selectors").value = f.figureNumber;
          });
          listEl.appendChild(li);
        }
      }
      toast(`Ingested ${res?.figureCount ?? 0} figure(s)`, "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-melomg-extract")?.addEventListener("click", async () => {
    try {
      const target = $("melomg-extract-target").value.trim();
      if (!target) return toast("Enter a document ID or PDF path.", "err");
      const selectors = $("melomg-extract-selectors").value
        .split(",")
        .map((s) => s.trim())
        .filter(Boolean);
      const dpi = Number($("melomg-extract-dpi").value);
      const res = await rpc.call("melomg.pdf.extract", {
        target,
        selectors: selectors.length ? selectors : undefined,
        outputDirectory: $("melomg-extract-out").value.trim() || undefined,
        format: $("melomg-extract-format").value,
        dpi: Number.isFinite(dpi) && dpi > 0 ? dpi : undefined,
        includeCaption: $("melomg-include-caption").checked,
        obfuscateAllLabels: $("melomg-mask-all").checked,
        obfuscateStyle: $("melomg-mask-style").value || undefined
      });
      $("melomg-output").textContent = fmtJson(res);
      toast(`Extracted ${(res || []).length} figure(s)`, "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-melomg-automask")?.addEventListener("click", async () => {
    try {
      const figureId = $("melomg-figure-id").value.trim();
      if (!figureId) return toast("Select or enter a Figure ID.", "err");
      const res = await rpc.call("melomg.figure.automask", { figureId });
      $("melomg-output").textContent = fmtJson(res);
      toast(`Auto-masked ${(res || []).length} label(s)`, "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  // View 6: Specs & AI Prime Workbench
  function renderTopicChips() {
    const container = $("spec-topic-chips");
    container.innerHTML = "";
    for (const topic of SPEC_TOPICS) {
      const chip = document.createElement("button");
      chip.className = "chip";
      chip.textContent = topic;
      chip.addEventListener("click", () => {
        $("spec-filter").value = topic;
        fetchSpec([topic]).catch((e) => toast(e.message, "err"));
      });
      container.appendChild(chip);
    }
  }

  async function fetchSpec(topics) {
    const res = await rpc.call("spec.get", {
      topics: topics && topics.length ? topics : undefined,
      includeTemplates: $("spec-templates").checked,
      includeNested: $("spec-nested").checked
    });
    $("spec-output").textContent = fmtJson(res);
  }

  $("btn-spec-fetch")?.addEventListener("click", () => {
    const raw = $("spec-filter").value.trim();
    const topics = raw ? raw.split(/[,\s]+/).filter(Boolean) : [];
    fetchSpec(topics).catch((e) => toast(e.message, "err"));
  });

  $("btn-spec-load-all")?.addEventListener("click", () => {
    fetchSpec([]).catch((e) => toast(e.message, "err"));
  });

  $("btn-prime-generate")?.addEventListener("click", async () => {
    try {
      const rawTopics = $("prime-topics").value.trim();
      const topics = rawTopics ? rawTopics.split(/[,\s]+/).filter(Boolean) : undefined;
      const res = await rpc.call("prime.generate", {
        format: $("prime-format").value,
        container: $("prime-container").value || undefined,
        topics
      });
      $("prime-output").textContent = res?.guide || fmtJson(res);
      $("prime-metrics").textContent = `~${res?.approximateTokens ?? 0} tokens · ${res?.characterCount ?? 0} chars`;
      toast("Prime guide generated", "ok");
    } catch (e) { toast(e.message, "err"); }
  });

  $("btn-prime-copy")?.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText($("prime-output").textContent || "");
      toast("Copied to clipboard", "ok");
    } catch {
      toast("Clipboard copy unavailable", "err");
    }
  });

  renderTopicChips();
  refreshAll();
})();
