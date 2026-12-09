using System.Globalization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using static Meloberry.Infrastructure.ContentSpecs.MarkdownDirectiveFrame;

namespace Meloberry.Infrastructure.ContentSpecs.Directives;

internal sealed class CalloutDirectiveParser : IMarkdownDirectiveParser
{
    public static CalloutDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> AllowedCalloutAttrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "tone", "title", "ref"
    };

    private static readonly HashSet<string> AllowedCalloutShorthandAttrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "ref"
    };

    public string CanonicalName => "callout";
    public IReadOnlyList<string> Aliases => ["callout", "pearl", "clinical", "warning"];
    public MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.ArticleBlock;

    public Result<MarkdownDirectiveResult> Parse(string[] lines, ref int lineIdx, MarkdownDirectiveParseContext ctx)
    {
        var dirLower = ctx.RawDirectiveName.ToLowerInvariant();
        string rawTone;
        string? calloutTitle = null;
        string? calloutRef = null;

        if (dirLower == "callout")
        {
            if (!string.IsNullOrWhiteSpace(ctx.PositionalArg))
                return new Error("Markdown.InvalidDirectiveAttr", $"Directive ':::callout' at line {ctx.OpenLine} does not accept positional text. Use ':::callout{{tone=\"...\" title=\"...\"}}'.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

            var attrCheck = ValidateDirectiveAttributes(ctx.Attrs, AllowedCalloutAttrs, ctx.RawDirectiveName, ctx.OpenLine, ctx.SourceLabel);
            if (!attrCheck.IsSuccess) return attrCheck.Error!;

            rawTone = ctx.Attrs.TryGetValue("tone", out var tVal) ? tVal : "pearl";
            calloutTitle = ctx.Attrs.TryGetValue("title", out var ctVal) ? ctVal : null;
            ctx.Attrs.TryGetValue("ref", out calloutRef);
        }
        else
        {
            if (ctx.Attrs.Count > 0)
            {
                var attrCheck = ValidateDirectiveAttributes(ctx.Attrs, AllowedCalloutShorthandAttrs, ctx.RawDirectiveName, ctx.OpenLine, ctx.SourceLabel);
                if (!attrCheck.IsSuccess) return attrCheck.Error!;
                calloutTitle = ctx.Attrs.TryGetValue("title", out var ctVal) ? ctVal : null;
                ctx.Attrs.TryGetValue("ref", out calloutRef);
            }
            else if (!string.IsNullOrWhiteSpace(ctx.PositionalArg))
            {
                calloutTitle = UnquoteYamlScalar(ctx.PositionalArg);
            }
            rawTone = dirLower;
        }

        if (!ArticleBlock.TryParseCalloutTone(rawTone, out _))
            return ArticleErrors.InvalidCalloutTone(rawTone);

        var bodyRes = ReadDirectiveBody(lines, ref lineIdx, ctx.OpenLine, ctx.SourceLabel, ctx.RawDirectiveName, EmptySubSections, "Markdown.UnclosedCallout");
        if (!bodyRes.IsSuccess) return bodyRes.Error!;

        var bodyText = bodyRes.Value.MainBody.Trim();
        if (string.IsNullOrWhiteSpace(bodyText))
            return ArticleErrors.EmptyCalloutContent();

        return new MarkdownDirectiveResult(Block: new DeclarativeArticleBlockSpec(
            "callout",
            bodyText,
            null,
            Ref: string.IsNullOrWhiteSpace(calloutRef) ? null : calloutRef,
            Tone: rawTone.ToLowerInvariant(),
            Title: string.IsNullOrWhiteSpace(calloutTitle) ? null : calloutTitle));
    }
}

