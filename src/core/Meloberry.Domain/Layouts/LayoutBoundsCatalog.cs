using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Layouts;

public enum LayoutPropertyType { Integer, Enum, Boolean, Color }

public sealed record LayoutPropertySpec(
    string Name,
    string Description,
    LayoutPropertyType ValueType,
    int? MinValue,
    int? MaxValue,
    IReadOnlyList<string> AllowedValues,
    string DefaultValue,
    IReadOnlyList<string> ApplicableTargets);

public static class LayoutBoundsCatalog
{
    public static readonly IReadOnlyList<string> SupportedTargets = ["mcq", "flashcard", "article"];
    public static readonly IReadOnlyList<string> ArticleSpecTargets = ContentTopicCatalog.ArticleTopics;
    public static readonly IReadOnlyList<string> QuizSpecTargets = ContentTopicCatalog.QuizTopics;
    public static readonly IReadOnlyList<string> AllSpecTargets = ContentTopicCatalog.AllTopics;
    public static readonly IReadOnlyList<string> AllValidTargets = [.. SupportedTargets, .. ArticleSpecTargets, .. QuizSpecTargets.Where(t => !SupportedTargets.Contains(t, StringComparer.OrdinalIgnoreCase))];
    public static readonly IReadOnlyList<string> GlobalOnlyProperties = ["themeMode", "slideTransitionMs"];

    private static readonly IReadOnlyList<string> ArticleAndSpecTargets = ["article", .. ArticleSpecTargets];
    private static readonly IReadOnlyList<string> GradedQuizTargets = [.. QuizSpecTargets.Where(t => !string.Equals(t, "flashcard", StringComparison.OrdinalIgnoreCase))];
    private static readonly IReadOnlyList<string> TextTargets = ["article", "text"];
    private static readonly IReadOnlyList<string> CalloutTargets = ["article", "callout"];
    private static readonly IReadOnlyList<string> TableTargets = ["article", "table"];
    private static readonly IReadOnlyList<string> TableZebraTargets = ["article", "table", "diff"];
    private static readonly IReadOnlyList<string> FontFamilies = ["system", "serif", "editorial", "geometric", "mono"];

