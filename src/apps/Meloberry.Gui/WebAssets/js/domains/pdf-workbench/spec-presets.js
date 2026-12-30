import { esc } from "../../core/rpc.js";

export const CATEGORIES = ["figure", "diagram", "chart", "table", "formula", "box", "algorithm", "region"];

export const SPEC_PRESETS = {
  relabel: {
    label: "Relabel Preset",
    summary: "Unmasked Image · Pre-load Coords ON → imagePath + boxes[]",
    obfuscateLabels: false,
    emitCoords: true,
    includeCaption: false,
    tableFormat: "image"
  },
  "diagram-explore": {
    label: "Diagram Explore Preset",
    summary: "Mask Labels OFF · Pre-load Coords ON → imagePath + hotspots[]",
    obfuscateLabels: false,
    emitCoords: true,
    includeCaption: false,
    tableFormat: "image"
  },
  table: {
    label: "Table Preset",
    summary: "Markdown + Image → title, headers[] & rows[][]",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "both"
  },
  equation: {
    label: "Equation (KaTeX) Preset",
    summary: "Extracts KaTeX LaTeX math block with optional high-DPI image fallback",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "image"
  },
  image: {
    label: "Image Preset",
    summary: "Clean Bitmap · Caption OFF in PNG → imagePath + caption & alt",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "image"
  },
  default: {
    label: "Question Image Preset",
    summary: "Clean Bitmap → attaches imagePath while preserving existing text/options",
    obfuscateLabels: false,
    emitCoords: false,
    includeCaption: false,
    tableFormat: "image"
  }
};

export function hydrateSpecPresets(serverPresets) {
  if (!serverPresets || typeof serverPresets !== "object") return;
  for (const [key, value] of Object.entries(serverPresets)) {
    if (!value || typeof value !== "object") continue;
    const existing = SPEC_PRESETS[key] || SPEC_PRESETS.default;
    SPEC_PRESETS[key] = {
      label: typeof value.label === "string" && value.label.trim() ? value.label : existing.label,
      summary: typeof value.summary === "string" && value.summary.trim() ? value.summary : existing.summary,
      obfuscateLabels: typeof value.obfuscateLabels === "boolean" ? value.obfuscateLabels : existing.obfuscateLabels,
      emitCoords: typeof value.emitCoords === "boolean" ? value.emitCoords : existing.emitCoords,
      includeCaption: typeof value.includeCaption === "boolean" ? value.includeCaption : existing.includeCaption,
      tableFormat: typeof value.tableFormat === "string" && value.tableFormat.trim() ? value.tableFormat : existing.tableFormat
    };
  }
}

export function getSpecPdfPreset(specTopic) {
  const key = String(specTopic || "").trim().toLowerCase();
  if (key === "question-relabel") return SPEC_PRESETS.relabel;
  if (key === "diagram_explore") return SPEC_PRESETS["diagram-explore"];
  if (key === "formula") return SPEC_PRESETS.equation;
  return SPEC_PRESETS[key] || SPEC_PRESETS.default;
}

export function disallowsBakedObfuscation(specTopic) {
  const key = String(specTopic || "").trim().toLowerCase();
  return key === "relabel" || key === "question-relabel" || key === "diagram-explore" || key === "diagram_explore";
}

export function defaultSpecTopicForCategory(cat) {
  const c = String(cat || "").toLowerCase();
  if (c === "table") return "table";
  if (c === "formula") return "equation";
  return "image";
}

export function renderLatexPreviewHtml(latex) {
  const clean = String(latex || "").trim().replace(/^\$\$\s*/, "").replace(/\s*\$\$$/, "");
  if (!clean) return '<span class="muted" style="font-size:11.5px;">No LaTeX extracted yet.</span>';
  if (window.katex?.renderToString) {
    try {
      return window.katex.renderToString(clean, { displayMode: true, throwOnError: false });
    } catch { /* fall back */ }
  }
  return `<code style="font-family:var(--font-mono);font-size:12px;">${esc(clean)}</code>`;
}
