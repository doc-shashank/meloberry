import { esc } from "../../../core/rpc.js";

const CALLOUT_TONES = new Set(["pearl", "clinical", "warning"]);
const ALIGNMENTS = new Set(["left", "center", "right"]);

export const BLOCK_TOPICS = new Set([
  "text",
  "image",
  "callout",
  "table",
  "reveal",
  "link",
  "diagram-explore"
]);

export function parseBlockForm(t, obj, subtype = "") {
  if (t === "text") {
    return {
      ok: true,
      data: { text: typeof obj.text === "string" ? obj.text : "" }
    };
  }

  if (t === "image") {
    return {
      ok: true,
      data: {
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        caption: typeof obj.caption === "string" ? obj.caption : "",
        alt: typeof obj.alt === "string" ? obj.alt : ""
      }
    };
  }

  if (t === "callout") {
    const rawTone = String(obj.tone || subtype || "pearl").toLowerCase();
    const tone = CALLOUT_TONES.has(rawTone) ? rawTone : "pearl";
    return {
      ok: true,
      data: {
        tone,
        title: typeof obj.title === "string" ? obj.title : "",
        text: typeof obj.text === "string" ? obj.text : ""
      }
    };
  }

  if (t === "table") {
    const headers = Array.isArray(obj.headers) && obj.headers.length > 0
      ? obj.headers.map((h) => String(h ?? ""))
      : ["Feature", "Entity A", "Entity B"];
    const colCount = headers.length;
    const rawAligns = Array.isArray(obj.alignments) ? obj.alignments : [];
    const alignments = headers.map((_, i) => {
      const a = String(rawAligns[i] || "left").toLowerCase();
      return ALIGNMENTS.has(a) ? a : "left";
    });
    const rawRows = Array.isArray(obj.rows) && obj.rows.length > 0
      ? obj.rows.map((r) => {
          const arr = Array.isArray(r) ? r.map((c) => String(c ?? "")) : [];
          while (arr.length < colCount) arr.push("");
          return arr.slice(0, colCount);
        })
      : [headers.map((_, i) => (i === 0 ? "Row 1" : ""))];
    const hideableCols = Array.isArray(obj.hideableCols)
      ? obj.hideableCols.map((n) => Number(n)).filter((n) => Number.isInteger(n) && n >= 1)
      : [];
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        caption: typeof obj.caption === "string" ? obj.caption : "",
        stickyFirstCol: Boolean(obj.stickyFirstCol),
        hideableColsText: hideableCols.join(", "),
        headers,
        alignments,
        rows: rawRows,
        footnote: typeof obj.footnote === "string" ? obj.footnote : ""
      }
    };
  }

  if (t === "reveal") {
    const steps = Array.isArray(obj.steps) && obj.steps.length > 0
      ? obj.steps.map((s) => ({
          heading: typeof s?.heading === "string" ? s.heading : "",
          body: typeof s?.body === "string" ? s.body : ""
        }))
      : [
          { heading: "Step 1", body: "" },
          { heading: "Step 2", body: "" }
        ];
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        showFirst: Boolean(obj.showFirst),
        steps
      }
    };
  }

  if (t === "link") {
    return {
      ok: true,
      data: {
        id: typeof obj.id === "string" ? obj.id : "",
        title: typeof obj.title === "string" ? obj.title : "",
        text: typeof obj.text === "string" ? obj.text : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : ""
      }
    };
  }

  if (t === "diagram-explore") {
    const masksPath = typeof obj.masksPath === "string" ? obj.masksPath : "";
    const useMasksSidecar = Boolean(masksPath.trim());
    const hotspots = Array.isArray(obj.hotspots) && obj.hotspots.length > 0
      ? obj.hotspots.map((h) => ({
          label: typeof h?.label === "string" ? h.label : "",
          note: typeof h?.note === "string" ? h.note : "",
          rect: Array.isArray(h?.rect) && h.rect.length === 4 ? h.rect.map((v) => Number(v) || 0) : [0.15, 0.2, 0.2, 0.12]
        }))
      : [{ label: "Structure A", note: "", rect: [0.15, 0.2, 0.2, 0.12] }];
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        caption: typeof obj.caption === "string" ? obj.caption : "",
        alt: typeof obj.alt === "string" ? obj.alt : "",
        useMasksSidecar,
        masksPath,
        hotspots
      }
    };
  }

  return { ok: false };
}

