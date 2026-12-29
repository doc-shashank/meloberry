import { rpc, toast, esc } from "../../core/rpc.js";
import { formatBytes, copyToClipboard } from "../../core/utils.js";
import {
  appState,
  subscribe,
  setState,
  setTheme,
  setExportDirectory,
  getEffectiveExportDirectory
} from "../../core/state.js";
import { formatWorkspaceLabel } from "./chrome.js";
import { renderQrSvg } from "./qr-svg.js";

const $ = (id) => document.getElementById(id);

let settingsReqId = 0;
let settingsUnsub = null;
let pairCountdownTimer = null;

function clearPairCountdown() {
  if (pairCountdownTimer) {
    clearInterval(pairCountdownTimer);
    pairCountdownTimer = null;
  }
}

export function closeSettingsModal() {
  settingsReqId++;
  clearPairCountdown();
  if (settingsUnsub) {
    settingsUnsub();
    settingsUnsub = null;
  }
  $("settingsModal")?.classList.add("hidden");
}

export async function refreshToolchainStatus() {
  if (!rpc.isAvailable) return appState.toolchain;
  try {
    const tc = await rpc.call("shell.toolchain.status");
    const nextToolchain = {
      checked: true,
      cliInstalled: Boolean(tc?.cliInstalled),
      cliPath: tc?.cliPath || null,
      pdfEngineAvailable: true,
      pdfRuntimeReady: Boolean(tc?.pdfRuntimeReady),
      pdfEngine: tc?.pdfEngine || "",
      pdfDiagnostic: tc?.pdfDiagnostic || ""
    };
    const patch = {
      toolchain: nextToolchain,
      pdfEngineAvailable: true,
      pdfRuntimeReady: Boolean(tc?.pdfRuntimeReady)
    };
    if (tc?.pdfStatus) {
      patch.pdfStatus = tc.pdfStatus;
    }
    setState(patch, "toolchain");
    return nextToolchain;
  } catch {
    return appState.toolchain;
  }
}

