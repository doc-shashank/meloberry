import { esc } from "../rpc.js";

const FORM_TOPICS = new Set(["callout", "flashcard", "mcq", "numeric", "assertion-reason", "fill-blank"]);

export function supportsGuidedForm(topic) {
  return FORM_TOPICS.has(String(topic || "").toLowerCase());
}

function stripOuterDirective(raw, expectedKind) {
  const text = String(raw || "").trim();
  if (!text) return { inner: "", headerArgs: "" };
  const lines = text.split(/\r?\n/);
  const first = lines[0].trim();
  const last = lines[lines.length - 1].trim();
  const re = new RegExp(`^:::${expectedKind}\\b(.*)$`, "i");
  const m = first.match(re);
  if (m && last === ":::") {
    return {
      inner: lines.slice(1, -1).join("\n"),
      headerArgs: (m[1] || "").trim()
    };
  }
  return { inner: text, headerArgs: "" };
}

function parseSimpleYamlAndBody(inner) {
  const lines = String(inner || "").split(/\r?\n/);
  const meta = {};
  let bodyStart = 0;
  let inFront = false;
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    if (i === 0 && line.trim() === "---") {
      inFront = true;
      continue;
    }
    if (inFront) {
      if (line.trim() === "---") {
        bodyStart = i + 1;
        break;
      }
      const m = line.match(/^([a-zA-Z0-9_-]+)\s*:\s*(.*)$/);
      if (m) meta[m[1].toLowerCase()] = m[2].trim().replace(/^["']|["']$/g, "");
      bodyStart = i + 1;
      continue;
    }
    const m = line.match(/^([a-zA-Z0-9_-]+)\s*:\s*(.*)$/);
    if (m && !line.startsWith("-") && !line.startsWith("#")) {
      meta[m[1].toLowerCase()] = m[2].trim().replace(/^["']|["']$/g, "");
      bodyStart = i + 1;
    } else if (!line.trim() && Object.keys(meta).length > 0) {
      bodyStart = i + 1;
      break;
    } else {
      break;
    }
  }
  return { meta, body: lines.slice(bodyStart).join("\n").trim() };
}

function quoteYaml(val) {
  const s = String(val ?? "").trim();
  if (!s) return '""';
  if (/[:#"\n']/.test(s)) return JSON.stringify(s);
  return s;
}

export function parseSpecToForm(topic, rawText, subtype = "") {
  const t = String(topic || "").toLowerCase();
  const raw = String(rawText || "").trim();

  if (t === "callout") {
    const { inner, headerArgs } = stripOuterDirective(raw, "callout");
    const { meta, body } = parseSimpleYamlAndBody(inner);
    const variant = (meta.variant || meta.type || headerArgs || subtype || "pearl").toLowerCase();
    return {
      ok: true,
      data: {
        variant: ["pearl", "clinical", "warning"].includes(variant) ? variant : "pearl",
        title: meta.title || "",
        body: body || (Object.keys(meta).length === 0 ? inner.trim() : "")
      }
    };
  }

  if (t === "flashcard") {
    const { inner } = stripOuterDirective(raw, "flashcard");
    if (!inner) return { ok: true, data: { front: "", back: "" } };
    const sepMatch = inner.match(/\r?\n---\r?\n/);
    if (sepMatch) {
      const parts = inner.split(/\r?\n---\r?\n/);
      return { ok: true, data: { front: parts[0].trim(), back: parts.slice(1).join("\n---\n").trim() } };
    }
    const frontM = inner.match(/^\s*front\s*:\s*(.+)$/im);
    const backM = inner.match(/^\s*back\s*:\s*(.+)$/im);
    if (frontM || backM) {
      return { ok: true, data: { front: (frontM?.[1] || "").trim(), back: (backM?.[1] || "").trim() } };
    }
    return { ok: false };
  }

  if (t === "mcq") {
    const { inner } = stripOuterDirective(raw, "mcq");
    if (!inner) {
      return {
        ok: true,
        data: {
          prompt: "",
          options: [
            { text: "", correct: true },
            { text: "", correct: false },
            { text: "", correct: false },
            { text: "", correct: false }
          ],
          explanation: ""
        }
      };
    }
    const lines = inner.split(/\r?\n/);
    const promptLines = [];
    const options = [];
    const expLines = [];
    let section = "prompt";
    for (const line of lines) {
      const optM = line.match(/^\s*-\s*\[([ xX])\]\s*(.*)$/);
      if (optM) {
        section = "options";
        options.push({ correct: optM[1].toLowerCase() === "x", text: optM[2].trim() });
        continue;
      }
      if (/^\s*explanation\s*:/i.test(line)) {
        section = "explanation";
        const rest = line.replace(/^\s*explanation\s*:\s*/i, "").trim();
        if (rest) expLines.push(rest);
        continue;
      }
      if (section === "prompt") {
        if (/^\s*(prompt|question)\s*:/i.test(line)) {
          promptLines.push(line.replace(/^\s*(prompt|question)\s*:\s*/i, "").trim());
        } else {
          promptLines.push(line);
        }
      } else if (section === "explanation") {
        expLines.push(line);
      } else if (section === "options" && line.trim()) {
        // Unrecognized trailing line after options — fall back to Source mode
        return { ok: false };
      }
    }
    if (options.length === 0) return { ok: false };
    return {
      ok: true,
      data: {
        prompt: promptLines.join("\n").trim(),
        options,
        explanation: expLines.join("\n").trim()
      }
    };
  }

  if (t === "numeric") {
    const { inner } = stripOuterDirective(raw, "numeric");
    if (!inner) return { ok: true, data: { prompt: "", answer: "", tolerance: "", unit: "", explanation: "" } };
    const { meta, body } = parseSimpleYamlAndBody(inner);
    if (!meta.answer && !meta.prompt && !body) return { ok: false };
    return {
      ok: true,
      data: {
        prompt: meta.prompt || body || "",
        answer: meta.answer || "",
        tolerance: meta.tolerance || "",
        unit: meta.unit || "",
        explanation: meta.explanation || ""
      }
    };
  }

  if (t === "assertion-reason") {
    const { inner } = stripOuterDirective(raw, "assertion-reason");
    if (!inner) return { ok: true, data: { assertion: "", reason: "", correct: "A", explanation: "" } };
    const { meta } = parseSimpleYamlAndBody(inner);
    if (!meta.assertion && !meta.reason) return { ok: false };
    return {
      ok: true,
      data: {
        assertion: meta.assertion || "",
        reason: meta.reason || "",
        correct: (meta.correct || meta.answer || "A").toUpperCase(),
        explanation: meta.explanation || ""
      }
    };
  }

  if (t === "fill-blank") {
    const { inner } = stripOuterDirective(raw, "fill-blank");
    if (!inner) return { ok: true, data: { prompt: "", explanation: "" } };
    const expIdx = inner.search(/^\s*explanation\s*:/im);
    if (expIdx >= 0) {
      const prompt = inner.slice(0, expIdx).trim();
      const explanation = inner.slice(expIdx).replace(/^\s*explanation\s*:\s*/i, "").trim();
      return { ok: true, data: { prompt, explanation } };
    }
    return { ok: true, data: { prompt: inner.trim(), explanation: "" } };
  }

  return { ok: false };
}

export function serializeFormToSpec(topic, data) {
  const t = String(topic || "").toLowerCase();
  if (t === "callout") {
    const lines = [`:::callout ${data.variant || "pearl"}`];
    if (data.title?.trim()) lines.push(`title: ${quoteYaml(data.title)}`);
    lines.push("");
    lines.push((data.body || "").trim());
    lines.push(":::");
    return lines.join("\n");
  }
  if (t === "flashcard") {
    return `:::flashcard\n${(data.front || "").trim()}\n---\n${(data.back || "").trim()}\n:::`;
  }
  if (t === "mcq") {
    const lines = [":::mcq", (data.prompt || "").trim(), ""];
    for (const opt of data.options || []) {
      lines.push(`- [${opt.correct ? "x" : " "}] ${(opt.text || "").trim()}`);
    }
    if (data.explanation?.trim()) {
      lines.push("", `explanation: ${data.explanation.trim()}`);
    }
    lines.push(":::");
    return lines.join("\n");
  }
  if (t === "numeric") {
    const lines = [":::numeric"];
    if (data.prompt?.trim()) lines.push(`prompt: ${quoteYaml(data.prompt)}`);
    if (data.answer !== undefined && String(data.answer).trim()) lines.push(`answer: ${String(data.answer).trim()}`);
    if (data.tolerance !== undefined && String(data.tolerance).trim()) lines.push(`tolerance: ${String(data.tolerance).trim()}`);
    if (data.unit?.trim()) lines.push(`unit: ${quoteYaml(data.unit)}`);
    if (data.explanation?.trim()) lines.push(`explanation: ${quoteYaml(data.explanation)}`);
    lines.push(":::");
    return lines.join("\n");
  }
  if (t === "assertion-reason") {
    const lines = [":::assertion-reason"];
    lines.push(`assertion: ${quoteYaml(data.assertion)}`);
    lines.push(`reason: ${quoteYaml(data.reason)}`);
    lines.push(`correct: ${data.correct || "A"}`);
    if (data.explanation?.trim()) lines.push(`explanation: ${quoteYaml(data.explanation)}`);
    lines.push(":::");
    return lines.join("\n");
  }
  if (t === "fill-blank") {
    const lines = [":::fill-blank", (data.prompt || "").trim()];
    if (data.explanation?.trim()) lines.push("", `explanation: ${data.explanation.trim()}`);
    lines.push(":::");
    return lines.join("\n");
  }
  return "";
}

export function renderSpecGuidedForm(hostEl, topic, data, onChange) {
  const t = String(topic || "").toLowerCase();
  const state = structuredClone(data);

  const emit = () => onChange?.(serializeFormToSpec(t, state));

  if (t === "callout") {
    hostEl.innerHTML = `
      <div class="form-grid">
        <label class="field">
          <span>Variant</span>
          <select class="select select-h30 full-width" id="sf-callout-variant">
            <option value="pearl" ${state.variant === "pearl" ? "selected" : ""}>Pearl</option>
            <option value="clinical" ${state.variant === "clinical" ? "selected" : ""}>Clinical</option>
            <option value="warning" ${state.variant === "warning" ? "selected" : ""}>Warning</option>
          </select>
        </label>
        <label class="field">
          <span>Title (optional)</span>
          <input class="input" type="text" id="sf-callout-title" value="${esc(state.title || "")}" placeholder="e.g. Clinical Pearl" />
        </label>
      </div>
      <label class="field mt-8">
        <span>Callout Body (Markdown &amp; KaTeX supported)</span>
        <textarea class="textarea" id="sf-callout-body" rows="5" placeholder="Write key insight...">${esc(state.body || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-callout-variant").onchange = (e) => { state.variant = e.target.value; emit(); };
    hostEl.querySelector("#sf-callout-title").oninput = (e) => { state.title = e.target.value; emit(); };
    hostEl.querySelector("#sf-callout-body").oninput = (e) => { state.body = e.target.value; emit(); };
    return;
  }

  if (t === "flashcard") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Front (Prompt)</span>
        <textarea class="textarea" id="sf-fc-front" rows="3" placeholder="Question or term...">${esc(state.front || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Back (Answer)</span>
        <textarea class="textarea" id="sf-fc-back" rows="4" placeholder="Answer or explanation...">${esc(state.back || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-fc-front").oninput = (e) => { state.front = e.target.value; emit(); };
    hostEl.querySelector("#sf-fc-back").oninput = (e) => { state.back = e.target.value; emit(); };
    return;
  }

  if (t === "mcq") {
    const paintMcq = () => {
      hostEl.innerHTML = `
        <label class="field">
          <span>Question Stem</span>
          <textarea class="textarea" id="sf-mcq-prompt" rows="3" placeholder="Enter question prompt...">${esc(state.prompt || "")}</textarea>
        </label>
        <div class="field mt-8">
          <div class="row-between">
            <span>Options (check correct answer)</span>
            <button type="button" class="btn btn-xs btn-ghost" id="sf-mcq-add-opt">+ Add Option</button>
          </div>
          <div class="spec-form-opt-list">
            ${(state.options || []).map((opt, idx) => `
              <div class="row gap-6">
                <input type="checkbox" data-sf-opt-correct="${idx}" ${opt.correct ? "checked" : ""} title="Mark correct" />
                <input class="input input-sm" style="flex:1 1 auto;" type="text" data-sf-opt-text="${idx}" value="${esc(opt.text || "")}" placeholder="Option ${idx + 1}" />
                ${state.options.length > 2 ? `<button type="button" class="btn btn-xs btn-ghost" data-sf-opt-rm="${idx}" title="Remove">&times;</button>` : ""}
              </div>
            `).join("")}
          </div>
        </div>
        <label class="field mt-8">
          <span>Explanation (optional)</span>
          <textarea class="textarea" id="sf-mcq-exp" rows="2" placeholder="Why is the answer correct?">${esc(state.explanation || "")}</textarea>
        </label>
      `;
      hostEl.querySelector("#sf-mcq-prompt").oninput = (e) => { state.prompt = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-add-opt").onclick = () => {
        state.options.push({ text: "", correct: false });
        paintMcq();
        emit();
      };
      for (const cb of hostEl.querySelectorAll("[data-sf-opt-correct]")) {
        cb.onchange = () => { state.options[Number(cb.dataset.sfOptCorrect)].correct = cb.checked; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-sf-opt-text]")) {
        inp.oninput = () => { state.options[Number(inp.dataset.sfOptText)].text = inp.value; emit(); };
      }
      for (const rm of hostEl.querySelectorAll("[data-sf-opt-rm]")) {
        rm.onclick = () => {
          state.options.splice(Number(rm.dataset.sfOptRm), 1);
          paintMcq();
          emit();
        };
      }
    };
    paintMcq();
    return;
  }

  if (t === "numeric") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Question Prompt</span>
        <textarea class="textarea" id="sf-num-prompt" rows="3" placeholder="Calculate the value...">${esc(state.prompt || "")}</textarea>
      </label>
      <div class="form-grid mt-8">
        <label class="field">
          <span>Answer</span>
          <input class="input" type="text" id="sf-num-ans" value="${esc(state.answer || "")}" placeholder="e.g. 120" />
        </label>
        <label class="field">
          <span>Tolerance (± optional)</span>
          <input class="input" type="text" id="sf-num-tol" value="${esc(state.tolerance || "")}" placeholder="e.g. 2" />
        </label>
        <label class="field">
          <span>Unit (optional)</span>
          <input class="input" type="text" id="sf-num-unit" value="${esc(state.unit || "")}" placeholder="e.g. mmHg" />
        </label>
      </div>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-num-exp" rows="2" placeholder="Formula or derivation...">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-num-prompt").oninput = (e) => { state.prompt = e.target.value; emit(); };
    hostEl.querySelector("#sf-num-ans").oninput = (e) => { state.answer = e.target.value; emit(); };
    hostEl.querySelector("#sf-num-tol").oninput = (e) => { state.tolerance = e.target.value; emit(); };
    hostEl.querySelector("#sf-num-unit").oninput = (e) => { state.unit = e.target.value; emit(); };
    hostEl.querySelector("#sf-num-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
    return;
  }

  if (t === "assertion-reason") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Assertion (A)</span>
        <textarea class="textarea" id="sf-ar-a" rows="2" placeholder="Statement A...">${esc(state.assertion || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Reason (R)</span>
        <textarea class="textarea" id="sf-ar-r" rows="2" placeholder="Statement R...">${esc(state.reason || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Correct Choice</span>
        <select class="select select-h30 full-width" id="sf-ar-correct">
          <option value="A" ${state.correct === "A" ? "selected" : ""}>A — Both true, R explains A</option>
          <option value="B" ${state.correct === "B" ? "selected" : ""}>B — Both true, R does not explain A</option>
          <option value="C" ${state.correct === "C" ? "selected" : ""}>C — A is true, R is false</option>
          <option value="D" ${state.correct === "D" ? "selected" : ""}>D — A is false, R is true</option>
          <option value="E" ${state.correct === "E" ? "selected" : ""}>E — Both false</option>
        </select>
      </label>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-ar-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-ar-a").oninput = (e) => { state.assertion = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-r").oninput = (e) => { state.reason = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-correct").onchange = (e) => { state.correct = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
    return;
  }

  if (t === "fill-blank") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Prompt (wrap blanks in <code>[[answer]]</code> or <code>[[ans1|ans2]]</code>)</span>
        <textarea class="textarea" id="sf-fb-prompt" rows="4" placeholder="The [[mitral]] valve separates the left atrium and left ventricle.">${esc(state.prompt || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-fb-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-fb-prompt").oninput = (e) => { state.prompt = e.target.value; emit(); };
    hostEl.querySelector("#sf-fb-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
  }
}