export function serializeBlockForm(t, data) {
  if (t === "text") {
    return { text: String(data.text || "") };
  }

  if (t === "image") {
    const out = { imagePath: String(data.imagePath || "").trim() };
    if (data.caption?.trim()) out.caption = data.caption.trim();
    if (data.alt?.trim()) out.alt = data.alt.trim();
    return out;
  }

  if (t === "callout") {
    const out = {
      tone: CALLOUT_TONES.has(data.tone) ? data.tone : "pearl",
      text: String(data.text || "")
    };
    if (data.title?.trim()) out.title = data.title.trim();
    return out;
  }

  if (t === "table") {
    const headers = (data.headers || []).map((h) => String(h ?? ""));
    const colCount = Math.max(1, headers.length);
    const alignments = headers.map((_, i) => {
      const a = String(data.alignments?.[i] || "left").toLowerCase();
      return ALIGNMENTS.has(a) ? a : "left";
    });
    const rows = (data.rows || []).map((r) => {
      const arr = Array.isArray(r) ? r.map((c) => String(c ?? "")) : [];
      while (arr.length < colCount) arr.push("");
      return arr.slice(0, colCount);
    });
    const out = { headers, alignments, rows };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.caption?.trim()) out.caption = data.caption.trim();
    if (data.stickyFirstCol) out.stickyFirstCol = true;
    const hideCols = String(data.hideableColsText || "")
      .split(/[,\s]+/)
      .map((x) => parseInt(x, 10))
      .filter((n) => Number.isInteger(n) && n >= 1 && n <= colCount);
    if (hideCols.length > 0) out.hideableCols = hideCols;
    if (data.footnote?.trim()) out.footnote = data.footnote.trim();
    return out;
  }

  if (t === "reveal") {
    const out = {
      steps: (data.steps || []).map((s) => ({
        heading: String(s.heading || ""),
        body: String(s.body || "")
      }))
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.showFirst) out.showFirst = true;
    return out;
  }

  if (t === "link") {
    const out = {
      id: String(data.id || "").trim(),
      text: String(data.text || "")
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    return out;
  }

  if (t === "diagram-explore") {
    const useMasks = Boolean(data.useMasksSidecar);
    const trimmedMasks = String(data.masksPath || "").trim();
    const out = {
      imagePath: String(data.imagePath || "").trim(),
      hotspots: (data.hotspots || []).map((h) => {
        const hs = { label: String(h.label || "") };
        if (h.note?.trim()) hs.note = h.note.trim();
        if (!useMasks && Array.isArray(h.rect) && h.rect.length === 4) {
          hs.rect = h.rect.map((v) => Number(Number(v || 0).toFixed(4)));
        }
        return hs;
      })
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.caption?.trim()) out.caption = data.caption.trim();
    if (data.alt?.trim()) out.alt = data.alt.trim();
    if (useMasks && trimmedMasks) out.masksPath = trimmedMasks;
    return out;
  }

  return {};
}

