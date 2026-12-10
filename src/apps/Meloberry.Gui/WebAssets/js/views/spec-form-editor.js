import { esc } from "../rpc.js";

const FORM_TOPICS = new Set(["callout", "flashcard", "mcq", "numeric", "assertion-reason", "fill-blank"]);
const CALLOUT_TONES = new Set(["pearl", "clinical", "warning"]);
const AR_ANSWERS = new Set(["both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"]);

export function supportsGuidedForm(topic) {
  return FORM_TOPICS.has(String(topic || "").toLowerCase());
}

function escapeAttr(val) {
  return `"${String(val ?? "").replaceAll("\\", "\\\\").replaceAll('"', '\\"')}"`;
}

function unescapeQuoted(val, quoteChar) {
  return val
    .replaceAll(`\\${quoteChar}`, quoteChar)
    .replaceAll("\\\\", "\\");
}

function parseAttrsBlock(rawAttrs) {
  const attrs = {};
  const re = /([a-zA-Z_][a-zA-Z0-9_-]*)\s*=\s*(?:"((?:\\.|[^"\\])*)"|'((?:\\.|[^'\\])*)'|([^\s}"']+))/g;
  let cursor = 0;
  let m;
  while ((m = re.exec(rawAttrs)) !== null) {
    if (rawAttrs.slice(cursor, m.index).trim()) return null;
    cursor = m.index + m[0].length;
    const key = m[1].toLowerCase();
    if (Object.hasOwn(attrs, key)) return null;
    attrs[key] = m[2] !== undefined
      ? unescapeQuoted(m[2], '"')
      : (m[3] !== undefined ? unescapeQuoted(m[3], "'") : m[4]);
  }
  if (rawAttrs.slice(cursor).trim()) return null;
  return attrs;
}

