using System.Globalization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using static Meloberry.Infrastructure.ContentSpecs.MarkdownDirectiveFrame;

namespace Meloberry.Infrastructure.ContentSpecs.Directives;

internal sealed class FillBlankDirectiveParser : StandardMarkdownDirectiveParser
{
    public static FillBlankDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "fuzzy", "caseSensitive", "placeholder", "explanation"
    };

    public override string CanonicalName => "fill-blank";
    public override IReadOnlyList<string> Aliases => ["fill-blank", "fillblank"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::fill-blank{fuzzy=true caseSensitive=false}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);

        var fuzzyRes = TryParseBoolAttr(attrs, "fuzzy", true, ":::fill-blank", openLine, sourceLabel);
        if (!fuzzyRes.IsSuccess) return fuzzyRes.Error!;
        bool fuzzy = fuzzyRes.Value;

        var csRes = TryParseBoolAttr(attrs, "caseSensitive", false, ":::fill-blank", openLine, sourceLabel);
        if (!csRes.IsSuccess) return csRes.Error!;
        bool caseSensitive = csRes.Value;

        attrs.TryGetValue("placeholder", out var rawPlaceholder);
        var placeholder = string.IsNullOrWhiteSpace(rawPlaceholder) ? null : rawPlaceholder.Trim();

        var template = body.MainBody.Trim();
        var slotsRes = Phase1PayloadRules.ParseFillBlankTemplate(template);
        if (!slotsRes.IsSuccess)
            return new Error("Markdown.InvalidFillBlank", $"Invalid ':::fill-blank' at line {openLine} of '{sourceLabel}': {slotsRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new FillBlankPayload(template, slotsRes.Value, fuzzy, caseSensitive, explanation, placeholder);
        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "fill-blank",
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

internal sealed class AssertionReasonDirectiveParser : StandardMarkdownDirectiveParser
{
    public static AssertionReasonDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "answer", "scheme", "explanation"
    };

    public override string CanonicalName => "assertion-reason";
    public override IReadOnlyList<string> Aliases => ["assertion-reason", "assertionreason"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::assertion-reason{answer=\"both-explain\" scheme=\"4opt\"}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        if (!attrs.TryGetValue("answer", out var rawAnswer) || string.IsNullOrWhiteSpace(rawAnswer))
            return new Error("Markdown.InvalidAssertionReason", $"':::assertion-reason' at line {openLine} of '{sourceLabel}' requires an 'answer' attribute ({string.Join(", ", Phase1PayloadRules.AssertionReasonAnswers)}).", ErrorType.Validation, Path: $"markdown:{openLine}");

        var answer = Phase1PayloadRules.NormalizeAssertionReasonAnswer(rawAnswer);
        if (!Phase1PayloadRules.IsValidAssertionReasonAnswer(answer))
            return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'answer' value '{rawAnswer}' on ':::assertion-reason' at line {openLine} of '{sourceLabel}'. Allowed: {string.Join(", ", Phase1PayloadRules.AssertionReasonAnswers)}.", ErrorType.Validation, Path: $"markdown:{openLine}");

        attrs.TryGetValue("scheme", out var rawScheme);
        if (!string.IsNullOrWhiteSpace(rawScheme) && !Phase1PayloadRules.IsValidAssertionReasonScheme(rawScheme))
            return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'scheme' value '{rawScheme}' on ':::assertion-reason' at line {openLine} of '{sourceLabel}'. Use '4opt' or '5opt'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var scheme = Phase1PayloadRules.ResolveAssertionReasonScheme(rawScheme, answer);
        if (answer == "both-false" && scheme == "4opt")
            return new Error("Markdown.InvalidAssertionReason", $"':::assertion-reason' at line {openLine} of '{sourceLabel}' cannot pair answer 'both-false' with scheme '4opt'. Use scheme='5opt' or omit scheme.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var assertionLines = new List<string>();
        var reasonLines = new List<string>();
        string? activePart = null;
        bool seenA = false;
        bool seenR = false;

        foreach (var rawLine in body.MainBody.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (trimmed.StartsWith("A:", StringComparison.OrdinalIgnoreCase) &&
                (trimmed.Length == 2 || char.IsWhiteSpace(trimmed[2])))
            {
                if (seenA)
                    return new Error("Markdown.InvalidAssertionReason", $"Duplicate 'A:' statement in ':::assertion-reason' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
                seenA = true;
                activePart = "A";
                assertionLines.Add(trimmed[2..].Trim());
                continue;
            }
            if (trimmed.StartsWith("R:", StringComparison.OrdinalIgnoreCase) &&
                (trimmed.Length == 2 || char.IsWhiteSpace(trimmed[2])))
            {
                if (seenR)
                    return new Error("Markdown.InvalidAssertionReason", $"Duplicate 'R:' statement in ':::assertion-reason' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");
                seenR = true;
                activePart = "R";
                reasonLines.Add(trimmed[2..].Trim());
                continue;
            }
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                if (activePart == "A") assertionLines.Add(string.Empty);
                else if (activePart == "R") reasonLines.Add(string.Empty);
                continue;
            }
            if (activePart == "A") assertionLines.Add(trimmed);
            else if (activePart == "R") reasonLines.Add(trimmed);
            else
                return new Error("Markdown.InvalidAssertionReason", $"Unexpected line '{trimmed}' in ':::assertion-reason' at line {openLine} of '{sourceLabel}'. Prefix statements with 'A:' and 'R:'.", ErrorType.Validation, Path: $"markdown:{openLine}");
        }

        var assertion = string.Join('\n', assertionLines).Trim();
        var reason = string.Join('\n', reasonLines).Trim();
        if (string.IsNullOrWhiteSpace(assertion) || string.IsNullOrWhiteSpace(reason))
            return new Error("Markdown.InvalidAssertionReason", $"':::assertion-reason' at line {openLine} of '{sourceLabel}' requires both non-empty 'A:' and 'R:' statements.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new AssertionReasonPayload(assertion, reason, answer, scheme, explanation);
        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "assertion-reason",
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

internal sealed class SpotErrorDirectiveParser : StandardMarkdownDirectiveParser
{
    public static SpotErrorDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "requireFix", "allowNoError", "noError", "image", "imagePath", "explanation"
    };

    public override string CanonicalName => "spot-error";
    public override IReadOnlyList<string> Aliases => ["spot-error", "spoterror"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override string PositionalArgHint => " Use ':::spot-error{requireFix=false allowNoError=true}'.";
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);

        var rfRes = TryParseBoolAttr(attrs, "requireFix", false, ":::spot-error", openLine, sourceLabel);
        if (!rfRes.IsSuccess) return rfRes.Error!;
        bool requireFix = rfRes.Value;

        var neRes = TryParseBoolAttr(attrs, "noError", false, ":::spot-error", openLine, sourceLabel);
        if (!neRes.IsSuccess) return neRes.Error!;
        bool noError = neRes.Value;

        var aneRes = TryParseBoolAttr(attrs, "allowNoError", noError, ":::spot-error", openLine, sourceLabel);
        if (!aneRes.IsSuccess) return aneRes.Error!;
        bool allowNoError = aneRes.Value;
        if (noError && !allowNoError)
            return new Error("Markdown.InvalidSpotError", $"':::spot-error' at line {openLine} of '{sourceLabel}' cannot set 'noError=true' with 'allowNoError=false'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var imgAttrRes = TryResolvePairAttr(attrs, "image", "imagePath", ":::spot-error", required: false, null, openLine, sourceLabel);
        if (!imgAttrRes.IsSuccess) return imgAttrRes.Error!;

        var extractRes = ExtractSingleStandaloneImage(
            body.MainBody, openLine, sourceLabel, "Markdown.InvalidSpotError",
            $"':::spot-error' at line {openLine} of '{sourceLabel}' specifies multiple images. Keep only one image (attribute or standalone image line).",
            imgAttrRes.Value);
        if (!extractRes.IsSuccess) return extractRes.Error!;
        var (template, imagePath, _) = extractRes.Value;
        var segsRes = Phase1PayloadRules.ParseSpotErrorTemplate(template);
        if (!segsRes.IsSuccess)
            return new Error("Markdown.InvalidSpotError", $"Invalid ':::spot-error' at line {openLine} of '{sourceLabel}': {segsRes.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        int candidateCount = segsRes.Value.Count(s => s.IsCandidate);
        int errorCount = segsRes.Value.Count(s => s.IsError);
        if (candidateCount < 2)
            return new Error("Markdown.InvalidSpotError", $"':::spot-error' at line {openLine} of '{sourceLabel}' must define at least 2 candidate '[span]' segments.", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (noError && errorCount > 0)
            return new Error("Markdown.InvalidSpotError", $"':::spot-error' at line {openLine} of '{sourceLabel}' has 'noError=true' but also marks error span(s).", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (!noError && errorCount == 0)
            return new Error("Markdown.InvalidSpotError", $"':::spot-error' at line {openLine} of '{sourceLabel}' must mark at least one error span '[~~wrong~~ -> right]' or set 'noError=true'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;
        string? explanation = expRes.Value;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new SpotErrorPayload(template, segsRes.Value, requireFix, allowNoError, noError, explanation, imagePath);
        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "spot-error",
            Text: null,
            MaxOptions: null,
            IsMultiCorrect: false,
            Options: [],
            Front: null,
            Back: null,
            LayoutOverrides: layoutOverrides,
            ImagePath: imagePath,
            Explanation: explanation,
            Ref: string.IsNullOrWhiteSpace(refKey) ? null : refKey,
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}

internal sealed class ClassifyDirectiveParser : StandardMarkdownDirectiveParser
{
    public static ClassifyDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "title", "explanation"
    };

    public override string CanonicalName => "classify";
    public override IReadOnlyList<string> Aliases => ["classify", "bucket-sort"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;

        var parsed = Phase3PayloadRules.ParseClassifyLines(body.MainBody, title, expRes.Value);
        if (!parsed.IsSuccess)
            return new Error("Markdown.InvalidClassify", $"Invalid ':::classify' at line {openLine} of '{sourceLabel}': {parsed.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "classify",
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
            PayloadJson: Phase1PayloadCodec.Serialize(parsed.Value)));
    }
}

internal sealed class MatchDirectiveParser : StandardMarkdownDirectiveParser
{
    public static MatchDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "title", "explanation"
    };

    public override string CanonicalName => "match";
    public override IReadOnlyList<string> Aliases => ["match", "match-following"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("title", out var title);

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;

        var parsed = Phase3PayloadRules.ParseMatchLines(body.MainBody, title, expRes.Value);
        if (!parsed.IsSuccess)
            return new Error("Markdown.InvalidMatch", $"Invalid ':::match' at line {openLine} of '{sourceLabel}': {parsed.Error!.Description}", ErrorType.Validation, Path: $"markdown:{openLine}");

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "match",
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
            PayloadJson: Phase1PayloadCodec.Serialize(parsed.Value)));
    }
}

internal sealed class NumericDirectiveParser : StandardMarkdownDirectiveParser
{
    public static NumericDirectiveParser Instance { get; } = new();

    private static readonly HashSet<string> Attrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ref", "answer", "tolerance", "toleranceMode", "unit", "placeholder", "image", "imagePath", "explanation"
    };

    public override string CanonicalName => "numeric";
    public override IReadOnlyList<string> Aliases => ["numeric", "numeric-tolerance"];
    public override MarkdownDirectiveCategory Category => MarkdownDirectiveCategory.Question;
    protected override HashSet<string> AllowedAttrs => Attrs;
    protected override HashSet<string> AllowedSubSections => AllowedExplanationLayoutSubSections;

    protected override Result<MarkdownDirectiveResult> ParseBody(
        int openLine, string sourceLabel, Dictionary<string, string> attrs, ParsedDirectiveBody body)
    {
        attrs.TryGetValue("ref", out var refKey);
        attrs.TryGetValue("unit", out var unit);
        attrs.TryGetValue("placeholder", out var placeholder);
        attrs.TryGetValue("toleranceMode", out var tolModeAttr);

        if (!attrs.TryGetValue("answer", out var rawAns) || string.IsNullOrWhiteSpace(rawAns))
            return new Error("Markdown.InvalidDirectiveAttr", $"':::numeric' at line {openLine} of '{sourceLabel}' requires an 'answer' attribute.", ErrorType.Validation, Path: $"markdown:{openLine}");
        if (!double.TryParse(rawAns.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ansVal) || !double.IsFinite(ansVal))
            return new Error("Markdown.InvalidDirectiveAttr", $"Invalid numeric 'answer' '{rawAns}' on ':::numeric' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        attrs.TryGetValue("tolerance", out var rawTol);
        if (!Phase3PayloadRules.TryParseToleranceSpec(rawTol, tolModeAttr, out var tolVal, out var tolMode))
            return new Error("Markdown.InvalidDirectiveAttr", $"Invalid 'tolerance'/'toleranceMode' on ':::numeric' at line {openLine} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{openLine}");

        var imgAttrRes = TryResolvePairAttr(attrs, "image", "imagePath", ":::numeric", required: false, null, openLine, sourceLabel);
        if (!imgAttrRes.IsSuccess) return imgAttrRes.Error!;

        var extractRes = ExtractSingleStandaloneImage(
            body.MainBody, openLine, sourceLabel, "Markdown.InvalidNumeric",
            $"':::numeric' at line {openLine} of '{sourceLabel}' specifies multiple images.",
            imgAttrRes.Value, normalizeNewlines: true);
        if (!extractRes.IsSuccess) return extractRes.Error!;
        var (prompt, imagePath, _) = extractRes.Value;

        var expRes = ResolveExplanation(attrs, body, openLine, sourceLabel);
        if (!expRes.IsSuccess) return expRes.Error!;

        var layoutRes = TryResolveLayoutOverrides(body, openLine, sourceLabel);
        if (!layoutRes.IsSuccess) return layoutRes.Error!;
        var layoutOverrides = layoutRes.Value;

        var payload = new NumericPayload(
            prompt,
            ansVal,
            tolVal,
            tolMode,
            string.IsNullOrWhiteSpace(unit) ? null : unit.Trim(),
            string.IsNullOrWhiteSpace(placeholder) ? null : placeholder.Trim(),
            expRes.Value,
            imagePath);

        return new MarkdownDirectiveResult(Question: new JsonQuestionSpec(
            Type: "numeric",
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
            PayloadJson: Phase1PayloadCodec.Serialize(payload)));
    }
}