export function openSettingsModal({ onClearPdfCache } = {}) {
  const modal = $("settingsModal");
  const body = $("settingsModalBody");
  if (!modal || !body) return;
  const wasOpen = !modal.classList.contains("hidden");
  const prevScrollTop = wasOpen ? body.scrollTop : 0;
  const prevAdvancedOpen = wasOpen && Boolean(body.querySelector("#settingsPdfAdvancedDetails")?.open);
  const prevOssOpen = wasOpen && Boolean(body.querySelector("#settingsOssNoticeDetails")?.open);
  const myReqId = ++settingsReqId;

  const themes = [
    { id: "berry", name: "Berry", desc: "Warm plum & rose accent (Default)", swatches: ["#fdf6f9", "#ffffff", "#b8295b"] },
    { id: "light", name: "Light", desc: "Crisp neutral daylight", swatches: ["#f6f8fa", "#ffffff", "#2563eb"] },
    { id: "dark", name: "Dark", desc: "Low-glare slate night mode", swatches: ["#0f1117", "#181b24", "#f43f5e"] },
    { id: "paper", name: "Paper", desc: "Warm editorial study paper", swatches: ["#f7f3e9", "#fffdf8", "#9a3412"] }
  ];

  const meta = appState.hostInfo?.metadata;
  const tc = appState.toolchain || {};
  const cliPath = tc.cliPath || "";
  const activeWs = appState.activeWorkspaceDir || "";
  const productMetaText = meta?.productName
    ? `${meta.productName} · ${meta.runtime || ".NET Desktop"}`
    : "";

  const isStale = () => myReqId !== settingsReqId || modal.classList.contains("hidden");
  const reopen = () => {
    if (isStale()) return;
    openSettingsModal({ onClearPdfCache });
  };

  body.innerHTML = `
    <section class="card settings-block">
      <h3>Appearance Theme</h3>
      <div class="form-grid">
        ${themes
          .map(
            (t) => `
          <button type="button" class="card settings-theme-card ${appState.theme === t.id ? "drop-target-active" : ""}" data-pick-theme="${t.id}">
            <div>
              <strong>${esc(t.name)}</strong>
              <div class="muted">${esc(t.desc)}</div>
            </div>
            <span class="settings-theme-swatches" aria-hidden="true">
              ${t.swatches.map((hex) => `<span class="settings-theme-swatch" style="background:${hex};"></span>`).join("")}
            </span>
          </button>
        `
          )
          .join("")}
      </div>
    </section>

    <section class="card settings-block">
      <div class="row-between gap-8 wrap" style="margin-bottom:10px;">
        <h3 style="margin:0;">Toolchain &amp; Runtime Status</h3>
        <button id="btnRecheckToolchain" class="btn btn-xs btn-ghost" type="button">Re-check Toolchain</button>
      </div>
      <div class="settings-status-list">
        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Host Version</span>
            <div class="row gap-8 wrap">
              <span class="pill pill-accent">${esc(appState.hostVersion)}</span>
              ${productMetaText ? `<span class="muted" style="font-size:12px;">${esc(productMetaText)}</span>` : ""}
            </div>
          </div>
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Meloberry CLI (mby)</span>
            <span class="pill ${tc.cliInstalled ? "pill-ok" : "pill-warn"}">${tc.cliInstalled ? "Installed" : "Not Detected"}</span>
          </div>
          ${tc.cliInstalled && cliPath ? `
            <div class="settings-path-row">
              <span class="settings-path-text" title="${esc(cliPath)}">${esc(cliPath)}</span>
              <button id="btnSettingsCopyCliPath" class="btn btn-xs btn-ghost" type="button">Copy</button>
            </div>
          ` : (!tc.cliInstalled ? `<div class="muted" style="font-size:11.5px;">Agentic Pipeline disabled until <code>mby</code> is installed.</div>` : "")}
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">PDF Extraction &amp; ONNX Engine</span>
            <div class="row gap-6 wrap">
              <span class="pill ${tc.pdfRuntimeReady ? "pill-ok" : "pill-warn"}">
                ${tc.pdfRuntimeReady ? "ONNX Ready" : "Runtime Not Downloaded"}
              </span>
              <span class="pill">${esc(tc.pdfEngine || "pdfium")}</span>
              ${!tc.pdfRuntimeReady ? `
                <button id="btnSettingsDownloadDirectMl" class="btn btn-xs btn-primary" type="button">Download DirectML</button>
                <button id="btnSettingsDownloadCpu" class="btn btn-xs btn-ghost" type="button">CPU Only</button>
              ` : `
                <button id="btnSettingsSwitchProvider" class="btn btn-xs btn-ghost" type="button">
                  Switch to ${String(appState.pdfStatus?.installedProvider || "").toLowerCase() === "directml" ? "CPU" : "DirectML"}
                </button>
                <button id="btnSettingsRemoveRuntime" class="btn btn-xs btn-danger-ghost" type="button">Remove Runtime</button>
              `}
              <button id="btnSettingsClearPdfCache" class="btn btn-xs btn-ghost" type="button">Clear Cache</button>
            </div>
          </div>
          <div id="settingsPdfCacheInfo" class="muted" style="font-size:11.5px;">Checking PDF document cache...</div>

          <details class="settings-pdf-details" id="settingsPdfAdvancedDetails" ${prevAdvancedOpen ? "open" : ""}>
            <summary>Extraction Defaults &amp; Model Thresholds</summary>
            <div id="settingsPdfAdvancedHost" class="muted" style="font-size:12px;margin-top:8px;">Loading PDF defaults and ONNX model settings...</div>
          </details>
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Active Workspace</span>
            <div class="row gap-6 wrap">
              <strong style="font-size:12.5px;" title="${esc(activeWs || "None selected")}">${esc(formatWorkspaceLabel(activeWs, "None selected"))}</strong>
              ${activeWs ? `<button id="btnSettingsCopyWsPath" class="btn btn-xs btn-ghost" type="button">Copy</button>` : ""}
              ${activeWs ? `<button id="btnSettingsOpenWsFolder" class="btn btn-xs btn-ghost" type="button">Open Folder</button>` : ""}
            </div>
          </div>
          ${activeWs ? `<div class="settings-path-text" title="${esc(activeWs)}">${esc(activeWs)}</div>` : ""}
        </div>

        <div class="settings-status-row">
          <div class="settings-status-row-head">
            <span class="settings-status-label">Default Export Folder</span>
            <div class="row gap-6 wrap">
              <button id="btnSettingsPickExportDir" class="btn btn-xs btn-ghost" type="button">Change...</button>
              ${appState.exportDirectory ? `<button id="btnSettingsResetExportDir" class="btn btn-xs btn-ghost" type="button">Reset Default</button>` : ""}
            </div>
          </div>
          <div class="settings-path-text" title="${esc(getEffectiveExportDirectory() || "Downloads\\Meloberry")}">${esc(getEffectiveExportDirectory() || "Downloads\\Meloberry")}</div>
          <div class="muted" style="font-size:11.5px;margin-top:4px;">Used as the default save location for WebApp, .mbypkg, Course Pack, and Review Pack exports.</div>
        </div>
      </div>
    </section>

    <section class="card settings-block" id="settingsLanSyncSection">
      <div class="row-between gap-8 wrap" style="margin-bottom:10px;">
        <div class="row gap-8 wrap">
          <h3 style="margin:0;">Android Companion (LAN Sync)</h3>
          <span id="lanSyncStatusPill" class="pill">Checking...</span>
        </div>
        <label class="check-label" style="font-size:12px;">
          <input type="checkbox" id="lanSyncEnabledToggle" />
          Enable LAN Sync
        </label>
      </div>
      <div id="lanSyncStatusDetails" class="muted" style="font-size:12px;margin-bottom:8px;">
        Sync sessions, review decks, telemetry, and exam targets directly over your local Wi-Fi with pinned self-signed TLS.
      </div>
      <div class="muted" style="font-size:11px;margin-bottom:10px;">
        Tip: When enabling LAN Sync for the first time on Windows, allow Meloberry Studio on Private networks in Windows Defender Firewall (TCP port 47821).
      </div>
      <div id="lanSyncHostRow" class="hidden row gap-8 wrap" style="margin-bottom:10px;align-items:center;">
        <label for="lanSyncHostSelect" class="muted" style="font-size:11.5px;">Pairing IP:</label>
        <select id="lanSyncHostSelect" class="input" style="max-width:220px;padding:4px 8px;font-size:12px;"></select>
      </div>
      <div class="row gap-8 wrap" style="margin-bottom:10px;">
        <button id="btnLanSyncPairStart" class="btn btn-xs btn-primary" type="button" disabled>Pair Android Device</button>
        <button id="btnLanSyncCopyFp" class="btn btn-xs btn-ghost" type="button" disabled>Copy Full Fingerprint</button>
        <button id="btnLanSyncRefresh" class="btn btn-xs btn-ghost" type="button">Refresh</button>
      </div>
      <div id="lanSyncPairingBox" class="hidden" style="border:1px solid var(--border, #d8dee4);border-radius:10px;padding:12px;margin-bottom:10px;">
        <div class="row gap-12 wrap" style="align-items:center;">
          <div id="lanSyncQrHost" style="background:#fff;padding:6px;border-radius:8px;line-height:0;"></div>
          <div style="flex:1 1 180px;">
            <div class="muted" style="font-size:11.5px;">Scan in Meloberry Android or enter PIN:</div>
            <div id="lanSyncPinDisplay" style="font-size:24px;font-weight:700;letter-spacing:4px;font-variant-numeric:tabular-nums;margin:4px 0;">------</div>
            <div id="lanSyncPairMeta" class="muted" style="font-size:11.5px;"></div>
            <div id="lanSyncPairCountdown" class="muted" style="font-size:11.5px;margin-top:4px;font-variant-numeric:tabular-nums;"></div>
            <div class="row gap-6 wrap" style="margin-top:8px;">
              <button id="btnLanSyncCopyLink" class="btn btn-xs btn-ghost" type="button">Copy Pairing Link</button>
            </div>
          </div>
        </div>
      </div>
      <div>
        <div class="muted" style="font-size:11.5px;margin-bottom:6px;font-weight:600;">Paired Devices</div>
        <div id="lanSyncDevicesList" class="muted" style="font-size:12px;">Loading paired devices...</div>
      </div>
    </section>

    <section class="card settings-block">
      <div class="row-between gap-8 wrap" style="margin-bottom:8px;">
        <h3 style="margin:0;">Open Source Notice</h3>
        <button id="btnSettingsCopyOssNotice" class="btn btn-xs btn-ghost" type="button" disabled>Copy Full Notice</button>
      </div>
      <div class="muted" style="font-size:12px;margin-bottom:10px;">
        Meloberry incorporates the following external open-source libraries under their respective licenses.
      </div>
      <div id="settingsOssNoticeHost" class="muted" style="font-size:12px;">Loading open-source attributions...</div>
    </section>
  `;

  body.querySelector("#btnSettingsCopyCliPath")?.addEventListener("click", async () => {
    if (await copyToClipboard(cliPath)) toast("CLI path copied to clipboard.", "ok");
    else toast("Could not copy CLI path.", "warn");
  });

  body.querySelector("#btnSettingsCopyWsPath")?.addEventListener("click", async () => {
    if (await copyToClipboard(activeWs)) toast("Workspace path copied to clipboard.", "ok");
    else toast("Could not copy workspace path.", "warn");
  });

  body.querySelector("#btnSettingsOpenWsFolder")?.addEventListener("click", async () => {
    try {
      await rpc.call("shell.openPath", { path: activeWs });
    } catch (err) {
      toast(`Could not open folder: ${err.message}`, "error");
    }
  });

  body.querySelector("#btnSettingsPickExportDir")?.addEventListener("click", async () => {
    try {
      const res = await rpc.call("shell.dialog.openFolder", { title: "Select Default Export Folder" });
      if (res?.path) {
        setExportDirectory(res.path);
        toast("Default export folder updated.", "ok");
        reopen();
      }
    } catch (err) {
      toast(err.message, "error");
    }
  });

  body.querySelector("#btnSettingsResetExportDir")?.addEventListener("click", () => {
    setExportDirectory("");
    toast("Reset export folder to Downloads\\Meloberry.", "ok");
    reopen();
  });

  for (const btn of body.querySelectorAll("[data-pick-theme]")) {
    btn.addEventListener("click", () => {
      const picked = btn.dataset.pickTheme;
      setTheme(picked);
      for (const card of body.querySelectorAll("[data-pick-theme]")) {
        card.classList.toggle("drop-target-active", card.dataset.pickTheme === appState.theme);
      }
    });
  }

  body.querySelector("#btnRecheckToolchain")?.addEventListener("click", async () => {
    const btn = body.querySelector("#btnRecheckToolchain");
    if (btn?.disabled) return;
    if (btn) {
      btn.disabled = true;
      btn.textContent = "Checking...";
    }
    const prevScrollTop = body.scrollTop;
    try {
      await refreshToolchainStatus();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      reopen();
      body.scrollTop = prevScrollTop;
      toast("Toolchain status refreshed.", "ok");
    } catch (err) {
      toast(err.message, "error");
      if (btn && myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        btn.disabled = false;
        btn.textContent = "Re-check Toolchain";
      }
    }
  });

  const installRuntime = async (provider, btnEl) => {
    if (btnEl) {
      btnEl.disabled = true;
      btnEl.textContent = "Downloading...";
    }
    try {
      await rpc.call("pdf.runtime.install", { provider, includeModel: true });
      await refreshToolchainStatus();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      reopen();
      toast(`PDF ONNX runtime (${provider}) ready.`, "ok");
    } catch (err) {
      toast(err.message, "error");
      if (btnEl && myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        btnEl.disabled = false;
        btnEl.textContent = provider === "cpu" ? "CPU Only" : "Download DirectML";
      }
    }
  };

  body.querySelector("#btnSettingsDownloadDirectMl")?.addEventListener("click", (e) => void installRuntime("directml", e.currentTarget));
  body.querySelector("#btnSettingsDownloadCpu")?.addEventListener("click", (e) => void installRuntime("cpu", e.currentTarget));
  body.querySelector("#btnSettingsSwitchProvider")?.addEventListener("click", (e) => {
    const nextProv = String(appState.pdfStatus?.installedProvider || "").toLowerCase() === "directml" ? "cpu" : "directml";
    void installRuntime(nextProv, e.currentTarget);
  });
  body.querySelector("#btnSettingsRemoveRuntime")?.addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    btn.disabled = true;
    btn.textContent = "Removing...";
    try {
      await rpc.call("pdf.runtime.uninstall", { keepModel: false });
      await refreshToolchainStatus();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      reopen();
      toast("Removed PDF ONNX runtime.", "ok");
    } catch (err) {
      toast(err.message, "error");
      if (myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        btn.disabled = false;
        btn.textContent = "Remove Runtime";
      }
    }
  });

  rpc.call("pdf.cache.status")
    .then((cs) => {
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      const infoEl = body.querySelector("#settingsPdfCacheInfo");
      if (!infoEl) return;
      const docs = Number(cs?.cachedDocumentCount || 0);
      const temps = Number(cs?.orphanTempCount || 0);
      const sizeLabel = formatBytes(cs?.totalBytes);
      infoEl.textContent = `Document cache: ${docs} doc${docs === 1 ? "" : "s"}${temps > 0 ? `, ${temps} temp` : ""} (${sizeLabel})`;
    })
    .catch(() => {
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      const infoEl = body.querySelector("#settingsPdfCacheInfo");
      if (infoEl) infoEl.textContent = "";
    });

  body.querySelector("#btnSettingsClearPdfCache")?.addEventListener("click", async () => {
    const clrBtn = body.querySelector("#btnSettingsClearPdfCache");
    if (clrBtn) {
      clrBtn.disabled = true;
      clrBtn.textContent = "Clearing...";
    }
    try {
      const res = await rpc.call("pdf.cache.clear");
      onClearPdfCache?.();
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      const sizeLabel = formatBytes(res?.freedBytes);
      toast(`Cleared ${res?.removedDocuments || 0} cached PDF doc(s) (${sizeLabel} freed).`, "ok");
      reopen();
    } catch (err) {
      toast(err.message, "error");
      if (clrBtn && myReqId === settingsReqId && !modal.classList.contains("hidden")) {
        clrBtn.disabled = false;
        clrBtn.textContent = "Clear Cache";
      }
    }
  });

  Promise.allSettled([rpc.call("pdf.config.get"), rpc.call("pdf.model.catalog")]).then(([cfgRes, catRes]) => {
    if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
    const host = body.querySelector("#settingsPdfAdvancedHost");
    if (!host) return;
    const cfg = cfgRes.status === "fulfilled" ? cfgRes.value : null;
    const catalog = catRes.status === "fulfilled" ? catRes.value : null;
    const mod = catalog?.activeModel || null;
    if (!cfg && !mod) {
      host.textContent = "PDF configuration unavailable.";
      return;
    }

    if (catalog) {
      setState({ pdfModelCatalog: catalog, pdfModelInfo: mod }, "pdf-catalog-loaded");
    }

    const catalogModels = Array.isArray(catalog?.models) ? catalog.models : [];
    const activeCatId = catalog?.activeCatalogModelId || mod?.catalogModelId || "";
    const isCustomActive = Boolean(mod && !mod.isBuiltIn && !catalogModels.some((m) => m.id === activeCatId));
    const formatCatalogOptionLabel = (m) => {
      if (m.isBuiltInFallback) return `${m.displayName} [Built-in]`;
      const sizeStr = formatBytes(m.isInstalled ? m.installedBytes : m.estimatedBytes);
      return `${m.displayName} [${m.isInstalled ? "Installed" : "Download"} · ${sizeStr}]`;
    };

    host.innerHTML = `
      <div class="settings-pdf-grid">
        <label class="field"><span>Default DPI</span><input id="spdfDpi" type="number" class="input input-sm" min="72" max="600" value="${Number(cfg?.dpi || 220)}" /></label>
        <label class="field"><span>Image Format</span>
          <select id="spdfFormat" class="select select-h30">
            <option value="png" ${cfg?.format === "png" ? "selected" : ""}>PNG</option>
            <option value="jpg" ${cfg?.format === "jpg" ? "selected" : ""}>JPG</option>
          </select>
        </label>
        <label class="field"><span>Mask Style</span>
          <select id="spdfMaskStyle" class="select select-h30">
            ${["solid", "blur", "pixelate", "whiteout"].map((s) => `<option value="${s}" ${cfg?.maskStyle === s ? "selected" : ""}>${s}</option>`).join("")}
          </select>
        </label>
        <label class="field"><span>Mask Color</span><input id="spdfMaskColor" type="color" class="input input-sm" style="height:30px;padding:2px;" value="${esc(cfg?.maskColorHex || "#18181b")}" /></label>
        <label class="field"><span>Confidence (<span id="spdfConfVal">${Number(mod?.confidenceThreshold ?? 0.35).toFixed(2)}</span>)</span>
          <input id="spdfConf" type="range" min="0.05" max="0.95" step="0.01" value="${Number(mod?.confidenceThreshold ?? 0.35)}" />
        </label>
        <label class="field"><span>IoU (<span id="spdfIouVal">${Number(mod?.iouThreshold ?? 0.45).toFixed(2)}</span>)</span>
          <input id="spdfIou" type="range" min="0.10" max="0.95" step="0.01" value="${Number(mod?.iouThreshold ?? 0.45)}" />
        </label>
      </div>
      <div class="row gap-12 wrap mt-8">
        <label class="check-label"><input type="checkbox" id="spdfTightMasks" ${cfg?.tightLabelMasks ? "checked" : ""} /> Tight ink-snapping masks</label>
        <label class="check-label"><input type="checkbox" id="spdfPreserveVectors" ${cfg?.preserveVectors ? "checked" : ""} /> Preserve vector SVG</label>
      </div>
      <div class="settings-model-select-wrap mt-8">
        <label class="field" style="flex:1 1 260px;">
          <span>Layout Detection Model</span>
          <select id="spdfModelSelect" class="select select-h30" style="font-variant-numeric:tabular-nums;">
            ${catalogModels.map((m) => `
              <option value="${esc(m.id)}" ${m.id === activeCatId ? "selected" : ""}>
                ${esc(formatCatalogOptionLabel(m))}
              </option>
            `).join("")}
            ${isCustomActive ? `<option value="__current_custom__" selected>Custom: ${esc(mod.modelName)} (${esc(mod.modelPath)})</option>` : ""}
            <option value="__browse_custom__">Custom .onnx File...</option>
          </select>
        </label>
        <div class="row gap-6 wrap mt-6">
          <button id="btnSpdfBrowseModel" class="btn btn-xs btn-ghost" type="button">Custom .onnx...</button>
          <button id="btnSpdfResetModel" class="btn btn-xs btn-ghost" type="button">Reset to Built-in Geometric</button>
        </div>
        <div id="spdfModelProgress" class="settings-model-progress muted" style="font-size:11.5px;margin-top:4px;font-variant-numeric:tabular-nums;">
          ${mod ? `Active: ${esc(mod.modelName)} (${mod.inputWidth}×${mod.inputHeight} · ${esc(mod.inferenceEngine || "managed-fallback")})` : ""}
        </div>
      </div>
      <div class="row-between gap-8 mt-8">
        <button id="btnSpdfResetDefaults" class="btn btn-xs btn-ghost" type="button">Reset Defaults</button>
        <button id="btnSpdfSaveDefaults" class="btn btn-xs btn-primary" type="button">Save PDF Defaults</button>
      </div>
    `;

    const setModelBusy = (busy, message = "") => {
      const sel = host.querySelector("#spdfModelSelect");
      const browseBtn = host.querySelector("#btnSpdfBrowseModel");
      const resetBtn = host.querySelector("#btnSpdfResetModel");
      const progEl = host.querySelector("#spdfModelProgress");
      if (sel) sel.disabled = busy;
      if (browseBtn) browseBtn.disabled = busy;
      if (resetBtn) resetBtn.disabled = busy;
      if (progEl && message) progEl.textContent = message;
    };

    const prevModelSelectValue = isCustomActive ? "__current_custom__" : (activeCatId || "");

    const pickCustomModel = async () => {
      try {
        const res = await rpc.call("shell.dialog.openFile", {
          title: "Select Custom Layout ONNX Model",
          filter: "ONNX Models (*.onnx)|*.onnx"
        });
        if (isStale()) return;
        if (!res?.path) {
          const sel = host.querySelector("#spdfModelSelect");
          if (sel) sel.value = prevModelSelectValue;
          return;
        }
        setModelBusy(true, "Validating custom ONNX model...");
        const updated = await rpc.call("pdf.model.set", {
          modelPath: res.path,
          confidenceThreshold: Number(host.querySelector("#spdfConf")?.value || 0.35),
          iouThreshold: Number(host.querySelector("#spdfIou")?.value || 0.45)
        });
        setState({ pdfModelInfo: updated }, "pdf-model-changed");
        await refreshToolchainStatus();
        toast("Updated layout ONNX model.", "ok");
        if (!isStale()) reopen();
      } catch (err) {
        toast(err.message, "error");
        if (isStale()) return;
        setModelBusy(false);
        const sel = host.querySelector("#spdfModelSelect");
        if (sel) sel.value = prevModelSelectValue;
      }
    };

    host.querySelector("#spdfModelSelect")?.addEventListener("change", async (e) => {
      const chosen = e.target.value;
      if (chosen === "__browse_custom__") {
        await pickCustomModel();
        return;
      }
      if (!chosen || chosen === "__current_custom__") return;
      setModelBusy(true, "Switching layout model...");
      try {
        const updated = await rpc.call("pdf.model.selectCatalog", { catalogModelId: chosen });
        setState({ pdfModelInfo: updated }, "pdf-model-changed");
        await refreshToolchainStatus();
        if (isStale()) return;
        toast(`Active layout model: ${updated?.modelName || chosen}.`, "ok");
        reopen();
      } catch (err) {
        toast(err.message || "Failed to activate layout model.", "error");
        if (isStale()) return;
        setModelBusy(false);
        const sel = host.querySelector("#spdfModelSelect");
        if (sel) sel.value = prevModelSelectValue;
      }
    });

    host.querySelector("#spdfConf")?.addEventListener("input", (e) => {
      const lbl = host.querySelector("#spdfConfVal");
      if (lbl) lbl.textContent = Number(e.target.value).toFixed(2);
    });
    host.querySelector("#spdfIou")?.addEventListener("input", (e) => {
      const lbl = host.querySelector("#spdfIouVal");
      if (lbl) lbl.textContent = Number(e.target.value).toFixed(2);
    });
    host.querySelector("#btnSpdfSaveDefaults")?.addEventListener("click", async () => {
      try {
        await rpc.call("pdf.config.update", {
          dpi: parseInt(host.querySelector("#spdfDpi")?.value, 10) || 220,
          format: host.querySelector("#spdfFormat")?.value || "png",
          maskStyle: host.querySelector("#spdfMaskStyle")?.value || "solid",
          maskColorHex: host.querySelector("#spdfMaskColor")?.value || "#18181b",
          tightLabelMasks: Boolean(host.querySelector("#spdfTightMasks")?.checked),
          preserveVectors: Boolean(host.querySelector("#spdfPreserveVectors")?.checked)
        });
        await rpc.call("pdf.model.threshold", {
          confidenceThreshold: Number(host.querySelector("#spdfConf")?.value || 0.35),
          iouThreshold: Number(host.querySelector("#spdfIou")?.value || 0.45)
        });
        toast("Saved PDF extraction defaults & model thresholds.", "ok");
      } catch (err) {
        toast(err.message, "error");
      }
    });
    host.querySelector("#btnSpdfResetDefaults")?.addEventListener("click", async () => {
      try {
        await rpc.call("pdf.config.reset");
        toast("Reset PDF extraction defaults.", "ok");
        if (!isStale()) reopen();
      } catch (err) {
        toast(err.message, "error");
      }
    });
    host.querySelector("#btnSpdfBrowseModel")?.addEventListener("click", () => void pickCustomModel());
    host.querySelector("#btnSpdfResetModel")?.addEventListener("click", async () => {
      setModelBusy(true, "Resetting to Built-in Geometric...");
      try {
        const updated = await rpc.call("pdf.model.reset", {});
        setState({ pdfModelInfo: updated }, "pdf-model-changed");
        await refreshToolchainStatus();
        toast("Reset layout model to Built-in Geometric.", "ok");
        if (!isStale()) reopen();
      } catch (err) {
        toast(err.message, "error");
        if (!isStale()) setModelBusy(false);
      }
    });

    if (wasOpen && prevScrollTop > 0) {
      body.scrollTop = prevScrollTop;
    }
  });

  if (settingsUnsub) {
    settingsUnsub();
    settingsUnsub = null;
  }
  settingsUnsub = subscribe((state, reason) => {
    if (myReqId !== settingsReqId || modal.classList.contains("hidden")) {
      settingsUnsub?.();
      settingsUnsub = null;
      return;
    }
    if (reason === "pdf-progress" && state.pdfProgress?.message) {
      const progEl = body.querySelector("#spdfModelProgress");
      if (progEl) progEl.textContent = state.pdfProgress.message;
    }
  });

  rpc.call("shell.notices.get")
    .then((notice) => {
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      const host = body.querySelector("#settingsOssNoticeHost");
      const copyBtn = body.querySelector("#btnSettingsCopyOssNotice");
      if (!host) return;
      const libs = Array.isArray(notice?.libraries) ? notice.libraries : [];
      const fullText = String(notice?.noticeText || "");
      if (libs.length === 0 && !fullText) {
        host.textContent = "Open-source notice unavailable.";
        return;
      }

      host.innerHTML = `
        <div class="settings-oss-list">
          ${libs
            .map(
              (lib) => `
            <div class="settings-oss-item">
              <div class="settings-status-row-head">
                <strong style="font-size:12.5px;">${esc(lib.name)}</strong>
                <div class="row gap-6 wrap">
                  <span class="pill">${esc(lib.version)}</span>
                  <span class="pill pill-accent">${esc(lib.license)}</span>
                </div>
              </div>
              <div class="muted" style="font-size:11.5px;">${esc(lib.purpose)}</div>
              ${lib.url ? `<div class="settings-path-text" title="${esc(lib.url)}">${esc(lib.url)}</div>` : ""}
            </div>
          `
            )
            .join("")}
        </div>
        ${fullText ? `
          <details id="settingsOssNoticeDetails" class="settings-pdf-details" style="margin-top:10px;" ${prevOssOpen ? "open" : ""}>
            <summary>Full Third-Party License Notice (NOTICE.txt)</summary>
            <pre class="settings-oss-pre">${esc(fullText)}</pre>
          </details>
        ` : ""}
      `;

      if (copyBtn && fullText) {
        copyBtn.disabled = false;
        copyBtn.addEventListener("click", async () => {
          if (await copyToClipboard(fullText)) toast("Open Source Notice copied to clipboard.", "ok");
          else toast("Could not copy Open Source Notice.", "warn");
        });
      }
      if (wasOpen && prevScrollTop > 0) {
        body.scrollTop = prevScrollTop;
      }
    })
    .catch(() => {
      if (myReqId !== settingsReqId || modal.classList.contains("hidden")) return;
      const host = body.querySelector("#settingsOssNoticeHost");
      if (host) host.textContent = "Open-source notice unavailable.";
    });

  let currentLanSyncStatus = null;
  let currentPairingTicket = null;

  const loadLanSyncState = async () => {
    const pill = body.querySelector("#lanSyncStatusPill");
    const toggle = body.querySelector("#lanSyncEnabledToggle");
    const details = body.querySelector("#lanSyncStatusDetails");
    const listEl = body.querySelector("#lanSyncDevicesList");
    const pairBtn = body.querySelector("#btnLanSyncPairStart");
    const copyFpBtn = body.querySelector("#btnLanSyncCopyFp");
    const hostRow = body.querySelector("#lanSyncHostRow");
    const hostSelect = body.querySelector("#lanSyncHostSelect");
    if (!pill || !details || !listEl) return;

    try {
      const [status, devResp] = await Promise.all([
        rpc.call("lansync.status"),
        rpc.call("lansync.devices.list")
      ]);
      if (isStale()) return;

      currentLanSyncStatus = status || null;
      const isRunning = Boolean(status?.isRunning);
      const isEnabled = Boolean(status?.enabled);
      if (toggle) toggle.checked = isEnabled;
      if (pairBtn) pairBtn.disabled = !isRunning;

      const fullFp = status?.certFingerprintSha256 ? String(status.certFingerprintSha256) : "";
      if (copyFpBtn) copyFpBtn.disabled = !fullFp;

      const lanList = Array.isArray(status?.lanAddresses) ? status.lanAddresses.filter(Boolean) : [];
      if (hostRow && hostSelect) {
        if (lanList.length > 1) {
          const prevSelection = hostSelect.value;
          hostSelect.innerHTML = lanList
            .map((ip, idx) => `<option value="${esc(ip)}">${esc(ip)}${idx === 0 ? " (Recommended)" : ""}</option>`)
            .join("");
          hostSelect.value = lanList.includes(prevSelection) ? prevSelection : lanList[0];
          hostRow.classList.remove("hidden");
        } else {
          hostSelect.innerHTML = "";
          hostRow.classList.add("hidden");
        }
      }

      pill.className = `pill ${isRunning ? "pill-ok" : isEnabled ? "pill-warn" : ""}`;
      pill.textContent = isRunning ? `Listening :${status.port}` : isEnabled ? "Starting / Stopped" : "Disabled";

      const ips = lanList.join(", ");
      const fpShort = fullFp ? `${fullFp.slice(0, 16)}…` : "—";
      details.innerHTML = isRunning
        ? `Host: <strong>${esc(status.serverName || "Meloberry Studio")}</strong> · LAN: <code>${esc(ips || "127.0.0.1")}:${esc(status.port)}</code> · Cert FP: <code title="${esc(fullFp)}">${esc(fpShort)}</code>`
        : esc(status?.lastError || (isEnabled ? "LAN Sync server is not currently listening." : "LAN Sync is disabled. Turn it on to pair Android devices."));

      const devices = Array.isArray(devResp?.devices) ? devResp.devices : [];
      if (devices.length === 0) {
        listEl.textContent = "No Android devices paired yet.";
      } else {
        listEl.innerHTML = devices
          .map(
            (d) => `
          <div class="settings-status-row" style="margin-bottom:6px;">
            <div class="settings-status-row-head">
              <div>
                <strong style="font-size:12.5px;">${esc(d.deviceName || "Android Device")}</strong>
                <span class="muted" style="font-size:11px;margin-left:6px;">${esc(d.platform || "android")}</span>
              </div>
              <button class="btn btn-xs btn-danger-ghost" type="button" data-revoke-device="${esc(d.deviceId)}">Revoke</button>
            </div>
          </div>`
          )
          .join("");

        for (const btn of listEl.querySelectorAll("[data-revoke-device]")) {
          btn.addEventListener("click", async () => {
            const devId = btn.dataset.revokeDevice;
            if (!devId) return;
            btn.disabled = true;
            try {
              await rpc.call("lansync.devices.revoke", { deviceId: devId });
              toast("Revoked companion device.", "ok");
              if (!isStale()) void loadLanSyncState();
            } catch (err) {
              toast(err.message, "error");
              btn.disabled = false;
            }
          });
        }
      }
    } catch {
      if (isStale()) return;
      currentLanSyncStatus = null;
      if (pairBtn) pairBtn.disabled = true;
      if (copyFpBtn) copyFpBtn.disabled = true;
      pill.className = "pill";
      pill.textContent = "Unavailable";
      listEl.textContent = "LAN Sync status unavailable.";
    }
  };

  body.querySelector("#lanSyncEnabledToggle")?.addEventListener("change", async (e) => {
    const toggleEl = e.currentTarget;
    const enabled = Boolean(toggleEl.checked);
    toggleEl.disabled = true;
    try {
      await rpc.call("lansync.toggle", { enabled });
      toast(enabled ? "LAN Sync enabled." : "LAN Sync disabled.", "ok");
      if (!enabled) {
        clearPairCountdown();
        currentPairingTicket = null;
        body.querySelector("#lanSyncPairingBox")?.classList.add("hidden");
      }
      if (!isStale()) await loadLanSyncState();
    } catch (err) {
      toast(err.message, "error");
      if (!isStale()) await loadLanSyncState();
    } finally {
      if (!isStale() && toggleEl) toggleEl.disabled = false;
    }
  });

  body.querySelector("#btnLanSyncRefresh")?.addEventListener("click", () => void loadLanSyncState());

  body.querySelector("#btnLanSyncCopyFp")?.addEventListener("click", async () => {
    const fp = currentLanSyncStatus?.certFingerprintSha256 ? String(currentLanSyncStatus.certFingerprintSha256) : "";
    if (!fp) return;
    if (await copyToClipboard(fp)) toast("Full 64-character certificate fingerprint copied.", "ok");
    else toast("Could not copy certificate fingerprint.", "warn");
  });

  body.querySelector("#btnLanSyncCopyLink")?.addEventListener("click", async () => {
    const qrUri = currentPairingTicket?.qrUri ? String(currentPairingTicket.qrUri) : "";
    if (!qrUri) return;
    if (await copyToClipboard(qrUri)) toast("Pairing link copied to clipboard.", "ok");
    else toast("Could not copy pairing link.", "warn");
  });

  body.querySelector("#btnLanSyncPairStart")?.addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    btn.disabled = true;
    try {
      const hostSelect = body.querySelector("#lanSyncHostSelect");
      const selectedHost = hostSelect && !body.querySelector("#lanSyncHostRow")?.classList.contains("hidden")
        ? hostSelect.value
        : "";
      const params = selectedHost ? { host: selectedHost } : {};
      const ticket = await rpc.call("lansync.pair.start", params);
      if (isStale()) return;
      currentPairingTicket = ticket || null;
      const box = body.querySelector("#lanSyncPairingBox");
      const qrHost = body.querySelector("#lanSyncQrHost");
      const pinEl = body.querySelector("#lanSyncPinDisplay");
      const metaEl = body.querySelector("#lanSyncPairMeta");
      const countEl = body.querySelector("#lanSyncPairCountdown");
      if (box && qrHost && pinEl && metaEl && countEl) {
        const svg = renderQrSvg(ticket?.qrUri || "", { pixelSize: 164, quietZone: 4 });
        qrHost.innerHTML = svg || `<div class="muted" style="font-size:11px;padding:12px;">QR unavailable</div>`;
        pinEl.textContent = String(ticket?.pin || "------");
        metaEl.textContent = `${ticket?.host || ""}:${ticket?.port || ""}`;
        box.classList.remove("hidden");

        clearPairCountdown();
        let remaining = Number(ticket?.expiresInSeconds || 120);
        const renderTick = () => {
          if (isStale()) {
            clearPairCountdown();
            return;
          }
          if (remaining <= 0) {
            countEl.textContent = "Ticket expired. Click Pair Android Device to generate a new code.";
            clearPairCountdown();
            return;
          }
          countEl.textContent = `Expires in ${remaining}s`;
          remaining--;
        };
        renderTick();
        pairCountdownTimer = setInterval(renderTick, 1000);
      }
      toast("Pairing QR code generated.", "ok");
    } catch (err) {
      toast(err.message, "error");
    } finally {
      if (!isStale()) btn.disabled = !Boolean(currentLanSyncStatus?.isRunning);
    }
  });

  clearPairCountdown();
  void loadLanSyncState();

  modal.classList.remove("hidden");
  if (wasOpen && prevScrollTop > 0) {
    body.scrollTop = prevScrollTop;
  }
}

export function bindSettingsModalControls({ closeHeaderPopovers, onClearPdfCache }) {
  $("btnOpenSettings")?.addEventListener("click", () => {
    closeHeaderPopovers();
    openSettingsModal({ onClearPdfCache });
  });
  $("btnCloseSettings")?.addEventListener("click", () => closeSettingsModal());
  $("settingsModal")?.addEventListener("click", (e) => {
    if (e.target === $("settingsModal")) closeSettingsModal();
  });
}
