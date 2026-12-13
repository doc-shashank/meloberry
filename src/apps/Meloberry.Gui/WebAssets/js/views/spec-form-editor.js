import { esc } from "../rpc.js";

const FORM_TOPICS = new Set([
  "text",
  "image",
  "callout",
  "flashcard",
  "mcq",
  "numeric",
  "assertion-reason",
  "fill-blank"
]);
const CALLOUT_TONES = new Set(["pearl", "clinical", "warning"]);
const AR_ANSWERS = new Set(["both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"]);

export function supportsGuidedForm(topic) {
  return FORM_TOPICS.has(String(topic || "").toLowerCase());
}

function coerceDataObject(input) {
  if (input === null || input === undefined) return { ok: true, empty: true, obj: {} };
  if (typeof input === "string") {
    const trimmed = input.trim();
    if (!trimmed) return { ok: true, empty: true, obj: {} };
    try {
      const parsed = JSON.parse(trimmed);
      if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return { ok: false };
      return { ok: true, empty: Object.keys(parsed).length === 0, obj: parsed };
    } catch {
      return { ok: false };
    }
  }
  if (typeof input === "object" && !Array.isArray(input)) {
    return { ok: true, empty: Object.keys(input).length === 0, obj: input };
  }
  return { ok: false };
}