    private static readonly IReadOnlyList<LayoutPropertySpec> AllSpecs =
    [
        // Existing core & per-spec layout properties
        new("cardMaxWidthPx", "Maximum card container width in pixels", LayoutPropertyType.Integer, 480, 1400, [], "840", AllValidTargets),
        new("cardPaddingPx", "Inner card padding in pixels", LayoutPropertyType.Integer, 12, 64, [], "32", AllValidTargets),
        new("promptFontSizePx", "Prompt / heading font size in pixels", LayoutPropertyType.Integer, 14, 42, [], "22", AllValidTargets),
        new("bodyFontSizePx", "Body / option font size in pixels", LayoutPropertyType.Integer, 12, 28, [], "16", AllValidTargets),
        new("imageMaxHeightPx", "Maximum rendered image height in pixels", LayoutPropertyType.Integer, 120, 800, [], "360", AllValidTargets),
        new("slideTransitionMs", "Horizontal slide animation duration in milliseconds", LayoutPropertyType.Integer, 100, 1200, [], "380", AllValidTargets),
        new("contentAlign", "Horizontal text and content alignment", LayoutPropertyType.Enum, null, null, ["left", "center", "right"], "left", AllValidTargets),
        new("themeMode", "WebApp color theme", LayoutPropertyType.Enum, null, null, ["berry", "light", "dark", "paper"], "berry", AllValidTargets),
        new("optionColumns", "Number of columns for MCQ options", LayoutPropertyType.Integer, 1, 2, [], "1", ["mcq", "assertion-reason"]),
        new("optionGapPx", "Vertical/grid gap between MCQ options in pixels", LayoutPropertyType.Integer, 6, 32, [], "12", ["mcq", "assertion-reason"]),
        new("defaultTextPosition", "Default flashcard text vs image stacking", LayoutPropertyType.Enum, null, null, ["belowImage", "aboveImage"], "belowImage", ["flashcard"]),
        new("flipDurationMs", "Flashcard 3D flip animation duration in milliseconds", LayoutPropertyType.Integer, 150, 1000, [], "450", ["flashcard"]),
        new("blockSpacingPx", "Vertical spacing between article blocks in pixels", LayoutPropertyType.Integer, 8, 48, [], "20", ArticleAndSpecTargets),
        new("hotspotPinSizePx", "Hotspot pin diameter in pixels for diagram-explore", LayoutPropertyType.Integer, 16, 40, [], "26", ["diagram-explore"]),
        new("revealStepGapPx", "Vertical gap between reveal steps in pixels", LayoutPropertyType.Integer, 6, 32, [], "14", ["reveal"]),
        new("linkCardMaxWidthPx", "Maximum width of link popover cards in pixels", LayoutPropertyType.Integer, 320, 900, [], "560", ["link"]),
        new("blankInputMinWidthPx", "Minimum width of fill-blank input fields in pixels", LayoutPropertyType.Integer, 72, 260, [], "120", ["fill-blank"]),
        new("bucketColumns", "Number of bucket columns for classify questions", LayoutPropertyType.Integer, 1, 3, [], "2", ["classify"]),
        new("matchGapPx", "Vertical gap between matching pairs in pixels", LayoutPropertyType.Integer, 6, 28, [], "12", ["match"]),
        new("numericInputWidthPx", "Width of numeric answer input in pixels", LayoutPropertyType.Integer, 100, 360, [], "180", ["numeric"]),
        new("caseStemMaxHeightPx", "Maximum scrollable height of case vignette stem in pixels", LayoutPropertyType.Integer, 160, 640, [], "320", ["case"]),

        // Shared Card Frame
        new("cardBorderRadiusPx", "Card outer corner radius in pixels", LayoutPropertyType.Integer, 0, 32, [], "18", AllValidTargets),
        new("cardBorderWidthPx", "Card border thickness in pixels", LayoutPropertyType.Integer, 0, 4, [], "1", AllValidTargets),
        new("cardBgColor", "Card surface background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),
        new("cardBorderColor", "Card border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),
        new("cardShadow", "Card elevation shadow preset", LayoutPropertyType.Enum, null, null, ["none", "subtle", "elevated"], "none", AllValidTargets),

        // Shared Type Tab
        new("showTypeTab", "Show or hide the top card type tab", LayoutPropertyType.Boolean, null, null, [], "true", AllValidTargets),
        new("typeTabFontSizePx", "Type tab label font size in pixels", LayoutPropertyType.Integer, 9, 16, [], "11", AllValidTargets),
        new("typeTabTextColor", "Type tab text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),
        new("typeTabBgColor", "Type tab background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),

        // Shared Heading / Prompt Typography
        new("promptFontFamily", "Heading and prompt font family preset", LayoutPropertyType.Enum, null, null, FontFamilies, "system", AllValidTargets),
        new("promptFontWeight", "Heading and prompt font weight", LayoutPropertyType.Enum, null, null, ["500", "600", "700", "800"], "700", AllValidTargets),
        new("promptLineHeight", "Heading and prompt line height", LayoutPropertyType.Enum, null, null, ["1.2", "1.35", "1.45", "1.6", "1.8"], "1.45", AllValidTargets),
        new("promptTextColor", "Heading and prompt text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),

        // Shared Body Typography
        new("bodyFontFamily", "Body text font family preset", LayoutPropertyType.Enum, null, null, FontFamilies, "system", AllValidTargets),
        new("bodyLineHeight", "Body text line height", LayoutPropertyType.Enum, null, null, ["1.35", "1.5", "1.55", "1.65", "1.8"], "1.55", AllValidTargets),
        new("bodyTextColor", "Body text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),

        // Shared Media & Figure
        new("mediaAlign", "Horizontal alignment of media figures and captions", LayoutPropertyType.Enum, null, null, ["left", "center", "right"], "center", AllValidTargets),
        new("imageBorderRadiusPx", "Rendered image corner radius in pixels", LayoutPropertyType.Integer, 0, 24, [], "12", AllValidTargets),
        new("figurePaddingPx", "Inner padding of figure containers in pixels", LayoutPropertyType.Integer, 0, 24, [], "10", AllValidTargets),
        new("figureBorderRadiusPx", "Figure container corner radius in pixels", LayoutPropertyType.Integer, 0, 24, [], "14", AllValidTargets),
        new("figureBgColor", "Figure container background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),
        new("figcaptionFontSizePx", "Figure caption font size in pixels", LayoutPropertyType.Integer, 11, 18, [], "14", AllValidTargets),
        new("figcaptionColor", "Figure caption text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", AllValidTargets),

        // Shared Graded Action Bar & Explanation
        new("actionBtnRadiusPx", "Action button corner radius in pixels", LayoutPropertyType.Integer, 4, 24, [], "10", GradedQuizTargets),
        new("checkBtnBgColor", "Primary Check Answer button background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", GradedQuizTargets),
        new("explanationFontSizePx", "Explanation box text size in pixels", LayoutPropertyType.Integer, 12, 22, [], "15", GradedQuizTargets),
        new("explanationAccentColor", "Explanation box accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", GradedQuizTargets),

        // Per-Spec: text
        new("inlineCodeFontSizePct", "Inline code font size percentage relative to surrounding text", LayoutPropertyType.Integer, 75, 110, [], "90", TextTargets),
        new("inlineCodeTextColor", "Inline code text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TextTargets),
        new("inlineCodeBgColor", "Inline code background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TextTargets),
        new("codeBlockFontSizePx", "Fenced code block font size in pixels", LayoutPropertyType.Integer, 11, 20, [], "14", TextTargets),
        new("codeBlockPaddingPx", "Fenced code block padding in pixels", LayoutPropertyType.Integer, 8, 28, [], "16", TextTargets),
        new("codeBlockAccentColor", "Fenced code block left accent border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TextTargets),
        new("codeBlockRadiusPx", "Fenced code block corner radius in pixels", LayoutPropertyType.Integer, 4, 20, [], "12", TextTargets),
        new("blockquoteBorderWidthPx", "Blockquote left border width in pixels", LayoutPropertyType.Integer, 2, 8, [], "4", TextTargets),
        new("blockquoteAccentColor", "Blockquote left accent border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TextTargets),
        new("blockquoteBgColor", "Blockquote background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TextTargets),

        // Per-Spec: callout
        new("calloutPaddingPx", "Callout inner padding in pixels", LayoutPropertyType.Integer, 8, 28, [], "16", CalloutTargets),
        new("calloutBorderRadiusPx", "Callout corner radius in pixels", LayoutPropertyType.Integer, 4, 24, [], "12", CalloutTargets),
        new("calloutAccentBarPx", "Callout left accent bar width in pixels", LayoutPropertyType.Integer, 0, 8, [], "4", CalloutTargets),
        new("calloutHeaderFontSizePx", "Callout header font size in pixels", LayoutPropertyType.Integer, 10, 18, [], "12", CalloutTargets),
        new("calloutHeaderWeight", "Callout header font weight", LayoutPropertyType.Enum, null, null, ["600", "700", "800"], "800", CalloutTargets),
        new("calloutHeaderTransform", "Callout header text casing", LayoutPropertyType.Enum, null, null, ["uppercase", "none"], "uppercase", CalloutTargets),
        new("calloutHeaderColor", "Callout header text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", CalloutTargets),
        new("calloutPearlColor", "Pearl callout accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", CalloutTargets),
        new("calloutClinicalColor", "Clinical callout accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", CalloutTargets),
        new("calloutWarningColor", "Warning callout accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", CalloutTargets),

        // Per-Spec: table (+ shared zebra striping with diff)
        new("tableHeaderPaddingPx", "Table header cell padding in pixels", LayoutPropertyType.Integer, 4, 24, [], "10", TableTargets),
        new("tableTitleFontSizePx", "Table toolbar title font size in pixels", LayoutPropertyType.Integer, 12, 22, [], "14", TableTargets),
        new("tableTitleColor", "Table toolbar title color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),
        new("tableHeaderBgColor", "Table header row background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),
        new("tableHeaderTextColor", "Table header row text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),
        new("tableCellPaddingPx", "Table cell padding in pixels", LayoutPropertyType.Integer, 6, 20, [], "12", TableTargets),
        new("tableHideableBgColor", "Hideable table column header background ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),
        new("tableHideableTextColor", "Hideable table column header text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),
        new("tableMaskBlurPx", "Blur radius in pixels for hidden recall table cells", LayoutPropertyType.Integer, 3, 12, [], "6", TableTargets),
        new("tableZebraStriping", "Enable alternating row zebra striping on tables", LayoutPropertyType.Boolean, null, null, [], "true", TableZebraTargets),
        new("tableBorderColor", "Table border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),
        new("tableCaptionFontSizePx", "Table caption and footnote font size in pixels", LayoutPropertyType.Integer, 10, 16, [], "12", TableTargets),
        new("tableCaptionColor", "Table caption and footnote text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", TableTargets),

        // Per-Spec: diagram-explore
        new("diagramTitleFontSizePx", "Diagram explore title font size in pixels", LayoutPropertyType.Integer, 13, 24, [], "15", ["diagram-explore"]),
        new("diagramTitleColor", "Diagram explore title color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["diagram-explore"]),
        new("hotspotColor", "Hotspot pin and border accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["diagram-explore"]),
        new("hotspotBorderRadiusPx", "Hotspot outline corner radius in pixels", LayoutPropertyType.Integer, 4, 999, [], "8", ["diagram-explore"]),
        new("diagramCardPaddingPx", "Diagram info card padding in pixels", LayoutPropertyType.Integer, 8, 24, [], "14", ["diagram-explore"]),
        new("diagramCardBorderColor", "Diagram info card border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["diagram-explore"]),
        new("diagramCardTitleColor", "Diagram info card title color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["diagram-explore"]),

        // Per-Spec: reveal
        new("revealTitleFontSizePx", "Reveal block title font size in pixels", LayoutPropertyType.Integer, 13, 24, [], "15", ["reveal"]),
        new("revealTitleColor", "Reveal block title color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["reveal"]),
        new("revealStepPaddingPx", "Reveal step card padding in pixels", LayoutPropertyType.Integer, 8, 22, [], "12", ["reveal"]),
        new("revealStepRadiusPx", "Reveal step card corner radius in pixels", LayoutPropertyType.Integer, 6, 20, [], "12", ["reveal"]),
        new("revealNextAccentColor", "Next-to-reveal step accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["reveal"]),
        new("revealLockedOpacityPct", "Locked reveal step opacity percentage", LayoutPropertyType.Integer, 25, 85, [], "55", ["reveal"]),
        new("revealUnlockBtnColor", "Reveal unlock button accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["reveal"]),
        new("revealUnlockBtnRadiusPx", "Reveal unlock button corner radius in pixels", LayoutPropertyType.Integer, 6, 999, [], "999", ["reveal"]),

        // Per-Spec: link
        new("linkTextColor", "Inline reference link text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["link"]),
        new("linkUnderlineStyle", "Inline reference link underline style", LayoutPropertyType.Enum, null, null, ["dotted", "solid", "dashed", "none"], "dotted", ["link"]),
        new("linkCardPaddingPx", "Link popover card padding in pixels", LayoutPropertyType.Integer, 10, 24, [], "16", ["link"]),
        new("linkCardRadiusPx", "Link popover card corner radius in pixels", LayoutPropertyType.Integer, 6, 24, [], "14", ["link"]),
        new("linkCardBgColor", "Link popover card background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["link"]),
        new("linkTitleFontSizePx", "Link popover title font size in pixels", LayoutPropertyType.Integer, 13, 22, [], "15", ["link"]),
        new("linkBadgeColor", "Link popover badge accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["link"]),
        new("linkExcerptMaxHeightPx", "Link popover excerpt max height in pixels", LayoutPropertyType.Integer, 80, 260, [], "145", ["link"]),

        // Per-Spec: mcq & assertion-reason
        new("optionPaddingPx", "Choice option button padding in pixels", LayoutPropertyType.Integer, 8, 24, [], "15", ["mcq", "assertion-reason"]),
        new("optionBorderRadiusPx", "Choice option button corner radius in pixels", LayoutPropertyType.Integer, 6, 20, [], "12", ["mcq", "assertion-reason"]),
        new("optionSelectedColor", "Selected choice option accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["mcq", "assertion-reason"]),

        // Per-Spec: assertion-reason
        new("arStackGapPx", "Vertical gap between Assertion and Reason boxes in pixels", LayoutPropertyType.Integer, 6, 28, [], "10", ["assertion-reason"]),
        new("arBoxPaddingPx", "Assertion / Reason box inner padding in pixels", LayoutPropertyType.Integer, 8, 24, [], "14", ["assertion-reason"]),
        new("arBoxRadiusPx", "Assertion / Reason box corner radius in pixels", LayoutPropertyType.Integer, 6, 20, [], "12", ["assertion-reason"]),
        new("arLabelColor", "Assertion / Reason label accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["assertion-reason"]),

        // Per-Spec: flashcard
        new("flashcardMinHeightPx", "Minimum height of flashcard faces in pixels", LayoutPropertyType.Integer, 180, 480, [], "270", ["flashcard"]),
        new("rateBtnGapPx", "Gap between flashcard rating buttons in pixels", LayoutPropertyType.Integer, 6, 24, [], "12", ["flashcard"]),
        new("rateBtnRadiusPx", "Flashcard rating button corner radius in pixels", LayoutPropertyType.Integer, 4, 20, [], "8", ["flashcard"]),
        new("showSideLabel", "Show or hide Front/Back side label on flashcard", LayoutPropertyType.Boolean, null, null, [], "true", ["flashcard"]),
        new("sideLabelColor", "Flashcard Front/Back side label color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["flashcard"]),

        // Per-Spec: fill-blank
        new("blankInputMaxWidthPx", "Maximum width of fill-blank input fields in pixels", LayoutPropertyType.Integer, 160, 400, [], "240", ["fill-blank"]),
        new("blankInputRadiusPx", "Fill-blank input corner radius in pixels", LayoutPropertyType.Integer, 4, 16, [], "8", ["fill-blank"]),
        new("blankInputBgColor", "Fill-blank input background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["fill-blank"]),
        new("blankInputBorderColor", "Fill-blank input border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["fill-blank"]),

        // Per-Spec: spot-error
        new("errorChipRadiusPx", "Spot-error candidate chip corner radius in pixels", LayoutPropertyType.Integer, 4, 16, [], "6", ["spot-error"]),
        new("errorChipPaddingX", "Spot-error candidate chip horizontal padding in pixels", LayoutPropertyType.Integer, 4, 14, [], "6", ["spot-error"]),
        new("errorChipBorderColor", "Spot-error candidate chip border color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["spot-error"]),
        new("errorChipSelectedColor", "Spot-error selected chip accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["spot-error"]),

        // Per-Spec: diff
        new("diffHeaderBgColor", "Diff table header background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["diff"]),
        new("diffHeaderTextColor", "Diff table header text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["diff"]),
        new("diffCellPaddingPx", "Diff table cell padding in pixels", LayoutPropertyType.Integer, 6, 20, [], "11", ["diff"]),
        new("diffCellRadiusPx", "Diff interactive cell button corner radius in pixels", LayoutPropertyType.Integer, 4, 16, [], "9", ["diff"]),
        new("diffBankChipSizePx", "Diff word bank chip font size in pixels", LayoutPropertyType.Integer, 11, 18, [], "13", ["diff"]),
        new("diffBankChipRadiusPx", "Diff word bank chip corner radius in pixels", LayoutPropertyType.Integer, 6, 999, [], "999", ["diff"]),
        new("diffBankGapPx", "Gap between diff word bank chips in pixels", LayoutPropertyType.Integer, 4, 16, [], "8", ["diff"]),

        // Per-Spec: mechanism
        new("mechSlotGapPx", "Vertical gap between mechanism sequence slots in pixels", LayoutPropertyType.Integer, 4, 20, [], "8", ["mechanism"]),
        new("mechZonePaddingPx", "Mechanism bank and sequence zone padding in pixels", LayoutPropertyType.Integer, 8, 20, [], "12", ["mechanism"]),
        new("mechSlotPaddingPx", "Mechanism sequence slot inner padding in pixels", LayoutPropertyType.Integer, 6, 18, [], "11", ["mechanism"]),
        new("mechSlotRadiusPx", "Mechanism sequence slot corner radius in pixels", LayoutPropertyType.Integer, 6, 18, [], "10", ["mechanism"]),
        new("mechBadgeBgColor", "Mechanism step number badge background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["mechanism"]),
        new("mechBadgeTextColor", "Mechanism step number badge text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["mechanism"]),
        new("mechChipFontSizePx", "Mechanism bank step chip font size in pixels", LayoutPropertyType.Integer, 12, 18, [], "14", ["mechanism"]),
        new("mechChipRadiusPx", "Mechanism bank step chip corner radius in pixels", LayoutPropertyType.Integer, 6, 20, [], "10", ["mechanism"]),

        // Per-Spec: relabel
        new("maskBoxRadiusPx", "Relabel occlusion mask box corner radius in pixels", LayoutPropertyType.Integer, 0, 16, [], "6", ["relabel"]),
        new("maskSolidColor", "Relabel solid mask background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["relabel"]),
        new("maskBadgeSizePx", "Relabel mask number badge size in pixels", LayoutPropertyType.Integer, 16, 32, [], "18", ["relabel"]),
        new("maskBlurStrengthPx", "Relabel blur mask filter strength in pixels", LayoutPropertyType.Integer, 4, 16, [], "8", ["relabel"]),
        new("relabelChipRadiusPx", "Relabel label bank chip corner radius in pixels", LayoutPropertyType.Integer, 6, 999, [], "999", ["relabel"]),

        // Per-Spec: classify
        new("bucketGapPx", "Grid gap between classification buckets in pixels", LayoutPropertyType.Integer, 6, 24, [], "10", ["classify"]),
        new("bucketMinHeightPx", "Minimum height of classification buckets in pixels", LayoutPropertyType.Integer, 72, 220, [], "96", ["classify"]),
        new("bucketRadiusPx", "Classification bucket corner radius in pixels", LayoutPropertyType.Integer, 6, 20, [], "12", ["classify"]),
        new("bucketTitleColor", "Classification bucket title color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["classify"]),
        new("bucketBgColor", "Classification bucket background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["classify"]),
        new("classifyChipRadiusPx", "Classification item chip corner radius in pixels", LayoutPropertyType.Integer, 6, 999, [], "999", ["classify"]),
        new("classifyChipBgColor", "Classification item chip background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["classify"]),

        // Per-Spec: match
        new("matchColumnRatio", "Left-to-right column width ratio for matching pairs", LayoutPropertyType.Enum, null, null, ["1:1", "1:1.2", "1:1.5"], "1:1.2", ["match"]),
        new("matchCellRadiusPx", "Match left/right cell corner radius in pixels", LayoutPropertyType.Integer, 6, 18, [], "10", ["match"]),
        new("matchLeftBgColor", "Match left prompt cell background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["match"]),
        new("matchSlotBorderStyle", "Match target slot border style", LayoutPropertyType.Enum, null, null, ["dashed", "solid"], "dashed", ["match"]),
        new("matchChipRadiusPx", "Match option bank chip corner radius in pixels", LayoutPropertyType.Integer, 6, 999, [], "999", ["match"]),

        // Per-Spec: numeric
        new("numericInputFontSizePx", "Numeric answer input font size in pixels", LayoutPropertyType.Integer, 13, 24, [], "15", ["numeric"]),
        new("numericInputRadiusPx", "Numeric answer input corner radius in pixels", LayoutPropertyType.Integer, 4, 18, [], "10", ["numeric"]),
        new("numericInputAlign", "Numeric answer input text alignment", LayoutPropertyType.Enum, null, null, ["left", "center", "right"], "left", ["numeric"]),
        new("numericUnitBgColor", "Numeric unit badge background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["numeric"]),
        new("numericUnitTextColor", "Numeric unit badge text color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["numeric"]),

        // Per-Spec: case
        new("caseLayoutMode", "Case study stem vs sub-question layout mode", LayoutPropertyType.Enum, null, null, ["auto", "split", "stacked"], "auto", ["case"]),
        new("caseSplitGapPx", "Gap between case vignette stem and sub-questions in pixels", LayoutPropertyType.Integer, 8, 28, [], "12", ["case"]),
        new("caseStemPaddingPx", "Case vignette stem inner padding in pixels", LayoutPropertyType.Integer, 8, 24, [], "14", ["case"]),
        new("caseStemRadiusPx", "Case vignette stem corner radius in pixels", LayoutPropertyType.Integer, 6, 20, [], "12", ["case"]),
        new("caseStemBgColor", "Case vignette stem background color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["case"]),
        new("caseBadgeColor", "Case stem badge accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["case"]),
        new("caseTabRadiusPx", "Case part tab pill corner radius in pixels", LayoutPropertyType.Integer, 6, 999, [], "999", ["case"]),
        new("caseTabActiveColor", "Active case part tab accent color ('theme' or #RRGGBB)", LayoutPropertyType.Color, null, null, [], "theme", ["case"])
    ];

    public static bool IsBaseProfileTarget(string targetType) =>
        SupportedTargets.Contains(targetType.Trim(), StringComparer.OrdinalIgnoreCase);

    public static string GetBaseProfileForTarget(string targetType)
    {
        var normalized = targetType.Trim().ToLowerInvariant();
        if (string.Equals(normalized, "flashcard", StringComparison.Ordinal))
            return "flashcard";
        if (string.Equals(normalized, "article", StringComparison.Ordinal) ||
            ArticleSpecTargets.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            return "article";
        return "mcq";
    }

    public static bool IsValidTargetType(string targetType) =>
        AllValidTargets.Contains(targetType.Trim(), StringComparer.OrdinalIgnoreCase);

    public static bool IsGlobalOnlyProperty(string propertyName) =>
        GlobalOnlyProperties.Contains(propertyName.Trim(), StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string> StripGlobalOnlyProperties(IReadOnlyDictionary<string, string> values)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, val) in values)
        {
            if (!IsGlobalOnlyProperty(key))
                result[key] = val;
        }
        return result;
    }

    public static bool IsValidPropertyForTarget(string targetType, string propertyName) =>
        FindSpec(targetType.Trim().ToLowerInvariant(), propertyName) is not null;

    public static IReadOnlyList<LayoutPropertySpec> GetSpecsForTarget(string targetType) =>
        AllSpecs.Where(s => s.ApplicableTargets.Contains(targetType.Trim(), StringComparer.OrdinalIgnoreCase)).ToList();

    public static string ResolveDeckGlobalValue(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string propertyName,
        string fallbackValue)
    {
        string? firstPresent = null;
        foreach (var target in new[] { "mcq", "article", "flashcard" })
        {
            if (!layouts.TryGetValue(target, out var profile)) continue;
            var value = profile.GetValue(propertyName);
            if (string.IsNullOrWhiteSpace(value)) continue;
            firstPresent ??= value;
            if (!string.Equals(value, fallbackValue, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        return firstPresent ?? fallbackValue;
    }

    public static Result<(string CanonicalName, string Value)> ValidateAndResolve(string targetType, string propertyName, string rawValue)
    {
        var normalizedTarget = targetType.Trim().ToLowerInvariant();
        if (!IsValidTargetType(normalizedTarget))
            return LayoutErrors.InvalidTargetType(targetType);

        var spec = FindSpec(normalizedTarget, propertyName);
        if (spec is null)
            return LayoutErrors.UnknownProperty(normalizedTarget, propertyName);

        var trimmed = rawValue.Trim();
        if (spec.ValueType == LayoutPropertyType.Integer)
        {
            if (!int.TryParse(trimmed, out int parsed) || parsed < spec.MinValue || parsed > spec.MaxValue)
                return LayoutErrors.OutOfBounds(spec.Name, rawValue, $"{spec.MinValue}..{spec.MaxValue}");
            return (spec.Name, parsed.ToString());
        }

        if (spec.ValueType == LayoutPropertyType.Boolean)
        {
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
                return (spec.Name, "true");
            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
                return (spec.Name, "false");
            return LayoutErrors.OutOfBounds(spec.Name, rawValue, "true | false");
        }

        if (spec.ValueType == LayoutPropertyType.Color)
        {
            if (string.Equals(trimmed, "theme", StringComparison.OrdinalIgnoreCase))
                return (spec.Name, "theme");
            if (trimmed.Length == 7 && trimmed[0] == '#' && trimmed.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
                return (spec.Name, trimmed.ToLowerInvariant());
            return LayoutErrors.OutOfBounds(spec.Name, rawValue, "theme | #RRGGBB");
        }

        var matched = spec.AllowedValues.FirstOrDefault(v => string.Equals(v, trimmed, StringComparison.OrdinalIgnoreCase));
        return matched is null
            ? LayoutErrors.OutOfBounds(spec.Name, rawValue, string.Join(" | ", spec.AllowedValues))
            : (spec.Name, matched);
    }

    public static Result<(string CanonicalName, string Value)> ValidateAndResolve(IReadOnlyList<string> targetTypes, string propertyName, string rawValue)
    {
        Result<(string CanonicalName, string Value)>? firstError = null;
        Result<(string CanonicalName, string Value)>? outOfBoundsError = null;
        foreach (var target in targetTypes)
        {
            var res = ValidateAndResolve(target, propertyName, rawValue);
            if (res.IsSuccess) return res;
            firstError ??= res;
            if (outOfBoundsError is null && string.Equals(res.Error?.Code, "Layout.OutOfBounds", StringComparison.Ordinal))
                outOfBoundsError = res;
        }
        return outOfBoundsError ?? firstError ?? LayoutErrors.UnknownProperty(targetTypes.FirstOrDefault() ?? string.Empty, propertyName);
    }

    public static Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(string targetType, string propertyName, string rawValue)
    {
        if (IsGlobalOnlyProperty(propertyName))
        {
            var canonical = GlobalOnlyProperties.First(p => string.Equals(p, propertyName.Trim(), StringComparison.OrdinalIgnoreCase));
            return LayoutErrors.EntityGlobalPropertyNotAllowed(canonical);
        }
        return ValidateAndResolve(targetType, propertyName, rawValue);
    }

    public static Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(IReadOnlyList<string> targetTypes, string propertyName, string rawValue)
    {
        if (IsGlobalOnlyProperty(propertyName))
        {
            var canonical = GlobalOnlyProperties.First(p => string.Equals(p, propertyName.Trim(), StringComparison.OrdinalIgnoreCase));
            return LayoutErrors.EntityGlobalPropertyNotAllowed(canonical);
        }
        return ValidateAndResolve(targetTypes, propertyName, rawValue);
    }

    public static string GetCanonicalPropertyName(string targetType, string propertyName) =>
        FindSpec(targetType.Trim().ToLowerInvariant(), propertyName)?.Name ?? propertyName;

    private static LayoutPropertySpec? FindSpec(string normalizedTarget, string propertyName) =>
        AllSpecs.FirstOrDefault(s =>
            string.Equals(s.Name, propertyName.Trim(), StringComparison.OrdinalIgnoreCase) &&
            s.ApplicableTargets.Contains(normalizedTarget, StringComparer.OrdinalIgnoreCase));

    private sealed class CatalogEntityLayoutOverrideValidator : IEntityLayoutOverrideValidator
    {
        public Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(
            string targetType,
            string propertyName,
            string rawValue) =>
            LayoutBoundsCatalog.ValidateAndResolveForEntityOverride(targetType, propertyName, rawValue);

        public Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(
            IReadOnlyList<string> targetTypes,
            string propertyName,
            string rawValue) =>
            LayoutBoundsCatalog.ValidateAndResolveForEntityOverride(targetTypes, propertyName, rawValue);

        public IReadOnlyList<LayoutPropertyDescriptor> GetAllLayoutPropertyDescriptors()
        {
            var seen = new Dictionary<string, (LayoutPropertySpec Spec, HashSet<string> Targets)>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in AllValidTargets)
            {
                foreach (var spec in GetSpecsForTarget(target))
                {
                    if (!seen.TryGetValue(spec.Name, out var entry))
                    {
                        entry = (spec, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                        seen[spec.Name] = entry;
                    }
                    entry.Targets.Add(target);
                }
            }

            return seen.Values
                .Select(v => new LayoutPropertyDescriptor(
                    v.Spec.Name,
                    v.Spec.ValueType switch
                    {
                        LayoutPropertyType.Integer => "integer",
                        LayoutPropertyType.Boolean => "boolean",
                        LayoutPropertyType.Color => "color",
                        _ => "enum"
                    },
                    v.Spec.DefaultValue,
                    v.Spec.MinValue,
                    v.Spec.MaxValue,
                    v.Spec.ValueType == LayoutPropertyType.Boolean
                        ? ["true", "false"]
                        : (v.Spec.AllowedValues.Count > 0 ? v.Spec.AllowedValues : null),
                    v.Targets.ToList(),
                    v.Spec.Description))
                .ToList();
        }
    }
}
