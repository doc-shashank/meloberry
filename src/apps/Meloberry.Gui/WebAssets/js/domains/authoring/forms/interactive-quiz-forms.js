import { esc } from "../../../core/rpc.js";

const DIFF_MODES = new Set(["fill", "spot-wrong", "rearrange"]);
const ALIGNMENTS = new Set(["left", "center", "right"]);
const RELABEL_MODES = new Set(["reveal", "bank", "recall"]);
const RELABEL_STYLES = new Set(["solid", "blur", "pixelate", "whiteout"]);

export const INTERACTIVE_QUIZ_TOPICS = new Set([
  "match",
  "classify",
  "mechanism",
  "diff",
  "relabel"
]);

export function parseInteractiveQuizForm(t, obj, subtype = "") {
  if (t === "match") {
    const pairs = Array.isArray(obj.pairs) && obj.pairs.length > 0
      ? obj.pairs.map((p) => ({
          left: typeof p?.left === "string" ? p.left : "",
          right: typeof p?.right === "string" ? p.right : "",
          leftImagePath: typeof p?.leftImagePath === "string" ? p.leftImagePath : "",
          rightImagePath: typeof p?.rightImagePath === "string" ? p.rightImagePath : ""
        }))
      : [
          { left: "", right: "", leftImagePath: "", rightImagePath: "" },
          { left: "", right: "", leftImagePath: "", rightImagePath: "" }
        ];
    const rawDistractors = Array.isArray(obj.distractors) ? obj.distractors : [];
    const distractors = rawDistractors.map((d) => (typeof d === "string" ? d : String(d?.text ?? "")));
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        leftHeader: typeof obj.leftHeader === "string" ? obj.leftHeader : "",
        rightHeader: typeof obj.rightHeader === "string" ? obj.rightHeader : "",
        shuffleBank: obj.shuffleBank !== false,
        pairs,
        distractorsText: distractors.join("\n"),
        rawDistractors,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "classify") {
    const buckets = Array.isArray(obj.buckets) && obj.buckets.length > 0
      ? obj.buckets.map((b) => String(b ?? ""))
      : ["Category A", "Category B"];
    const items = Array.isArray(obj.items) && obj.items.length > 0
      ? obj.items.map((it) => ({
          bucket: typeof it?.bucket === "string" ? it.bucket : (it?.isDistractor ? "" : (buckets[0] || "")),
          text: typeof it?.text === "string" ? it.text : "",
          imagePath: typeof it?.imagePath === "string" ? it.imagePath : "",
          isDistractor: Boolean(it?.isDistractor)
        }))
      : [
          { bucket: buckets[0] || "", text: "", imagePath: "", isDistractor: false },
          { bucket: buckets[1] || buckets[0] || "", text: "", imagePath: "", isDistractor: false }
        ];
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        shuffleBank: obj.shuffleBank !== false,
        buckets,
        items,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "mechanism") {
    const steps = Array.isArray(obj.steps) && obj.steps.length > 0
      ? obj.steps.map((s, idx) => ({
          orderGroup: Number.isInteger(s?.orderGroup) ? s.orderGroup : idx + 1,
          text: typeof s?.text === "string" ? s.text : "",
          isDistractor: Boolean(s?.isDistractor)
        }))
      : [
          { orderGroup: 1, text: "", isDistractor: false },
          { orderGroup: 2, text: "", isDistractor: false }
        ];
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        showTargetCount: Boolean(obj.showTargetCount),
        shuffleBank: obj.shuffleBank !== false,
        steps,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "diff") {
    const rawMode = String(obj.mode || subtype || "fill").toLowerCase();
    const mode = DIFF_MODES.has(rawMode) ? rawMode : "fill";
    const headers = Array.isArray(obj.headers) && obj.headers.length > 0
      ? obj.headers.map((h) => String(h ?? ""))
      : ["Feature", "Condition A", "Condition B"];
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
      : [headers.map((_, i) => (i === 0 ? "Onset" : "{{Answer}}"))];
    return {
      ok: true,
      data: {
        title: typeof obj.title === "string" ? obj.title : "",
        mode,
        bank: Boolean(obj.bank),
        fuzzy: obj.fuzzy !== false,
        caseSensitive: Boolean(obj.caseSensitive),
        allowNoError: Boolean(obj.allowNoError),
        requireFix: Boolean(obj.requireFix),
        shuffleBank: obj.shuffleBank !== false,
        distractorsText: Array.isArray(obj.distractors) ? obj.distractors.map((d) => String(d ?? "")).join("\n") : "",
        placeholder: typeof obj.placeholder === "string" ? obj.placeholder : "",
        headers,
        alignments,
        rows: rawRows,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "relabel") {
    const rawMode = String(obj.mode || "bank").toLowerCase();
    const rawStyle = String(obj.style || "solid").toLowerCase();
    const masksPath = typeof obj.masksPath === "string" ? obj.masksPath : "";
    const useMasksSidecar = Boolean(masksPath.trim());
    const include = Array.isArray(obj.include) ? obj.include.map((s) => String(s ?? "")).filter(Boolean) : [];
    const boxes = Array.isArray(obj.boxes) && obj.boxes.length > 0
      ? obj.boxes.map((b) => ({
          label: typeof b?.label === "string" ? b.label : "",
          aliasesText: Array.isArray(b?.aliases) ? b.aliases.join(", ") : "",
          rect: Array.isArray(b?.rect) && b.rect.length === 4 ? b.rect.map((v) => Number(v) || 0) : [0.15, 0.2, 0.22, 0.12]
        }))
      : [{ label: "Structure A", aliasesText: "", rect: [0.15, 0.2, 0.22, 0.12] }];
    const distractors = Array.isArray(obj.distractors) ? obj.distractors.map((d) => String(d ?? "")) : [];
    return {
      ok: true,
      data: {
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        prompt: typeof obj.prompt === "string" ? obj.prompt : "",
        mode: RELABEL_MODES.has(rawMode) ? rawMode : "bank",
        style: RELABEL_STYLES.has(rawStyle) ? rawStyle : "solid",
        fuzzy: obj.fuzzy !== false,
        caseSensitive: Boolean(obj.caseSensitive),
        uniformMaskWidth: Boolean(obj.uniformMaskWidth),
        shuffleBank: obj.shuffleBank !== false,
        useMasksSidecar,
        masksPath,
        includeText: include.join("\n"),
        boxes,
        distractorsText: distractors.join("\n"),
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  return { ok: false };
}

export function serializeInteractiveQuizForm(t, data) {
  if (t === "match") {
    const out = {
      pairs: (data.pairs || []).map((p) => {
        const item = { left: String(p.left || ""), right: String(p.right || "") };
        if (p.leftImagePath?.trim()) item.leftImagePath = p.leftImagePath.trim();
        if (p.rightImagePath?.trim()) item.rightImagePath = p.rightImagePath.trim();
        return item;
      })
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.leftHeader?.trim()) out.leftHeader = data.leftHeader.trim();
    if (data.rightHeader?.trim()) out.rightHeader = data.rightHeader.trim();
    if (data.shuffleBank === false) out.shuffleBank = false;
    const distractors = String(data.distractorsText || "")
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter(Boolean);
    if (distractors.length > 0) out.distractors = distractors;
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "classify") {
    const buckets = (data.buckets || []).map((b) => String(b || "").trim()).filter(Boolean);
    const out = {
      buckets,
      items: (data.items || []).map((it) => {
        const item = { text: String(it.text || "") };
        if (it.imagePath?.trim()) item.imagePath = it.imagePath.trim();
        if (it.isDistractor) item.isDistractor = true;
        else item.bucket = String(it.bucket || buckets[0] || "");
        return item;
      })
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.shuffleBank === false) out.shuffleBank = false;
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "mechanism") {
    const out = {
      steps: (data.steps || []).map((s, idx) => {
        const st = { text: String(s.text || "") };
        if (s.isDistractor) {
          st.isDistractor = true;
        } else {
          st.isDistractor = false;
          st.orderGroup = Math.max(1, parseInt(s.orderGroup, 10) || (idx + 1));
        }
        return st;
      })
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    if (data.showTargetCount) out.showTargetCount = true;
    if (data.shuffleBank === false) out.shuffleBank = false;
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "diff") {
    const headers = (data.headers || []).map((h) => String(h ?? ""));
    const colCount = Math.max(2, headers.length);
    const alignments = headers.map((_, i) => {
      const a = String(data.alignments?.[i] || "left").toLowerCase();
      return ALIGNMENTS.has(a) ? a : "left";
    });
    const rows = (data.rows || []).map((r) => {
      const arr = Array.isArray(r) ? r.map((c) => String(c ?? "")) : [];
      while (arr.length < colCount) arr.push("");
      return arr.slice(0, colCount);
    });
    const out = {
      mode: DIFF_MODES.has(data.mode) ? data.mode : "fill",
      headers,
      alignments,
      rows
    };
    if (data.title?.trim()) out.title = data.title.trim();
    if (data.bank) out.bank = true;
    if (data.fuzzy === false) out.fuzzy = false;
    if (data.caseSensitive) out.caseSensitive = true;
    if (data.allowNoError) out.allowNoError = true;
    if (data.requireFix) out.requireFix = true;
    if (data.shuffleBank === false) out.shuffleBank = false;
    const distractors = String(data.distractorsText || "").split(/\r?\n/).map((s) => s.trim()).filter(Boolean);
    if (distractors.length > 0) out.distractors = distractors;
    if (data.placeholder?.trim()) out.placeholder = data.placeholder.trim();
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "relabel") {
    const out = {
      imagePath: String(data.imagePath || "").trim(),
      mode: RELABEL_MODES.has(data.mode) ? data.mode : "bank",
      style: RELABEL_STYLES.has(data.style) ? data.style : "solid"
    };
    if (data.prompt?.trim()) out.prompt = data.prompt.trim();
    if (data.uniformMaskWidth) out.uniformMaskWidth = true;
    if (data.shuffleBank === false) out.shuffleBank = false;
    const useMasks = Boolean(data.useMasksSidecar);
    if (useMasks) {
      if (data.masksPath?.trim()) out.masksPath = data.masksPath.trim();
      const include = String(data.includeText || "")
        .split(/\r?\n/)
        .map((s) => s.trim())
        .filter(Boolean);
      if (include.length > 0) out.include = include;
    } else {
      out.boxes = (data.boxes || []).map((b) => {
        const box = {
          label: String(b.label || ""),
          rect: Array.isArray(b.rect) && b.rect.length === 4 ? b.rect.map((v) => Number(Number(v || 0).toFixed(4))) : [0.15, 0.2, 0.22, 0.12]
        };
        const aliases = String(b.aliasesText || "")
          .split(",")
          .map((a) => a.trim())
          .filter(Boolean);
        if (aliases.length > 0) box.aliases = aliases;
        return box;
      });
    }
    const distractors = String(data.distractorsText || "")
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter(Boolean);
    if (distractors.length > 0) out.distractors = distractors;
    if (data.fuzzy === false) out.fuzzy = false;
    if (data.caseSensitive) out.caseSensitive = true;
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  return {};
}

export function renderInteractiveQuizForm(hostEl, t, state, emit) {
  if (t === "match") {
    const paint = () => {
      hostEl.innerHTML = `
        <label class="field">
          <span>Title / Prompt (optional)</span>
          <input class="input" type="text" id="sf-mat-title" value="${esc(state.title || "")}" placeholder="e.g. Match each receptor to its signaling pathway" />
        </label>
        <div class="row-between mt-8">
          <span class="muted" style="font-size:12px;">Matched Pairs (${state.pairs.length})</span>
          <button type="button" class="btn btn-xs btn-ghost" id="sf-mat-add">+ Add Pair</button>
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;margin-top:6px;">
          ${state.pairs.map((p, idx) => `
            <div class="row gap-6">
              <input class="input input-sm" style="flex:1;" type="text" data-mat-l="${idx}" value="${esc(p.left)}" placeholder="Left term ${idx + 1}" />
              <span class="muted">&harr;</span>
              <input class="input input-sm" style="flex:1;" type="text" data-mat-r="${idx}" value="${esc(p.right)}" placeholder="Right match ${idx + 1}" />
              ${state.pairs.length > 2 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-mat-rm="${idx}">&times;</button>` : ""}
            </div>
          `).join("")}
        </div>
        <label class="field mt-8">
          <span>Distractors (optional, one per line)</span>
          <textarea class="textarea" id="sf-mat-dist" rows="2" placeholder="Extra unmatched right-side options...">${esc(state.distractorsText || "")}</textarea>
        </label>
        <label class="field mt-8">
          <span>Explanation (optional)</span>
          <textarea class="textarea" id="sf-mat-exp" rows="2">${esc(state.explanation || "")}</textarea>
        </label>
      `;
      hostEl.querySelector("#sf-mat-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-mat-dist").oninput = (e) => { state.distractorsText = e.target.value; emit(); };
      hostEl.querySelector("#sf-mat-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-mat-add").onclick = () => {
        state.pairs.push({ left: "", right: "" });
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-mat-l]")) {
        inp.oninput = () => { state.pairs[Number(inp.dataset.matL)].left = inp.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-mat-r]")) {
        inp.oninput = () => { state.pairs[Number(inp.dataset.matR)].right = inp.value; emit(); };
      }
      for (const btn of hostEl.querySelectorAll("[data-mat-rm]")) {
        btn.onclick = () => { state.pairs.splice(Number(btn.dataset.matRm), 1); paint(); emit(); };
      }
    };
    paint();
    return;
  }

  if (t === "classify") {
    const paint = () => {
      hostEl.innerHTML = `
        <label class="field">
          <span>Title / Prompt (optional)</span>
          <input class="input" type="text" id="sf-cls-title" value="${esc(state.title || "")}" placeholder="e.g. Classify each antibiotic by mechanism" />
        </label>
        <div class="row-between mt-8">
          <span class="muted" style="font-size:12px;">Category Buckets (${state.buckets.length})</span>
          <button type="button" class="btn btn-xs btn-ghost" id="sf-cls-add-b">+ Add Bucket</button>
        </div>
        <div class="row gap-6 wrap mt-6">
          ${state.buckets.map((b, bi) => `
            <div class="row gap-4" style="flex:1 1 140px;">
              <input class="input input-sm" style="flex:1;" type="text" data-cls-b="${bi}" value="${esc(b)}" placeholder="Bucket ${bi + 1}" />
              ${state.buckets.length > 2 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-cls-rm-b="${bi}">&times;</button>` : ""}
            </div>
          `).join("")}
        </div>
        <div class="row-between mt-10">
          <span class="muted" style="font-size:12px;">Items to Sort (${state.items.length})</span>
          <button type="button" class="btn btn-xs btn-ghost" id="sf-cls-add-i">+ Add Item</button>
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;margin-top:6px;">
          ${state.items.map((it, ii) => `
            <div class="row gap-6">
              <input class="input input-sm" style="flex:2;" type="text" data-cls-it-t="${ii}" value="${esc(it.text)}" placeholder="Item text" />
              <select class="select select-h30" style="flex:1;" data-cls-it-b="${ii}">
                ${state.buckets.map((b) => `<option value="${esc(b)}" ${it.bucket === b ? "selected" : ""}>${esc(b)}</option>`).join("")}
              </select>
              ${state.items.length > 2 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-cls-rm-i="${ii}">&times;</button>` : ""}
            </div>
          `).join("")}
        </div>
        <label class="field mt-8">
          <span>Explanation (optional)</span>
          <textarea class="textarea" id="sf-cls-exp" rows="2">${esc(state.explanation || "")}</textarea>
        </label>
      `;
      hostEl.querySelector("#sf-cls-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-cls-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-cls-add-b").onclick = () => {
        state.buckets.push(`Category ${state.buckets.length + 1}`);
        paint();
        emit();
      };
      hostEl.querySelector("#sf-cls-add-i").onclick = () => {
        state.items.push({ bucket: state.buckets[0] || "", text: "" });
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-cls-b]")) {
        inp.onchange = () => {
          const bi = Number(inp.dataset.clsB);
          const oldName = state.buckets[bi];
          const newName = inp.value;
          state.buckets[bi] = newName;
          for (const it of state.items) {
            if (it.bucket === oldName) it.bucket = newName;
          }
          paint();
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-cls-rm-b]")) {
        btn.onclick = () => {
          state.buckets.splice(Number(btn.dataset.clsRmB), 1);
          paint();
          emit();
        };
      }
      for (const inp of hostEl.querySelectorAll("[data-cls-it-t]")) {
        inp.oninput = () => { state.items[Number(inp.dataset.clsItT)].text = inp.value; emit(); };
      }
      for (const sel of hostEl.querySelectorAll("[data-cls-it-b]")) {
        sel.onchange = () => { state.items[Number(sel.dataset.clsItB)].bucket = sel.value; emit(); };
      }
      for (const btn of hostEl.querySelectorAll("[data-cls-rm-i]")) {
        btn.onclick = () => { state.items.splice(Number(btn.dataset.clsRmI), 1); paint(); emit(); };
      }
    };
    paint();
    return;
  }

  if (t === "mechanism") {
    const paint = () => {
      hostEl.innerHTML = `
        <label class="field">
          <span>Title / Prompt (optional)</span>
          <input class="input" type="text" id="sf-mec-title" value="${esc(state.title || "")}" placeholder="e.g. Order the RAAS activation cascade" />
        </label>
        <div class="row-between mt-8">
          <span class="muted" style="font-size:12px;">Sequence Steps (same Order # = parallel branch)</span>
          <button type="button" class="btn btn-xs btn-ghost" id="sf-mec-add">+ Add Step</button>
        </div>
        <div style="display:flex;flex-direction:column;gap:6px;margin-top:6px;">
          ${state.steps.map((st, idx) => `
            <div class="row gap-6 wrap">
              <input class="input input-sm" style="width:54px;text-align:center;" type="number" min="1" data-mec-grp="${idx}" value="${st.orderGroup}" ${st.isDistractor ? "disabled" : ""} title="Order group number" />
              <input class="input input-sm" style="flex:1 1 180px;" type="text" data-mec-txt="${idx}" value="${esc(st.text)}" placeholder="Step description" />
              <label class="check-label" style="font-size:11.5px;"><input type="checkbox" data-mec-dist="${idx}" ${st.isDistractor ? "checked" : ""} /> Distractor</label>
              ${state.steps.length > 2 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-mec-rm="${idx}">&times;</button>` : ""}
            </div>
          `).join("")}
        </div>
        <label class="field mt-8">
          <span>Explanation (optional)</span>
          <textarea class="textarea" id="sf-mec-exp" rows="2">${esc(state.explanation || "")}</textarea>
        </label>
      `;
      hostEl.querySelector("#sf-mec-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-mec-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-mec-add").onclick = () => {
        state.steps.push({ orderGroup: state.steps.length + 1, text: "", isDistractor: false });
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-mec-grp]")) {
        inp.oninput = () => { state.steps[Number(inp.dataset.mecGrp)].orderGroup = Math.max(1, parseInt(inp.value, 10) || 1); emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-mec-txt]")) {
        inp.oninput = () => { state.steps[Number(inp.dataset.mecTxt)].text = inp.value; emit(); };
      }
      for (const cb of hostEl.querySelectorAll("[data-mec-dist]")) {
        cb.onchange = () => {
          state.steps[Number(cb.dataset.mecDist)].isDistractor = cb.checked;
          paint();
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-mec-rm]")) {
        btn.onclick = () => { state.steps.splice(Number(btn.dataset.mecRm), 1); paint(); emit(); };
      }
    };
    paint();
    return;
  }

  if (t === "diff") {
    const paint = () => {
      const cols = state.headers.length;
      const modeHint = state.mode === "spot-wrong"
        ? "Mark wrong cells with ~~wrong~~ -> fix"
        : state.mode === "rearrange"
          ? "Cells in row columns 2+ will be shuffled for the learner"
          : "Wrap target blanks with {{answer}} or {{a | b}}";
      hostEl.innerHTML = `
        <div class="form-grid">
          <label class="field">
            <span>Title (optional)</span>
            <input class="input" type="text" id="sf-dif-title" value="${esc(state.title || "")}" placeholder="e.g. Compare Type 1 vs Type 2 Diabetes" />
          </label>
          <label class="field">
            <span>Mode</span>
            <select class="select select-h30 full-width" id="sf-dif-mode">
              <option value="fill" ${state.mode === "fill" ? "selected" : ""}>Fill Blanks</option>
              <option value="spot-wrong" ${state.mode === "spot-wrong" ? "selected" : ""}>Spot Wrong Cell</option>
              <option value="rearrange" ${state.mode === "rearrange" ? "selected" : ""}>Rearrange Cells</option>
            </select>
          </label>
        </div>
        <div class="row-between wrap gap-8 mt-6">
          <div class="row gap-10 wrap" style="font-size:12px;">
            <label class="check-label"><input type="checkbox" id="sf-dif-bank" ${state.bank ? "checked" : ""} /> Word Bank</label>
            <label class="check-label"><input type="checkbox" id="sf-dif-fuzzy" ${state.fuzzy !== false ? "checked" : ""} /> Fuzzy</label>
            <label class="check-label"><input type="checkbox" id="sf-dif-cs" ${state.caseSensitive ? "checked" : ""} /> Case-sensitive</label>
            <label class="check-label"><input type="checkbox" id="sf-dif-noerr" ${state.allowNoError ? "checked" : ""} /> Allow No-Error</label>
          </div>
          <div class="row gap-6">
            <button type="button" class="btn btn-xs btn-ghost" id="sf-dif-add-col">+ Col</button>
            <button type="button" class="btn btn-xs btn-ghost" id="sf-dif-add-row">+ Row</button>
          </div>
        </div>
        <div class="muted mt-4" style="font-size:11.5px;">${esc(modeHint)}</div>
        <div style="overflow-x:auto;margin-top:6px;">
          <table style="width:100%;border-collapse:collapse;font-size:12px;">
            <thead>
              <tr>
                ${state.headers.map((h, ci) => `
                  <th style="padding:4px;border:1px solid var(--border);vertical-align:top;">
                    <div class="row gap-4">
                      <input class="input input-sm" style="flex:1 1 80px;" type="text" data-dif-h="${ci}" value="${esc(h)}" />
                      ${cols > 2 ? `<button type="button" class="btn btn-xs btn-ghost" data-dif-rm-col="${ci}">&times;</button>` : ""}
                    </div>
                    <select class="select select-h30 full-width mt-4" style="height:24px;font-size:11px;" data-dif-align="${ci}">
                      <option value="left" ${(state.alignments?.[ci] || "left") === "left" ? "selected" : ""}>Left</option>
                      <option value="center" ${state.alignments?.[ci] === "center" ? "selected" : ""}>Center</option>
                      <option value="right" ${state.alignments?.[ci] === "right" ? "selected" : ""}>Right</option>
                    </select>
                  </th>
                `).join("")}
                <th style="width:28px;"></th>
              </tr>
            </thead>
            <tbody>
              ${state.rows.map((r, ri) => `
                <tr>
                  ${r.map((cell, ci) => `
                    <td style="padding:4px;border:1px solid var(--border);">
                      <input class="input input-sm full-width" type="text" data-dif-cell="${ri}:${ci}" value="${esc(cell)}" />
                    </td>
                  `).join("")}
                  <td style="padding:4px;text-align:center;">
                    ${state.rows.length > 1 ? `<button type="button" class="btn btn-xs btn-ghost" data-dif-rm-row="${ri}">&times;</button>` : ""}
                  </td>
                </tr>
              `).join("")}
            </tbody>
          </table>
        </div>
        <label class="field mt-8">
          <span>Blank Input Placeholder (optional)</span>
          <input class="input input-sm" type="text" id="sf-dif-placeholder" value="${esc(state.placeholder || "")}" placeholder="e.g. Type value..." />
        </label>
        <label class="field mt-8">
          <span>Explanation (optional)</span>
          <textarea class="textarea" id="sf-dif-exp" rows="2">${esc(state.explanation || "")}</textarea>
        </label>
      `;
      hostEl.querySelector("#sf-dif-title").oninput = (e) => { state.title = e.target.value; emit(); };
      hostEl.querySelector("#sf-dif-mode").onchange = (e) => { state.mode = e.target.value; paint(); emit(); };
      hostEl.querySelector("#sf-dif-bank").onchange = (e) => { state.bank = e.target.checked; emit(); };
      hostEl.querySelector("#sf-dif-fuzzy").onchange = (e) => { state.fuzzy = e.target.checked; emit(); };
      hostEl.querySelector("#sf-dif-cs").onchange = (e) => { state.caseSensitive = e.target.checked; emit(); };
      hostEl.querySelector("#sf-dif-noerr").onchange = (e) => { state.allowNoError = e.target.checked; emit(); };
      hostEl.querySelector("#sf-dif-placeholder").oninput = (e) => { state.placeholder = e.target.value; emit(); };
      hostEl.querySelector("#sf-dif-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-dif-add-col").onclick = () => {
        state.headers.push(`Entity ${state.headers.length}`);
        if (!Array.isArray(state.alignments)) state.alignments = state.headers.map(() => "left");
        else state.alignments.push("left");
        for (const r of state.rows) r.push("");
        paint();
        emit();
      };
      hostEl.querySelector("#sf-dif-add-row").onclick = () => {
        state.rows.push(state.headers.map(() => ""));
        paint();
        emit();
      };
      for (const inp of hostEl.querySelectorAll("[data-dif-h]")) {
        inp.oninput = () => { state.headers[Number(inp.dataset.difH)] = inp.value; emit(); };
      }
      for (const sel of hostEl.querySelectorAll("[data-dif-align]")) {
        sel.onchange = () => {
          if (!Array.isArray(state.alignments)) state.alignments = state.headers.map(() => "left");
          state.alignments[Number(sel.dataset.difAlign)] = sel.value;
          emit();
        };
      }
      for (const inp of hostEl.querySelectorAll("[data-dif-cell]")) {
        inp.oninput = () => {
          const [ri, ci] = inp.dataset.difCell.split(":").map(Number);
          state.rows[ri][ci] = inp.value;
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-dif-rm-col]")) {
        btn.onclick = () => {
          const ci = Number(btn.dataset.difRmCol);
          state.headers.splice(ci, 1);
          if (Array.isArray(state.alignments)) state.alignments.splice(ci, 1);
          for (const r of state.rows) r.splice(ci, 1);
          paint();
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-dif-rm-row]")) {
        btn.onclick = () => { state.rows.splice(Number(btn.dataset.difRmRow), 1); paint(); emit(); };
      }
    };
    paint();
    return;
  }

  if (t === "relabel") {
    const paint = () => {
      const useMasks = Boolean(state.useMasksSidecar);
      hostEl.innerHTML = `
        <div class="form-grid">
          <label class="field">
            <span>Image Path</span>
            <input class="input" type="text" id="sf-rel-img" value="${esc(state.imagePath || "")}" placeholder="assets/diagram.png" />
          </label>
          <label class="field">
            <span>Prompt (optional)</span>
            <input class="input" type="text" id="sf-rel-prompt" value="${esc(state.prompt || "")}" placeholder="Identify the labeled structures." />
          </label>
          <label class="field">
            <span>Mode</span>
            <select class="select select-h30 full-width" id="sf-rel-mode">
              <option value="bank" ${state.mode === "bank" ? "selected" : ""}>Word Bank</option>
              <option value="recall" ${state.mode === "recall" ? "selected" : ""}>Typed Recall</option>
              <option value="reveal" ${state.mode === "reveal" ? "selected" : ""}>Tap to Reveal</option>
            </select>
          </label>
          <label class="field">
            <span>Mask Style</span>
            <select class="select select-h30 full-width" id="sf-rel-style">
              <option value="solid" ${state.style === "solid" ? "selected" : ""}>Solid</option>
              <option value="blur" ${state.style === "blur" ? "selected" : ""}>Blur</option>
              <option value="pixelate" ${state.style === "pixelate" ? "selected" : ""}>Pixelate</option>
              <option value="whiteout" ${state.style === "whiteout" ? "selected" : ""}>Whiteout</option>
            </select>
          </label>
          <label class="field">
            <span>Label Boxes Source</span>
            <select class="select select-h30 full-width" id="sf-rel-src-mode">
              <option value="inline" ${!useMasks ? "selected" : ""}>Inline Label Boxes</option>
              <option value="masks" ${useMasks ? "selected" : ""}>Sidecar .meta.json (masksPath)</option>
            </select>
          </label>
          ${useMasks ? `
            <label class="field">
              <span>Masks Sidecar Path (.meta.json)</span>
              <input class="input" type="text" id="sf-rel-masks" value="${esc(state.masksPath || "")}" placeholder="assets/diagram.meta.json" />
            </label>
          ` : ""}
        </div>
        <div class="row gap-12 wrap mt-6" style="font-size:12px;">
          <label class="check-label"><input type="checkbox" id="sf-rel-fuzzy" ${state.fuzzy !== false ? "checked" : ""} /> Fuzzy matching</label>
          <label class="check-label"><input type="checkbox" id="sf-rel-cs" ${state.caseSensitive ? "checked" : ""} /> Case-sensitive</label>
        </div>
        ${useMasks ? `
          <label class="field mt-8">
            <span>Include Filter Labels (optional, one per line; blank = all sidecar masks)</span>
            <textarea class="textarea" id="sf-rel-include" rows="3" placeholder="Glomerulus&#10;Proximal tubule">${esc(state.includeText || "")}</textarea>
          </label>
        ` : `
          <div class="row-between mt-8">
            <span class="muted" style="font-size:12px;">Label Boxes (${state.boxes.length}) &middot; Tip: use "Extract from PDF" above for visual mask drawing</span>
            <button type="button" class="btn btn-xs btn-ghost" id="sf-rel-add">+ Add Box</button>
          </div>
          <div style="display:flex;flex-direction:column;gap:6px;margin-top:6px;">
            ${state.boxes.map((b, idx) => `
              <div class="card" style="padding:8px 10px;display:flex;flex-direction:column;gap:5px;">
                <div class="row gap-6">
                  <input class="input input-sm" style="flex:1;" type="text" data-rel-lbl="${idx}" value="${esc(b.label)}" placeholder="Correct label" />
                  <input class="input input-sm" style="flex:1;" type="text" data-rel-ali="${idx}" value="${esc(b.aliasesText)}" placeholder="Aliases (comma-separated)" />
                  ${state.boxes.length > 1 ? `<button type="button" class="btn btn-xs btn-danger-ghost" data-rel-rm="${idx}">&times;</button>` : ""}
                </div>
                <div class="row gap-6">
                  ${["x", "y", "w", "h"].map((axis, ai) => `
                    <label class="row gap-4 muted" style="font-size:11px;flex:1;">
                      <span>${axis}</span>
                      <input class="input input-sm" style="width:100%;" type="number" step="0.01" min="0" max="1" data-rel-rect="${idx}:${ai}" value="${b.rect?.[ai] ?? 0}" />
                    </label>
                  `).join("")}
                </div>
              </div>
            `).join("")}
          </div>
        `}
        <label class="field mt-8">
          <span>Distractor Labels (optional, one per line)</span>
          <textarea class="textarea" id="sf-rel-dist" rows="2">${esc(state.distractorsText || "")}</textarea>
        </label>
        <label class="field mt-8">
          <span>Explanation (optional)</span>
          <textarea class="textarea" id="sf-rel-exp" rows="2">${esc(state.explanation || "")}</textarea>
        </label>
      `;
      hostEl.querySelector("#sf-rel-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
      hostEl.querySelector("#sf-rel-prompt").oninput = (e) => { state.prompt = e.target.value; emit(); };
      hostEl.querySelector("#sf-rel-mode").onchange = (e) => { state.mode = e.target.value; emit(); };
      hostEl.querySelector("#sf-rel-style").onchange = (e) => { state.style = e.target.value; emit(); };
      hostEl.querySelector("#sf-rel-src-mode").onchange = (e) => {
        state.useMasksSidecar = e.target.value === "masks";
        paint();
        emit();
      };
      const masksInp = hostEl.querySelector("#sf-rel-masks");
      if (masksInp) masksInp.oninput = (e) => { state.masksPath = e.target.value; emit(); };
      const incTa = hostEl.querySelector("#sf-rel-include");
      if (incTa) incTa.oninput = (e) => { state.includeText = e.target.value; emit(); };
      hostEl.querySelector("#sf-rel-fuzzy").onchange = (e) => { state.fuzzy = e.target.checked; emit(); };
      hostEl.querySelector("#sf-rel-cs").onchange = (e) => { state.caseSensitive = e.target.checked; emit(); };
      hostEl.querySelector("#sf-rel-dist").oninput = (e) => { state.distractorsText = e.target.value; emit(); };
      hostEl.querySelector("#sf-rel-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      const addBtn = hostEl.querySelector("#sf-rel-add");
      if (addBtn) {
        addBtn.onclick = () => {
          state.boxes.push({ label: `Label ${state.boxes.length + 1}`, aliasesText: "", rect: [0.15, 0.2, 0.22, 0.12] });
          paint();
          emit();
        };
      }
      for (const inp of hostEl.querySelectorAll("[data-rel-lbl]")) {
        inp.oninput = () => { state.boxes[Number(inp.dataset.relLbl)].label = inp.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-rel-ali]")) {
        inp.oninput = () => { state.boxes[Number(inp.dataset.relAli)].aliasesText = inp.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-rel-rect]")) {
        inp.oninput = () => {
          const [idx, ai] = inp.dataset.relRect.split(":").map(Number);
          state.boxes[idx].rect[ai] = Number(inp.value) || 0;
          emit();
        };
      }
      for (const btn of hostEl.querySelectorAll("[data-rel-rm]")) {
        btn.onclick = () => { state.boxes.splice(Number(btn.dataset.relRm), 1); paint(); emit(); };
      }
    };
    paint();
    return;
  }
}
