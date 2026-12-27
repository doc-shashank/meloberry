import { rpc, toast, esc } from "../../core/rpc.js";
import { CATEGORIES, disallowsBakedObfuscation, renderLatexPreviewHtml } from "./spec-presets.js";

export function renderPageStageHtml({ pageFigs, renderedPage, currentPage, selectedFigureId, pageDrawMode, citationHighlight }) {
  const pw = renderedPage?.pageWidthPts || 612;
  const ph = renderedPage?.pageHeightPts || 792;
  return `
    <div class="pdf-wb-canvas-toolbar">
      <div class="row gap-6 wrap">
        <button type="button" id="wbToggleDrawBox" class="btn btn-xs ${pageDrawMode ? "btn-primary" : "btn-ghost"}">
          ${pageDrawMode ? "Drawing Box... (Drag on Page)" : "+ Draw Box"}
        </button>
        <button type="button" id="wbGoMasksBtn" class="btn btn-xs btn-ghost" ${!selectedFigureId ? "disabled" : ""}>
          Edit Label Masks &rarr;
        </button>
      </div>
      <div class="row gap-6">
        <span class="muted" style="font-size:11.5px;">Drag boxes to reposition or drag corners to resize.</span>
      </div>
    </div>
    <div class="pdf-wb-canvas-viewport" id="wbPageViewport">
      ${renderedPage?.previewUrl ? `
        <div class="pdf-wb-page-frame ${pageDrawMode ? "mode-draw" : ""}" id="wbPageFrame" data-pw="${pw}" data-ph="${ph}">
          <img class="pdf-wb-page-img" src="${esc(renderedPage.previewUrl)}" alt="PDF Page ${currentPage}" draggable="false" />
          <div class="pdf-wb-overlay-layer ${pageDrawMode ? "interactive" : ""}" id="wbPageOverlay">
            ${pageFigs.map((f) => {
              const b = f.boundingBoxPts;
              const leftPct = (b.x / pw) * 100;
              const topPct = (b.y / ph) * 100;
              const wPct = (b.width / pw) * 100;
              const hPct = (b.height / ph) * 100;
              const isSel = f.figureId === selectedFigureId;
              return `
                <div class="pdf-wb-box ${isSel ? "selected" : ""}" data-box-fig="${esc(f.figureId)}"
                     style="left:${leftPct.toFixed(3)}%;top:${topPct.toFixed(3)}%;width:${wPct.toFixed(3)}%;height:${hPct.toFixed(3)}%;">
                  <span class="pdf-wb-box-badge">${esc(f.label || f.category)}</span>
                  ${isSel ? `
                    <span class="pdf-wb-resize-handle nw" data-resize="nw"></span>
                    <span class="pdf-wb-resize-handle ne" data-resize="ne"></span>
                    <span class="pdf-wb-resize-handle sw" data-resize="sw"></span>
                    <span class="pdf-wb-resize-handle se" data-resize="se"></span>
                  ` : ""}
                </div>
              `;
            }).join("")}
            ${citationHighlight && Number(citationHighlight.pageNumber) === Number(currentPage) && Array.isArray(citationHighlight.region) && citationHighlight.region.length === 4 ? `
              <div class="pdf-wb-citation-highlight"
                   style="left:${(citationHighlight.region[0] * 100).toFixed(2)}%;top:${(citationHighlight.region[1] * 100).toFixed(2)}%;width:${(citationHighlight.region[2] * 100).toFixed(2)}%;height:${(citationHighlight.region[3] * 100).toFixed(2)}%;"></div>
            ` : ""}
          </div>
        </div>
      ` : `<div class="muted" style="margin:auto;">Rendering page preview...</div>`}
    </div>
  `;
}

