using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using static Meloberry.Infrastructure.ContentSpecs.Parsers.SessionIrJsonReader;

namespace Meloberry.Infrastructure.ContentSpecs.Parsers;

internal sealed class McqSpecIrParser : IQuizSpecIrParser
{
    public static McqSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "text", "imagePath", "isMultiCorrect", "shuffleOptions", "maxOptions", "options", "explanation" };
    private static readonly HashSet<string> OptionKeys = new(StringComparer.Ordinal)
        { "index", "text", "imagePath", "isCorrect", "explanation" };

    public string Topic => "mcq";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var text = GetOptionalString(d, "text", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var isMulti = GetOptionalBool(d, "isMultiCorrect", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var shuffleOpts = GetOptionalBool(d, "shuffleOptions", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var maxOpts = GetOptionalInt(d, "maxOptions", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(imgPath))
            ctx.Issues.Add(new($"{ctx.DataPath}.text", "Json.InvalidQuestion", "MCQ requires non-empty 'text' or 'imagePath'.", null, ctx.CompId, ctx.SpecId));

        var opts = new List<JsonMcqOptionSpec>();
        if (!d.TryGetProperty("options", out var optsEl) || optsEl.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.options", "Json.InvalidQuestion", "MCQ requires an 'options' array.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        int oIdx = 0;
        foreach (var oEl in optsEl.EnumerateArray())
        {
            var oPath = $"{ctx.DataPath}.options[{oIdx}]";
            if (oEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(oPath, "Json.InvalidQuestion", "MCQ option must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                oIdx++;
                continue;
            }
            CheckAllowedKeys(oEl, oPath, OptionKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var idxVal = GetOptionalInt(oEl, "index", oPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? (oIdx + 1);
            var oText = GetOptionalString(oEl, "text", oPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var oImg = GetOptionalString(oEl, "imagePath", oPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var oCorr = GetOptionalBool(oEl, "isCorrect", oPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
            var oExp = GetOptionalString(oEl, "explanation", oPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            opts.Add(new JsonMcqOptionSpec(idxVal, oText, oImg, oCorr, oExp));
            oIdx++;
        }

        ctx.Questions.Add(new JsonQuestionSpec("mcq", text, maxOpts, isMulti, opts, null, null, ctx.LayoutOverrides, imgPath, exp, ctx.RefKey, ShuffleOptions: shuffleOpts));
    }
}

internal sealed class FlashcardSpecIrParser : IQuizSpecIrParser
{
    public static FlashcardSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "front", "back" };
    private static readonly HashSet<string> SideKeys = new(StringComparer.Ordinal) { "text", "imagePath", "position" };

    public string Topic => "flashcard";

    public void Parse(QuizSpecParseContext ctx)
    {
        CheckAllowedKeys(ctx.Data, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var front = ReadSide(ctx.Data, "front", ctx);
        var back = ReadSide(ctx.Data, "back", ctx);
        ctx.Questions.Add(new JsonQuestionSpec("flashcard", null, null, false, [], front, back, ctx.LayoutOverrides, null, null, ctx.RefKey));
    }

    private static JsonFlashcardSideSpec? ReadSide(JsonElement parent, string propName, QuizSpecParseContext ctx)
    {
        var sidePath = $"{ctx.DataPath}.{propName}";
        if (!parent.TryGetProperty(propName, out var sideEl) || sideEl.ValueKind != JsonValueKind.Object)
        {
            ctx.Issues.Add(new(sidePath, "Json.InvalidQuestion", $"Flashcard requires a '{propName}' object.", null, ctx.CompId, ctx.SpecId));
            return null;
        }
        CheckAllowedKeys(sideEl, sidePath, SideKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var text = GetOptionalString(sideEl, "text", sidePath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var img = GetOptionalString(sideEl, "imagePath", sidePath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var pos = GetOptionalString(sideEl, "position", sidePath, ctx.Issues, ctx.CompId, ctx.SpecId);
        return new JsonFlashcardSideSpec(text, img, pos);
    }
}

internal sealed class FillBlankSpecIrParser : IQuizSpecIrParser
{
    public static FillBlankSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "text", "imagePath", "fuzzy", "caseSensitive", "placeholder", "explanation" };

    public string Topic => "fill-blank";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var text = GetRequiredString(d, "text", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Fill-blank requires 'text' with '{{answer}}' slots.") ?? string.Empty;
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var fuzzy = GetOptionalBool(d, "fuzzy", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
        var cs = GetOptionalBool(d, "caseSensitive", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var ph = GetOptionalString(d, "placeholder", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var parsedBlanks = PayloadRules.ParseFillBlankTemplate(text);
        if (!parsedBlanks.IsSuccess)
            ctx.Issues.Add(new($"{ctx.DataPath}.text", parsedBlanks.Error!.Code, parsedBlanks.Error.Description, parsedBlanks.Error.Hint, ctx.CompId, ctx.SpecId));
        var payload = new FillBlankPayload(text, parsedBlanks.IsSuccess ? parsedBlanks.Value : [], fuzzy, cs, exp, ph, imgPath);
        ctx.Questions.Add(new JsonQuestionSpec("fill-blank", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class AssertionReasonSpecIrParser : IQuizSpecIrParser
{
    public static AssertionReasonSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "assertion", "reason", "answer", "scheme", "imagePath", "customOptions", "explanation" };
    private static readonly HashSet<string> CustomOptKeys = new(StringComparer.Ordinal)
        { "code", "label" };

    public string Topic => "assertion-reason";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var assertion = GetRequiredString(d, "assertion", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Assertion-Reason requires 'assertion'.") ?? string.Empty;
        var reason = GetRequiredString(d, "reason", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Assertion-Reason requires 'reason'.") ?? string.Empty;
        var answer = GetRequiredString(d, "answer", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Assertion-Reason requires 'answer'.") ?? string.Empty;
        var scheme = GetOptionalString(d, "scheme", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        List<AssertionReasonCustomOption>? customOpts = null;
        if (d.TryGetProperty("customOptions", out var coEl) && coEl.ValueKind != JsonValueKind.Null)
        {
            if (coEl.ValueKind != JsonValueKind.Array)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.customOptions", "Json.InvalidType", "Assertion-Reason 'customOptions' must be an array of {code, label}.", null, ctx.CompId, ctx.SpecId));
            }
            else
            {
                customOpts = [];
                int idx = 0;
                foreach (var item in coEl.EnumerateArray())
                {
                    var itemPath = $"{ctx.DataPath}.customOptions[{idx}]";
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        ctx.Issues.Add(new(itemPath, "Json.InvalidQuestion", "Custom option must be a JSON object with 'code' and 'label'.", null, ctx.CompId, ctx.SpecId));
                        idx++;
                        continue;
                    }
                    CheckAllowedKeys(item, itemPath, CustomOptKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
                    var code = GetRequiredString(item, "code", itemPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Custom option requires 'code'.") ?? string.Empty;
                    var label = GetRequiredString(item, "label", itemPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Custom option requires 'label'.") ?? string.Empty;
                    customOpts.Add(new AssertionReasonCustomOption(code, label));
                    idx++;
                }
            }
        }
        var normAns = customOpts is { Count: > 0 } ? answer.Trim() : PayloadRules.NormalizeAssertionReasonAnswer(answer);
        var normScheme = PayloadRules.ResolveAssertionReasonScheme(scheme, normAns);
        var payload = new AssertionReasonPayload(assertion, reason, normAns, normScheme, exp, imgPath, customOpts);
        ctx.Questions.Add(new JsonQuestionSpec("assertion-reason", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class SpotErrorSpecIrParser : IQuizSpecIrParser
{
    public static SpotErrorSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "text", "imagePath", "requireFix", "allowNoError", "noError", "explanation" };

    public string Topic => "spot-error";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var text = GetRequiredString(d, "text", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Spot-error requires 'text'.") ?? string.Empty;
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var requireFix = GetOptionalBool(d, "requireFix", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var noError = GetOptionalBool(d, "noError", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var allowNoError = GetOptionalBool(d, "allowNoError", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? noError;
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var parsedSegs = PayloadRules.ParseSpotErrorTemplate(text);
        if (!parsedSegs.IsSuccess)
            ctx.Issues.Add(new($"{ctx.DataPath}.text", parsedSegs.Error!.Code, parsedSegs.Error.Description, parsedSegs.Error.Hint, ctx.CompId, ctx.SpecId));
        var payload = new SpotErrorPayload(text, parsedSegs.IsSuccess ? parsedSegs.Value : [], requireFix, allowNoError, noError, exp, imgPath);
        ctx.Questions.Add(new JsonQuestionSpec("spot-error", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class DiffSpecIrParser : IQuizSpecIrParser
{
    public static DiffSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "mode", "title", "bank", "distractors", "requireFix", "shuffleBank", "fuzzy", "caseSensitive", "allowNoError", "placeholder", "headers", "alignments", "rows", "explanation" };

    public string Topic => "diff";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var modeRaw = GetRequiredString(d, "mode", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Diff requires 'mode' ('fill', 'spot-wrong', or 'rearrange').") ?? string.Empty;
        var mode = PayloadRules.NormalizeDiffMode(modeRaw);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var bank = GetOptionalBool(d, "bank", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var distractors = GetOptionalStringArray(d, "distractors", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var requireFix = GetOptionalBool(d, "requireFix", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var shuffleBank = GetOptionalBool(d, "shuffleBank", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
        var fuzzy = GetOptionalBool(d, "fuzzy", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
        var cs = GetOptionalBool(d, "caseSensitive", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var allowNoError = GetOptionalBool(d, "allowNoError", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var ph = GetOptionalString(d, "placeholder", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var headers = GetOptionalStringArray(d, "headers", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var alignments = GetOptionalStringArray(d, "alignments", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var rows = GetOptionalStringMatrix(d, "rows", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);

        if (ctx.LoadedBody is not null)
        {
            if (headers is not null || rows is not null)
            {
                ctx.Issues.Add(new(ctx.SpecPath, "Json.ConflictingContent", "Diff spec cannot specify both 'bodyFile' and inline 'headers'/'rows'.", null, ctx.CompId, ctx.SpecId));
                return;
            }
            var tblRes = PayloadRules.ParseMarkdownTable(ctx.LoadedBody);
            if (!tblRes.IsSuccess)
            {
                ctx.Issues.Add(new($"{ctx.SpecPath}.bodyFile", tblRes.Error!.Code, tblRes.Error.Description, tblRes.Error.Hint, ctx.CompId, ctx.SpecId));
                return;
            }
            headers = tblRes.Value.Headers.ToList();
            alignments = tblRes.Value.Alignments.ToList();
            rows = tblRes.Value.Rows.ToList();
        }

        headers ??= [];
        rows ??= [];
        alignments ??= Enumerable.Repeat("left", headers.Count).ToList();
        var parsedCells = PayloadRules.ParseDifferentiationTable(mode, headers, rows);
        if (!parsedCells.IsSuccess)
            ctx.Issues.Add(new(ctx.DataPath, parsedCells.Error!.Code, parsedCells.Error.Description, parsedCells.Error.Hint, ctx.CompId, ctx.SpecId));

        var payload = new DifferentiationPayload(mode, title, bank, fuzzy, cs, allowNoError, headers, alignments, rows,
            parsedCells.IsSuccess ? parsedCells.Value : [], exp, ph, distractors, requireFix, shuffleBank);
        ctx.Questions.Add(new JsonQuestionSpec("diff", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}
