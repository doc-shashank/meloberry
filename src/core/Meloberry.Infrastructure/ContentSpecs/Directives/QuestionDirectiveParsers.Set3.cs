using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using static Meloberry.Infrastructure.ContentSpecs.MarkdownDirectiveFrame;

namespace Meloberry.Infrastructure.ContentSpecs.Directives;

internal sealed partial class McqDirectiveParser : StandardMarkdownDirectiveParser
{
    public static McqDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "multi", "isMultiCorrect", "maxOptions", "image", "imagePath", "explanation"
    };

    [GeneratedRegex(@"^-\s*\[(?<mark>[ xX])\]\s*(?<text>.*)$", RegexOptions.Compiled)]
    private static partial Regex McqOptionLineRegex();

    [GeneratedRegex(@"!\[(?<alt>[^\]]*)\]\((?:<(?<ang>[^>]+)>|(?<path>[^)\s""']+))(?:\s+(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'))?\)", RegexOptions.Compiled)]
    private static partial Regex InlineImageRegex();

    public override string CanonicalName => "mcq";
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::mcq{ref=\"...\" multi=false}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);

        bool hasMulti = attrs.TryGetValue("multi", out var rawMulti);
        bool hasIsMulti = attrs.TryGetValue("isMultiCorrect", out var rawIsMulti);
        if (hasMulti && hasIsMulti)
            return new Error("Markdown.InvalidDirectiveAttr", $"Specify either 'multi' or 'isMultiCorrect' on ':::mcq' at line {openLine} of '{sourceLabel}', not both.", ErrorType.Validation, Path: $"markdown:{openLine}");

        bool isMultiCorrect = false;
        var multiText = hasMulti ? rawMulti : rawIsMulti;
        if (!string.IsNullOrWhiteSpace(multiText))
        {
            if (!bool.TryParse(multiText, out isMultiCorrect))
                return new Error("Markdown.InvalidDirectiveAttr", $"Invalid boolean '{multiText}' for 'multi' on ':::mcq' at line {openLine} of '{sourceLabel}'. Use 'true' or 'false'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        }

        int? explicitMaxOptions = null;
        if (attrs.TryGetValue("maxOptions", out var rawMax))
        {
            if (!int.TryParse(rawMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMax) || parsedMax < 2 || parsedMax > 26)
                return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'maxOptions' value '{rawMax}' on ':::mcq' at line {openLine} of '{sourceLabel}'. Must be an integer between 2 and 26.", ErrorType.Validation, Path: $"markdown:{openLine}");
            explicitMaxOptions = parsedMax;
        }

        var imgRes = TryResolvePairAttr(attrs, "image", "imagePath", ":::mcq", required: false, null, openLine, sourceLabel);
        if (!imgRes.IsSuccess) return imgRes.Error!;
        string? promptImagePath = imgRes.Value;

        var promptLines = new List<string>();
        var rawOptions = new List<(bool IsCorrect, StringBuilder Content)>();
        bool inOptions = false;
        string? codeFence = null;

        foreach (var rawLine in body.MainBody.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (codeFence is null && MarkdownFenceHelper.TryOpenCodeFence(trimmed, out var token))
            {
                if (inOptions)
                    return new Error("Markdown.InvalidMcq", $"Code fence inside MCQ options is not supported at directive line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
                codeFence = token;
                promptLines.Add(rawLine);
                continue;
            }
            if (codeFence is not null)
            {
                promptLines.Add(rawLine);
                if (MarkdownFenceHelper.IsCloseCodeFence(trimmed, codeFence))
                    codeFence = null;
                continue;
            }

            var optMatch = McqOptionLineRegex().Match(trimmed);
            if (optMatch.Success)
            {
                inOptions = true;
                bool isCorrect = optMatch.Groups["mark"].Value.Equals("x", StringComparison.OrdinalIgnoreCase);
                var sb = new StringBuilder(optMatch.Groups["text"].Value.Trim());
                rawOptions.Add((isCorrect, sb));
                continue;
            }

            if (!inOptions)
            {
                if (TryParseStandaloneImage(trimmed, out _, out var imgPath, out _))
                {
                    if (promptImagePath is not null)
                        return new Error("Markdown.InvalidMcq", $"MCQ at line {openLine} of '{sourceLabel}' specifies multiple prompt images. Keep only one prompt image (attribute or standalone image line).", ErrorType.Validation, Path: $"markdown:{openLine}");
                    promptImagePath = imgPath;
                }
                else
                {
                    promptLines.Add(rawLine);
                }
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
                continue;

            bool indented = rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t');
            if (indented && rawOptions.Count > 0)
            {
                var last = rawOptions[^1].Content;
                if (last.Length > 0) last.Append('\n');
                last.Append(trimmed);
                continue;
            }

            var mcqHint = trimmed.StartsWith('>')
                ? "Use ':::explanation' instead of '> Explanation' inside ':::mcq'. Close the entire ':::mcq' block once with a single ':::'."
                : null;

            return new Error(
                "Markdown.InvalidMcq",
                $"Unexpected line '{trimmed}' inside ':::mcq' options at directive line {openLine} of '{sourceLabel}'. Prefix options with '- [ ]' or '- [x]', or indent continuation lines.",
                ErrorType.Validation,
                Path: $"markdown:{openLine}",
                Hint: mcqHint);
        }

        var promptText = string.Join('\n', promptLines).Trim();
        var options = new List<JsonMcqOptionSpec>(rawOptions.Count);
        for (int idx = 0; idx < rawOptions.Count; idx++)
        {
            var (isCorrect, sb) = rawOptions[idx];
            var optRaw = sb.ToString().Trim();
            string? optImage = null;
            var imgMatches = InlineImageRegex().Matches(optRaw);
            if (imgMatches.Count > 1)
                return new Error("Markdown.InvalidMcq", $"MCQ option {idx + 1} at directive line {openLine} of '{sourceLabel}' contains multiple images; at most one image per option is supported.", ErrorType.Validation, Path: $"markdown:{openLine}");
            if (imgMatches.Count == 1)
            {
                var m = imgMatches[0];
                optImage = (m.Groups["ang"].Success ? m.Groups["ang"].Value : m.Groups["path"].Value).Trim();
                optRaw = (optRaw[..m.Index] + optRaw[(m.Index + m.Length)..]).Trim();
            }

            options.Add(new JsonMcqOptionSpec(
                idx + 1,
                string.IsNullOrWhiteSpace(optRaw) ? null : optRaw,
                string.IsNullOrWhiteSpace(optImage) ? null : optImage,
                isCorrect));
        }

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        int? effectiveMaxOptions = explicitMaxOptions ?? (options.Count >= 2 ? Math.Clamp(options.Count, 2, 26) : null);

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "mcq",
            Text: string.IsNullOrWhiteSpace(promptText) ? null : promptText,
            MaxOptions: effectiveMaxOptions,
            IsMultiCorrect: isMultiCorrect,
            Options: options,
            Front: null,
            Back: null,
            LayoutOverrides: layoutOverrides,
            ImagePath: promptImagePath,
            Explanation: explanation,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey));
    }
}

internal sealed class FlashcardDirectiveParser : StandardMarkdownDirectiveParser
{
    public static FlashcardDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "frontPosition", "backPosition"
    };

    public override string CanonicalName => "flashcard";
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::flashcard{ref=\"...\" frontPosition=\"belowImage\"}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedFlashcardSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("frontPosition", out var frontPos);
        attrs.TryGetValue("backPosition", out var backPos);

        string frontRaw;
        if (body.SubSections.TryGetValue("front", out var explicitFront))
        {
            if (!string.IsNullOrWhiteSpace(body.MainBody))
                return new Error("Markdown.InvalidFlashcard", $"Flashcard at line {openLine} of '{sourceLabel}' has content before ':::front'. Put front content inside ':::front' or omit ':::front'.", ErrorType.Validation, Path: $"markdown:{openLine}");
            frontRaw = explicitFront;
        }
        else
        {
            frontRaw = body.MainBody;
        }

        if (!body.SubSections.TryGetValue("back", out var backRaw))
            return new Error("Markdown.InvalidFlashcard", $"Flashcard directive at line {openLine} of '{sourceLabel}' requires a ':::back' section.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var frontRes = ParseFlashcardFace(frontRaw, frontPos, "front", openLine, sourceLabel);
        if (!frontRes.IsSuccess) return frontRes.Error!;
        var backRes = ParseFlashcardFace(backRaw, backPos, "back", openLine, sourceLabel);
        if (!backRes.IsSuccess) return backRes.Error!;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "flashcard",
            Text: null,
            MaxOptions: null,
            IsMultiCorrect: false,
            Options: [],
            Front: frontRes.Value,
            Back: backRes.Value,
            LayoutOverrides: layoutOverrides,
            ImagePath: null,
            Explanation: null,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey));
    }

    private static Result<JsonFlashcardSideSpec> ParseFlashcardFace(
        string raw,
        string? positionAttr,
        string faceLabel,
        int openLine,
        string sourceLabel)
    {
        var imgRes = ExtractSingleStandaloneImage(
            raw, openLine, sourceLabel, "Markdown.InvalidFlashcard",
            $"Flashcard {faceLabel} face at line {openLine} of '{sourceLabel}' contains multiple images; at most one image per face is supported.",
            initialImagePath: null);
        if (!imgRes.IsSuccess) return imgRes.Error!;

        var (text, imagePath, _) = imgRes.Value;
        return new JsonFlashcardSideSpec(
            string.IsNullOrWhiteSpace(text) ? null : text,
            string.IsNullOrWhiteSpace(imagePath) ? null : imagePath,
            string.IsNullOrWhiteSpace(positionAttr) ? null : positionAttr);
    }
}

