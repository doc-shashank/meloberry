import { esc } from "../../../core/rpc.js";

const AR_ANSWERS = new Set(["both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"]);

export const SIMPLE_QUIZ_TOPICS = new Set([
  "flashcard",
  "mcq",
  "numeric",
  "free-recall",
  "assertion-reason",
  "fill-blank",
  "spot-error"
]);

export function parseSimpleQuizForm(t, obj, subtype = "") {
  if (t === "flashcard") {
    const frontObj = obj.front && typeof obj.front === "object" ? obj.front : {};
    const backObj = obj.back && typeof obj.back === "object" ? obj.back : {};
    return {
      ok: true,
      data: {
        frontText: typeof frontObj.text === "string" ? frontObj.text : "",
        frontImage: typeof frontObj.imagePath === "string" ? frontObj.imagePath : "",
        frontPosition: frontObj.position === "aboveImage" ? "aboveImage" : "belowImage",
        backText: typeof backObj.text === "string" ? backObj.text : "",
        backImage: typeof backObj.imagePath === "string" ? backObj.imagePath : "",
        backPosition: backObj.position === "aboveImage" ? "aboveImage" : "belowImage"
      }
    };
  }

  if (t === "mcq") {
    const rawOpts = Array.isArray(obj.options) ? obj.options : [];
    const options = rawOpts.length > 0
      ? rawOpts.map((o) => ({
          text: typeof o?.text === "string" ? o.text : "",
          imagePath: typeof o?.imagePath === "string" ? o.imagePath : "",
          isCorrect: Boolean(o?.isCorrect),
          explanation: typeof o?.explanation === "string" ? o.explanation : ""
        }))
      : [
          { text: "", imagePath: "", isCorrect: true, explanation: "" },
          { text: "", imagePath: "", isCorrect: false, explanation: "" },
          { text: "", imagePath: "", isCorrect: false, explanation: "" },
          { text: "", imagePath: "", isCorrect: false, explanation: "" }
        ];
    const correctCount = options.filter((o) => o.isCorrect).length;
    const isMultiCorrect = obj.isMultiCorrect !== undefined
      ? Boolean(obj.isMultiCorrect)
      : (String(subtype || "").toLowerCase().includes("multi") || correctCount > 1);
    const maxOptions = Number.isInteger(obj.maxOptions) && obj.maxOptions >= 2 && obj.maxOptions <= 26
      ? String(obj.maxOptions)
      : "";
    return {
      ok: true,
      data: {
        text: typeof obj.text === "string" ? obj.text : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        isMultiCorrect,
        shuffleOptions: Boolean(obj.shuffleOptions),
        maxOptions,
        options,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "numeric") {
    const tolMode = String(obj.toleranceMode || "absolute").toLowerCase() === "percent" ? "percent" : "absolute";
    const unitAliases = Array.isArray(obj.unitAliases) ? obj.unitAliases.map((u) => String(u ?? "")).filter(Boolean) : [];
    const imagePosition = String(obj.imagePosition || "above").toLowerCase() === "below" ? "below" : "above";
    return {
      ok: true,
      data: {
        prompt: typeof obj.prompt === "string" ? obj.prompt : "",
        answer: obj.answer !== undefined && obj.answer !== null ? String(obj.answer) : "",
        tolerance: obj.tolerance !== undefined && obj.tolerance !== null ? String(obj.tolerance) : "0",
        toleranceMode: tolMode,
        unit: typeof obj.unit === "string" ? obj.unit : "",
        unitAliasesText: unitAliases.join(", "),
        placeholder: typeof obj.placeholder === "string" ? obj.placeholder : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        imagePosition,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "free-recall") {
    const keyPoints = Array.isArray(obj.keyPoints)
      ? obj.keyPoints.map((k) => String(k ?? "").trim()).filter(Boolean)
      : [];
    const imagePosition = String(obj.imagePosition || "above").toLowerCase() === "below" ? "below" : "above";
    return {
      ok: true,
      data: {
        prompt: typeof obj.prompt === "string" ? obj.prompt : "",
        modelAnswer: typeof obj.modelAnswer === "string" ? obj.modelAnswer : "",
        keyPointsText: keyPoints.join("\n"),
        placeholder: typeof obj.placeholder === "string" ? obj.placeholder : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        imagePosition,
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "assertion-reason") {
    const rawAns = String(obj.answer || "both-explain").toLowerCase();
    const customOptions = Array.isArray(obj.customOptions) ? obj.customOptions : null;
    const answer = customOptions ? String(obj.answer || "") : (AR_ANSWERS.has(rawAns) ? rawAns : "both-explain");
    const rawScheme = String(obj.scheme || "").toLowerCase();
    const subLower = String(subtype || "").toLowerCase();
    const scheme = answer === "both-false"
      ? "5opt"
      : (rawScheme === "5opt" || rawScheme === "4opt" ? rawScheme : (subLower.includes("5opt") ? "5opt" : "4opt"));
    return {
      ok: true,
      data: {
        assertion: typeof obj.assertion === "string" ? obj.assertion : "",
        reason: typeof obj.reason === "string" ? obj.reason : "",
        answer,
        scheme,
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        customOptions,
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
        placeholder: typeof obj.placeholder === "string" ? obj.placeholder : "",
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  if (t === "spot-error") {
    const subLower = String(subtype || "").toLowerCase();
    return {
      ok: true,
      data: {
        text: typeof obj.text === "string" ? obj.text : "",
        requireFix: obj.requireFix !== undefined ? Boolean(obj.requireFix) : subLower.includes("requirefix"),
        allowNoError: obj.allowNoError !== undefined ? Boolean(obj.allowNoError) : subLower.includes("allownoerror"),
        noError: Boolean(obj.noError),
        imagePath: typeof obj.imagePath === "string" ? obj.imagePath : "",
        explanation: typeof obj.explanation === "string" ? obj.explanation : ""
      }
    };
  }

  return { ok: false };
}

export function serializeSimpleQuizForm(t, data) {
  if (t === "flashcard") {
    const front = {};
    if (data.frontText?.trim()) front.text = String(data.frontText);
    if (data.frontImage?.trim()) {
      front.imagePath = data.frontImage.trim();
      front.position = data.frontPosition === "aboveImage" ? "aboveImage" : "belowImage";
    }
    if (!front.text && !front.imagePath) front.text = "";

    const back = {};
    if (data.backText?.trim()) back.text = String(data.backText);
    if (data.backImage?.trim()) {
      back.imagePath = data.backImage.trim();
      back.position = data.backPosition === "aboveImage" ? "aboveImage" : "belowImage";
    }
    if (!back.text && !back.imagePath) back.text = "";

    return { front, back };
  }

  if (t === "mcq") {
    const opts = (data.options || []).map((o) => {
      const item = { text: String(o.text || ""), isCorrect: Boolean(o.isCorrect) };
      if (o.imagePath?.trim()) item.imagePath = o.imagePath.trim();
      if (o.explanation?.trim()) item.explanation = o.explanation.trim();
      return item;
    });
    const out = {
      isMultiCorrect: Boolean(data.isMultiCorrect),
      options: opts
    };
    if (data.shuffleOptions) out.shuffleOptions = true;
    if (String(data.text || "").trim() || !data.imagePath?.trim()) {
      out.text = String(data.text || "");
    }
    const rawMax = String(data.maxOptions ?? "").trim();
    if (rawMax !== "") {
      const parsedMax = parseInt(rawMax, 10);
      if (Number.isInteger(parsedMax) && parsedMax >= 2 && parsedMax <= 26) {
        out.maxOptions = parsedMax;
      }
    }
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
    const aliases = String(data.unitAliasesText || "").split(",").map((s) => s.trim()).filter(Boolean);
    if (aliases.length > 0) out.unitAliases = aliases;
    if (data.placeholder?.trim()) out.placeholder = data.placeholder.trim();
    if (data.imagePath?.trim()) {
      out.imagePath = data.imagePath.trim();
      if (data.imagePosition === "below") out.imagePosition = "below";
    }
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "free-recall") {
    const out = {
      prompt: String(data.prompt || ""),
      modelAnswer: String(data.modelAnswer || "")
    };
    const keyPoints = String(data.keyPointsText || "")
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter(Boolean);
    if (keyPoints.length > 0) out.keyPoints = keyPoints;
    if (data.placeholder?.trim()) out.placeholder = data.placeholder.trim();
    if (data.imagePath?.trim()) {
      out.imagePath = data.imagePath.trim();
      if (data.imagePosition === "below") out.imagePosition = "below";
    }
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "assertion-reason") {
    const hasCustom = Array.isArray(data.customOptions) && data.customOptions.length >= 2;
    const answer = hasCustom ? String(data.answer || "") : (AR_ANSWERS.has(data.answer) ? data.answer : "both-explain");
    const scheme = answer === "both-false"
      ? "5opt"
      : (data.scheme === "5opt" ? "5opt" : "4opt");
    const out = {
      assertion: String(data.assertion || ""),
      reason: String(data.reason || ""),
      answer,
      scheme
    };
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    if (hasCustom) out.customOptions = data.customOptions;
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "fill-blank") {
    const out = {
      text: String(data.text || ""),
      fuzzy: data.fuzzy !== false,
      caseSensitive: Boolean(data.caseSensitive)
    };
    if (data.placeholder?.trim()) out.placeholder = data.placeholder.trim();
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  if (t === "spot-error") {
    const out = {
      text: String(data.text || ""),
      requireFix: Boolean(data.requireFix),
      allowNoError: Boolean(data.allowNoError),
      noError: Boolean(data.noError)
    };
    if (data.imagePath?.trim()) out.imagePath = data.imagePath.trim();
    if (data.explanation?.trim()) out.explanation = data.explanation.trim();
    return out;
  }

  return {};
}

export function renderSimpleQuizForm(hostEl, t, state, emit) {
  if (t === "flashcard") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Front (Prompt)</span>
        <textarea class="textarea" id="sf-fc-front" rows="3" placeholder="Question or term...">${esc(state.frontText || "")}</textarea>
      </label>
      <div class="form-grid mt-6">
        <label class="field">
          <span>Front Image Path (optional)</span>
          <input class="input input-sm" type="text" id="sf-fc-fimg" value="${esc(state.frontImage || "")}" placeholder="assets/front.png" />
        </label>
        <label class="field">
          <span>Front Text Position</span>
          <select class="select select-h30 full-width" id="sf-fc-fpos">
            <option value="belowImage" ${state.frontPosition !== "aboveImage" ? "selected" : ""}>Text Below Image</option>
            <option value="aboveImage" ${state.frontPosition === "aboveImage" ? "selected" : ""}>Text Above Image</option>
          </select>
        </label>
      </div>
      <label class="field mt-10">
        <span>Back (Answer)</span>
        <textarea class="textarea" id="sf-fc-back" rows="4" placeholder="Answer or explanation...">${esc(state.backText || "")}</textarea>
      </label>
      <div class="form-grid mt-6">
        <label class="field">
          <span>Back Image Path (optional)</span>
          <input class="input input-sm" type="text" id="sf-fc-bimg" value="${esc(state.backImage || "")}" placeholder="assets/back.png" />
        </label>
        <label class="field">
          <span>Back Text Position</span>
          <select class="select select-h30 full-width" id="sf-fc-bpos">
            <option value="belowImage" ${state.backPosition !== "aboveImage" ? "selected" : ""}>Text Below Image</option>
            <option value="aboveImage" ${state.backPosition === "aboveImage" ? "selected" : ""}>Text Above Image</option>
          </select>
        </label>
      </div>
    `;
    hostEl.querySelector("#sf-fc-front").oninput = (e) => { state.frontText = e.target.value; emit(); };
    hostEl.querySelector("#sf-fc-fimg").oninput = (e) => { state.frontImage = e.target.value; emit(); };
    hostEl.querySelector("#sf-fc-fpos").onchange = (e) => { state.frontPosition = e.target.value; emit(); };
    hostEl.querySelector("#sf-fc-back").oninput = (e) => { state.backText = e.target.value; emit(); };
    hostEl.querySelector("#sf-fc-bimg").oninput = (e) => { state.backImage = e.target.value; emit(); };
    hostEl.querySelector("#sf-fc-bpos").onchange = (e) => { state.backPosition = e.target.value; emit(); };
    return;
  }

  if (t === "mcq") {
    const paintMcq = () => {
      hostEl.innerHTML = `
        <label class="field">
          <span>Question Stem</span>
          <textarea class="textarea" id="sf-mcq-prompt" rows="3" placeholder="Enter question prompt...">${esc(state.text || "")}</textarea>
        </label>
        <label class="field mt-6">
          <span>Stem Image Path (optional)</span>
          <input class="input input-sm" type="text" id="sf-mcq-img" value="${esc(state.imagePath || "")}" placeholder="assets/stem.png" />
        </label>
        <div class="row-between wrap gap-8 mt-8">
          <label class="check-label"><input type="checkbox" id="sf-mcq-multi" ${state.isMultiCorrect ? "checked" : ""} /> Multi-correct (allow multiple answers)</label>
          <label class="row gap-6 muted" style="font-size:12px;">
            <span>Max options (2–26)</span>
            <input class="input input-sm" style="width:74px;" type="number" min="2" max="26" id="sf-mcq-max" value="${esc(state.maxOptions ?? "")}" placeholder="Auto" />
          </label>
        </div>
        <div class="field mt-8">
          <div class="row-between">
            <span>Options (check correct answer; optional image per option)</span>
            <button type="button" class="btn btn-xs btn-ghost" id="sf-mcq-add-opt">+ Add Option</button>
          </div>
          <div class="spec-form-opt-list">
            ${(state.options || []).map((opt, idx) => `
              <div class="row gap-6 wrap">
                <input type="checkbox" data-sf-opt-correct="${idx}" ${opt.isCorrect ? "checked" : ""} title="Mark correct" />
                <input class="input input-sm" style="flex:2 1 160px;" type="text" data-sf-opt-text="${idx}" value="${esc(opt.text || "")}" placeholder="Option ${idx + 1}" />
                <input class="input input-sm" style="flex:1 1 110px;" type="text" data-sf-opt-img="${idx}" value="${esc(opt.imagePath || "")}" placeholder="Image path (opt)" />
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
      hostEl.querySelector("#sf-mcq-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-multi").onchange = (e) => { state.isMultiCorrect = e.target.checked; emit(); };
      hostEl.querySelector("#sf-mcq-max").oninput = (e) => { state.maxOptions = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
      hostEl.querySelector("#sf-mcq-add-opt").onclick = () => {
        state.options.push({ text: "", imagePath: "", isCorrect: false });
        paintMcq();
        emit();
      };
      for (const cb of hostEl.querySelectorAll("[data-sf-opt-correct]")) {
        cb.onchange = () => {
          state.options[Number(cb.dataset.sfOptCorrect)].isCorrect = cb.checked;
          if (state.options.filter((o) => o.isCorrect).length > 1 && !state.isMultiCorrect) {
            state.isMultiCorrect = true;
            const multiCb = hostEl.querySelector("#sf-mcq-multi");
            if (multiCb) multiCb.checked = true;
          }
          emit();
        };
      }
      for (const inp of hostEl.querySelectorAll("[data-sf-opt-text]")) {
        inp.oninput = () => { state.options[Number(inp.dataset.sfOptText)].text = inp.value; emit(); };
      }
      for (const inp of hostEl.querySelectorAll("[data-sf-opt-img]")) {
        inp.oninput = () => { state.options[Number(inp.dataset.sfOptImg)].imagePath = inp.value; emit(); };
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
        <label class="field">
          <span>Input Placeholder (optional)</span>
          <input class="input" type="text" id="sf-num-placeholder" value="${esc(state.placeholder || "")}" placeholder="e.g. Enter value..." />
        </label>
        <label class="field">
          <span>Optional Image Path</span>
          <input class="input" type="text" id="sf-num-img" value="${esc(state.imagePath || "")}" placeholder="assets/chart.png" />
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
    hostEl.querySelector("#sf-num-placeholder").oninput = (e) => { state.placeholder = e.target.value; emit(); };
    hostEl.querySelector("#sf-num-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
    hostEl.querySelector("#sf-num-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
    return;
  }

  if (t === "free-recall") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Question Prompt (Markdown / KaTeX; supports inline (a), (b), (c) parts)</span>
        <textarea class="textarea" id="sf-fr-prompt" rows="4" placeholder="Explain the mechanism...\n\n(a) First part...\n(b) Second part...">${esc(state.prompt || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Model Answer (Markdown / KaTeX)</span>
        <textarea class="textarea" id="sf-fr-model" rows="4" placeholder="Reference model answer shown when toggling Model Answer...">${esc(state.modelAnswer || "")}</textarea>
      </label>
      <label class="field mt-8">
        <span>Rubric Key Points (optional, one per line)</span>
        <textarea class="textarea" id="sf-fr-keypoints" rows="3" placeholder="Identifies primary trigger\nExplains downstream effect">${esc(state.keyPointsText || "")}</textarea>
      </label>
      <div class="form-grid mt-8">
        <label class="field">
          <span>Input Placeholder (optional)</span>
          <input class="input" type="text" id="sf-fr-placeholder" value="${esc(state.placeholder || "")}" placeholder="Write your answer from memory..." />
        </label>
        <label class="field">
          <span>Optional Image Path</span>
          <input class="input" type="text" id="sf-fr-img" value="${esc(state.imagePath || "")}" placeholder="assets/diagram.png" />
        </label>
        <label class="field">
          <span>Image Position</span>
          <select class="select select-h30 full-width" id="sf-fr-img-pos">
            <option value="above" ${state.imagePosition !== "below" ? "selected" : ""}>Above prompt</option>
            <option value="below" ${state.imagePosition === "below" ? "selected" : ""}>Below prompt</option>
          </select>
        </label>
      </div>
      <label class="field mt-8">
        <span>Explanation / Study Notes (optional)</span>
        <textarea class="textarea" id="sf-fr-exp" rows="2" placeholder="Additional context or common pitfalls...">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-fr-prompt").oninput = (e) => { state.prompt = e.target.value; emit(); };
    hostEl.querySelector("#sf-fr-model").oninput = (e) => { state.modelAnswer = e.target.value; emit(); };
    hostEl.querySelector("#sf-fr-keypoints").oninput = (e) => { state.keyPointsText = e.target.value; emit(); };
    hostEl.querySelector("#sf-fr-placeholder").oninput = (e) => { state.placeholder = e.target.value; emit(); };
    hostEl.querySelector("#sf-fr-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
    hostEl.querySelector("#sf-fr-img-pos").onchange = (e) => { state.imagePosition = e.target.value; emit(); };
    hostEl.querySelector("#sf-fr-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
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
      <div class="form-grid mt-8">
        <label class="field">
          <span>Choice Scheme</span>
          <select class="select select-h30 full-width" id="sf-ar-scheme">
            <option value="4opt" ${state.scheme !== "5opt" ? "selected" : ""}>4 Options (A–D)</option>
            <option value="5opt" ${state.scheme === "5opt" ? "selected" : ""}>5 Options (A–E, includes Both false)</option>
          </select>
        </label>
        <label class="field">
          <span>Correct Choice</span>
          <select class="select select-h30 full-width" id="sf-ar-answer">
            <option value="both-explain" ${state.answer === "both-explain" ? "selected" : ""}>Both true, R explains A</option>
            <option value="both-no-explain" ${state.answer === "both-no-explain" ? "selected" : ""}>Both true, R does not explain A</option>
            <option value="a-true-r-false" ${state.answer === "a-true-r-false" ? "selected" : ""}>A is true, R is false</option>
            <option value="a-false-r-true" ${state.answer === "a-false-r-true" ? "selected" : ""}>A is false, R is true</option>
            <option value="both-false" ${state.answer === "both-false" ? "selected" : ""}>Both false (requires 5-option scheme)</option>
          </select>
        </label>
      </div>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-ar-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    const schemeSel = hostEl.querySelector("#sf-ar-scheme");
    const answerSel = hostEl.querySelector("#sf-ar-answer");
    hostEl.querySelector("#sf-ar-a").oninput = (e) => { state.assertion = e.target.value; emit(); };
    hostEl.querySelector("#sf-ar-r").oninput = (e) => { state.reason = e.target.value; emit(); };
    schemeSel.onchange = (e) => {
      state.scheme = e.target.value === "5opt" ? "5opt" : "4opt";
      if (state.scheme === "4opt" && state.answer === "both-false") {
        state.answer = "both-explain";
        answerSel.value = "both-explain";
      }
      emit();
    };
    answerSel.onchange = (e) => {
      state.answer = e.target.value;
      if (state.answer === "both-false" && state.scheme !== "5opt") {
        state.scheme = "5opt";
        schemeSel.value = "5opt";
      }
      emit();
    };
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
        <span>Blank Input Placeholder (optional)</span>
        <input class="input input-sm" type="text" id="sf-fb-placeholder" value="${esc(state.placeholder || "")}" placeholder="e.g. Type answer..." />
      </label>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-fb-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-fb-prompt").oninput = (e) => { state.text = e.target.value; emit(); };
    hostEl.querySelector("#sf-fb-fuzzy").onchange = (e) => { state.fuzzy = e.target.checked; emit(); };
    hostEl.querySelector("#sf-fb-cs").onchange = (e) => { state.caseSensitive = e.target.checked; emit(); };
    hostEl.querySelector("#sf-fb-placeholder").oninput = (e) => { state.placeholder = e.target.value; emit(); };
    hostEl.querySelector("#sf-fb-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
    return;
  }

  if (t === "spot-error") {
    hostEl.innerHTML = `
      <label class="field">
        <span>Passage (mark clickable spans with <code>[span]</code> and error with <code>[~~wrong~~ -&gt; fix]</code>)</span>
        <textarea class="textarea" id="sf-se-text" rows="4" placeholder="The [left ventricle] pumps blood into the [~~pulmonary artery~~ -> aorta].">${esc(state.text || "")}</textarea>
      </label>
      <div class="row gap-12 wrap mt-8">
        <label class="check-label"><input type="checkbox" id="sf-se-fix" ${state.requireFix ? "checked" : ""} /> Require typed correction</label>
        <label class="check-label"><input type="checkbox" id="sf-se-allow-none" ${state.allowNoError ? "checked" : ""} /> Show "No Error" button</label>
        <label class="check-label"><input type="checkbox" id="sf-se-no-err" ${state.noError ? "checked" : ""} /> Passage has no error</label>
      </div>
      <label class="field mt-8">
        <span>Optional Image Path</span>
        <input class="input input-sm" type="text" id="sf-se-img" value="${esc(state.imagePath || "")}" placeholder="assets/ecg.png" />
      </label>
      <label class="field mt-8">
        <span>Explanation (optional)</span>
        <textarea class="textarea" id="sf-se-exp" rows="2">${esc(state.explanation || "")}</textarea>
      </label>
    `;
    hostEl.querySelector("#sf-se-text").oninput = (e) => { state.text = e.target.value; emit(); };
    hostEl.querySelector("#sf-se-fix").onchange = (e) => { state.requireFix = e.target.checked; emit(); };
    hostEl.querySelector("#sf-se-allow-none").onchange = (e) => { state.allowNoError = e.target.checked; emit(); };
    hostEl.querySelector("#sf-se-no-err").onchange = (e) => { state.noError = e.target.checked; emit(); };
    hostEl.querySelector("#sf-se-img").oninput = (e) => { state.imagePath = e.target.value; emit(); };
    hostEl.querySelector("#sf-se-exp").oninput = (e) => { state.explanation = e.target.value; emit(); };
  }
}
