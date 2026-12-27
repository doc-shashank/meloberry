import { BLOCK_TOPICS, parseBlockForm, serializeBlockForm, renderBlockForm } from "./block-forms.js";
import { SIMPLE_QUIZ_TOPICS, parseSimpleQuizForm, serializeSimpleQuizForm, renderSimpleQuizForm } from "./simple-quiz-forms.js";
import { INTERACTIVE_QUIZ_TOPICS, parseInteractiveQuizForm, serializeInteractiveQuizForm, renderInteractiveQuizForm } from "./interactive-quiz-forms.js";

const ALL_FORM_TOPICS = new Set([
  ...BLOCK_TOPICS,
  ...SIMPLE_QUIZ_TOPICS,
  ...INTERACTIVE_QUIZ_TOPICS
]);

export function supportsGuidedForm(topic) {
  return ALL_FORM_TOPICS.has(String(topic || "").toLowerCase());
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
  if (!ALL_FORM_TOPICS.has(t)) return { ok: false };

  const coerced = coerceDataObject(dataOrJson);
  if (!coerced.ok) return { ok: false };
  const obj = coerced.obj;

  let res = { ok: false };
  if (BLOCK_TOPICS.has(t)) res = parseBlockForm(t, obj, subtype);
  else if (SIMPLE_QUIZ_TOPICS.has(t)) res = parseSimpleQuizForm(t, obj, subtype);
  else if (INTERACTIVE_QUIZ_TOPICS.has(t)) res = parseInteractiveQuizForm(t, obj, subtype);

  if (res.ok && res.data && obj.sourceCitation && typeof obj.sourceCitation === "object" && !Array.isArray(obj.sourceCitation)) {
    res.data._sourceCitation = structuredClone(obj.sourceCitation);
  }
  return res;
}

export function serializeFormToSpec(topic, data) {
  const t = String(topic || "").toLowerCase();
  let out = {};
  if (BLOCK_TOPICS.has(t)) out = serializeBlockForm(t, data);
  else if (SIMPLE_QUIZ_TOPICS.has(t)) out = serializeSimpleQuizForm(t, data);
  else if (INTERACTIVE_QUIZ_TOPICS.has(t)) out = serializeInteractiveQuizForm(t, data);

  if (data?._sourceCitation && typeof data._sourceCitation === "object" && !Array.isArray(data._sourceCitation)) {
    out.sourceCitation = structuredClone(data._sourceCitation);
  }
  return out;
}

export function renderSpecGuidedForm(hostEl, topic, data, onChange) {
  const t = String(topic || "").toLowerCase();
  const state = structuredClone(data);
  const emit = () => onChange?.(serializeFormToSpec(t, state));

  if (BLOCK_TOPICS.has(t)) {
    renderBlockForm(hostEl, t, state, emit);
    return;
  }
  if (SIMPLE_QUIZ_TOPICS.has(t)) {
    renderSimpleQuizForm(hostEl, t, state, emit);
    return;
  }
  if (INTERACTIVE_QUIZ_TOPICS.has(t)) {
    renderInteractiveQuizForm(hostEl, t, state, emit);
  }
}
