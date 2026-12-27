import { rpc, toast, esc } from "../../core/rpc.js";
import { disallowsBakedObfuscation } from "./spec-presets.js";

export function renderMaskStageHtml({
  figureDetail,
  figurePreview,
  selectedFigureId,
  runningOcr,
  ocrResultByFig,
  maskDrawMode,
  polyDraftPts,
  maskTab,
  zoomPct,
  extractOpts,
  activeMaskIndex,
  labelOverrides
}) {
  const masks = figureDetail?.labelMasks || [];
  const figBox = figureDetail?.boundingBoxPts || { x: 0, y: 0, width: 100, height: 100 };
  const hasTableMd = Boolean(figurePreview?.markdownContent);
  const isFit = zoomPct === "fit";
  const zoomLabel = isFit ? "Fit" : `${zoomPct}%`;
  const frameStyle = isFit
    ? ""
    : `style="width:${Math.round((figurePreview?.pixelWidth || 500) * (Number(zoomPct) / 100))}px;max-width:none;"`;

  return `
    <div class="pdf-wb-canvas-toolbar">
      <div class="pdf-wb-toolbar-clusters">
        <div class="pdf-wb-toolbar-cluster" role="group" aria-label="Detect labels">
          <button type="button" id="wbAutoMaskBtn" class="btn btn-xs btn-primary">Auto-Detect</button>
          <button type="button" id="wbRunOcrBtn" class="btn btn-xs btn-ghost" ${runningOcr ? "disabled" : ""} title="Run local Windows 10/11 OCR on this cropped figure">${runningOcr ? "OCR..." : "Windows OCR"}</button>
          ${(ocrResultByFig.get(selectedFigureId)?.words?.length || 0) > 0 ? `<button type="button" id="wbOcrToMasksBtn" class="btn btn-xs btn-ghost">Save OCR (${ocrResultByFig.get(selectedFigureId).words.length})</button>` : ""}
        </div>
        <span class="pdf-wb-toolbar-sep" aria-hidden="true"></span>
        <div class="pdf-wb-toolbar-cluster" role="group" aria-label="Draw masks">
          <button type="button" id="wbMaskRectBtn" class="btn btn-xs ${maskDrawMode === "rect" ? "btn-primary" : "btn-ghost"}">+ Rect</button>
          <button type="button" id="wbMaskPolyBtn" class="btn btn-xs ${maskDrawMode === "poly" ? "btn-primary" : "btn-ghost"}">
            ${maskDrawMode === "poly" ? `Poly (${polyDraftPts.length} pts)` : "+ Polygon"}
          </button>
          ${maskDrawMode === "poly" ? `<button type="button" id="wbFinishPolyBtn" class="btn btn-xs btn-primary" ${polyDraftPts.length < 3 ? "disabled" : ""}>Finish</button>` : ""}
        </div>
        <span class="pdf-wb-toolbar-sep" aria-hidden="true"></span>
        <div class="pdf-wb-toolbar-cluster">
          <button type="button" id="wbClearMasksBtn" class="btn btn-xs btn-danger-ghost" ${masks.length === 0 ? "disabled" : ""}>Clear Masks</button>
        </div>
      </div>
      ${hasTableMd ? `
        <div class="segmented segmented-inline">
          <button type="button" class="seg-btn ${maskTab === "canvas" ? "active" : ""}" id="wbTabCanvas">Crop &amp; Masks</button>
          <button type="button" class="seg-btn ${maskTab === "table" ? "active" : ""}" id="wbTabTable">GFM Table</button>
        </div>
      ` : ""}
    </div>
    <div class="pdf-wb-canvas-viewport" id="wbMaskViewport">
      ${maskTab === "table" && hasTableMd ? `
        <div class="pdf-wb-table-preview">
          <h4 style="margin:0 0 8px;">Extracted GFM Markdown Table</h4>
          <pre>${esc(figurePreview.markdownContent)}</pre>
        </div>
      ` : figurePreview?.previewUrl ? `
        <div class="pdf-wb-page-frame ${maskDrawMode !== "none" ? "mode-draw" : ""}" id="wbMaskFrame" ${frameStyle}>
          <img class="pdf-wb-page-img" ${isFit ? "" : 'style="width:100%;max-width:none;"'} src="${esc(figurePreview.previewUrl)}" alt="Cropped Figure" draggable="false" />
          <div class="pdf-wb-overlay-layer interactive" id="wbMaskOverlay">
            ${masks.map((m) => {
              const mb = m.boundingBoxPts;
              const lx = ((mb.x - figBox.x) / Math.max(1, figBox.width)) * 100;
              const ty = ((mb.y - figBox.y) / Math.max(1, figBox.height)) * 100;
              const rw = (mb.width / Math.max(1, figBox.width)) * 100;
              const rh = (mb.height / Math.max(1, figBox.height)) * 100;
              const liveStyle = extractOpts.obfuscateLabels
                ? (extractOpts.maskStyle === "whiteout"
                  ? "background:rgba(255,255,255,0.92);"
                  : extractOpts.maskStyle === "blur"
                    ? "background:rgba(148,163,184,0.35);backdrop-filter:blur(5px);"
                    : extractOpts.maskStyle === "pixelate"
                      ? "background:repeating-conic-gradient(rgba(100,116,139,0.55) 0% 25%, rgba(226,232,240,0.55) 0% 50%) 50% / 8px 8px;"
                      : `background:${esc(extractOpts.maskColorHex || "#18181b")};opacity:0.86;`)
                : "";
              return `
                <div class="pdf-wb-mask-rect ${m.index === activeMaskIndex ? "active" : ""}" data-mask-idx="${m.index}"
                     style="left:${lx.toFixed(3)}%;top:${ty.toFixed(3)}%;width:${rw.toFixed(3)}%;height:${rh.toFixed(3)}%;${liveStyle}"
                     title="${esc(labelOverrides[m.index] ?? m.labelText ?? `Mask #${m.index}`)}"></div>
              `;
            }).join("")}
            ${(ocrResultByFig.get(selectedFigureId)?.words || []).map((w) => {
              const wb = w.boundingBoxPts;
              if (!wb) return "";
              const olx = ((wb.x - figBox.x) / Math.max(1, figBox.width)) * 100;
              const oty = ((wb.y - figBox.y) / Math.max(1, figBox.height)) * 100;
              const orw = (wb.width / Math.max(1, figBox.width)) * 100;
              const orh = (wb.height / Math.max(1, figBox.height)) * 100;
              return `<div class="pdf-wb-ocr-word-box" style="left:${olx.toFixed(2)}%;top:${oty.toFixed(2)}%;width:${orw.toFixed(2)}%;height:${orh.toFixed(2)}%;" title="OCR: ${esc(w.text || "")}"></div>`;
            }).join("")}
            <svg class="pdf-wb-mask-svg" id="wbMaskSvg" viewBox="0 0 100 100" preserveAspectRatio="none">
              ${masks.filter((m) => Array.isArray(m.polygon) && m.polygon.length >= 3).map((m) => {
                const pts = m.polygon
                  .map((p) => `${(((p.x - figBox.x) / Math.max(1, figBox.width)) * 100).toFixed(2)},${(((p.y - figBox.y) / Math.max(1, figBox.height)) * 100).toFixed(2)}`)
                  .join(" ");
                const polyFill = extractOpts.obfuscateLabels
                  ? (extractOpts.maskStyle === "whiteout" ? "rgba(255,255,255,0.92)" : esc(extractOpts.maskColorHex || "#18181b"))
                  : "rgba(245,158,11,0.34)";
                return `<polygon points="${pts}" fill="${polyFill}" fill-opacity="${extractOpts.obfuscateLabels ? "0.86" : "0.34"}" stroke="#f59e0b" stroke-width="0.6" />`;
              }).join("")}
              <polyline id="wbPolyDraftLine"
                        points="${polyDraftPts.map((p) => `${p.nx.toFixed(2)},${p.ny.toFixed(2)}`).join(" ")}"
                        fill="rgba(184,41,91,0.18)" stroke="var(--accent)" stroke-width="0.7" stroke-dasharray="1.5 1" />
            </svg>
          </div>
        </div>
      ` : `<div class="muted" style="margin:auto;">Loading figure crop...</div>`}
    </div>
    ${maskTab !== "table" && figurePreview?.previewUrl ? `
      <div class="pdf-wb-zoom-float" aria-label="Zoom controls">
        <button type="button" class="btn btn-xs btn-ghost" id="wbZoomOut" title="Zoom out">&minus;</button>
        <span class="pdf-wb-zoom-label" id="wbZoomLabel">${esc(zoomLabel)}</span>
        <button type="button" class="btn btn-xs btn-ghost" id="wbZoomIn" title="Zoom in">+</button>
        <button type="button" class="btn btn-xs ${isFit ? "btn-primary" : "btn-ghost"}" id="wbZoomFit" title="Fit figure to viewport">Fit</button>
      </div>
    ` : ""}
  `;
}

export function renderMaskInspectorHtml({ figureDetail, context, extractOpts, activeMaskIndex, labelOverrides }) {
  const masks = figureDetail?.labelMasks || [];
  const lockUnmasked = disallowsBakedObfuscation(context?.specTopic);
  return `
    <div style="display:flex;flex-direction:column;gap:8px;">
      <div class="row-between">
        <strong style="font-size:13px;">Mask Styling</strong>
        <button type="button" id="wbBackToPageStage" class="btn btn-xs btn-ghost">&larr; Page</button>
      </div>
      <div class="row gap-8">
        <label class="field" style="flex:1 1 0;">
          <span>Style</span>
          <select id="wbMaskStyle" class="select select-h30">
            ${["solid", "blur", "pixelate", "whiteout"].map((s) => `<option value="${s}" ${extractOpts.maskStyle === s ? "selected" : ""}>${s}</option>`).join("")}
          </select>
        </label>
        <label class="field" style="width:92px;">
          <span>Color</span>
          <input id="wbMaskColor" type="color" class="input input-sm" style="padding:2px;height:30px;" value="${esc(extractOpts.maskColorHex || "#18181b")}" />
        </label>
      </div>
      <label class="check-label" ${lockUnmasked ? 'title="Interactive relabel and diagram-explore specs require an unmasked image with client-side overlays."' : ""}><input type="checkbox" id="wbOptMask" data-wb-opt="obfuscateLabels" ${!lockUnmasked && extractOpts.obfuscateLabels ? "checked" : ""} ${lockUnmasked ? "disabled" : ""} /> Apply masks to exported image${lockUnmasked ? ' <span class="muted">(unmasked for interactive overlay)</span>' : ""}</label>
      <label class="check-label"><input type="checkbox" id="wbOptTightMasks" data-wb-opt="tightLabelMasks" ${extractOpts.tightLabelMasks ? "checked" : ""} /> Tight ink-snapping masks</label>
    </div>

    <div class="menu-divider"></div>

    <div style="display:flex;flex-direction:column;gap:8px;flex:1 1 auto;min-height:0;">
      <div class="row-between">
        <strong style="font-size:13px;">Label Masks (${masks.length})</strong>
        <span class="muted" style="font-size:11px;">Proofread OCR text</span>
      </div>
      ${masks.length === 0 ? `
        <div class="muted" style="font-size:12px;line-height:1.45;">
          No masks saved yet. Click <strong>Auto-Detect Labels</strong> or draw rectangle/polygon masks directly on the cropped diagram.
        </div>
      ` : `
        <div style="display:flex;flex-direction:column;gap:6px;overflow-y:auto;">
          ${masks.map((m) => `
            <div class="pdf-wb-mask-row ${m.index === activeMaskIndex ? "active" : ""}">
              <span class="pill" style="font-size:10px;">#${m.index}</span>
              <input type="text" class="input input-sm" style="flex:1 1 auto;" data-wb-mask-label="${m.index}"
                     value="${esc(labelOverrides[m.index] ?? m.labelText ?? "")}" placeholder="Label text..." />
              <button type="button" class="btn btn-xs btn-danger-ghost" data-wb-mask-rm="${m.index}" title="Delete mask">&times;</button>
            </div>
          `).join("")}
        </div>
      `}
    </div>
  `;
}

export function bindMaskStageInteractions(containerEl, {
  stage,
  selectedFigureId,
  figureDetail,
  extractOpts,
  labelOverrides,
  getMaskDrawMode,
  setMaskDrawMode,
  getPolyDraftPts,
  setPolyDraftPts,
  setMaskTab,
  getZoomPct,
  setZoomPct,
  setActiveMaskIndex,
  clearLabelOverrides,
  runFigureOcr,
  convertOcrToMasks,
  refreshFigureMaskStage,
  render
}) {
  if (stage !== "masks") return () => {};

  let activeCancel = null;

  containerEl.querySelector("#wbTabCanvas")?.addEventListener("click", () => {
    setMaskTab("canvas");
    render();
  });
  containerEl.querySelector("#wbTabTable")?.addEventListener("click", () => {
    setMaskTab("table");
    render();
  });
  containerEl.querySelector("#wbZoomOut")?.addEventListener("click", () => {
    const cur = getZoomPct() === "fit" ? 100 : Number(getZoomPct());
    setZoomPct(Math.max(40, cur - 20));
    render();
  });
  containerEl.querySelector("#wbZoomIn")?.addEventListener("click", () => {
    const cur = getZoomPct() === "fit" ? 100 : Number(getZoomPct());
    setZoomPct(Math.min(240, cur + 20));
    render();
  });
  containerEl.querySelector("#wbZoomFit")?.addEventListener("click", () => {
    setZoomPct("fit");
    render();
  });

  containerEl.querySelector("#wbRunOcrBtn")?.addEventListener("click", () => void runFigureOcr());
  containerEl.querySelector("#wbOcrToMasksBtn")?.addEventListener("click", () => void convertOcrToMasks());

  containerEl.querySelector("#wbAutoMaskBtn")?.addEventListener("click", async () => {
    if (!selectedFigureId) return;
    try {
      const res = await rpc.call("pdf.mask.auto", {
        figureId: selectedFigureId,
        style: extractOpts.maskStyle,
        colorHex: extractOpts.maskColorHex
      });
      toast(`Detected ${res?.addedCount ?? 0} label mask(s).`, "ok");
      await refreshFigureMaskStage();
    } catch (err) {
      toast(err.message, "error");
    }
  });

  containerEl.querySelector("#wbMaskRectBtn")?.addEventListener("click", () => {
    setMaskDrawMode(getMaskDrawMode() === "rect" ? "none" : "rect");
    setPolyDraftPts([]);
    render();
  });

  containerEl.querySelector("#wbMaskPolyBtn")?.addEventListener("click", () => {
    setMaskDrawMode(getMaskDrawMode() === "poly" ? "none" : "poly");
    setPolyDraftPts([]);
    render();
  });

  containerEl.querySelector("#wbClearMasksBtn")?.addEventListener("click", async () => {
    if (!selectedFigureId) return;
    try {
      await rpc.call("pdf.mask.clear", { figureId: selectedFigureId });
      clearLabelOverrides();
      setActiveMaskIndex(-1);
      await refreshFigureMaskStage();
      toast("Cleared all masks.", "ok");
    } catch (err) {
      toast(err.message, "error");
    }
  });

  for (const input of containerEl.querySelectorAll("[data-wb-mask-label]")) {
    input.addEventListener("input", (e) => {
      const idx = Number(input.dataset.wbMaskLabel);
      labelOverrides[idx] = e.target.value;
    });
    input.addEventListener("focus", () => {
      setActiveMaskIndex(Number(input.dataset.wbMaskLabel));
    });
  }

  for (const delBtn of containerEl.querySelectorAll("[data-wb-mask-rm]")) {
    delBtn.addEventListener("click", async () => {
      const idx = Number(delBtn.dataset.wbMaskRm);
      if (!selectedFigureId || !idx) return;
      try {
        await rpc.call("pdf.mask.remove", { figureId: selectedFigureId, maskIndex: idx });
        delete labelOverrides[idx];
        await refreshFigureMaskStage();
      } catch (err) {
        toast(err.message, "error");
      }
    });
  }

  const frame = containerEl.querySelector("#wbMaskFrame");
  const overlay = containerEl.querySelector("#wbMaskOverlay");
  const figBox = figureDetail?.boundingBoxPts;
  if (!frame || !overlay || !figBox) return () => {};

  if (getMaskDrawMode() === "rect") {
    overlay.addEventListener("mousedown", (e) => {
      if (e.button !== 0) return;
      e.preventDefault();
      activeCancel?.();
      const rect = frame.getBoundingClientRect();
      const sx = Math.max(0, Math.min(rect.width, e.clientX - rect.left));
      const sy = Math.max(0, Math.min(rect.height, e.clientY - rect.top));
      const ghost = document.createElement("div");
      ghost.className = "pdf-wb-draw-ghost";
      ghost.style.left = `${sx}px`;
      ghost.style.top = `${sy}px`;
      overlay.appendChild(ghost);
      let cx = sx;
      let cy = sy;
      const onMove = (mv) => {
        cx = Math.max(0, Math.min(rect.width, mv.clientX - rect.left));
        cy = Math.max(0, Math.min(rect.height, mv.clientY - rect.top));
        ghost.style.left = `${Math.min(sx, cx)}px`;
        ghost.style.top = `${Math.min(sy, cy)}px`;
        ghost.style.width = `${Math.abs(cx - sx)}px`;
        ghost.style.height = `${Math.abs(cy - sy)}px`;
      };
      const detach = () => {
        window.removeEventListener("mousemove", onMove);
        window.removeEventListener("mouseup", onUp);
        window.removeEventListener("blur", cancelDraw);
        if (activeCancel === cancelDraw) activeCancel = null;
        ghost.remove();
      };
      const cancelDraw = () => {
        detach();
      };
      const onUp = async () => {
        detach();
        if (Math.abs(cx - sx) < 4 || Math.abs(cy - sy) < 4) return;
        const xPts = figBox.x + (Math.min(sx, cx) / rect.width) * figBox.width;
        const yPts = figBox.y + (Math.min(sy, cy) / rect.height) * figBox.height;
        const wPts = (Math.abs(cx - sx) / rect.width) * figBox.width;
        const hPts = (Math.abs(cy - sy) / rect.height) * figBox.height;
        setMaskDrawMode("none");
        try {
          await rpc.call("pdf.mask.add", {
            figureId: selectedFigureId,
            x: Number(xPts.toFixed(2)),
            y: Number(yPts.toFixed(2)),
            width: Number(wPts.toFixed(2)),
            height: Number(hPts.toFixed(2)),
            labelText: `Label ${(figureDetail?.labelMasks?.length || 0) + 1}`,
            style: extractOpts.maskStyle,
            colorHex: extractOpts.maskColorHex
          });
          await refreshFigureMaskStage();
        } catch (err) {
          toast(err.message, "error");
        }
      };
      activeCancel = cancelDraw;
      window.addEventListener("mousemove", onMove);
      window.addEventListener("mouseup", onUp);
      window.addEventListener("blur", cancelDraw);
    });
  } else if (getMaskDrawMode() === "poly") {
    const updatePolyDraftInPlace = () => {
      const pts = getPolyDraftPts();
      const polyLine = containerEl.querySelector("#wbPolyDraftLine");
      if (polyLine) {
        polyLine.setAttribute(
          "points",
          pts.map((p) => `${p.nx.toFixed(2)},${p.ny.toFixed(2)}`).join(" ")
        );
      }
      const polyBtn = containerEl.querySelector("#wbMaskPolyBtn");
      if (polyBtn) {
        polyBtn.textContent = `Polygon (${pts.length} pts · DblClick or Finish)`;
      }
      const finishBtn = containerEl.querySelector("#wbFinishPolyBtn");
      if (finishBtn) {
        finishBtn.disabled = pts.length < 3;
      }
    };

    const commitPolygonMask = async () => {
      const draftPts = getPolyDraftPts();
      if (draftPts.length < 3) return;
      const pts = draftPts.map((p) => [
        Number((figBox.x + (p.nx / 100) * figBox.width).toFixed(2)),
        Number((figBox.y + (p.ny / 100) * figBox.height).toFixed(2))
      ]);
      setPolyDraftPts([]);
      setMaskDrawMode("none");
      try {
        await rpc.call("pdf.mask.add", {
          figureId: selectedFigureId,
          polygon: pts,
          labelText: `Region ${(figureDetail?.labelMasks?.length || 0) + 1}`,
          style: extractOpts.maskStyle,
          colorHex: extractOpts.maskColorHex
        });
        await refreshFigureMaskStage();
      } catch (err) {
        toast(err.message, "error");
        render();
      }
    };

    containerEl.querySelector("#wbFinishPolyBtn")?.addEventListener("click", () => {
      void commitPolygonMask();
    });

    overlay.addEventListener("click", (e) => {
      if (e.detail >= 2) return;
      const rect = frame.getBoundingClientRect();
      const nx = Math.max(0, Math.min(100, ((e.clientX - rect.left) / rect.width) * 100));
      const ny = Math.max(0, Math.min(100, ((e.clientY - rect.top) / rect.height) * 100));
      getPolyDraftPts().push({ nx, ny });
      updatePolyDraftInPlace();
    });
    overlay.addEventListener("dblclick", (e) => {
      e.preventDefault();
      void commitPolygonMask();
    });
  }

  return () => { activeCancel?.(); };
}
