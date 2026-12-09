using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using static Meloberry.Infrastructure.ContentSpecs.MarkdownDirectiveFrame;

namespace Meloberry.Infrastructure.ContentSpecs.Directives;

internal sealed class DiffDirectiveParser : StandardMarkdownDirectiveParser
{
    public static DiffDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "mode", "title", "bank", "fuzzy", "caseSensitive", "allowNoError", "placeholder", "explanation"
    };

    public override string CanonicalName => "diff";
    public override IReadOnlyList<string> Aliases => ["diff", "differentiation"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::diff{mode=\"fill\" title=\"...\"}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);

        attrs.TryGetValue("placeholder", out var rawPlaceholder);
        var placeholder = string.IsNullOrWhiteSpace(rawPlaceholder) ? null : rawPlaceholder.Trim();
        if (!attrs.TryGetValue("mode", out var rawMode) || string.IsNullOrWhiteSpace(rawMode))
            return new Error("Markdown.InvalidDirectiveAttr", $"':::diff' at line {openLine} of '{sourceLabel}' requires a 'mode' attribute ('fill', 'spot-wrong', or 'rearrange').", ErrorType.Validation, Path: $"markdown:{openLine}");

        var mode = Phase2PayloadRules.NormalizeDiffMode(rawMode);
        if (!Phase2PayloadRules.IsValidDiffMode(mode))
            return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'mode' value '{rawMode}' on ':::diff' at line {openLine} of '{sourceLabel}'. Use 'fill', 'spot-wrong', or 'rearrange'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var bankRes = TryParseBoolAttr(attrs, "bank", false, ":::diff", openLine, sourceLabel);
        if (!bankRes.IsSuccess) return bankRes.Error!;
        var fuzzyRes = TryParseBoolAttr(attrs, "fuzzy", true, ":::diff", openLine, sourceLabel);
        if (!fuzzyRes.IsSuccess) return fuzzyRes.Error!;
        var csRes = TryParseBoolAttr(attrs, "caseSensitive", false, ":::diff", openLine, sourceLabel);
        if (!csRes.IsSuccess) return csRes.Error!;
        var aneRes = TryParseBoolAttr(attrs, "allowNoError", false, ":::diff", openLine, sourceLabel);
        if (!aneRes.IsSuccess) return aneRes.Error!;

        bool bank = bankRes.Value, fuzzy = fuzzyRes.Value, caseSensitive = csRes.Value, allowNoError = aneRes.Value;

        var tableRes = Phase1PayloadRules.ParseMarkdownTable(body.MainBody);
        if (!tableRes.IsSuccess)
            return new Error("Markdown.InvalidDiff", $"Invalid ':::diff' table at line {openLine} of '{sourceLabel}': {tableRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var (headers, alignments, rows) = tableRes.Value;
        var specialRes = Phase2PayloadRules.ParseDifferentiationTable(mode, headers, rows);
        if (!specialRes.IsSuccess)
            return new Error("Markdown.InvalidDiff", $"Invalid ':::diff' at line {openLine} of '{sourceLabel}': {specialRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        if (mode == "fill" && specialRes.Value.Count(c => c.IsBlank) == 0)
            return new Error("Markdown.InvalidDiff", $"':::diff{{mode=\"fill\"}}' at line {openLine} of '{sourceLabel}' must contain at least one '{{{{answer}}}}' blank cell.", ErrorType.Validation, Path: $"markdown:{openLine}");

        if (mode == "spot-wrong" && !allowNoError && specialRes.Value.Count(c => c.IsError) == 0)
            return new Error("Markdown.InvalidDiff", $"':::diff{{mode=\"spot-wrong\"}}' at line {openLine} of '{sourceLabel}' must mark at least one '~~wrong~~ -> correction' cell or set 'allowNoError=true'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new DifferentiationPayload(
            mode,
            string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            bank,
            fuzzy,
            caseSensitive,
            allowNoError,
            headers,
            alignments,
            rows,
            specialRes.Value, explanation, placeholder);

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "diff",
            Text: null,
            MaxOptions: null,
            IsMultiCorrect: false,
            Options: [],
            Front: null,
            Back: null,
            LayoutOverrides: layoutOverrides,
            ImagePath: null,
            Explanation: explanation,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}

internal sealed class MechanismDirectiveParser : StandardMarkdownDirectiveParser
{
    public static MechanismDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "title", "explanation"
    };

    public override string CanonicalName => "mechanism";
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::mechanism{title=\"...\"}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);

        var stepsRes = Phase2PayloadRules.ParseMechanismLines(body.MainBody);
        if (!stepsRes.IsSuccess)
            return new Error("Markdown.InvalidMechanism", $"Invalid ':::mechanism' at line {openLine} of '{sourceLabel}': {stepsRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var steps = stepsRes.Value;
        if (steps.Count(s => !s.IsDistractor) < 2)
            return new Error("Markdown.InvalidMechanism", $"':::mechanism' at line {openLine} of '{sourceLabel}' requires at least 2 ordered steps.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            if (!seen.Add(step.Text.Trim()))
                return new Error("Markdown.InvalidMechanism", $"':::mechanism' at line {openLine} of '{sourceLabel}' contains duplicate step text '{step.Text.Trim()}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        }

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new MechanismPayload(
            string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            steps,
            explanation);

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "mechanism",
            Text: null,
            MaxOptions: null,
            IsMultiCorrect: false,
            Options: [],
            Front: null,
            Back: null,
            LayoutOverrides: layoutOverrides,
            ImagePath: null,
            Explanation: explanation,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}

internal sealed class RelabelDirectiveParser : StandardMarkdownDirectiveParser
{
    public static RelabelDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "image", "imagePath", "masks", "masksPath", "mode", "style", "fuzzy", "caseSensitive", "explanation"
    };

    public override string CanonicalName => "relabel";
    public override IReadOnlyList<string> Aliases => ["relabel", "relabel-image"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::relabel{image=\"...\" mode=\"bank\" style=\"blur\"}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);

        var imgRes = TryResolvePairAttr(attrs, "image", "imagePath", ":::relabel", required: true,
            $"':::relabel' at line {openLine} of '{sourceLabel}' requires an 'image' (or 'imagePath') attribute.", openLine, sourceLabel);
        if (!imgRes.IsSuccess) return imgRes.Error!;
        var imagePath = imgRes.Value!;

        var masksRes = TryResolvePairAttr(attrs, "masks", "masksPath", ":::relabel", required: false, null, openLine, sourceLabel);
        if (!masksRes.IsSuccess) return masksRes.Error!;
        string? masksPath = masksRes.Value;

        string mode = "bank";
        if (attrs.TryGetValue("mode", out var rawMode) && !string.IsNullOrWhiteSpace(rawMode))
        {
            mode = Phase2PayloadRules.NormalizeRelabelMode(rawMode);
            if (!Phase2PayloadRules.IsValidRelabelMode(mode))
                return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'mode' value '{rawMode}' on ':::relabel' at line {openLine} of '{sourceLabel}'. Use 'reveal', 'bank', or 'recall'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        }

        string style = "solid";
        if (attrs.TryGetValue("style", out var rawStyle) && !string.IsNullOrWhiteSpace(rawStyle))
        {
            style = Phase2PayloadRules.NormalizeRelabelStyle(rawStyle);
            if (!Phase2PayloadRules.IsValidRelabelStyle(style))
                return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'style' value '{rawStyle}' on ':::relabel' at line {openLine} of '{sourceLabel}'. Use 'solid', 'blur', 'pixelate', or 'whiteout'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        }

        var fuzzyRes = TryParseBoolAttr(attrs, "fuzzy", true, ":::relabel", openLine, sourceLabel);
        if (!fuzzyRes.IsSuccess) return fuzzyRes.Error!;
        var csRes = TryParseBoolAttr(attrs, "caseSensitive", false, ":::relabel", openLine, sourceLabel);
        if (!csRes.IsSuccess) return csRes.Error!;
        bool fuzzy = fuzzyRes.Value, caseSensitive = csRes.Value;

        string? prompt = null;
        List<string>? include = null;
        List<string> distractors = [];
        List<RelabelBox> boxes = [];

        string? section = null;
        bool inBoxAliases = false;
        string? curLabel = null;
        List<string>? curAliases = null;
        double? curX = null, curY = null, curW = null, curH = null;
        bool hasCurBox = false;

        Result FlushCurrentBox()
        {
            if (!hasCurBox) return Result.Success();
            if (string.IsNullOrWhiteSpace(curLabel))
                return new Error("Markdown.InvalidRelabel", $"':::relabel' at line {openLine} of '{sourceLabel}' has a box missing a non-empty 'label'.", ErrorType.Validation, Path: $"markdown:{openLine}");
            if (!curX.HasValue || !curY.HasValue || !curW.HasValue || !curH.HasValue)
                return new Error("Markdown.InvalidRelabel", $"':::relabel' at line {openLine} of '{sourceLabel}' box '{curLabel}' is missing 'rect: [x, y, w, h]' or x/y/w/h coordinates.", ErrorType.Validation, Path: $"markdown:{openLine}");
            var candidate = new RelabelBox(boxes.Count + 1, curLabel.Trim(), curAliases ?? [], curX.Value, curY.Value, curW.Value, curH.Value);
            if (!Phase2PayloadRules.ValidateRelabelBox(candidate))
                return new Error(
                    "Markdown.InvalidRelabel",
                    $"':::relabel' at line {openLine} of '{sourceLabel}' box '{curLabel}' has out-of-bounds normalized coordinates [{curX.Value}, {curY.Value}, {curW.Value}, {curH.Value}]. Expected normalized 0..1 image fractions with 0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1.",
                    ErrorType.Validation,
                    Path: $"markdown:{openLine}",
                    Hint: "Use normalized 0.0–1.0 image fractions (not pixel coordinates): rect: [x, y, w, h] where x+w <= 1 and y+h <= 1.");
            boxes.Add(candidate);
            hasCurBox = false; inBoxAliases = false; curLabel = null; curAliases = null;
            curX = curY = curW = curH = null;
            return Result.Success();
        }

        static Result<List<string>> ParseInlineYamlList(string raw, string keyName, int line, string label)
        {
            var t = raw.Trim();
            if (!t.StartsWith('[') || !t.EndsWith(']'))
                return new Error("Markdown.InvalidRelabel", $"Invalid '{keyName}' list syntax in ':::relabel' at line {line} of '{label}'. Expected '[item1, item2]'.", ErrorType.Validation, Path: $"markdown:{line}");
            var list = new List<string>();
            foreach (var part in SplitRespectingQuotes(t[1..^1], ','))
            {
                var item = UnquoteYamlScalar(part);
                if (!string.IsNullOrWhiteSpace(item)) list.Add(item);
            }
            return list;
        }

        Result ApplyBoxKeyVal(string bKey, string bVal)
        {
            inBoxAliases = false;
            switch (bKey.ToLowerInvariant())
            {
                case "label":
                    curLabel = UnquoteYamlScalar(bVal);
                    return Result.Success();
                case "aliases":
                    if (string.IsNullOrEmpty(bVal)) { curAliases ??= []; inBoxAliases = true; return Result.Success(); }
                    var alRes = ParseInlineYamlList(bVal, "aliases", openLine, sourceLabel);
                    if (!alRes.IsSuccess) return alRes.Error!;
                    curAliases = alRes.Value;
                    return Result.Success();
                case "rect":
                case "x":
                case "y":
                case "w":
                case "h":
                    var coordRes = TryApplyYamlBoxCoord(bKey, bVal, "Markdown.InvalidRelabel", ":::relabel", openLine, sourceLabel, ref curX, ref curY, ref curW, ref curH);
                    return coordRes.IsSuccess ? Result.Success() : coordRes.Error!;
                default:
                    return new Error("Markdown.InvalidRelabel", $"Unknown box key '{bKey}' in ':::relabel' at line {openLine} of '{sourceLabel}'. Allowed box keys: label, aliases, rect, x, y, w, h.", ErrorType.Validation, Path: $"markdown:{openLine}");
            }
        }

        var relLines = body.MainBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < relLines.Length; i++)
        {
            var rawLine = relLines[i];
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                continue;

            bool indented = rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t');

            if (section == "boxes" && (indented || trimmed.StartsWith('-')))
            {
                if (inBoxAliases && trimmed.StartsWith('-') && !trimmed.Contains(':'))
                {
                    var aliasItem = UnquoteYamlScalar(trimmed[1..]);
                    if (!string.IsNullOrWhiteSpace(aliasItem)) (curAliases ??= []).Add(aliasItem);
                    continue;
                }

                if (trimmed.StartsWith('-'))
                {
                    var flushRes = FlushCurrentBox();
                    if (!flushRes.IsSuccess) return flushRes.Error!;
                    hasCurBox = true;
                    curAliases = [];
                    var afterDash = trimmed[1..].Trim();
                    if (!string.IsNullOrEmpty(afterDash))
                    {
                        int cIdx = afterDash.IndexOf(':');
                        if (cIdx <= 0)
                            return new Error("Markdown.InvalidRelabel", $"Expected 'key: value' after '-' in ':::relabel' boxes at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
                        var kvRes = ApplyBoxKeyVal(afterDash[..cIdx].Trim(), afterDash[(cIdx + 1)..].Trim());
                        if (!kvRes.IsSuccess) return kvRes.Error!;
                    }
                    continue;
                }

                if (hasCurBox)
                {
                    int cIdx = trimmed.IndexOf(':');
                    if (cIdx <= 0)
                        return new Error("Markdown.InvalidRelabel", $"Expected 'key: value' inside ':::relabel' box at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
                    var kvRes = ApplyBoxKeyVal(trimmed[..cIdx].Trim(), trimmed[(cIdx + 1)..].Trim());
                    if (!kvRes.IsSuccess) return kvRes.Error!;
                    continue;
                }
            }

            if ((section is "include" or "distractors") && trimmed.StartsWith('-'))
            {
                var item = UnquoteYamlScalar(trimmed[1..]);
                if (!string.IsNullOrWhiteSpace(item))
                {
                    if (section == "include") (include ??= []).Add(item);
                    else distractors.Add(item);
                }
                continue;
            }

            var flushPrev = FlushCurrentBox();
            if (!flushPrev.IsSuccess) return flushPrev.Error!;
            section = null;

            int sep = trimmed.IndexOf(':');
            if (sep <= 0)
                return new Error("Markdown.InvalidRelabel", $"Invalid line '{trimmed}' in ':::relabel' at line {openLine} of '{sourceLabel}'. Use YAML keys 'prompt:', 'include:', 'distractors:', or 'boxes:'.", ErrorType.Validation, Path: $"markdown:{openLine}");

            var key = trimmed[..sep].Trim();
            var val = trimmed[(sep + 1)..].Trim();
            switch (key.ToLowerInvariant())
            {
                case "prompt":
                    if (val is "|" or "|-")
                    {
                        int keyIndent = 0;
                        while (keyIndent < rawLine.Length && rawLine[keyIndent] == ' ') keyIndent++;
                        prompt = ReadYamlLiteralBlock(relLines, ref i, relLines.Length, keyIndent);
                    }
                    else
                    {
                        prompt = UnquoteYamlScalar(val);
                    }
                    break;
                case "include":
                    if (string.IsNullOrEmpty(val)) { include ??= []; section = "include"; }
                    else
                    {
                        var listRes = ParseInlineYamlList(val, "include", openLine, sourceLabel);
                        if (!listRes.IsSuccess) return listRes.Error!;
                        include = listRes.Value;
                    }
                    break;
                case "distractors":
                    if (string.IsNullOrEmpty(val)) { section = "distractors"; }
                    else
                    {
                        var listRes = ParseInlineYamlList(val, "distractors", openLine, sourceLabel);
                        if (!listRes.IsSuccess) return listRes.Error!;
                        distractors.AddRange(listRes.Value);
                    }
                    break;
                case "boxes":
                    if (!string.IsNullOrEmpty(val))
                        return new Error("Markdown.InvalidRelabel", $"'boxes:' in ':::relabel' at line {openLine} of '{sourceLabel}' must be followed by indented '- label: ...' items.", ErrorType.Validation, Path: $"markdown:{openLine}");
                    section = "boxes";
                    break;
                default:
                    return new Error("Markdown.InvalidRelabel", $"Unknown YAML key '{key}' in ':::relabel' at line {openLine} of '{sourceLabel}'. Allowed keys: prompt, include, distractors, boxes.", ErrorType.Validation, Path: $"markdown:{openLine}");
            }
        }

        var finalFlush = FlushCurrentBox();
        if (!finalFlush.IsSuccess) return finalFlush.Error!;

        if (masksPath is not null && boxes.Count > 0)
            return new Error("Markdown.InvalidRelabel", $"':::relabel' at line {openLine} of '{sourceLabel}' cannot specify both a 'masks'/'masksPath' sidecar and inline 'boxes'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (masksPath is null && boxes.Count == 0)
            return new Error("Markdown.InvalidRelabel", $"':::relabel' at line {openLine} of '{sourceLabel}' must specify either a 'masks'/'masksPath' sidecar or at least 1 inline box under 'boxes:'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (include is { Count: > 0 } && masksPath is null)
            return new Error("Markdown.InvalidRelabel", $"':::relabel' at line {openLine} of '{sourceLabel}' can only use 'include:' with a 'masks'/'masksPath' sidecar.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new RelabelImagePayload(
            imagePath,
            string.IsNullOrWhiteSpace(prompt) ? null : prompt.Trim(),
            mode,
            style,
            boxes,
            distractors,
            fuzzy,
            caseSensitive,
            explanation,
            SourceMasksPath: masksPath,
            IncludeLabels: include);

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "relabel",
            Text: null,
            MaxOptions: null,
            IsMultiCorrect: false,
            Options: [],
            Front: null,
            Back: null,
            LayoutOverrides: layoutOverrides,
            ImagePath: null,
            Explanation: explanation,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}