export function renderPageInspectorHtml({ selFig, preset, context, batchQueue, equationByFig, loadingEquation, extractOpts }) {
  return `
    <div style="display:flex;flex-direction:column;gap:10px;">
      <strong style="font-size:13px;">Figure Properties</strong>
      ${!selFig ? `<div class="muted" style="font-size:12px;">Click a bounding box on the page or draw a new one.</div>` : `
        <label class="field">
          <span>Category</span>
          <select id="wbFigCat" class="select select-h30">
            ${CATEGORIES.map((c) => `<option value="${c}" ${String(selFig.category || "").toLowerCase() === c ? "selected" : ""}>${c}</option>`).join("")}
          </select>
        </label>
        <label class="field">
          <span>Label / Number</span>
          <input id="wbFigNum" type="text" class="input input-sm" value="${esc(selFig.figureNumber || "")}" placeholder="e.g. 1.2" />
        </label>
        <label class="field">
          <span>Caption</span>
          <textarea id="wbFigCaption" class="textarea" rows="3" placeholder="Optional caption...">${esc(selFig.caption || "")}</textarea>
        </label>
        <div class="row-between gap-6 wrap">
          <button type="button" id="wbSaveFigMeta" class="btn btn-xs btn-primary">Save Metadata</button>
          <button type="button" id="wbToggleBatchCurrent" class="btn btn-xs btn-ghost">${batchQueue.has(selFig.figureId) ? "Remove from Batch" : "+ Batch Queue"}</button>
          <button type="button" id="wbDeleteFig" class="btn btn-xs btn-danger-ghost">Delete Box</button>
        </div>
        ${(String(selFig.category || "").toLowerCase() === "formula" || String(context?.specTopic || "").toLowerCase() === "equation") ? (() => {
          const eq = equationByFig.get(selFig.figureId);
          return `
            <div class="pdf-wb-equation-card">
              <div class="row-between gap-4">
                <strong style="font-size:12px;">Equation (KaTeX)</strong>
                <div class="row gap-4">
                  ${eq ? `<span class="pill" style="font-size:10px;">${Math.round((eq.confidence || 0) * 100)}% &middot; ${esc(eq.source)}</span>` : ""}
                  <button type="button" id="wbReExtractEquation" class="btn btn-xs btn-ghost" ${loadingEquation ? "disabled" : ""}>${loadingEquation ? "..." : "Re-scan"}</button>
                </div>
              </div>
              <div class="pdf-wb-katex-preview" id="wbKatexPreview">${renderLatexPreviewHtml(eq?.latex || "")}</div>
              <label class="field">
                <span>LaTeX Source</span>
                <textarea id="wbEquationLatex" class="textarea" rows="2" style="font-family:var(--font-mono);font-size:11.5px;" placeholder="e.g. \\frac{a+b}{c}">${esc(eq?.latex || "")}</textarea>
              </label>
              <label class="check-label">
                <input type="checkbox" id="wbEquationImgFallback" ${eq?.preferImage ? "checked" : ""} />
                Use High-DPI Image Fallback${eq?.recommendImageFallback ? " (recommended)" : ""}
              </label>
            </div>
          `;
        })() : ""}
      `}
    </div>

    <div class="menu-divider"></div>

    <div style="display:flex;flex-direction:column;gap:8px;">
      <strong style="font-size:13px;">Extraction Preset &amp; Options</strong>
      <div class="muted" style="font-size:11.5px;line-height:1.4;">${esc(preset.summary)}</div>
      <div class="row gap-8">
        <label class="field" style="flex:1 1 0;">
          <span>DPI</span>
          <input id="wbOptDpi" type="number" class="input input-sm" min="72" max="600" value="${extractOpts.dpi}" />
        </label>
        <label class="field" style="flex:1 1 0;">
          <span>Format</span>
          <select id="wbOptFormat" class="select select-h30">
            <option value="png" ${extractOpts.format === "png" ? "selected" : ""}>PNG</option>
            <option value="jpg" ${extractOpts.format === "jpg" ? "selected" : ""}>JPG</option>
          </select>
        </label>
      </div>
      <label class="check-label" ${disallowsBakedObfuscation(context?.specTopic) ? 'title="Interactive relabel and diagram-explore specs require an unmasked image with client-side overlays."' : ""}><input type="checkbox" id="wbOptMask" ${!disallowsBakedObfuscation(context?.specTopic) && extractOpts.obfuscateLabels ? "checked" : ""} ${disallowsBakedObfuscation(context?.specTopic) ? "disabled" : ""} /> Mask detected labels in image${disallowsBakedObfuscation(context?.specTopic) ? ' <span class="muted">(client-side overlay)</span>' : ""}</label>
      <label class="check-label"><input type="checkbox" id="wbOptCoords" ${extractOpts.emitCoords ? "checked" : ""} /> Pre-load label coordinates</label>
      <label class="check-label"><input type="checkbox" id="wbOptCaption" ${extractOpts.includeCaption ? "checked" : ""} /> Bake caption into bitmap</label>
      <label class="check-label"><input type="checkbox" id="wbOptSplit" ${extractOpts.splitPanels ? "checked" : ""} /> Split multi-panel subfigures (A, B, C)</label>
      <label class="check-label"><input type="checkbox" id="wbOptVectors" ${extractOpts.preserveVectors ? "checked" : ""} /> Preserve crisp vector SVG</label>
    </div>
  `;
}

