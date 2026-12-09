using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Components.AuxiliarySpecs;
using Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

namespace Meloberry.Infrastructure.WebApp;

/// <summary>
/// Canonical CSS tokens, base component styles, and shared DOM/flashcard runtime JS shared identically
/// between <see cref="SlidingWebAppGenerator"/> and <see cref="LayoutEditorPageBuilder"/>.
/// </summary>
internal static class WebAppSharedStyles
{
    private const string BerryVarsBody =
        "--bg: #fdf6f9; --surface: #ffffff; --text: #1f1722; --muted: #6c5b70; --accent: #b8295b; --accent-soft: #fce8ef; --select: #2563eb; --select-soft: #e0edff; --table-hideable-bg: #eef2ff; --table-hideable-color: #3730a3; --border: #ecd7e0; --ok: #198754; --bad: #dc3545; --gray-label: #9e9e9e; --slide-ms: 380ms; --callout-pearl: #b45309; --callout-pearl-bg: #fffbeb; --callout-clinical: #0369a1; --callout-clinical-bg: #f0f9ff; --callout-warning: #dc2626; --callout-warning-bg: #fef2f2;";

    private const string LightVarsBody =
        "--bg: #f6f8fa; --surface: #ffffff; --accent: #2563eb; --accent-soft: #dbeafe; --select: #7c3aed; --select-soft: #ede9fe; --table-hideable-bg: #ecfdf5; --table-hideable-color: #065f46; --border: #e2e8f0; --text: #0f172a; --muted: #475569; --callout-pearl: #b45309; --callout-pearl-bg: #fffbeb; --callout-clinical: #0369a1; --callout-clinical-bg: #f0f9ff; --callout-warning: #dc2626; --callout-warning-bg: #fef2f2;";

    private const string DarkVarsBody =
        "--bg: #0f1117; --surface: #181b24; --text: #f1f5f9; --muted: #94a3b8; --accent: #f43f5e; --accent-soft: #311520; --select: #38bdf8; --select-soft: rgba(56, 189, 248, 0.16); --table-hideable-bg: rgba(99, 102, 241, 0.22); --table-hideable-color: #c7d2fe; --border: #2a2f3d; --callout-pearl: #fbbf24; --callout-pearl-bg: rgba(245, 158, 11, 0.12); --callout-clinical: #38bdf8; --callout-clinical-bg: rgba(14, 165, 233, 0.12); --callout-warning: #f87171; --callout-warning-bg: rgba(239, 68, 68, 0.13);";

    private const string PaperVarsBody =
        "--bg: #f7f3e9; --surface: #fffdf8; --text: #2c241b; --muted: #6f6254; --accent: #9a3412; --accent-soft: #ffedd5; --select: #1d4ed8; --select-soft: #e0e7ff; --table-hideable-bg: #eef2e6; --table-hideable-color: #3f6212; --border: #e7dcc8; --callout-pearl: #b45309; --callout-pearl-bg: #fef7e0; --callout-clinical: #0369a1; --callout-clinical-bg: #eef7fb; --callout-warning: #dc2626; --callout-warning-bg: #fdf0ed;";

    private const string BerryVars = ":root { " + BerryVarsBody + " }";
    private const string LightOverrides = "html[data-theme=\"light\"] { " + LightVarsBody + " }";
    private const string DarkOverrides = "html[data-theme=\"dark\"] { " + DarkVarsBody + " }";
    private const string PaperOverrides = "html[data-theme=\"paper\"] { " + PaperVarsBody + " }";

    private const string EditorAppThemeCss =
        "html[data-app-theme=\"berry\"] { " + BerryVarsBody + " }\n" +
        "html[data-app-theme=\"light\"] { " + LightVarsBody + " }\n" +
        "html[data-app-theme=\"dark\"] { " + DarkVarsBody + " }\n" +
        "html[data-app-theme=\"paper\"] { " + PaperVarsBody + " }\n" +
        "#previewStage[data-theme=\"berry\"], #canvasStage[data-theme=\"berry\"] { " + BerryVarsBody + " }\n" +
        "#previewStage[data-theme=\"light\"], #canvasStage[data-theme=\"light\"] { " + LightVarsBody + " }\n" +
        "#previewStage[data-theme=\"dark\"], #canvasStage[data-theme=\"dark\"] { " + DarkVarsBody + " }\n" +
        "#previewStage[data-theme=\"paper\"], #canvasStage[data-theme=\"paper\"] { " + PaperVarsBody + " }";