internal sealed class TableDirectiveParser : StandardMarkdownDirectiveParser
{
    public static TableDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "title", "caption", "stickyFirstCol", "hideableCols"
    };

    public override string CanonicalName => "table";
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.ArticleBlock;
    protected override string PositionalArgHint => " Use ':::table{title=\"...\" stickyFirstCol=true hideableCols=\"2,3\"}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedTableSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);
        attrs.TryGetValue("caption", out var caption);

        var stickyRes = TryParseBoolAttr(attrs, "stickyFirstCol", false, ":::table", openLine, sourceLabel);
        if (!stickyRes.IsSuccess) return stickyRes.Error!;
        bool stickyFirstCol = stickyRes.Value;

        var tableRes = Phase1PayloadRules.ParseMarkdownTable(body.MainBody);
        if (!tableRes.IsSuccess)
            return new Error("Markdown.InvalidTable", $"Invalid ':::table' at line {openLine} of '{sourceLabel}': {tableRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var (headers, alignments, rows) = tableRes.Value;
        var hideableCols = new List<int>();
        if (attrs.TryGetValue("hideableCols", out var rawHideable) && !string.IsNullOrWhiteSpace(rawHideable))
        {
            foreach (var part in rawHideable.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int colIdx) || colIdx < 1 || colIdx > headers.Count)
                {
                    return new Error(
                        "Markdown.InvalidDirectiveAttr",
                        $"Invalid 'hideableCols' entry '{part.Trim()}' on ':::table' at line {openLine} of '{sourceLabel}'. Column indices must be between 1 and {headers.Count}.",
                        ErrorType.Validation,
                        Path: $"markdown:{openLine}");
                }
                if (!hideableCols.Contains(colIdx))
                    hideableCols.Add(colIdx);
            }
        }

        string? footnote = body.SubSections.TryGetValue("footnote", out var rawFn) && !string.IsNullOrWhiteSpace(rawFn)
            ? rawFn
            : null;

        var payload = new TableBlockPayload(
            string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
            stickyFirstCol,
            hideableCols,
            headers,
            alignments,
            rows,
            footnote);

        return new MarkdownDirectiveResult(Block: new DeclarativeArticleBlockSpec(
            Kind: "table",
            Text: null,
            ImagePath: null,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            Caption: payload.Caption,
            Alt: null,
            Tone: null,
            Title: payload.Title,
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}

internal sealed class DiagramExploreDirectiveParser : StandardMarkdownDirectiveParser
{
    public static DiagramExploreDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "image", "imagePath", "masks", "masksPath", "title", "caption", "alt"
    };

    public override string CanonicalName => "diagram-explore";
    public override IReadOnlyList<string> Aliases => ["diagram-explore", "diagramexplore"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.ArticleBlock;
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => EmptySubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);
        attrs.TryGetValue("caption", out var caption);
        attrs.TryGetValue("alt", out var alt);

        var imgRes = TryResolvePairAttr(attrs, "image", "imagePath", ":::diagram-explore", required: true,
            $"':::diagram-explore' at line {openLine} of '{sourceLabel}' requires an 'image' (or 'imagePath') attribute.", openLine, sourceLabel);
        if (!imgRes.IsSuccess) return imgRes.Error!;
        var imagePath = imgRes.Value!;

        var masksRes = TryResolvePairAttr(attrs, "masks", "masksPath", ":::diagram-explore", required: false, null, openLine, sourceLabel);
        if (!masksRes.IsSuccess) return masksRes.Error!;
        string? masksPath = masksRes.Value;

        List<DiagramHotspot> hotspots;
        if (masksPath is not null)
        {
            if (body.MainBody.Replace("\r\n", "\n").Split('\n').Any(l => l.TrimStart().StartsWith("boxes:", StringComparison.OrdinalIgnoreCase)))
                return new Error("Markdown.InvalidDiagramExplore", $"':::diagram-explore' at line {openLine} of '{sourceLabel}' cannot combine 'masks' sidecar with inline 'boxes:'. Use '- Label: Annotation Markdown' bullets instead.", ErrorType.Validation, Path: $"markdown:{openLine}");

            var annRes = Phase3PayloadRules.ParseDiagramHotspotAnnotations(body.MainBody);
            if (!annRes.IsSuccess)
                return new Error("Markdown.InvalidDiagramExplore", $"Invalid ':::diagram-explore' at line {openLine} of '{sourceLabel}': {annRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

            hotspots = annRes.Value.Select((a, idx) => new DiagramHotspot(idx, a.Label, a.Note, 0, 0, 0, 0)).ToList();
        }
        else
        {
            var inlineRes = ParseInlineDiagramHotspotsYaml(body.MainBody, openLine, sourceLabel);
            if (!inlineRes.IsSuccess) return inlineRes.Error!;
            hotspots = inlineRes.Value;
        }

        var payload = new DiagramExplorePayload(
            imagePath,
            string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
            hotspots,
            masksPath);

        return new MarkdownDirectiveResult(Block: new DeclarativeArticleBlockSpec(
            "diagram-explore",
            null,
            imagePath,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            Caption: string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
            Alt: string.IsNullOrWhiteSpace(alt) ? null : alt.Trim(),
            Title: string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }

    private static Result<List<DiagramHotspot>> ParseInlineDiagramHotspotsYaml(string rawBody, int openLine, string sourceLabel)
    {
        var lines = rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool inBoxes = false;
        var hotspots = new List<DiagramHotspot>();
        bool hasCur = false;
        string? curLabel = null, curNote = null;
        double? curX = null, curY = null, curW = null, curH = null;

        Result FlushCur()
        {
            if (!hasCur) return Result.Success();
            if (string.IsNullOrWhiteSpace(curLabel))
                return new Error("Markdown.InvalidDiagramExplore", $"':::diagram-explore' at line {openLine} of '{sourceLabel}' has a box missing 'label'.", ErrorType.Validation, Path: $"markdown:{openLine}");
            if (string.IsNullOrWhiteSpace(curNote))
                return new Error("Markdown.InvalidDiagramExplore", $"':::diagram-explore' at line {openLine} of '{sourceLabel}' box '{curLabel}' is missing 'note'.", ErrorType.Validation, Path: $"markdown:{openLine}");
            if (!curX.HasValue || !curY.HasValue || !curW.HasValue || !curH.HasValue)
                return new Error("Markdown.InvalidDiagramExplore", $"':::diagram-explore' at line {openLine} of '{sourceLabel}' box '{curLabel}' is missing 'rect: [x,y,w,h]' or x/y/w/h.", ErrorType.Validation, Path: $"markdown:{openLine}");
            if (!Phase3PayloadRules.HasValidHotspotBounds(curX.Value, curY.Value, curW.Value, curH.Value))
                return new Error(
                    "Markdown.InvalidDiagramExplore",
                    $"':::diagram-explore' at line {openLine} of '{sourceLabel}' box '{curLabel}' has out-of-bounds coordinates [{curX.Value}, {curY.Value}, {curW.Value}, {curH.Value}]. Expected normalized 0..1 image fractions with 0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1.",
                    ErrorType.Validation,
                    Path: $"markdown:{openLine}",
                    Hint: "Use normalized 0.0–1.0 image fractions (not pixel coordinates): rect: [x, y, w, h] where x+w <= 1 and y+h <= 1.");
            hotspots.Add(new DiagramHotspot(hotspots.Count, curLabel.Trim(), curNote.Trim(), curX.Value, curY.Value, curW.Value, curH.Value));
            hasCur = false; curLabel = null; curNote = null; curX = curY = curW = curH = null;
            return Result.Success();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#')) continue;

            if (!inBoxes)
            {
                var col = trimmed.IndexOf(':');
                if (col <= 0)
                    return new Error("Markdown.InvalidDiagramExplore", $"':::diagram-explore' without 'masks=' requires YAML 'boxes:' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
                var k = trimmed[..col].Trim().ToLowerInvariant();
                if (k != "boxes")
                    return new Error("Markdown.InvalidDiagramExplore", $"Unknown YAML key '{k}' in ':::diagram-explore' at line {openLine}. Use 'boxes:' when 'masks' is omitted.", ErrorType.Validation, Path: $"markdown:{openLine}");
                inBoxes = true;
                continue;
            }

            int keyColumn = 0;
            while (keyColumn < rawLine.Length && rawLine[keyColumn] == ' ') keyColumn++;

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                var fl = FlushCur();
                if (!fl.IsSuccess) return fl.Error!;
                hasCur = true;
                int afterDash = keyColumn + 1;
                while (afterDash < rawLine.Length && rawLine[afterDash] == ' ') afterDash++;
                keyColumn = afterDash;
                trimmed = trimmed[2..].Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;
            }
            else if (!hasCur)
            {
                return new Error("Markdown.InvalidDiagramExplore", $"Expected '- label: ...' under 'boxes:' in ':::diagram-explore' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
            }

            var cIdx = trimmed.IndexOf(':');
            if (cIdx <= 0)
                return new Error("Markdown.InvalidDiagramExplore", $"Invalid box entry line '{trimmed}' in ':::diagram-explore' at line {openLine}.", ErrorType.Validation, Path: $"markdown:{openLine}");

            var bKey = trimmed[..cIdx].Trim().ToLowerInvariant();
            var bVal = trimmed[(cIdx + 1)..].Trim();
            switch (bKey)
            {
                case "label":
                    curLabel = UnquoteYamlScalar(bVal);
                    break;
                case "note":
                    curNote = bVal is "|" or "|-"
                        ? ReadYamlLiteralBlock(lines, ref i, lines.Length, keyColumn)
                        : UnquoteYamlScalar(bVal);
                    break;
                case "rect":
                case "x":
                case "y":
                case "w":
                case "h":
                    var coordRes = TryApplyYamlBoxCoord(bKey, bVal, "Markdown.InvalidDiagramExplore", ":::diagram-explore", openLine, sourceLabel, ref curX, ref curY, ref curW, ref curH);
                    if (!coordRes.IsSuccess) return coordRes.Error!;
                    break;
                default:
                    return new Error("Markdown.InvalidDiagramExplore", $"Unknown box key '{bKey}' in ':::diagram-explore' at line {openLine}. Allowed: label, note, rect, x, y, w, h.", ErrorType.Validation, Path: $"markdown:{openLine}");
            }
        }

        var endFlush = FlushCur();
        if (!endFlush.IsSuccess) return endFlush.Error!;
        if (hotspots.Count == 0)
            return new Error("Markdown.InvalidDiagramExplore", $"':::diagram-explore' at line {openLine} of '{sourceLabel}' must define at least 1 hotspot.", ErrorType.Validation, Path: $"markdown:{openLine}");
        return hotspots;
    }
}

internal sealed class RevealDirectiveParser : StandardMarkdownDirectiveParser
{
    public static RevealDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "title", "showFirst"
    };

    public override string CanonicalName => "reveal";
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.ArticleBlock;
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => EmptySubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);
        var sfRes = TryParseBoolAttr(attrs, "showFirst", false, ":::reveal", openLine, sourceLabel);
        if (!sfRes.IsSuccess) return sfRes.Error!;
        bool showFirst = sfRes.Value;

        var stepsRes = Phase3PayloadRules.ParseRevealSteps(body.MainBody);
        if (!stepsRes.IsSuccess)
            return new Error("Markdown.InvalidReveal", $"Invalid ':::reveal' at line {openLine} of '{sourceLabel}': {stepsRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var payload = new RevealBlockPayload(
            string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            showFirst,
            stepsRes.Value);

        return new MarkdownDirectiveResult(Block: new DeclarativeArticleBlockSpec(
            "reveal",
            null,
            null,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            Title: string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}

internal sealed class LinkDirectiveParser : IMarkdownDirectiveParser
{
    public static LinkDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "title", "image", "imagePath"
    };

    public string CanonicalName => "link";
    public IReadOnlyList<string> Aliases => ["link", "link-card"];
    public MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.LinkCard;

    public Result<MarkdownDirectiveResult> Parse(string[] lines, ref int lineIdx, MarkdownDirectiveParseContext ctx)
    {
        if (!string.IsNullOrWhiteSpace(ctx.PositionalArg))
            return new Error("Markdown.InvalidDirectiveAttr", $"Directive ':::link' at line {ctx.OpenLine} does not accept positional arguments. Use ':::link{{id=\"...\" title=\"...\" image=\"...\"}}'.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

        var attrCheck = ValidateDirectiveAttributes(ctx.Attrs, Attrs, "link", ctx.OpenLine, ctx.SourceLabel);
        if (!attrCheck.IsSuccess) return attrCheck.Error!;

        var bodyRes = ReadDirectiveBody(lines, ref lineIdx, ctx.OpenLine, ctx.SourceLabel, ctx.RawDirectiveName, EmptySubSections);
        if (!bodyRes.IsSuccess) return bodyRes.Error!;

        if (!ctx.Attrs.TryGetValue("id", out var rawId) || string.IsNullOrWhiteSpace(rawId))
            return new Error("Markdown.InvalidDirectiveAttr", $"':::link' at line {ctx.OpenLine} of '{ctx.SourceLabel}' requires a non-empty 'id' attribute.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

        var idRes = ArticleLinkRules.ValidateAndNormalizeCardId(rawId);
        if (!idRes.IsSuccess || string.IsNullOrWhiteSpace(idRes.Value))
            return idRes.Error ?? new Error("Markdown.InvalidDirectiveAttr", $"Invalid link card id '{rawId}' at line {ctx.OpenLine} of '{ctx.SourceLabel}'.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

        ctx.Attrs.TryGetValue("title", out var rawTitle);
        var imgAttrRes = TryResolvePairAttr(ctx.Attrs, "image", "imagePath", ":::link", required: false, null, ctx.OpenLine, ctx.SourceLabel);
        if (!imgAttrRes.IsSuccess) return imgAttrRes.Error!;

        var extractRes = ExtractSingleStandaloneImage(
            bodyRes.Value.MainBody, ctx.OpenLine, ctx.SourceLabel, "Markdown.InvalidLink",
            $"':::link' at line {ctx.OpenLine} of '{ctx.SourceLabel}' specifies multiple images; at most one image is supported.",
            imgAttrRes.Value);
        if (!extractRes.IsSuccess) return extractRes.Error!;
        var (text, imagePath, _) = extractRes.Value;

        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(imagePath))
            return new Error("Markdown.InvalidLink", $"':::link' '{idRes.Value}' at line {ctx.OpenLine} of '{ctx.SourceLabel}' must contain text, an image, or both.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

        return new MarkdownDirectiveResult(Link: new DeclarativeLinkCardSpec(
            idRes.Value,
            string.IsNullOrWhiteSpace(rawTitle) ? null : rawTitle.Trim(),
            string.IsNullOrWhiteSpace(text) ? null : text,
            imagePath));
    }
}