function parseOuterDirective(raw, allowedNames) {
  const text = String(raw || "").trim();
  if (!text) return { ok: true, empty: true, name: allowedNames[0], attrs: {}, mainBody: "", subSections: {} };

  const lines = text.replaceAll("\r\n", "\n").split("\n");
  const first = lines[0].trim();
  const last = lines[lines.length - 1].trim();
  if (lines.length < 2 || last !== ":::") return { ok: false };

  const openMatch = first.match(/^:::\s*([a-zA-Z_][a-zA-Z0-9_-]*)(.*)$/);
  if (!openMatch) return { ok: false };

  const name = openMatch[1].toLowerCase();
  if (!allowedNames.includes(name)) return { ok: false };

  const rest = openMatch[2].trim();
  let attrs = {};
  let positional = "";
  if (rest) {
    if (rest.startsWith("{")) {
      if (!rest.endsWith("}")) return { ok: false };
      const parsedAttrs = parseAttrsBlock(rest.slice(1, -1));
      if (!parsedAttrs) return { ok: false };
      attrs = parsedAttrs;
    } else if (!openMatch[2].startsWith(" ") && !openMatch[2].startsWith("\t")) {
      return { ok: false };
    } else if (rest.includes("{") || rest.includes("}")) {
      return { ok: false };
    } else {
      positional = rest.replace(/^["']|["']$/g, "");
    }
  }

  const innerLines = lines.slice(1, -1);
  const mainLines = [];
  const subSections = {};
  let activeSub = null;
  let inCodeFence = false;

  for (const line of innerLines) {
    const trimmed = line.trim();
    if (trimmed.startsWith("```")) {
      inCodeFence = !inCodeFence;
    }
    if (!inCodeFence) {
      if (trimmed === ":::") return { ok: false };
      const subMatch = trimmed.match(/^:::\s*([a-zA-Z_][a-zA-Z0-9_-]*)\s*$/);
      if (subMatch) {
        const subName = subMatch[1].toLowerCase();
        if (Object.hasOwn(subSections, subName)) return { ok: false };
        activeSub = [];
        subSections[subName] = activeSub;
        continue;
      }
    }
    if (activeSub) activeSub.push(line);
    else mainLines.push(line);
  }

  const normalizedSubs = {};
  for (const [k, v] of Object.entries(subSections)) {
    normalizedSubs[k] = v.join("\n").trim();
  }

  return {
    ok: true,
    empty: false,
    name,
    attrs,
    positional,
    mainBody: mainLines.join("\n").trim(),
    subSections: normalizedSubs
  };
}

function hasOnlyKeys(obj, allowed) {
  return Object.keys(obj).every((k) => allowed.has(k));
}

export function parseSpecToForm(topic, rawText, subtype = "") {
  const t = String(topic || "").toLowerCase();
  const raw = String(rawText || "").trim();

  if (t === "callout") {
    const parsed = parseOuterDirective(raw, ["callout", "pearl", "clinical", "warning"]);
    if (!parsed.ok) return { ok: false };
    if (parsed.empty) {
      const defTone = CALLOUT_TONES.has(String(subtype || "").toLowerCase()) ? String(subtype).toLowerCase() : "pearl";
      return { ok: true, data: { tone: defTone, title: "", body: "" } };
    }
    if (Object.keys(parsed.subSections).length > 0) return { ok: false };

    let tone;
    let title = "";
    if (parsed.name === "callout") {
      if (parsed.positional) return { ok: false };
      if (!hasOnlyKeys(parsed.attrs, new Set(["tone", "title"]))) return { ok: false };
      tone = (parsed.attrs.tone || "pearl").toLowerCase();
      title = parsed.attrs.title || "";
    } else {
      if (!hasOnlyKeys(parsed.attrs, new Set(["title"]))) return { ok: false };
      tone = parsed.name;
      title = parsed.attrs.title || parsed.positional || "";
    }
    if (!CALLOUT_TONES.has(tone)) return { ok: false };
    return { ok: true, data: { tone, title, body: parsed.mainBody } };
  }

  if (t === "flashcard") {
    const parsed = parseOuterDirective(raw, ["flashcard"]);
    if (!parsed.ok) return { ok: false };
    if (parsed.empty) return { ok: true, data: { front: "", back: "" } };
    if (parsed.positional || Object.keys(parsed.attrs).length > 0) return { ok: false };
    if (!hasOnlyKeys(parsed.subSections, new Set(["front", "back"]))) return { ok: false };
    if (!Object.hasOwn(parsed.subSections, "back")) return { ok: false };

    let front;
    if (Object.hasOwn(parsed.subSections, "front")) {
      if (parsed.mainBody) return { ok: false };
      front = parsed.subSections.front;
    } else {
      front = parsed.mainBody;
    }
    return { ok: true, data: { front, back: parsed.subSections.back } };
  }

  if (t === "mcq") {
    const parsed = parseOuterDirective(raw, ["mcq"]);
    if (!parsed.ok) return { ok: false };
    if (parsed.empty) {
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
    if (parsed.positional || !hasOnlyKeys(parsed.attrs, new Set(["multi", "explanation"]))) return { ok: false };
    if (!hasOnlyKeys(parsed.subSections, new Set(["explanation"]))) return { ok: false };
    if (parsed.attrs.explanation && Object.hasOwn(parsed.subSections, "explanation")) return { ok: false };

    const lines = parsed.mainBody.split("\n");
    const promptLines = [];
    const options = [];
    let inOptions = false;
    for (const line of lines) {
      const optM = line.match(/^\s*-\s*\[([ xX])\]\s*(.*)$/);
      if (optM) {
        inOptions = true;
        options.push({ correct: optM[1].toLowerCase() === "x", text: optM[2].trim() });
        continue;
      }
      if (!inOptions) {
        promptLines.push(line);
      } else if (line.trim()) {
        return { ok: false };
      }
    }
    if (options.length === 0) return { ok: false };
    return {
      ok: true,
      data: {
        prompt: promptLines.join("\n").trim(),
        options,
        explanation: parsed.subSections.explanation ?? parsed.attrs.explanation ?? ""
      }
    };
  }

  if (t === "numeric") {
    const parsed = parseOuterDirective(raw, ["numeric"]);
    if (!parsed.ok) return { ok: false };
    if (parsed.empty) return { ok: true, data: { prompt: "", answer: "", tolerance: "", unit: "", explanation: "" } };
    if (parsed.positional || !hasOnlyKeys(parsed.attrs, new Set(["answer", "tolerance", "unit", "explanation"]))) return { ok: false };
    if (!hasOnlyKeys(parsed.subSections, new Set(["explanation"]))) return { ok: false };
    if (parsed.attrs.explanation && Object.hasOwn(parsed.subSections, "explanation")) return { ok: false };
    if (!parsed.attrs.answer) return { ok: false };

    return {
      ok: true,
      data: {
        prompt: parsed.mainBody,
        answer: parsed.attrs.answer || "",
        tolerance: parsed.attrs.tolerance || "",
        unit: parsed.attrs.unit || "",
        explanation: parsed.subSections.explanation ?? parsed.attrs.explanation ?? ""
      }
    };
  }

  if (t === "assertion-reason") {
    const parsed = parseOuterDirective(raw, ["assertion-reason"]);
    if (!parsed.ok) return { ok: false };
    if (parsed.empty) return { ok: true, data: { assertion: "", reason: "", answer: "both-explain", explanation: "" } };
    if (parsed.positional || !hasOnlyKeys(parsed.attrs, new Set(["answer", "explanation"]))) return { ok: false };
    if (!hasOnlyKeys(parsed.subSections, new Set(["explanation"]))) return { ok: false };
    if (parsed.attrs.explanation && Object.hasOwn(parsed.subSections, "explanation")) return { ok: false };

    const answer = (parsed.attrs.answer || "").trim().toLowerCase();
    if (!AR_ANSWERS.has(answer)) return { ok: false };

    const aLines = [];
    const rLines = [];
    let activePart = null;
    let seenA = false;
    let seenR = false;
    for (const rawLine of parsed.mainBody.split("\n")) {
      const trimmed = rawLine.trim();
      if (/^A:(?:\s|$)/i.test(trimmed)) {
        if (seenA) return { ok: false };
        seenA = true;
        activePart = "A";
        aLines.push(trimmed.slice(2).trim());
        continue;
      }
      if (/^R:(?:\s|$)/i.test(trimmed)) {
        if (seenR) return { ok: false };
        seenR = true;
        activePart = "R";
        rLines.push(trimmed.slice(2).trim());
        continue;
      }
      if (!trimmed) {
        if (activePart === "A") aLines.push("");
        else if (activePart === "R") rLines.push("");
        continue;
      }
      if (activePart === "A") aLines.push(trimmed);
      else if (activePart === "R") rLines.push(trimmed);
      else return { ok: false };
    }
    if (!seenA || !seenR) return { ok: false };

    return {
      ok: true,
      data: {
        assertion: aLines.join("\n").trim(),
        reason: rLines.join("\n").trim(),
        answer,
        explanation: parsed.subSections.explanation ?? parsed.attrs.explanation ?? ""
      }
    };
  }

  if (t === "fill-blank") {
    const parsed = parseOuterDirective(raw, ["fill-blank"]);
    if (!parsed.ok) return { ok: false };
    if (parsed.empty) return { ok: true, data: { prompt: "", explanation: "" } };
    if (parsed.positional || !hasOnlyKeys(parsed.attrs, new Set(["explanation"]))) return { ok: false };
    if (!hasOnlyKeys(parsed.subSections, new Set(["explanation"]))) return { ok: false };
    if (parsed.attrs.explanation && Object.hasOwn(parsed.subSections, "explanation")) return { ok: false };

    return {
      ok: true,
      data: {
        prompt: parsed.mainBody,
        explanation: parsed.subSections.explanation ?? parsed.attrs.explanation ?? ""
      }
    };
  }

  return { ok: false };
}

export function serializeFormToSpec(topic, data) {
  const t = String(topic || "").toLowerCase();

  if (t === "callout") {
    const attrs = [`tone=${escapeAttr(data.tone || "pearl")}`];
    if (data.title?.trim()) attrs.push(`title=${escapeAttr(data.title.trim())}`);
    return `:::callout{${attrs.join(" ")}}\n${(data.body || "").trim()}\n:::`;
  }

  if (t === "flashcard") {
    return `:::flashcard\n:::front\n${(data.front || "").trim()}\n:::back\n${(data.back || "").trim()}\n:::`;
  }

  if (t === "mcq") {
    const opts = data.options || [];
    const correctCount = opts.filter((o) => o.correct).length;
    const header = correctCount > 1 ? ":::mcq{multi=true}" : ":::mcq";
    const lines = [header, (data.prompt || "").trim()];
    for (const opt of opts) {
      lines.push(`- [${opt.correct ? "x" : " "}] ${(opt.text || "").trim()}`);
    }
    if (data.explanation?.trim()) {
      lines.push(":::explanation", data.explanation.trim());
    }
    lines.push(":::");
    return lines.join("\n");
  }

  if (t === "numeric") {
    const attrs = [];
    const ans = String(data.answer ?? "").trim();
    if (ans) attrs.push(`answer=${/^[+-]?\d+(?:\.\d+)?$/.test(ans) ? ans : escapeAttr(ans)}`);
    const tol = String(data.tolerance ?? "").trim();
    if (tol) attrs.push(`tolerance=${/^[+-]?\d+(?:\.\d+)?$/.test(tol) ? tol : escapeAttr(tol)}`);
    if (data.unit?.trim()) attrs.push(`unit=${escapeAttr(data.unit.trim())}`);
    const header = attrs.length > 0 ? `:::numeric{${attrs.join(" ")}}` : ":::numeric";
    const lines = [header, (data.prompt || "").trim()];
    if (data.explanation?.trim()) {
      lines.push(":::explanation", data.explanation.trim());
    }
    lines.push(":::");
    return lines.join("\n");
  }

  if (t === "assertion-reason") {
    const answer = AR_ANSWERS.has(data.answer) ? data.answer : "both-explain";
    const lines = [
      `:::assertion-reason{answer=${escapeAttr(answer)}}`,
      `A: ${(data.assertion || "").trim()}`,
      `R: ${(data.reason || "").trim()}`
    ];
    if (data.explanation?.trim()) {
      lines.push(":::explanation", data.explanation.trim());
    }
    lines.push(":::");
    return lines.join("\n");
  }

  if (t === "fill-blank") {
    const lines = [":::fill-blank", (data.prompt || "").trim()];
    if (data.explanation?.trim()) {
      lines.push(":::explanation", data.explanation.trim());
    }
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
        <textarea class="textarea" id="sf-callout-body" rows="5" placeholder="Write key insight...">${esc(state.body || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-callout-tone").onchange = (e) => { state.tone = e.target.value; emit(); };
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
          <input class="input" type="text" id="sf-num-tol" value="${esc(state.tolerance || "")}" placeholder="e.g. 2 or 5%" />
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
        <select class="select select-h30 full-width" id="sf-ar-answer">
          <option value="both-explain" ${state.answer === "both-explain" ? "selected" : ""}>Both true, R explains A</option>
          <option value="both-no-explain" ${state.answer === "both-no-explain" ? "selected" : ""}>Both true, R does not explain A</option>
          <option value="a-true-r-false" ${state.answer === "a-true-r-false" ? "selected" : ""}>A is true, R is false</option>
          <option value="a-false-r-true" ${state.answer === "a-false-r-true" ? "selected" : ""}>A is false, R is true</option>
          <option value="both-false" ${state.answer === "both-false" ? "selected" : ""}>Both false (5-option scheme)</option>
        </select>
      </label>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-ar-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-ar-a").oninput = (e) => { state.assertion = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-r").oninput = (e) => { state.reason = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-answer").onchange = (e) => { state.answer = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
    return;
  }

  if (t === "fill-blank") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Prompt (wrap blanks in <code>{{answer}}</code> or <code>{{ans1 | ans2}}</code>)</span>
        <textarea class="textarea" id="sf-fb-prompt" rows="4" placeholder="The {{mitral | bicuspid}} valve separates the left atrium and left ventricle.">${esc(state.prompt || "")}</textarea>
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