    public static string BuildThemeCss(string? activeTheme) => activeTheme?.Trim().ToLowerInvariant() switch
    {
        "berry" => BerryVars,
        "light" => $"{BerryVars}\n{LightOverrides}",
        "dark" => $"{BerryVars}\n{DarkOverrides}",
        "paper" => $"{BerryVars}\n{PaperOverrides}",
        _ => $"{BerryVars}\n{LightOverrides}\n{DarkOverrides}\n{PaperOverrides}"
    };

    public static string BuildBaseCss() => """
* { box-sizing: border-box; scrollbar-width: thin; scrollbar-color: color-mix(in srgb, var(--muted) 36%, transparent) transparent; }
::-webkit-scrollbar { width: 8px; height: 8px; }
::-webkit-scrollbar-track { background: transparent; margin: 2px; }
::-webkit-scrollbar-thumb { background: color-mix(in srgb, var(--muted) 34%, transparent); border-radius: 999px; border: 2px solid transparent; background-clip: padding-box; }
::-webkit-scrollbar-thumb:hover { background: color-mix(in srgb, var(--accent) 58%, var(--muted)); border: 2px solid transparent; background-clip: padding-box; }
::-webkit-scrollbar-thumb:active { background: var(--accent); border: 2px solid transparent; background-clip: padding-box; }
::-webkit-scrollbar-corner { background: transparent; }
html, body { margin: 0; padding: 0; font-family: 'Segoe UI', system-ui, -apple-system, sans-serif; background: var(--bg); color: var(--text); }
.hidden { display: none !important; }
.mby-greeting-card, .mby-card, .mby-flashcard-face { background: var(--card-bg, var(--surface)); border: var(--card-border-width, 1px) solid var(--card-border-color, var(--border)); border-radius: var(--card-radius, 18px); box-shadow: var(--card-shadow, none); overflow: hidden; }
.mby-card { width: 100%; max-width: var(--card-max-width, 840px); display: flex; flex-direction: column; text-align: var(--content-align, left); font-size: var(--body-font-size, 16px); font-family: var(--body-font-family, inherit); line-height: var(--body-line-height, 1.55); color: var(--body-color, var(--text)); }
.mby-type-tab { display: inline-block; align-self: flex-start; width: fit-content; margin-left: var(--card-padding, 32px); padding: 5px 14px; background: var(--type-tab-bg, var(--accent-soft)); color: var(--type-tab-color, var(--accent)); font-size: var(--type-tab-font-size, 11px); font-weight: 800; letter-spacing: 0.04em; text-transform: uppercase; border: 1px solid var(--border); border-top: none; border-radius: 0 0 10px 10px; }
[data-show-type-tab="false"] > .mby-type-tab, [data-show-type-tab="false"] .mby-flashcard-face > .mby-type-tab { display: none; }
.mby-card-body { padding: 16px var(--card-padding, 32px) var(--card-padding, 32px); }
.mby-prompt { font-size: var(--prompt-font-size, 22px); font-family: var(--prompt-font-family, inherit); font-weight: var(--prompt-font-weight, 700); margin-bottom: 18px; line-height: var(--prompt-line-height, 1.45); color: var(--prompt-color, var(--text)); }
.mby-prompt p:first-child { margin-top: 0; }
.math { overflow-x: auto; max-width: 100%; }
code { font-family: 'Cascadia Code', 'Fira Code', ui-monospace, SFMono-Regular, Consolas, monospace; background: var(--inline-code-bg, var(--accent-soft)); color: var(--inline-code-color, var(--accent)); border: 1px solid var(--border); border-radius: 6px; padding: 2px 7px; font-size: var(--inline-code-size, 90%); font-weight: 600; }
pre { background: var(--accent-soft); border: 1px solid var(--border); border-left: 4px solid var(--code-block-accent, var(--accent)); border-radius: var(--code-block-radius, 12px); padding: var(--code-block-padding, 16px); overflow-x: auto; margin: 12px 0; font-family: 'Cascadia Code', 'Fira Code', ui-monospace, SFMono-Regular, Consolas, monospace; font-size: var(--code-block-size, 14px); line-height: 1.55; text-align: left; }
pre code { background: transparent; color: var(--text); border: none; padding: 0; font-size: inherit; font-weight: 500; }
.mby-nav-btn { display: inline-flex; align-items: center; justify-content: center; gap: 6px; padding: 10px 18px; border-radius: 10px; border: 1px solid var(--border); background: var(--surface); color: var(--text); font-weight: 600; cursor: pointer; user-select: none; }
.mby-nav-btn.primary { background: var(--accent); color: #ffffff; border-color: var(--accent); }
.mby-nav-btn:disabled { opacity: 0.45; cursor: not-allowed; }
.mby-retry-btn { display: inline-flex; align-items: center; justify-content: center; gap: 5px; padding: 10px 14px; border-radius: 10px; border: 1px solid var(--border); background: var(--bg); color: var(--text); font: inherit; font-size: 14px; font-weight: 600; cursor: pointer; user-select: none; transition: border-color 140ms ease, color 140ms ease, background 140ms ease; }
.mby-retry-btn:hover { border-color: var(--select); color: var(--select); background: var(--select-soft); }
.mby-retry-btn.is-compact { padding: 7px 14px; font-size: 13px; border-radius: 8px; }
.mby-step-counter { font-size: 11px; font-weight: 800; color: var(--muted); font-family: ui-monospace, Consolas, monospace; }
.mby-save-icon { width: 16px; height: 16px; fill: currentColor; }
.mby-generator-footer { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; padding: 11px 20px; border-top: 1px solid var(--border); background: var(--bg); color: var(--muted); font-size: 12px; line-height: 1.4; }
.mby-generator-link { display: inline-flex; align-items: center; gap: 6px; font-weight: 700; color: var(--accent); text-decoration: none; }
.mby-generator-link:hover { text-decoration: underline; }
.mby-github-icon { width: 15px; height: 15px; fill: currentColor; flex-shrink: 0; }
.mby-generator-meta { font-family: ui-monospace, Consolas, monospace; font-size: 11px; }
.mby-diff-subnote { font-size: 12px; color: var(--muted); }
.mby-article-blocks h1, .mby-flashcard-body h1 { margin: 0.35em 0 0.25em; font-size: calc(var(--prompt-font-size, 22px) * 1.25); font-family: var(--prompt-font-family, inherit); line-height: var(--prompt-line-height, 1.25); font-weight: var(--prompt-font-weight, 800); color: var(--prompt-color, var(--text)); }
.mby-article-blocks h2, .mby-flashcard-body h2 { margin: 0.35em 0 0.2em; font-size: var(--prompt-font-size, 22px); font-family: var(--prompt-font-family, inherit); line-height: var(--prompt-line-height, 1.3); font-weight: var(--prompt-font-weight, 750); color: var(--prompt-color, var(--text)); }
.mby-article-blocks h3, .mby-flashcard-body h3 { margin: 0.3em 0 0.15em; font-size: calc(var(--prompt-font-size, 22px) * 0.88); font-family: var(--prompt-font-family, inherit); line-height: var(--prompt-line-height, 1.35); font-weight: var(--prompt-font-weight, 700); color: var(--prompt-color, var(--text)); }
.mby-article-blocks h4, .mby-flashcard-body h4 { margin: 0.25em 0 0.15em; font-size: calc(var(--prompt-font-size, 22px) * 0.8); font-family: var(--prompt-font-family, inherit); line-height: var(--prompt-line-height, 1.4); font-weight: var(--prompt-font-weight, 700); color: var(--prompt-color, var(--text)); }
""";