export function bindPageBoxInteractions(containerEl, {
  pageFigs,
  renderedPage,
  docState,
  currentPage,
  context,
  getPageDrawMode,
  setPageDrawMode,
  getSelectedFigureId,
  setSelectedFigureId,
  refreshDocFigures,
  render
}) {
  const frame = containerEl.querySelector("#wbPageFrame");
  const overlay = containerEl.querySelector("#wbPageOverlay");
  if (!frame || !overlay || !renderedPage) return;

  const pw = Number(frame.dataset.pw) || renderedPage.pageWidthPts || 612;
  const ph = Number(frame.dataset.ph) || renderedPage.pageHeightPts || 792;

  if (getPageDrawMode()) {
    overlay.addEventListener("mousedown", (e) => {
      if (e.button !== 0) return;
      e.preventDefault();
      const rect = frame.getBoundingClientRect();
      const startX = Math.max(0, Math.min(rect.width, e.clientX - rect.left));
      const startY = Math.max(0, Math.min(rect.height, e.clientY - rect.top));
      const ghost = document.createElement("div");
      ghost.className = "pdf-wb-draw-ghost";
      ghost.style.left = `${startX}px`;
      ghost.style.top = `${startY}px`;
      overlay.appendChild(ghost);

      let curX = startX;
      let curY = startY;
      const onMove = (mv) => {
        curX = Math.max(0, Math.min(rect.width, mv.clientX - rect.left));
        curY = Math.max(0, Math.min(rect.height, mv.clientY - rect.top));
        ghost.style.left = `${Math.min(startX, curX)}px`;
        ghost.style.top = `${Math.min(startY, curY)}px`;
        ghost.style.width = `${Math.abs(curX - startX)}px`;
        ghost.style.height = `${Math.abs(curY - startY)}px`;
      };
      const onUp = async () => {
        window.removeEventListener("mousemove", onMove);
        window.removeEventListener("mouseup", onUp);
        ghost.remove();
        const wPx = Math.abs(curX - startX);
        const hPx = Math.abs(curY - startY);
        if (wPx < 8 || hPx < 8) return;
        const xPts = (Math.min(startX, curX) / rect.width) * pw;
        const yPts = (Math.min(startY, curY) / rect.height) * ph;
        const wPts = (wPx / rect.width) * pw;
        const hPts = (hPx / rect.height) * ph;
        setPageDrawMode(false);
        try {
          const added = await rpc.call("pdf.figure.add", {
            documentId: docState.documentId,
            pageNumber: currentPage,
            x: Number(xPts.toFixed(2)),
            y: Number(yPts.toFixed(2)),
            width: Number(wPts.toFixed(2)),
            height: Number(hPts.toFixed(2)),
            category: String(context?.specTopic || "").toLowerCase() === "table" ? "table" : "figure"
          });
          await refreshDocFigures();
          if (added?.figureId) setSelectedFigureId(added.figureId);
          toast("Added figure bounding box.", "ok");
        } catch (err) {
          toast(err.message, "error");
        }
        render();
      };
      window.addEventListener("mousemove", onMove);
      window.addEventListener("mouseup", onUp);
    });
    return;
  }

  for (const boxEl of overlay.querySelectorAll("[data-box-fig]")) {
    boxEl.addEventListener("mousedown", (e) => {
      if (e.button !== 0) return;
      e.stopPropagation();
      const figId = boxEl.dataset.boxFig;
      const fig = pageFigs.find((f) => f.figureId === figId);
      if (!fig) return;
      const handleDir = e.target.closest("[data-resize]")?.dataset.resize || "";

      if (getSelectedFigureId() !== figId) {
        setSelectedFigureId(figId);
        if (!handleDir) {
          render();
          return;
        }
      }

      const rect = frame.getBoundingClientRect();
      const startClientX = e.clientX;
      const startClientY = e.clientY;
      const orig = { ...fig.boundingBoxPts };
      let nextBox = { ...orig };
      let moved = false;

      const onMove = (mv) => {
        const dxPts = ((mv.clientX - startClientX) / rect.width) * pw;
        const dyPts = ((mv.clientY - startClientY) / rect.height) * ph;
        if (Math.hypot(mv.clientX - startClientX, mv.clientY - startClientY) > 2) moved = true;

        let { x, y, width, height } = orig;
        if (!handleDir) {
          x = Math.max(0, Math.min(pw - width, orig.x + dxPts));
          y = Math.max(0, Math.min(ph - height, orig.y + dyPts));
        } else {
          if (handleDir.includes("e")) width = Math.max(12, Math.min(pw - x, orig.width + dxPts));
          if (handleDir.includes("s")) height = Math.max(12, Math.min(ph - y, orig.height + dyPts));
          if (handleDir.includes("w")) {
            const newX = Math.max(0, Math.min(orig.x + orig.width - 12, orig.x + dxPts));
            width = orig.width + (orig.x - newX);
            x = newX;
          }
          if (handleDir.includes("n")) {
            const newY = Math.max(0, Math.min(orig.y + orig.height - 12, orig.y + dyPts));
            height = orig.height + (orig.y - newY);
            y = newY;
          }
        }

        nextBox = { x, y, width, height };
        boxEl.style.left = `${(x / pw) * 100}%`;
        boxEl.style.top = `${(y / ph) * 100}%`;
        boxEl.style.width = `${(width / pw) * 100}%`;
        boxEl.style.height = `${(height / ph) * 100}%`;
      };

      const onUp = async () => {
        window.removeEventListener("mousemove", onMove);
        window.removeEventListener("mouseup", onUp);
        if (!moved) return;
        try {
          await rpc.call("pdf.figure.patch", {
            figureId: figId,
            x: Number(nextBox.x.toFixed(2)),
            y: Number(nextBox.y.toFixed(2)),
            width: Number(nextBox.width.toFixed(2)),
            height: Number(nextBox.height.toFixed(2))
          });
          await refreshDocFigures();
        } catch (err) {
          toast(err.message, "error");
        }
        render();
      };

      window.addEventListener("mousemove", onMove);
      window.addEventListener("mouseup", onUp);
    });
  }
}