export function parseSpecToForm(topic, dataOrJson, subtype = "") {
  const t = String(topic || "").toLowerCase();
  if (!FORM_TOPICS.has(t)) return { ok: false };

  const coerced = coerceDataObject(dataOrJson);
  if (!coerced.ok) return { ok: false };
  const obj = coerced.obj;

  if (t === "text") {
    return {
      ok: true,
      data: {
        text: typeof obj.text === "string" ? obj.text : ""
      }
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

  if (t === "flashcard") {
    const frontObj = obj.front && typeof obj.front === "object" ? obj.front : {};
    const backObj = obj.back && typeof obj.back === "object" ? obj.back : {};
    if (frontObj.imagePath || backObj.imagePath) {
      // Keep image-bearing flashcards editable cleanly in JSON view so imagePath/position aren't lost.
      return { ok: false };
    }
    return {
      ok: true,
      data: {
        front: typeof frontObj.text === "string" ? frontObj.text : "",
        back: typeof backObj.text === "string" ? backObj.text : ""
      }
    };
  }

  if (t === "mcq") {
    const rawOpts = Array.isArray(obj.options) ? obj.options : [];
    if (rawOpts.some((o) => o && typeof o === "object" && o.imagePath)) {
      return { ok: false };
    }
    const options = rawOpts.length > 0
      ? rawOpts.map((o) => ({
          text: typeof o?.text === "string" ? o.text : "",
          isCorrect: Boolean(o?.isCorrect)
        }))
      : [
          { text: "", isCorrect: true },
          { text: "", isCorrect: false },
          { text: "", isCorrect: false },
          { text: "", isCorrect: false }
        ];
    return {
      ok: true,
      data: {
        text: typeof obj.text === "string" ? obj.text : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        options,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "numeric") {
    const tolMode = String(obj.toleranceMode || "absolute").toLowerCase() === "percent" ? "percent" : "absolute";
    return {
      ok: true,
      data: {
        prompt: typeof obj.prompt === "string" ? obj.prompt : "",
        answer: obj.answer !== undefined && obj.answer !== null ? String(obj.answer) : "",
        tolerance: obj.tolerance !== undefined && obj.tolerance !== null ? String(obj.tolerance) : "0",
        toleranceMode: tolMode,
        unit: typeof obj.unit === "string" ? obj.unit : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "assertion-reason") {
    const rawAns = String(obj.answer || "both-explain").toLowerCase();
    const answer = AR_ANSWERS.has(rawAns) ? rawAns : "both-explain";
    return {
      ok: true,
      data: {
        assertion: typeof obj.assertion === "string" ? obj.assertion : "",
        reason: typeof obj.reason === "string" ? obj.reason : "",
        answer,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "fill-blank") {
    return {
      ok: true,
      data: {
        text: typeof obj.text === "string" ? obj.text : "",
        fuzzy: obj.fuzzy !== false,
        caseSensitive: Boolean(obj.caseSensitive),
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  return { ok: false };
}

export function serializeFormToSpec(topic, data) {
  const t = String(topic || "").toLowerCase();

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

  if (t === "flashcard") {
    return {
      front: { text: String(data.front || "") },
      back: { text: String(data.back || "") }
    };
  }

  if (t === "mcq") {
    const opts = (data.options || []).map((o) => ({
      text: String(o.text || ""),
      isCorrect: Boolean(o.isCorrect)
    }));
    const correctCount = opts.filter((o) => o.isCorrect).length;
    const out = {
      text: String(data.text || ""),
      isMultiCorrect: correctCount > 1,
      options: opts
    };
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "numeric") {
    const parsedAns = Number(String(data.answer ?? "").trim());
    const parsedTol = Number(String(data.tolerance ?? "").trim());
    const out = {
      prompt: String(data.prompt || ""),
      answer: Number.isFinite(parsedAns) ? parsedAns : 0,
      tolerance: Number.isFinite(parsedTol) && parsedTol >= 0 ? parsedTol : 0,
      toleranceMode: data.toleranceMode === "percent" ? "percent" : "absolute"
    };
    if (data.unit?.trim()) out.unit = data.unit.trim();
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "assertion-reason") {
    const answer = AR_ANSWERS.has(data.answer) ? data.answer : "both-explain";
    const out = {
      assertion: String(data.assertion || ""),
      reason: String(data.reason || ""),
      answer,
      scheme: answer === "both-false" ? "5opt" : "4opt"
    };
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "fill-blank") {
    const out = {
      text: String(data.text || ""),
      fuzzy: data.fuzzy !== false,
      caseSensitive: Boolean(data.caseSensitive)
    };
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  return {};
}

export function renderSpecGuidedForm(hostEl, topic, data, onChange) {
  const t = String(topic || "").toLowerCase();
  const state = structuredClone(data);

  const emit = () => onChange?.(serializeFormToSpec(t, state));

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
          <textarea class="textarea" id="sf-mcq-prompt" rows="3" placeholder="Enter question prompt...">${esc(state.text || "")}</textarea>
        </label>
        <div class="field mt-8">
          <div class="row-between">
            <span>Options (check correct answer)</span>
            <button type="button" class="btn btn-xs btn-ghost" id="sf-mcq-add-opt">+ Add Option</button>
          </div>
          <div class="spec-form-opt-list">
            ${(state.options || []).map((opt, idx) => `
              <div class="row gap-6">
                <input type="checkbox" data-sf-opt-correct="${idx}" ${opt.isCorrect ? "checked" : ""} title="Mark correct" />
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
      hostEl.querySelector("#sf-mcq-prompt").oninput = (e) => { state.text = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-add-opt").onclick = () => {
        state.options.push({ text: "", isCorrect: false });
        paintMcq();
        emit();
      };
      for (const cb of hostEl.querySelectorAll("[data-sf-opt-correct]")) {
        cb.onchange = () => { state.options[Number(cb.dataset.sfOptCorrect)].isCorrect = cb.checked; emit(); };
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
          <input class="input" type="number" step="any" id="sf-num-ans" value="${esc(state.answer ?? "")}" placeholder="e.g. 120" />
        </label>
        <label class="field">
          <span>Tolerance (&ge; 0)</span>
          <input class="input" type="number" step="any" min="0" id="sf-num-tol" value="${esc(state.tolerance ?? "0")}" placeholder="e.g. 2" />
        </label>
        <label class="field">
          <span>Tolerance Mode</span>
          <select class="select select-h30 full-width" id="sf-num-tol-mode">
            <option value="absolute" ${state.toleranceMode !== "percent" ? "selected" : ""}>Absolute (&plusmn;value)</option>
            <option value="percent" ${state.toleranceMode === "percent" ? "selected" : ""}>Percent (&plusmn;%)</option>
          </select>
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
    hostEl.querySelector("#sf-num-tol-mode").onchange = (e) => { state.toleranceMode = e.target.value; emit(); };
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
        <textarea class="textarea" id="sf-fb-prompt" rows="4" placeholder="The {{mitral | bicuspid}} valve separates the left atrium and left ventricle.">${esc(state.text || "")}</textarea>
      </label>
      <div class="row gap-12 mt-8">
        <label class="row gap-6"><input type="checkbox" id="sf-fb-fuzzy" ${state.fuzzy !== false ? "checked" : ""} /> <span>Fuzzy matching</span></label>
        <label class="row gap-6"><input type="checkbox" id="sf-fb-cs" ${state.caseSensitive ? "checked" : ""} /> <span>Case-sensitive</span></label>
      </div>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-fb-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-fb-prompt").oninput = (e) => { state.text = e.target.value; emit(); };
    hostEl.querySelector("#sf-fb-fuzzy").onchange = (e) => { state.fuzzy = e.target.checked; emit(); };
    hostEl.querySelector("#sf-fb-cs").onchange = (e) => { state.caseSensitive = e.target.checked; emit(); };
    hostEl.querySelector("#sf-fb-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
  }
}
