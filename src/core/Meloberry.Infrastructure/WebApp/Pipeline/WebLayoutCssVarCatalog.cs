using System.Text.Json;
using Meloberry.Infrastructure.WebApp.Capabilities;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal enum LayoutCssVarKind
{
    Value,
    Color,
    Special
}

internal sealed record LayoutCssVarBinding(
    string PropertyName,
    LayoutCssVarKind Kind,
    string? CssVar = null,
    string Unit = "",
    IReadOnlyList<string>? RequiredFeatures = null);

internal static class WebLayoutCssVarCatalog
{
    private static readonly IReadOnlyList<string> Shared = [];
    private static readonly IReadOnlyList<string> Article = [WebCapabilities.Article];
    private static readonly IReadOnlyList<string> Graded = [WebCapabilities.GradedCore];
    private static readonly IReadOnlyList<string> ChoiceGrid = [WebCapabilities.ChoiceGrid];
    private static readonly IReadOnlyList<string> NativeLinks = [WebCapabilities.NativeLinks];
    private static readonly IReadOnlyList<string> CaseStudy = [WebCapabilities.CaseStudy];

    public static IReadOnlyList<LayoutCssVarBinding> All { get; } =
    [
        // Deck-global / JS-behavior / data-attribute properties
        new("themeMode", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("slideTransitionMs", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("defaultTextPosition", LayoutCssVarKind.Special, RequiredFeatures: ["flashcard"]),
        new("flipDurationMs", LayoutCssVarKind.Special, RequiredFeatures: ["flashcard"]),
        new("promptFontFamily", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("bodyFontFamily", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("cardShadow", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("matchColumnRatio", LayoutCssVarKind.Special, RequiredFeatures: ["match"]),
        new("revealLockedOpacityPct", LayoutCssVarKind.Special, RequiredFeatures: ["reveal"]),
        new("mediaAlign", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("showTypeTab", LayoutCssVarKind.Special, RequiredFeatures: Shared),
        new("showSideLabel", LayoutCssVarKind.Special, RequiredFeatures: ["flashcard"]),
        new("tableZebraStriping", LayoutCssVarKind.Special, RequiredFeatures: ["table", "diff"]),
        new("caseLayoutMode", LayoutCssVarKind.Special, RequiredFeatures: CaseStudy),

        // Shared card, typography & media value vars
        new("cardMaxWidthPx", LayoutCssVarKind.Value, "--card-max-width", "px", Shared),
        new("cardPaddingPx", LayoutCssVarKind.Value, "--card-padding", "px", Shared),
        new("cardBorderRadiusPx", LayoutCssVarKind.Value, "--card-radius", "px", Shared),
        new("cardBorderWidthPx", LayoutCssVarKind.Value, "--card-border-width", "px", Shared),
        new("typeTabFontSizePx", LayoutCssVarKind.Value, "--type-tab-font-size", "px", Shared),
        new("promptFontSizePx", LayoutCssVarKind.Value, "--prompt-font-size", "px", Shared),
        new("promptFontWeight", LayoutCssVarKind.Value, "--prompt-font-weight", "", Shared),
        new("promptLineHeight", LayoutCssVarKind.Value, "--prompt-line-height", "", Shared),
        new("bodyFontSizePx", LayoutCssVarKind.Value, "--body-font-size", "px", Shared),
        new("bodyLineHeight", LayoutCssVarKind.Value, "--body-line-height", "", Shared),
        new("imageMaxHeightPx", LayoutCssVarKind.Value, "--image-max-height", "px", Shared),
        new("imageBorderRadiusPx", LayoutCssVarKind.Value, "--image-radius", "px", Shared),
        new("figurePaddingPx", LayoutCssVarKind.Value, "--figure-padding", "px", Shared),
        new("figureBorderRadiusPx", LayoutCssVarKind.Value, "--figure-radius", "px", Shared),
        new("figcaptionFontSizePx", LayoutCssVarKind.Value, "--figcaption-size", "px", Shared),
        new("contentAlign", LayoutCssVarKind.Value, "--content-align", "", Shared),

        // Shared card, typography & media color vars
        new("cardBgColor", LayoutCssVarKind.Color, "--card-bg", RequiredFeatures: Shared),
        new("cardBorderColor", LayoutCssVarKind.Color, "--card-border-color", RequiredFeatures: Shared),
        new("typeTabTextColor", LayoutCssVarKind.Color, "--type-tab-color", RequiredFeatures: Shared),
        new("typeTabBgColor", LayoutCssVarKind.Color, "--type-tab-bg", RequiredFeatures: Shared),
        new("promptTextColor", LayoutCssVarKind.Color, "--prompt-color", RequiredFeatures: Shared),
        new("bodyTextColor", LayoutCssVarKind.Color, "--body-color", RequiredFeatures: Shared),
        new("figureBgColor", LayoutCssVarKind.Color, "--figure-bg", RequiredFeatures: Shared),
        new("figcaptionColor", LayoutCssVarKind.Color, "--figcaption-color", RequiredFeatures: Shared),

        // Shared graded action bar & explanation
        new("actionBtnRadiusPx", LayoutCssVarKind.Value, "--action-btn-radius", "px", Graded),
        new("explanationFontSizePx", LayoutCssVarKind.Value, "--explanation-size", "px", Graded),
        new("checkBtnBgColor", LayoutCssVarKind.Color, "--check-btn-bg", RequiredFeatures: Graded),
        new("explanationAccentColor", LayoutCssVarKind.Color, "--explanation-accent", RequiredFeatures: Graded),

        // Choice grid (mcq & assertion-reason)
        new("optionColumns", LayoutCssVarKind.Value, "--option-columns", "", ChoiceGrid),
        new("optionGapPx", LayoutCssVarKind.Value, "--option-gap", "px", ChoiceGrid),
        new("optionPaddingPx", LayoutCssVarKind.Value, "--option-padding", "px", ChoiceGrid),
        new("optionBorderRadiusPx", LayoutCssVarKind.Value, "--option-radius", "px", ChoiceGrid),
        new("optionSelectedColor", LayoutCssVarKind.Color, "--option-selected-color", RequiredFeatures: ChoiceGrid),

        // Article / Text
        new("blockSpacingPx", LayoutCssVarKind.Value, "--block-spacing", "px", Article),
        new("inlineCodeFontSizePct", LayoutCssVarKind.Value, "--inline-code-size", "%", Article),
        new("codeBlockFontSizePx", LayoutCssVarKind.Value, "--code-block-size", "px", Article),
        new("codeBlockPaddingPx", LayoutCssVarKind.Value, "--code-block-padding", "px", Article),
        new("codeBlockRadiusPx", LayoutCssVarKind.Value, "--code-block-radius", "px", Article),
        new("blockquoteBorderWidthPx", LayoutCssVarKind.Value, "--blockquote-border-w", "px", Article),
        new("inlineCodeTextColor", LayoutCssVarKind.Color, "--inline-code-color", RequiredFeatures: Article),
        new("inlineCodeBgColor", LayoutCssVarKind.Color, "--inline-code-bg", RequiredFeatures: Article),
        new("codeBlockAccentColor", LayoutCssVarKind.Color, "--code-block-accent", RequiredFeatures: Article),
        new("blockquoteAccentColor", LayoutCssVarKind.Color, "--blockquote-accent", RequiredFeatures: Article),
        new("blockquoteBgColor", LayoutCssVarKind.Color, "--blockquote-bg", RequiredFeatures: Article),

        // Callout
        new("calloutPaddingPx", LayoutCssVarKind.Value, "--callout-padding", "px", ["callout"]),
        new("calloutBorderRadiusPx", LayoutCssVarKind.Value, "--callout-radius", "px", ["callout"]),
        new("calloutAccentBarPx", LayoutCssVarKind.Value, "--callout-accent-bar", "px", ["callout"]),
        new("calloutHeaderFontSizePx", LayoutCssVarKind.Value, "--callout-header-size", "px", ["callout"]),
        new("calloutHeaderWeight", LayoutCssVarKind.Value, "--callout-header-weight", "", ["callout"]),
        new("calloutHeaderTransform", LayoutCssVarKind.Value, "--callout-header-transform", "", ["callout"]),
        new("calloutHeaderColor", LayoutCssVarKind.Color, "--callout-header-color", RequiredFeatures: ["callout"]),
        new("calloutPearlColor", LayoutCssVarKind.Color, "--callout-pearl-custom", RequiredFeatures: ["callout"]),
        new("calloutClinicalColor", LayoutCssVarKind.Color, "--callout-clinical-custom", RequiredFeatures: ["callout"]),
        new("calloutWarningColor", LayoutCssVarKind.Color, "--callout-warning-custom", RequiredFeatures: ["callout"]),

        // Table
        new("tableHeaderPaddingPx", LayoutCssVarKind.Value, "--table-header-padding", "px", ["table"]),
        new("tableTitleFontSizePx", LayoutCssVarKind.Value, "--table-title-size", "px", ["table"]),
        new("tableCellPaddingPx", LayoutCssVarKind.Value, "--table-cell-padding", "px", ["table"]),
        new("tableMaskBlurPx", LayoutCssVarKind.Value, "--table-mask-blur", "px", ["table"]),
        new("tableCaptionFontSizePx", LayoutCssVarKind.Value, "--table-caption-size", "px", ["table"]),
        new("tableTitleColor", LayoutCssVarKind.Color, "--table-title-color", RequiredFeatures: ["table"]),
        new("tableHeaderBgColor", LayoutCssVarKind.Color, "--table-header-bg", RequiredFeatures: ["table"]),
        new("tableHeaderTextColor", LayoutCssVarKind.Color, "--table-header-color", RequiredFeatures: ["table"]),
        new("tableHideableBgColor", LayoutCssVarKind.Color, "--table-hideable-bg-custom", RequiredFeatures: ["table"]),
        new("tableHideableTextColor", LayoutCssVarKind.Color, "--table-hideable-color-custom", RequiredFeatures: ["table"]),
        new("tableBorderColor", LayoutCssVarKind.Color, "--table-border-color", RequiredFeatures: ["table"]),
        new("tableCaptionColor", LayoutCssVarKind.Color, "--table-caption-color", RequiredFeatures: ["table"]),

        // Diagram Explore
        new("diagramTitleFontSizePx", LayoutCssVarKind.Value, "--diagram-title-size", "px", ["diagram-explore"]),
        new("hotspotPinSizePx", LayoutCssVarKind.Value, "--hotspot-pin-size", "px", ["diagram-explore"]),
        new("hotspotBorderRadiusPx", LayoutCssVarKind.Value, "--hotspot-radius", "px", ["diagram-explore"]),
        new("diagramCardPaddingPx", LayoutCssVarKind.Value, "--diagram-card-padding", "px", ["diagram-explore"]),
        new("diagramTitleColor", LayoutCssVarKind.Color, "--diagram-title-color", RequiredFeatures: ["diagram-explore"]),
        new("hotspotColor", LayoutCssVarKind.Color, "--hotspot-color", RequiredFeatures: ["diagram-explore"]),
        new("diagramCardBorderColor", LayoutCssVarKind.Color, "--diagram-card-border", RequiredFeatures: ["diagram-explore"]),
        new("diagramCardTitleColor", LayoutCssVarKind.Color, "--diagram-card-title-color", RequiredFeatures: ["diagram-explore"]),

        // Reveal
        new("revealTitleFontSizePx", LayoutCssVarKind.Value, "--reveal-title-size", "px", ["reveal"]),
        new("revealStepGapPx", LayoutCssVarKind.Value, "--reveal-step-gap", "px", ["reveal"]),
        new("revealStepPaddingPx", LayoutCssVarKind.Value, "--reveal-step-padding", "px", ["reveal"]),
        new("revealStepRadiusPx", LayoutCssVarKind.Value, "--reveal-step-radius", "px", ["reveal"]),
        new("revealUnlockBtnRadiusPx", LayoutCssVarKind.Value, "--reveal-unlock-radius", "px", ["reveal"]),
        new("revealTitleColor", LayoutCssVarKind.Color, "--reveal-title-color", RequiredFeatures: ["reveal"]),
        new("revealNextAccentColor", LayoutCssVarKind.Color, "--reveal-next-accent", RequiredFeatures: ["reveal"]),
        new("revealUnlockBtnColor", LayoutCssVarKind.Color, "--reveal-unlock-color", RequiredFeatures: ["reveal"]),

        // Native Links
        new("linkCardMaxWidthPx", LayoutCssVarKind.Value, "--link-card-max-width", "px", NativeLinks),
        new("linkUnderlineStyle", LayoutCssVarKind.Value, "--link-underline", "", NativeLinks),
        new("linkCardPaddingPx", LayoutCssVarKind.Value, "--link-card-padding", "px", NativeLinks),
        new("linkCardRadiusPx", LayoutCssVarKind.Value, "--link-card-radius", "px", NativeLinks),
        new("linkTitleFontSizePx", LayoutCssVarKind.Value, "--link-title-size", "px", NativeLinks),
        new("linkExcerptMaxHeightPx", LayoutCssVarKind.Value, "--link-excerpt-max-h", "px", NativeLinks),
        new("linkTextColor", LayoutCssVarKind.Color, "--link-color", RequiredFeatures: NativeLinks),
        new("linkCardBgColor", LayoutCssVarKind.Color, "--link-card-bg", RequiredFeatures: NativeLinks),
        new("linkBadgeColor", LayoutCssVarKind.Color, "--link-badge-color", RequiredFeatures: NativeLinks),

        // Assertion-Reason
        new("arStackGapPx", LayoutCssVarKind.Value, "--ar-stack-gap", "px", ["assertion-reason"]),
        new("arBoxPaddingPx", LayoutCssVarKind.Value, "--ar-box-padding", "px", ["assertion-reason"]),
        new("arBoxRadiusPx", LayoutCssVarKind.Value, "--ar-box-radius", "px", ["assertion-reason"]),
        new("arLabelColor", LayoutCssVarKind.Color, "--ar-label-color", RequiredFeatures: ["assertion-reason"]),

        // Flashcard
        new("flashcardMinHeightPx", LayoutCssVarKind.Value, "--flashcard-min-height", "px", ["flashcard"]),
        new("rateBtnGapPx", LayoutCssVarKind.Value, "--rate-btn-gap", "px", ["flashcard"]),
        new("rateBtnRadiusPx", LayoutCssVarKind.Value, "--rate-btn-radius", "px", ["flashcard"]),
        new("sideLabelColor", LayoutCssVarKind.Color, "--side-label-color", RequiredFeatures: ["flashcard"]),

        // Fill-Blank
        new("blankInputMinWidthPx", LayoutCssVarKind.Value, "--blank-input-min-width", "px", ["fill-blank"]),
        new("blankInputMaxWidthPx", LayoutCssVarKind.Value, "--blank-input-max-width", "px", ["fill-blank"]),
        new("blankInputRadiusPx", LayoutCssVarKind.Value, "--blank-input-radius", "px", ["fill-blank"]),
        new("blankInputBgColor", LayoutCssVarKind.Color, "--blank-input-bg", RequiredFeatures: ["fill-blank"]),
        new("blankInputBorderColor", LayoutCssVarKind.Color, "--blank-input-border", RequiredFeatures: ["fill-blank"]),

        // Spot-Error
        new("errorChipRadiusPx", LayoutCssVarKind.Value, "--error-chip-radius", "px", ["spot-error"]),
        new("errorChipPaddingX", LayoutCssVarKind.Value, "--error-chip-px", "px", ["spot-error"]),
        new("errorChipBorderColor", LayoutCssVarKind.Color, "--error-chip-border", RequiredFeatures: ["spot-error"]),
        new("errorChipSelectedColor", LayoutCssVarKind.Color, "--error-chip-selected", RequiredFeatures: ["spot-error"]),

        // Diff
        new("diffCellPaddingPx", LayoutCssVarKind.Value, "--diff-cell-padding", "px", ["diff"]),
        new("diffCellRadiusPx", LayoutCssVarKind.Value, "--diff-cell-radius", "px", ["diff"]),
        new("diffBankChipSizePx", LayoutCssVarKind.Value, "--diff-bank-chip-size", "px", ["diff"]),
        new("diffBankChipRadiusPx", LayoutCssVarKind.Value, "--diff-bank-chip-radius", "px", ["diff"]),
        new("diffBankGapPx", LayoutCssVarKind.Value, "--diff-bank-gap", "px", ["diff"]),
        new("diffHeaderBgColor", LayoutCssVarKind.Color, "--diff-header-bg", RequiredFeatures: ["diff"]),
        new("diffHeaderTextColor", LayoutCssVarKind.Color, "--diff-header-color", RequiredFeatures: ["diff"]),

        // Mechanism
        new("mechSlotGapPx", LayoutCssVarKind.Value, "--mech-slot-gap", "px", ["mechanism"]),
        new("mechZonePaddingPx", LayoutCssVarKind.Value, "--mech-zone-padding", "px", ["mechanism"]),
        new("mechSlotPaddingPx", LayoutCssVarKind.Value, "--mech-slot-padding", "px", ["mechanism"]),
        new("mechSlotRadiusPx", LayoutCssVarKind.Value, "--mech-slot-radius", "px", ["mechanism"]),
        new("mechChipFontSizePx", LayoutCssVarKind.Value, "--mech-chip-size", "px", ["mechanism"]),
        new("mechChipRadiusPx", LayoutCssVarKind.Value, "--mech-chip-radius", "px", ["mechanism"]),
        new("mechBadgeBgColor", LayoutCssVarKind.Color, "--mech-badge-bg", RequiredFeatures: ["mechanism"]),
        new("mechBadgeTextColor", LayoutCssVarKind.Color, "--mech-badge-color", RequiredFeatures: ["mechanism"]),

        // Relabel
        new("maskBoxRadiusPx", LayoutCssVarKind.Value, "--mask-radius", "px", ["relabel"]),
        new("maskBadgeSizePx", LayoutCssVarKind.Value, "--mask-badge-size", "px", ["relabel"]),
        new("maskBlurStrengthPx", LayoutCssVarKind.Value, "--mask-blur", "px", ["relabel"]),
        new("relabelChipRadiusPx", LayoutCssVarKind.Value, "--relabel-chip-radius", "px", ["relabel"]),
        new("maskSolidColor", LayoutCssVarKind.Color, "--mask-solid-color", RequiredFeatures: ["relabel"]),

        // Classify
        new("bucketColumns", LayoutCssVarKind.Value, "--bucket-columns", "", ["classify"]),
        new("bucketGapPx", LayoutCssVarKind.Value, "--bucket-gap", "px", ["classify"]),
        new("bucketMinHeightPx", LayoutCssVarKind.Value, "--bucket-min-h", "px", ["classify"]),
        new("bucketRadiusPx", LayoutCssVarKind.Value, "--bucket-radius", "px", ["classify"]),
        new("classifyChipRadiusPx", LayoutCssVarKind.Value, "--classify-chip-radius", "px", ["classify"]),
        new("bucketTitleColor", LayoutCssVarKind.Color, "--bucket-title-color", RequiredFeatures: ["classify"]),
        new("bucketBgColor", LayoutCssVarKind.Color, "--bucket-bg", RequiredFeatures: ["classify"]),
        new("classifyChipBgColor", LayoutCssVarKind.Color, "--classify-chip-bg", RequiredFeatures: ["classify"]),

        // Match
        new("matchGapPx", LayoutCssVarKind.Value, "--match-gap", "px", ["match"]),
        new("matchCellRadiusPx", LayoutCssVarKind.Value, "--match-cell-radius", "px", ["match"]),
        new("matchSlotBorderStyle", LayoutCssVarKind.Value, "--match-slot-border-style", "", ["match"]),
        new("matchChipRadiusPx", LayoutCssVarKind.Value, "--match-chip-radius", "px", ["match"]),
        new("matchLeftBgColor", LayoutCssVarKind.Color, "--match-left-bg", RequiredFeatures: ["match"]),

        // Numeric
        new("numericInputWidthPx", LayoutCssVarKind.Value, "--numeric-input-width", "px", ["numeric"]),
        new("numericInputFontSizePx", LayoutCssVarKind.Value, "--numeric-font-size", "px", ["numeric"]),
        new("numericInputRadiusPx", LayoutCssVarKind.Value, "--numeric-radius", "px", ["numeric"]),
        new("numericInputAlign", LayoutCssVarKind.Value, "--numeric-align", "", ["numeric"]),
        new("numericUnitBgColor", LayoutCssVarKind.Color, "--numeric-unit-bg", RequiredFeatures: ["numeric"]),
        new("numericUnitTextColor", LayoutCssVarKind.Color, "--numeric-unit-color", RequiredFeatures: ["numeric"]),

        // Case Study
        new("caseStemMaxHeightPx", LayoutCssVarKind.Value, "--case-stem-max-height", "px", CaseStudy),
        new("caseSplitGapPx", LayoutCssVarKind.Value, "--case-split-gap", "px", CaseStudy),
        new("caseStemPaddingPx", LayoutCssVarKind.Value, "--case-stem-padding", "px", CaseStudy),
        new("caseStemRadiusPx", LayoutCssVarKind.Value, "--case-stem-radius", "px", CaseStudy),
        new("caseTabRadiusPx", LayoutCssVarKind.Value, "--case-tab-radius", "px", CaseStudy),
        new("caseStemBgColor", LayoutCssVarKind.Color, "--case-stem-bg", RequiredFeatures: CaseStudy),
        new("caseBadgeColor", LayoutCssVarKind.Color, "--case-badge-color", RequiredFeatures: CaseStudy),
        new("caseTabActiveColor", LayoutCssVarKind.Color, "--case-tab-active-color", RequiredFeatures: CaseStudy)
    ];

    private static bool IsActiveFor(LayoutCssVarBinding binding, WebAppFeatureSet features)
    {
        if (binding.RequiredFeatures is null || binding.RequiredFeatures.Count == 0)
            return true;
        foreach (var req in binding.RequiredFeatures)
        {
            if (features.Has(req))
                return true;
        }
        return false;
    }

    public static string BuildCssVarBootstrapJs(WebAppFeatureSet features)
    {
        var valueMap = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var colorMap = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var b in All)
        {
            if (!IsActiveFor(b, features) || string.IsNullOrEmpty(b.CssVar))
                continue;

            if (b.Kind == LayoutCssVarKind.Value)
                valueMap[b.PropertyName] = [b.CssVar, b.Unit];
            else if (b.Kind == LayoutCssVarKind.Color)
                colorMap[b.PropertyName] = b.CssVar;
        }

        return $"window.MBY_LAYOUT_VAR_MAP={JsonSerializer.Serialize(valueMap)};window.MBY_COLOR_VAR_MAP={JsonSerializer.Serialize(colorMap)};";
    }
}