    public static string BuildEditorCss() =>
        $"{BuildThemeCss(null)}\n{EditorAppThemeCss}\n{BuildBaseCss()}\n{WebComponentCatalog.BuildCombinedCss(WebAppFeatureSet.All)}";

    public static string BuildBaseCoreJs() => """
function mk(tag, cls, text, children) {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text !== undefined && text !== null) n.textContent = text;
  if (children) children.forEach(c => { if (c) n.appendChild(c); });
  return n;
}
function escapeHtml(value) {
  return String(value ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;');
}
const MBY_FONT_STACKS = {
  system: '',
  serif: "Georgia, Cambria, 'Times New Roman', serif",
  editorial: "'Palatino Linotype', 'Book Antiqua', Palatino, Georgia, serif",
  geometric: "'Trebuchet MS', 'Avenir Next', 'Segoe UI', sans-serif",
  mono: "'Cascadia Code', 'Fira Code', ui-monospace, Consolas, monospace"
};
const MBY_SHADOW_PRESETS = {
  none: 'none',
  subtle: '0 4px 16px rgba(15, 10, 20, 0.08)',
  elevated: '0 14px 36px rgba(15, 10, 20, 0.16)'
};
const MBY_MATCH_RATIOS = {
  '1:1': 'minmax(0, 1fr) minmax(0, 1fr)',
  '1:1.2': 'minmax(0, 1fr) minmax(0, 1.2fr)',
  '1:1.5': 'minmax(0, 1fr) minmax(0, 1.5fr)'
};
function setColorCssVar(el, cssVar, val) {
  if (!val || String(val).toLowerCase() === 'theme') el.style.removeProperty(cssVar);
  else el.style.setProperty(cssVar, String(val));
}
function applySlideLayoutVars(el, l) {
  if (!l) return;
  const map = {
    cardMaxWidthPx: ['--card-max-width', 'px'],
    cardPaddingPx: ['--card-padding', 'px'],
    cardBorderRadiusPx: ['--card-radius', 'px'],
    cardBorderWidthPx: ['--card-border-width', 'px'],
    typeTabFontSizePx: ['--type-tab-font-size', 'px'],
    promptFontSizePx: ['--prompt-font-size', 'px'],
    promptFontWeight: ['--prompt-font-weight', ''],
    promptLineHeight: ['--prompt-line-height', ''],
    bodyFontSizePx: ['--body-font-size', 'px'],
    bodyLineHeight: ['--body-line-height', ''],
    imageMaxHeightPx: ['--image-max-height', 'px'],
    imageBorderRadiusPx: ['--image-radius', 'px'],
    figurePaddingPx: ['--figure-padding', 'px'],
    figureBorderRadiusPx: ['--figure-radius', 'px'],
    figcaptionFontSizePx: ['--figcaption-size', 'px'],
    actionBtnRadiusPx: ['--action-btn-radius', 'px'],
    explanationFontSizePx: ['--explanation-size', 'px'],
    contentAlign: ['--content-align', ''],
    optionColumns: ['--option-columns', ''],
    optionGapPx: ['--option-gap', 'px'],
    optionPaddingPx: ['--option-padding', 'px'],
    optionBorderRadiusPx: ['--option-radius', 'px'],
    blockSpacingPx: ['--block-spacing', 'px'],
    inlineCodeFontSizePct: ['--inline-code-size', '%'],
    codeBlockFontSizePx: ['--code-block-size', 'px'],
    codeBlockPaddingPx: ['--code-block-padding', 'px'],
    codeBlockRadiusPx: ['--code-block-radius', 'px'],
    blockquoteBorderWidthPx: ['--blockquote-border-w', 'px'],
    calloutPaddingPx: ['--callout-padding', 'px'],
    calloutBorderRadiusPx: ['--callout-radius', 'px'],
    calloutAccentBarPx: ['--callout-accent-bar', 'px'],
    calloutHeaderFontSizePx: ['--callout-header-size', 'px'],
    calloutHeaderWeight: ['--callout-header-weight', ''],
    calloutHeaderTransform: ['--callout-header-transform', ''],
    tableTitleFontSizePx: ['--table-title-size', 'px'],
    tableCellPaddingPx: ['--table-cell-padding', 'px'],
    tableMaskBlurPx: ['--table-mask-blur', 'px'],
    tableCaptionFontSizePx: ['--table-caption-size', 'px'],
    diagramTitleFontSizePx: ['--diagram-title-size', 'px'],
    hotspotPinSizePx: ['--hotspot-pin-size', 'px'],
    hotspotBorderRadiusPx: ['--hotspot-radius', 'px'],
    diagramCardPaddingPx: ['--diagram-card-padding', 'px'],
    revealTitleFontSizePx: ['--reveal-title-size', 'px'],
    revealStepGapPx: ['--reveal-step-gap', 'px'],
    revealStepPaddingPx: ['--reveal-step-padding', 'px'],
    revealStepRadiusPx: ['--reveal-step-radius', 'px'],
    revealUnlockBtnRadiusPx: ['--reveal-unlock-radius', 'px'],
    linkCardMaxWidthPx: ['--link-card-max-width', 'px'],
    linkUnderlineStyle: ['--link-underline', ''],
    linkCardPaddingPx: ['--link-card-padding', 'px'],
    linkCardRadiusPx: ['--link-card-radius', 'px'],
    linkTitleFontSizePx: ['--link-title-size', 'px'],
    linkExcerptMaxHeightPx: ['--link-excerpt-max-h', 'px'],
    arStackGapPx: ['--ar-stack-gap', 'px'],
    arBoxPaddingPx: ['--ar-box-padding', 'px'],
    arBoxRadiusPx: ['--ar-box-radius', 'px'],
    flashcardMinHeightPx: ['--flashcard-min-height', 'px'],
    rateBtnGapPx: ['--rate-btn-gap', 'px'],
    rateBtnRadiusPx: ['--rate-btn-radius', 'px'],
    blankInputMinWidthPx: ['--blank-input-min-width', 'px'],
    blankInputMaxWidthPx: ['--blank-input-max-width', 'px'],
    blankInputRadiusPx: ['--blank-input-radius', 'px'],
    errorChipRadiusPx: ['--error-chip-radius', 'px'],
    errorChipPaddingX: ['--error-chip-px', 'px'],
    diffCellPaddingPx: ['--diff-cell-padding', 'px'],
    diffCellRadiusPx: ['--diff-cell-radius', 'px'],
    diffBankChipSizePx: ['--diff-bank-chip-size', 'px'],
    diffBankChipRadiusPx: ['--diff-bank-chip-radius', 'px'],
    diffBankGapPx: ['--diff-bank-gap', 'px'],
    mechSlotGapPx: ['--mech-slot-gap', 'px'],
    mechZonePaddingPx: ['--mech-zone-padding', 'px'],
    mechSlotPaddingPx: ['--mech-slot-padding', 'px'],
    mechSlotRadiusPx: ['--mech-slot-radius', 'px'],
    mechChipFontSizePx: ['--mech-chip-size', 'px'],
    mechChipRadiusPx: ['--mech-chip-radius', 'px'],
    maskBoxRadiusPx: ['--mask-radius', 'px'],
    maskBadgeSizePx: ['--mask-badge-size', 'px'],
    maskBlurStrengthPx: ['--mask-blur', 'px'],
    relabelChipRadiusPx: ['--relabel-chip-radius', 'px'],
    bucketColumns: ['--bucket-columns', ''],
    bucketGapPx: ['--bucket-gap', 'px'],
    bucketMinHeightPx: ['--bucket-min-h', 'px'],
    bucketRadiusPx: ['--bucket-radius', 'px'],
    classifyChipRadiusPx: ['--classify-chip-radius', 'px'],
    matchGapPx: ['--match-gap', 'px'],
    matchCellRadiusPx: ['--match-cell-radius', 'px'],
    matchSlotBorderStyle: ['--match-slot-border-style', ''],
    matchChipRadiusPx: ['--match-chip-radius', 'px'],
    numericInputWidthPx: ['--numeric-input-width', 'px'],
    numericInputFontSizePx: ['--numeric-font-size', 'px'],
    numericInputRadiusPx: ['--numeric-radius', 'px'],
    numericInputAlign: ['--numeric-align', ''],
    caseStemMaxHeightPx: ['--case-stem-max-height', 'px'],
    caseSplitGapPx: ['--case-split-gap', 'px'],
    caseStemPaddingPx: ['--case-stem-padding', 'px'],
    caseStemRadiusPx: ['--case-stem-radius', 'px'],
    caseTabRadiusPx: ['--case-tab-radius', 'px']
  };
  Object.entries(map).forEach(([k, [cssVar, unit]]) => { if (l[k] !== undefined && l[k] !== '') el.style.setProperty(cssVar, l[k] + unit); });

  const colorMap = {
    cardBgColor: '--card-bg',
    cardBorderColor: '--card-border-color',
    typeTabTextColor: '--type-tab-color',
    typeTabBgColor: '--type-tab-bg',
    promptTextColor: '--prompt-color',
    bodyTextColor: '--body-color',
    figureBgColor: '--figure-bg',
    figcaptionColor: '--figcaption-color',
    checkBtnBgColor: '--check-btn-bg',
    explanationAccentColor: '--explanation-accent',
    inlineCodeTextColor: '--inline-code-color',
    inlineCodeBgColor: '--inline-code-bg',
    codeBlockAccentColor: '--code-block-accent',
    blockquoteAccentColor: '--blockquote-accent',
    blockquoteBgColor: '--blockquote-bg',
    calloutPearlColor: '--callout-pearl-custom',
    calloutClinicalColor: '--callout-clinical-custom',
    calloutWarningColor: '--callout-warning-custom',
    tableTitleColor: '--table-title-color',
    tableHeaderBgColor: '--table-header-bg',
    tableHeaderTextColor: '--table-header-color',
    tableHideableBgColor: '--table-hideable-bg-custom',
    tableHideableTextColor: '--table-hideable-color-custom',
    tableBorderColor: '--table-border-color',
    tableCaptionColor: '--table-caption-color',
    diagramTitleColor: '--diagram-title-color',
    hotspotColor: '--hotspot-color',
    diagramCardBorderColor: '--diagram-card-border',
    diagramCardTitleColor: '--diagram-card-title-color',
    revealTitleColor: '--reveal-title-color',
    revealNextAccentColor: '--reveal-next-accent',
    revealUnlockBtnColor: '--reveal-unlock-color',
    linkTextColor: '--link-color',
    linkCardBgColor: '--link-card-bg',
    linkBadgeColor: '--link-badge-color',
    optionSelectedColor: '--option-selected-color',
    arLabelColor: '--ar-label-color',
    sideLabelColor: '--side-label-color',
    blankInputBgColor: '--blank-input-bg',
    blankInputBorderColor: '--blank-input-border',
    errorChipBorderColor: '--error-chip-border',
    errorChipSelectedColor: '--error-chip-selected',
    diffHeaderBgColor: '--diff-header-bg',
    diffHeaderTextColor: '--diff-header-color',
    mechBadgeBgColor: '--mech-badge-bg',
    mechBadgeTextColor: '--mech-badge-color',
    maskSolidColor: '--mask-solid-color',
    bucketTitleColor: '--bucket-title-color',
    bucketBgColor: '--bucket-bg',
    classifyChipBgColor: '--classify-chip-bg',
    matchLeftBgColor: '--match-left-bg',
    numericUnitBgColor: '--numeric-unit-bg',
    numericUnitTextColor: '--numeric-unit-color',
    caseStemBgColor: '--case-stem-bg',
    caseBadgeColor: '--case-badge-color',
    caseTabActiveColor: '--case-tab-active-color'
  };
  Object.entries(colorMap).forEach(([k, cssVar]) => { if (k in l) setColorCssVar(el, cssVar, l[k]); });

  if ('promptFontFamily' in l) {
    const stack = MBY_FONT_STACKS[l.promptFontFamily] || '';
    if (stack) el.style.setProperty('--prompt-font-family', stack); else el.style.removeProperty('--prompt-font-family');
  }
  if ('bodyFontFamily' in l) {
    const stack = MBY_FONT_STACKS[l.bodyFontFamily] || '';
    if (stack) el.style.setProperty('--body-font-family', stack); else el.style.removeProperty('--body-font-family');
  }
  if (l.cardShadow) el.style.setProperty('--card-shadow', MBY_SHADOW_PRESETS[l.cardShadow] || 'none');
  if (l.matchColumnRatio) el.style.setProperty('--match-cols', MBY_MATCH_RATIOS[l.matchColumnRatio] || MBY_MATCH_RATIOS['1:1.2']);
  if (l.revealLockedOpacityPct) el.style.setProperty('--reveal-locked-opacity', String(Math.max(0.1, Math.min(1, Number(l.revealLockedOpacityPct) / 100))));
  if (l.showTypeTab !== undefined) el.dataset.showTypeTab = String(l.showTypeTab);
  if (l.showSideLabel !== undefined) el.dataset.showSideLabel = String(l.showSideLabel);
  if (l.tableZebraStriping !== undefined) el.dataset.zebra = String(l.tableZebraStriping);
  if (l.caseLayoutMode) el.dataset.caseLayout = String(l.caseLayoutMode);
  if (l.linkUnderlineStyle) el.dataset.linkUnderline = String(l.linkUnderlineStyle);
  if (l.tableHeaderPaddingPx) el.style.setProperty('--table-header-padding', l.tableHeaderPaddingPx + 'px');
  if ('calloutHeaderColor' in l) setColorCssVar(el, '--callout-header-color', l.calloutHeaderColor);
  const effectiveMediaAlign = l.mediaAlign || l.contentAlign;
  if (effectiveMediaAlign) {
    const alignMap = { left: 'flex-start', center: 'center', right: 'flex-end' };
    el.style.setProperty('--media-align', alignMap[effectiveMediaAlign] || 'center');
  }
}
function applyLinkRootLayoutVars(l, targetEl) {
  if (!l) return;
  const root = targetEl || document.documentElement;
  if (l.linkCardMaxWidthPx) root.style.setProperty('--link-card-max-width', l.linkCardMaxWidthPx + 'px');
  if (l.linkCardPaddingPx) root.style.setProperty('--link-card-padding', l.linkCardPaddingPx + 'px');
  if (l.linkCardRadiusPx) root.style.setProperty('--link-card-radius', l.linkCardRadiusPx + 'px');
  if (l.linkTitleFontSizePx) root.style.setProperty('--link-title-size', l.linkTitleFontSizePx + 'px');
  if (l.linkExcerptMaxHeightPx) root.style.setProperty('--link-excerpt-max-h', l.linkExcerptMaxHeightPx + 'px');
  if (l.linkUnderlineStyle) { root.style.setProperty('--link-underline', l.linkUnderlineStyle); root.dataset.linkUnderline = String(l.linkUnderlineStyle); }
  if ('linkTextColor' in l) setColorCssVar(root, '--link-color', l.linkTextColor);
  if ('linkCardBgColor' in l) setColorCssVar(root, '--link-card-bg', l.linkCardBgColor);
  if ('linkBadgeColor' in l) setColorCssVar(root, '--link-badge-color', l.linkBadgeColor);
}
function resolveSlideLayout(slide, baseProfileKey, specKey) {
  const key = baseProfileKey || (slide.kind === 'article' ? 'article' : (slide.kind === 'flashcard' ? 'flashcard' : 'mcq'));
  const sk = specKey || slide.kind;
  const profiles = typeof DATA !== 'undefined' && DATA.profiles ? DATA.profiles : {};
  return { ...(profiles[key] || {}), ...(sk && sk !== key ? (profiles[sk] || {}) : {}), ...(slide.layoutOverrides || {}) };
}
function createUpperTab(label) { return mk('div', 'mby-type-tab', label); }
""";

    public static string BuildEditorCoreJs() =>
        $"{BuildBaseCoreJs()}\n{AuxiliarySpecsCatalog.EditorMediaZoomJs}\n{AuxiliarySpecsCatalog.EditorGradedFeedbackJs}\n{QuestionSpecsSet1.FlashcardFlipJs}";
}