internal sealed class CaseDirectiveParser : IMarkdownDirectiveParser
{
    public static CaseDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "title", "image", "imagePath", "caption", "explanation"
    };

    private sealed record ParsedCaseBody(
        string StemRaw,
        List<string> ChildDirectiveDocs,
        Dictionary<string, string> SubSections);

    public string CanonicalName => "case";
    public IReadOnlyList<string> Aliases => ["case", "case-group", "casegroup"];
    public MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;

    public Result<MarkdownDirectiveResult> Parse(string[] lines, ref int lineIdx, MarkdownDirectiveParseContext ctx)
    {
        if (!string.IsNullOrWhiteSpace(ctx.PositionalArg))
            return new Error("Markdown.InvalidDirectiveAttr", $"Directive ':::case' at line {ctx.OpenLine} does not accept positional arguments.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

        var attrCheck = ValidateDirectiveAttributes(ctx.Attrs, Attrs, "case", ctx.OpenLine, ctx.SourceLabel);
        if (!attrCheck.IsSuccess) return attrCheck.Error!;

        var caseBodyRes = ReadCaseDirectiveBody(lines, ref lineIdx, ctx.OpenLine, ctx.SourceLabel);
        if (!caseBodyRes.IsSuccess) return caseBodyRes.Error!;

        var body = caseBodyRes.Value;
        ctx.Attrs.TryGetValue("ref", out var refKey);
        ctx.Attrs.TryGetValue("title", out var title);
        ctx.Attrs.TryGetValue("caption", out var captionAttr);

        var imgAttrRes = TryResolvePairAttr(ctx.Attrs, "image", "imagePath", ":::case", required: false, null, ctx.OpenLine, ctx.SourceLabel);
        if (!imgAttrRes.IsSuccess) return imgAttrRes.Error!;

        var extractRes = ExtractSingleStandaloneImage(
            body.StemRaw, ctx.OpenLine, ctx.SourceLabel, "Markdown.InvalidCase",
            $"':::case' at line {ctx.OpenLine} of '{ctx.SourceLabel}' specifies multiple stem images.",
            imgAttrRes.Value, normalizeNewlines: true);
        if (!extractRes.IsSuccess) return extractRes.Error!;
        var (stem, stemImagePath, extractedCaption) = extractRes.Value;
        string? stemCaption = string.IsNullOrWhiteSpace(captionAttr) ? extractedCaption : captionAttr.Trim();

        var subQuestionSpecs = new List<JsonQuestionSpec>();
        for (int idx = 0; idx < body.ChildDirectiveDocs.Count; idx++)
        {
            var childDoc = body.ChildDirectiveDocs[idx];
            var childLines = childDoc.Replace("\r\n", "\n").Split('\n');
            var childRes = ctx.ParseNestedQuizQuestions(childLines, $"{ctx.SourceLabel}:case:{idx + 1}");
            if (!childRes.IsSuccess) return childRes.Error!;
            foreach (var childQ in childRes.Value)
            {
                if (string.Equals(childQ.Type?.Trim(), "case", StringComparison.OrdinalIgnoreCase))
                    return new Error("Case.NestedCaseNotAllowed", $"Nested '::::case' inside ':::case' at line {ctx.OpenLine} of '{ctx.SourceLabel}' is not allowed.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");
                subQuestionSpecs.Add(childQ);
            }
        }

        if (subQuestionSpecs.Count == 0)
            return new Error("Markdown.InvalidCase", $"':::case' at line {ctx.OpenLine} of '{ctx.SourceLabel}' must contain at least one '::::<type>' sub-question.", ErrorType.Validation, Path: $"markdown:{ctx.OpenLine}");

        var expBody = new ParsedDirectiveBody(string.Empty, body.SubSections);
        var expRes = ResolveExplanation(ctx.Attrs, expBody, ctx.OpenLine, ctx.SourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;

        var layoutRes = TryResolveLayoutOverrides(expBody, ctx.OpenLine, ctx.SourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new CaseGroupPayload(
            string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            stem,
            stemImagePath,
            stemCaption,
            [],
            expRes.Value);

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "case",
            Text: null,
            MaxOptions: null,
            IsMultiCorrect: false,
            Options: [],
            Front: null,
            Back: null,
            LayoutOverrides: layoutOverrides,
            ImagePath: null,
            Explanation: expRes.Value,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            PayloadJson: Phase1PayloadCodec.Serialize(payload),
            SubQuestions: subQuestionSpecs));
    }

    private static Result<ParsedCaseBody> ReadCaseDirectiveBody(
        string[] lines,
        ref int lineIdx,
        int openLine,
        string sourceLabel)
    {
        var stemBuffer = new StringBuilder();
        var subSections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var childDocs = new List<string>();
        var currentSectionBuffer = stemBuffer;
        string? activeSection = null;
        StringBuilder? activeChildBuffer = null;
        string? innerCodeFence = null;
        bool closed = false;

        for (lineIdx = lineIdx + 1; lineIdx < lines.Length; lineIdx++)
        {
            var innerLine = lines[lineIdx];
            var innerTrim = innerLine.Trim();

            if (innerCodeFence is null && MarkdownFenceHelper.TryOpenCodeFence(innerTrim, out var innerToken))
            {
                innerCodeFence = innerToken;
                (activeChildBuffer ?? currentSectionBuffer).AppendLine(innerLine);
                continue;
            }
            if (innerCodeFence is not null)
            {
                (activeChildBuffer ?? currentSectionBuffer).AppendLine(innerLine);
                if (MarkdownFenceHelper.IsCloseCodeFence(innerTrim, innerCodeFence))
                    innerCodeFence = null;
                continue;
            }

            if (activeChildBuffer is not null)
            {
                if (innerTrim == "::::")
                {
                    activeChildBuffer.AppendLine(":::");
                    childDocs.Add(activeChildBuffer.ToString());
                    activeChildBuffer = null;
                    continue;
                }
                if (innerTrim.StartsWith("::::", StringComparison.Ordinal))
                {
                    var subM = QuadSubSectionRegex().Match(innerTrim);
                    if (subM.Success)
                    {
                        activeChildBuffer.AppendLine(":::" + subM.Groups["section"].Value);
                        continue;
                    }
                    return new Error("Markdown.UnclosedDirective", $"Nested '::::' fence inside ':::case' sub-question at line {lineIdx + 1} of '{sourceLabel}' is not supported.", ErrorType.Validation, Path: $"markdown:{lineIdx + 1}");
                }
                if (innerTrim == ":::")
                {
                    return new Error("Markdown.UnclosedDirective", $"Unclosed child '::::' block inside ':::case' starting at line {openLine} before closing ':::' at line {lineIdx + 1}.", ErrorType.Validation, Path: $"markdown:{openLine}");
                }
                activeChildBuffer.AppendLine(innerLine);
                continue;
            }

            if (innerTrim == ":::")
            {
                closed = true;
                break;
            }

            if (innerTrim.StartsWith("::::", StringComparison.Ordinal))
            {
                if (activeSection is not null)
                    return new Error("Markdown.InvalidCase", $"Child directive '{innerTrim}' at line {lineIdx + 1} cannot appear inside ':::{activeSection}' of ':::case'. Put all child directives before ':::explanation' or ':::layout'.", ErrorType.Validation, Path: $"markdown:{lineIdx + 1}");

                var quadOpen = QuadDirectiveOpenRegex().Match(innerTrim);
                if (!quadOpen.Success)
                    return new Error("Markdown.InvalidDirectiveAttr", $"Malformed quad-colon directive '{innerTrim}' inside ':::case' at line {lineIdx + 1} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{lineIdx + 1}");

                activeChildBuffer = new StringBuilder();
                activeChildBuffer.AppendLine(":::" + quadOpen.Groups["name"].Value + quadOpen.Groups["rest"].Value);
                continue;
            }

            if (innerTrim.StartsWith(":::", StringComparison.Ordinal))
            {
                var subMatch = DirectiveSubSectionRegex().Match(innerTrim);
                if (subMatch.Success)
                {
                    var sectionName = subMatch.Groups["section"].Value.Trim().ToLowerInvariant();
                    if (!AllowedExplanationLayoutSubSections.Contains(sectionName))
                    {
                        return new Error(
                            "Markdown.UnknownSubSection",
                            $"Unknown sub-section ':::{sectionName}' inside ':::case' at line {lineIdx + 1} of '{sourceLabel}'. Allowed sub-sections: ':::explanation', ':::layout'.",
                            ErrorType.Validation,
                            Path: $"markdown:{lineIdx + 1}");
                    }
                    if (string.Equals(activeSection, sectionName, StringComparison.OrdinalIgnoreCase) || subSections.ContainsKey(sectionName))
                    {
                        return new Error("Markdown.DuplicateSubSection", $"Duplicate sub-section ':::{sectionName}' inside ':::case' at line {lineIdx + 1} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{lineIdx + 1}");
                    }
                    if (activeSection is not null)
                        subSections[activeSection] = currentSectionBuffer.ToString().Trim();
                    activeSection = sectionName;
                    currentSectionBuffer = new StringBuilder();
                    continue;
                }

                return new Error("Markdown.UnclosedDirective", $"Unclosed ':::case' starting at line {openLine} before new fence '{innerTrim}' at line {lineIdx + 1}. Use quad-colon '::::<type>' for nested sub-questions.", ErrorType.Validation, Path: $"markdown:{openLine}");
            }

            currentSectionBuffer.AppendLine(innerLine);
        }

        if (!closed)
            return new Error("Markdown.UnclosedDirective", $"Unclosed ':::case' starting at line {openLine} of '{sourceLabel}'. Add a closing ':::' line.", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (activeSection is not null)
            subSections[activeSection] = currentSectionBuffer.ToString().Trim();

        return new ParsedCaseBody(stemBuffer.ToString(), childDocs, subSections);
    }
}