export function renderBlockForm(hostEl, t, state, emit) {
  if (t === "text") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Prose Content (Markdown &amp; KaTeX supported)</span>
        <textarea class="textarea" id="sf-text-body" rows="7" placeholder="## Heading&#10;&#10;Write explanation...">${esc(state.text || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-text-body").oninput = (e) => { state.text = e.target.value; emit(); };
    return;
  }

  if (t === "image") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Workspace Image Path</span>
        <input class="input" type="text" id="sf-img-path" value="${esc(state.imagePath || "")}" placeholder="assets/fig_1.png" />
      </label>
      <div class="form-grid mt-8">
        <label class="field">
          <span>Caption (optional)</span>
          <input class="input" type="text" id="sf-img-caption" value="${esc(state.caption || "")}" placeholder="Figure 1: ..." />
        </label>
        <label class="field">
          <span>Alt Text (optional)</span>
          <input class="input" type="text" id="sf-img-alt" value="${esc(state.alt || "")}" placeholder="Short accessibility description" />
        </label>
      </div>
    `;
    hostEl.querySelector("#sf-img-path").oninput = (e) => { state.imagePath = e.target.value; emit(); };
    hostEl.querySelector("#sf-img-caption").oninput = (e) => { state.caption = e.target.value; emit(); };
    hostEl.querySelector("#sf-img-alt").oninput = (e) => { state.alt = e.target.value; emit(); };
    return;
  }

  if (t === "callout") {
    hostEl.innerHTML = `
      <div class="form-grid">
        <label class="field">
          <span>Tone</span>
          <select class="select select-h30 full-width" id="sf-callout-tone">
            <option value="pearl" ${state.tone === "pearl" ? "selected" : ""}>Pearl</option>
            <option value="clinical" ${state.tone === "clinical" ? "selected" : ""}>Clinical</option>
            <option value="warning" ${state.tone === "warning" ? "selected" : ""}>Warning</option>
          </select>
        </label>
        <label class="field">
          <span>Title (optional)</span>
          <input class="input" type="text" id="sf-callout-title" value="${esc(state.title || "")}" placeholder="e.g. Clinical Pearl" />
        </label>
      </div>
      <label class="field mt-8">
        <span>Callout Body (Markdown &amp; KaTeX supported)</span>
        <textarea class="textarea" id="sf-callout-body" rows="5" placeholder="Write key insight...">${esc(state.text || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-callout-tone").onchange = (e) => { state.tone = e.target.value; emit(); };
    hostEl.querySelector("#sf-callout-title").oninput = (e) => { state.title = e.target.value; emit(); };
    hostEl.querySelector("#sf-callout-body").oninput = (e) => { state.text = e.target.value; emit(); };
    return;
  }

  if (t === "table") {
    const paint = () => {
      const cols = state.headers.length;
      hostEl.innerHTML = `
        <div class="form-grid">
          <label class="field">
            <span>Table Title (optional)</span>
            <input class="input" type="text" id="sf-tbl-title" value="${esc(state.title || "")}" placeholder="e.g. Comparison Table" />
          </label>
          <label class="field">
            <span>Caption (optional)</span>
            <input class="input" type="text" id="sf-tbl-caption" value="${esc(state.caption || "")}" placeholder="Optional subtitle" />
          </label>
        </div>
        <div class="row-between wrap gap-8 mt-8">
          <div class="row gap-10 wrap">
            <label class="check-label"><input type="checkbox" id="sf-tbl-sticky" ${state.stickyFirstCol ? "checked" : ""} /> Sticky first column</label>
            <label class="row gap-6 muted" style="font-size:12px;">
              <span>Hideable cols (1-based)</span>
              <input class="input input-sm" style="width:90px;" type="text" id="sf-tbl-hide" value="${esc(state.hideableColsText || "")}" placeholder="e.g. 2, 3" />
            </label>
          </div>
          <div class="row gap-6">
            <button type="button" class="btn btn-xs btn-ghost" id="sf-tbl-add-col">+ Column</button>
            <button type="button" class="btn btn-xs btn-ghost" id="sf-tbl-add-row">+ Row</button>
          </div>
        </div>
        <div style="overflow-x:auto;margin-top:8px;">
          <table style="width:100%;border-collapse:collapse;font-size:12px;">
            <thead>
              <tr>
                ${state.headers.map((h, ci) => `
                  <th style="padding:4px;border:1px solid var(--border);vertical-align:top;">
                    <div class="row gap-4">
                      <input class="input input-sm" style="flex:1 1 80px;" type="text" data-tbl-h="${ci}" value="${esc(h)}" placeholder="Col ${ci + 1}" />
                      ${cols > 1 ? `<button type="button" class="btn btn-xs btn-ghost" data-tbl-rm-col="${ci}" title="Delete column">&times;</button>` : ""}
                    </div>
                    <select class="select select-h30 full-width mt-4" style="height:24px;font-size:11px;" data-tbl-align="${ci}">
                      <option value="left" ${state.alignments[ci] === "left" ? "selected" : ""}>Left</option>
                      <option value="center" ${state.alignments[ci] === "center" ? "selected" : ""}>Center</option>
                      <option value="right" ${state.alignments[ci] === "right" ? "selected" : ""}>Right</option>
                    </select>
                  </th>
                `).join("")}
                <th style="width:30px;"></th>
              </tr>
            </thead>
            <tbody>
              ${state.rows.map((r, ri) => `
                <tr>
                  ${r.map((cell, ci) => `
                    <td style="padding:4px;border:1px solid var(--border);">
                      <input class="input input-sm full-width" type="text" data-tbl-cell="${ri}:${ci}" value="${esc(cell)}" placeholder="Cell" />
                    </td>
                  `).join("")}
                  <td style="padding:4px;text-align:center;">
                    ${state.rows.length > 1 ? `<button type="button" class="btn btn-xs btn-ghost" data-tbl-rm-row="${ri}" title="Delete row">&times;</button>` : ""}
                  </td>
                </tr>
              `).join("")}
            </tbody>
          </table>
        </div>
        <label class="field mt-8">
          <span>Footnote (optional)</span>
          <input class="input" type="text" id="sf-tbl-foot" value="${esc(state.footnote || "")}" placeholder="Source or notes..." />
        </label>
      `;

      hostEl.querySelector("#sf-tbl-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-tbl-caption").oninput = (e) => { state.caption = e.target.value; emit(); };
      hostEl.querySelector("#sf-tbl-sticky").onchange = (e) => { state.stickyFirstCol = e.target.checked; emit(); };
      hostEl.querySelector("#sf-tbl-hide").oninput = (e) => { state.hideableColsText = e.target.value; emit(); };
      hostEl.querySelector("#sf-tbl-foot").oninput = (e) => { state.footnote = e.target.value; emit(); };

      hostEl.querySelector("#sf-tbl-add-col").onclick = () => {
        state.headers.push(`Column ${state.headers.length + 1}`);
        state.alignments.push("left");
        for (const r of state.rows) r.push("");
        paint();
        emit();
      };
      hostEl.querySelector("#sf-tbl-add-row").onclick = () => {
        state.rows.push(state.headers.map(() => ""));
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-tbl-h]")) {
        inp.oninput = () => { state.headers[Number(inp.dataset.tblH)] = inp.value; emit(); };
      }
      for (const sel of hostEl.querySelectorAll("[data-tbl-align]")) {
        sel.onchange = () => { state.alignments[Number(sel.dataset.tblAlign)] = sel.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-tbl-cell]")) {
        inp.oninput = () => {
          const [ri, ci] = inp.dataset.tblCell.split(":").map(Number);
          state.rows[ri][ci] = inp.value;
          emit();
        };
      }
      for (const rm of hostEl.querySelectorAll("[data-tbl-rm-col]")) {
        rm.onclick = () => {
          const ci = Number(rm.dataset.tblRmCol);
          state.headers.splice(ci, 1);
          state.alignments.splice(ci, 1);
          for (const r of state.rows) r.splice(ci, 1);
          paint();
          emit();
        };
      }
      for (const rm of hostEl.querySelectorAll("[data-tbl-rm-row]")) {
        rm.onclick = () => {
          state.rows.splice(Number(rm.dataset.tblRmRow), 1);
          paint();
          emit();
        };
      }
    };
    paint();
    return;
  }

  if (t === "reveal") {
    const paint = () => {
      hostEl.innerHTML = `
        <div class="row-between wrap gap-8">
          <label class="field" style="flex:1 1 220px;">
            <span>Title (optional)</span>
            <input class="input" type="text" id="sf-rev-title" value="${esc(state.title || "")}" placeholder="e.g. Step-by-Step Mechanism" />
          </label>
          <label class="check-label" style="margin-top:16px;">
            <input type="checkbox" id="sf-rev-first" ${state.showFirst ? "checked" : ""} /> Reveal first step open
          </label>
        </div>
        <div class="row-between mt-8">
          <span class="muted" style="font-size:12px;">Accordion Steps (${state.steps.length})</span>
          <button type="button" class="btn btn-xs btn-ghost" id="sf-rev-add">+ Add Step</button>
        </div>
        <div style="display:flex;flex-direction:column;gap:8px;margin-top:6px;">
          ${state.steps.map((st, idx) => `
            <div class="card" style="padding:8px 10px;display:flex;flex-direction:column;gap:6px;">
              <div class="row gap-6">
                <span class="pill">#${idx + 1}</span>
                <input class="input input-sm" style="flex:1 1 auto;" type="text" data-rev-h="${idx}" value="${esc(st.heading)}" placeholder="Step heading" />
                ${idx > 0 ? `<button type="button" class="btn btn-xs btn-ghost" data-rev-up="${idx}" title="Move up">&uarr;</button>` : ""}
                ${idx < state.steps.length - 1 ? `<button type="button" class="btn btn-xs btn-ghost" data-rev-dn="${idx}" title="Move down">&darr;</button>` : ""}
                ${state.steps.length > 1 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-rev-rm="${idx}" title="Delete">&times;</button>` : ""}
              </div>
              <textarea class="textarea" rows="2" data-rev-b="${idx}" placeholder="Step explanation (Markdown supported)...">${esc(st.body)}</textarea>
            </div>
          `).join("")}
        </div>
      `;
      hostEl.querySelector("#sf-rev-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-rev-first").onchange = (e) => { state.showFirst = e.target.checked; emit(); };
      hostEl.querySelector("#sf-rev-add").onclick = () => {
        state.steps.push({ heading: `Step ${state.steps.length + 1}`, body: "" });
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-rev-h]")) {
        inp.oninput = () => { state.steps[Number(inp.dataset.revH)].heading = inp.value; emit(); };
      }
      for (const ta of hostEl.querySelectorAll("[data-rev-b]")) {
        ta.oninput = () => { state.steps[Number(ta.dataset.revB)].body = ta.value; emit(); };
      }
      for (const btn of hostEl.querySelectorAll("[data-rev-up]")) {
        btn.onclick = () => {
          const i = Number(btn.dataset.revUp);
          [state.steps[i - 1], state.steps[i]] = [state.steps[i], state.steps[i - 1]];
          paint();
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-rev-dn]")) {
        btn.onclick = () => {
          const i = Number(btn.dataset.revDn);
          [state.steps[i + 1], state.steps[i]] = [state.steps[i], state.steps[i + 1]];
          paint();
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-rev-rm]")) {
        btn.onclick = () => {
          state.steps.splice(Number(btn.dataset.revRm), 1);
          paint();
          emit();
        };
      }
    };
    paint();
    return;
  }

  if (t === "link") {
    hostEl.innerHTML = `
      <div class="form-grid">
        <label class="field">
          <span>Reference Card ID (target for <code>[label](mby://card/&lt;id&gt;)</code>)</span>
          <input class="input" type="text" id="sf-lnk-id" value="${esc(state.id || "")}" placeholder="e.g. frank-starling" />
        </label>
        <label class="field">
          <span>Card Title (optional)</span>
          <input class="input" type="text" id="sf-lnk-title" value="${esc(state.title || "")}" placeholder="e.g. Frank-Starling Law" />
        </label>
      </div>
      <label class="field mt-8">
        <span>Hover Card Definition / Content</span>
        <textarea class="textarea" id="sf-lnk-text" rows="4" placeholder="Concise definition shown on hover...">${esc(state.text || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Optional Image Path</span>
        <input class="input" type="text" id="sf-lnk-img" value="${esc(state.imagePath || "")}" placeholder="assets/ref_diagram.png" />
      </label>
    `;
    hostEl.querySelector("#sf-lnk-id").oninput = (e) => { state.id = e.target.value; emit(); };
    hostEl.querySelector("#sf-lnk-title").oninput = (e) => { state.title = e.target.value; emit(); };
    hostEl.querySelector("#sf-lnk-text").oninput = (e) => { state.text = e.target.value; emit(); };
    hostEl.querySelector("#sf-lnk-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
    return;
  }

  if (t === "diagram-explore") {
    const paint = () => {
      const useMasks = Boolean(state.useMasksSidecar);
      hostEl.innerHTML = `
        <div class="form-grid">
          <label class="field">
            <span>Diagram Image Path</span>
            <input class="input" type="text" id="sf-de-img" value="${esc(state.imagePath || "")}" placeholder="assets/diagram.png" />
          </label>
          <label class="field">
            <span>Title (optional)</span>
            <input class="input" type="text" id="sf-de-title" value="${esc(state.title || "")}" placeholder="e.g. Nephron Anatomy" />
          </label>
          <label class="field">
            <span>Caption (optional)</span>
            <input class="input" type="text" id="sf-de-cap" value="${esc(state.caption || "")}" placeholder="Optional caption" />
          </label>
          <label class="field">
            <span>Alt Text (optional)</span>
            <input class="input" type="text" id="sf-de-alt" value="${esc(state.alt || "")}" placeholder="Accessibility description" />
          </label>
          <label class="field">
            <span>Hotspot Coordinates Source</span>
            <select class="select select-h30 full-width" id="sf-de-src-mode">
              <option value="inline" ${!useMasks ? "selected" : ""}>Inline Coordinates [x, y, w, h]</option>
              <option value="masks" ${useMasks ? "selected" : ""}>Sidecar .meta.json (masksPath)</option>
            </select>
          </label>
          ${useMasks ? `
            <label class="field">
              <span>Masks Sidecar Path (.meta.json)</span>
              <input class="input" type="text" id="sf-de-masks" value="${esc(state.masksPath || "")}" placeholder="assets/diagram.meta.json" />
            </label>
          ` : ""}
        </div>
        <div class="row-between mt-8">
          <span class="muted" style="font-size:12px;">Hotspots (${state.hotspots.length}) &middot; ${useMasks ? "Matched by label against masksPath sidecar" : "Normalized coords [x, y, w, h] in 0..1"}</span>
          <button type="button" class="btn btn-xs btn-ghost" id="sf-de-add">+ Add Hotspot</button>
        </div>
        <div style="display:flex;flex-direction:column;gap:8px;margin-top:6px;">
          ${state.hotspots.map((hs, idx) => `
            <div class="card" style="padding:8px 10px;display:flex;flex-direction:column;gap:6px;">
              <div class="row gap-6">
                <input class="input input-sm" style="flex:1 1 auto;" type="text" data-de-lbl="${idx}" value="${esc(hs.label)}" placeholder="Hotspot label" />
                ${state.hotspots.length > 1 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-de-rm="${idx}">&times;</button>` : ""}
              </div>
              <input class="input input-sm" type="text" data-de-note="${idx}" value="${esc(hs.note)}" placeholder="Popover note / explanation" />
              ${!useMasks ? `
                <div class="row gap-6">
                  ${["x", "y", "w", "h"].map((axis, ai) => `
                    <label class="row gap-4 muted" style="font-size:11px;flex:1;">
                      <span>${axis}</span>
                      <input class="input input-sm" style="width:100%;" type="number" step="0.01" min="0" max="1" data-de-rect="${idx}:${ai}" value="${hs.rect?.[ai] ?? 0}" />
                    </label>
                  `).join("")}
                </div>
              ` : ""}
            </div>
          `).join("")}
        </div>
      `;
      hostEl.querySelector("#sf-de-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
      hostEl.querySelector("#sf-de-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-de-cap").oninput = (e) => { state.caption = e.target.value; emit(); };
      hostEl.querySelector("#sf-de-alt").oninput = (e) => { state.alt = e.target.value; emit(); };
      hostEl.querySelector("#sf-de-src-mode").onchange = (e) => {
        state.useMasksSidecar = e.target.value === "masks";
        paint();
        emit();
      };
      const masksInp = hostEl.querySelector("#sf-de-masks");
      if (masksInp) masksInp.oninput = (e) => { state.masksPath = e.target.value; emit(); };
      hostEl.querySelector("#sf-de-add").onclick = () => {
        state.hotspots.push({ label: `Structure ${state.hotspots.length + 1}`, note: "", rect: [0.15, 0.2, 0.2, 0.12] });
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-de-lbl]")) {
        inp.oninput = () => { state.hotspots[Number(inp.dataset.deLbl)].label = inp.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-de-note]")) {
        inp.oninput = () => { state.hotspots[Number(inp.dataset.deNote)].note = inp.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-de-rect]")) {
        inp.oninput = () => {
          const [idx, ai] = inp.dataset.deRect.split(":").map(Number);
          state.hotspots[idx].rect[ai] = Number(inp.value) || 0;
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-de-rm]")) {
        btn.onclick = () => {
          state.hotspots.splice(Number(btn.dataset.deRm), 1);
          paint();
          emit();
        };
      }
    };
    paint();
  }
}
