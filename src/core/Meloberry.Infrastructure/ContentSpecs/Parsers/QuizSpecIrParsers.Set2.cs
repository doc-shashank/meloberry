using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using static Meloberry.Infrastructure.ContentSpecs.Parsers.SessionIrJsonReader;

namespace Meloberry.Infrastructure.ContentSpecs.Parsers;

internal sealed class MechanismSpecIrParser : IQuizSpecIrParser
{
    public static MechanismSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "steps", "explanation" };
    private static readonly HashSet<string> StepKeys = new(StringComparer.Ordinal) { "stepId", "orderGroup", "text", "isDistractor" };

    public string Topic => "mechanism";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (!d.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.steps", "Json.InvalidQuestion", "Mechanism requires a 'steps' array.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var steps = new List<MechanismStep>();
        int stIdx = 0;
        foreach (var stEl in stepsEl.EnumerateArray())
        {
            var stPath = $"{ctx.DataPath}.steps[{stIdx}]";
            if (stEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(stPath, "Json.InvalidQuestion", "Mechanism step must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                stIdx++;
                continue;
            }
            CheckAllowedKeys(stEl, stPath, StepKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var stepId = GetOptionalInt(stEl, "stepId", stPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? (stIdx + 1);
            var orderGroup = GetOptionalInt(stEl, "orderGroup", stPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? 0;
            var text = GetRequiredString(stEl, "text", stPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Mechanism step requires 'text'.") ?? string.Empty;
            var isDist = GetOptionalBool(stEl, "isDistractor", stPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
            steps.Add(new MechanismStep(stepId, isDist ? 0 : orderGroup, text, isDist));
            stIdx++;
        }
        var payload = new MechanismPayload(title, steps, exp);
        ctx.Questions.Add(new JsonQuestionSpec("mechanism", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class RelabelSpecIrParser : IQuizSpecIrParser
{
    public static RelabelSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "imagePath", "prompt", "mode", "style", "masksPath", "include", "boxes", "distractors", "fuzzy", "caseSensitive", "explanation" };
    private static readonly HashSet<string> BoxKeys = new(StringComparer.Ordinal) { "label", "aliases", "rect" };

    public string Topic => "relabel";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetRequiredString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Relabel requires 'imagePath'.") ?? string.Empty;
        var prompt = GetOptionalString(d, "prompt", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var mode = PayloadRules.NormalizeRelabelMode(GetOptionalString(d, "mode", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? "bank");
        var style = PayloadRules.NormalizeRelabelStyle(GetOptionalString(d, "style", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? "solid");
        var masksPath = GetOptionalString(d, "masksPath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var include = GetOptionalStringArray(d, "include", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var distractors = GetOptionalStringArray(d, "distractors", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
        var fuzzy = GetOptionalBool(d, "fuzzy", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
        var cs = GetOptionalBool(d, "caseSensitive", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);

        var boxes = new List<RelabelBox>();
        bool hasBoxesProp = d.TryGetProperty("boxes", out var boxesEl) && boxesEl.ValueKind != JsonValueKind.Null;
        if (masksPath is not null && hasBoxesProp)
            ctx.Issues.Add(new(ctx.DataPath, "Json.InvalidQuestion", "Relabel cannot specify both 'masksPath' and inline 'boxes'.", null, ctx.CompId, ctx.SpecId));

        if (hasBoxesProp)
        {
            if (boxesEl.ValueKind != JsonValueKind.Array)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.boxes", "Json.InvalidType", "Relabel 'boxes' must be an array.", null, ctx.CompId, ctx.SpecId));
            }
            else
            {
                int bIdx = 0;
                foreach (var bEl in boxesEl.EnumerateArray())
                {
                    var bPath = $"{ctx.DataPath}.boxes[{bIdx}]";
                    if (bEl.ValueKind != JsonValueKind.Object)
                    {
                        ctx.Issues.Add(new(bPath, "Json.InvalidQuestion", "Relabel box must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                        bIdx++;
                        continue;
                    }
                    CheckAllowedKeys(bEl, bPath, BoxKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
                    var label = GetRequiredString(bEl, "label", bPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Relabel box requires 'label'.") ?? string.Empty;
                    var aliases = GetOptionalStringArray(bEl, "aliases", bPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
                    var rect = ReadNormalizedRect(bEl, bPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
                    boxes.Add(new RelabelBox(bIdx + 1, label, aliases, rect));
                    bIdx++;
                }
            }
        }

        var payload = new RelabelImagePayload(imgPath, prompt, mode, style, boxes, distractors, fuzzy, cs, exp, masksPath, include);
        ctx.Questions.Add(new JsonQuestionSpec("relabel", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class ClassifySpecIrParser : IQuizSpecIrParser
{
    public static ClassifySpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "buckets", "items", "explanation" };
    private static readonly HashSet<string> ItemKeys = new(StringComparer.Ordinal) { "bucket", "text" };

    public string Topic => "classify";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var bucketNames = GetOptionalStringArray(d, "buckets", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (bucketNames is null || bucketNames.Count == 0)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.buckets", "Json.InvalidQuestion", "Classify requires a non-empty 'buckets' string array.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var buckets = bucketNames.Select((name, idx) => new ClassifyBucket(idx, name)).ToList();
        var items = new List<ClassifyItem>();
        if (!d.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.items", "Json.InvalidQuestion", "Classify requires an 'items' array.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        int itIdx = 0;
        foreach (var itEl in itemsEl.EnumerateArray())
        {
            var itPath = $"{ctx.DataPath}.items[{itIdx}]";
            if (itEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(itPath, "Json.InvalidQuestion", "Classify item must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                itIdx++;
                continue;
            }
            CheckAllowedKeys(itEl, itPath, ItemKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var bName = GetRequiredString(itEl, "bucket", itPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Classify item requires 'bucket'.") ?? string.Empty;
            var text = GetRequiredString(itEl, "text", itPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Classify item requires 'text'.") ?? string.Empty;
            int bid = buckets.FirstOrDefault(b => string.Equals(b.Name, bName, StringComparison.OrdinalIgnoreCase))?.BucketId ?? -1;
            items.Add(new ClassifyItem(itIdx, bid, text));
            itIdx++;
        }
        var payload = new ClassifyPayload(title, buckets, items, exp);
        ctx.Questions.Add(new JsonQuestionSpec("classify", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class MatchSpecIrParser : IQuizSpecIrParser
{
    public static MatchSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "pairs", "distractors", "explanation" };
    private static readonly HashSet<string> PairKeys = new(StringComparer.Ordinal) { "left", "right" };

    public string Topic => "match";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var distractors = GetOptionalStringArray(d, "distractors", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
        if (!d.TryGetProperty("pairs", out var pairsEl) || pairsEl.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.pairs", "Json.InvalidQuestion", "Match requires a 'pairs' array.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var pairs = new List<MatchPair>();
        int pIdx = 0;
        foreach (var pEl in pairsEl.EnumerateArray())
        {
            var pPath = $"{ctx.DataPath}.pairs[{pIdx}]";
            if (pEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(pPath, "Json.InvalidQuestion", "Match pair must be a JSON object.", null, ctx.CompId, ctx.SpecId));
                pIdx++;
                continue;
            }
            CheckAllowedKeys(pEl, pPath, PairKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var left = GetRequiredString(pEl, "left", pPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Match pair requires 'left'.") ?? string.Empty;
            var right = GetRequiredString(pEl, "right", pPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Match pair requires 'right'.") ?? string.Empty;
            pairs.Add(new MatchPair(pIdx, left, right));
            pIdx++;
        }
        var payload = new MatchPayload(title, pairs, distractors, exp);
        ctx.Questions.Add(new JsonQuestionSpec("match", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class NumericSpecIrParser : IQuizSpecIrParser
{
    public static NumericSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "prompt", "answer", "tolerance", "toleranceMode", "unit", "placeholder", "imagePath", "explanation" };

    public string Topic => "numeric";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var prompt = GetRequiredString(d, "prompt", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Numeric requires 'prompt'.") ?? string.Empty;
        var answer = GetRequiredDouble(d, "answer", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Numeric requires a finite numeric 'answer'.") ?? double.NaN;
        var tol = GetOptionalDouble(d, "tolerance", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? 0.0;
        var tolModeRaw = GetOptionalString(d, "toleranceMode", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (!PayloadRules.IsValidToleranceMode(tolModeRaw))
            ctx.Issues.Add(new($"{ctx.DataPath}.toleranceMode", "Json.InvalidQuestion", $"Invalid toleranceMode '{tolModeRaw}'. Use 'absolute' or 'percent'.", null, ctx.CompId, ctx.SpecId));
        if (!double.IsFinite(tol) || tol < 0)
            ctx.Issues.Add(new($"{ctx.DataPath}.tolerance", "Json.InvalidQuestion", "Numeric 'tolerance' must be a finite number >= 0.", null, ctx.CompId, ctx.SpecId));
        var unit = GetOptionalString(d, "unit", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var ph = GetOptionalString(d, "placeholder", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var payload = new NumericPayload(prompt, answer, tol, PayloadRules.NormalizeToleranceMode(tolModeRaw), unit, ph, exp, imgPath);
        ctx.Questions.Add(new JsonQuestionSpec("numeric", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class CaseSpecIrParser : IQuizSpecIrParser
{
    public static CaseSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "title", "stem", "imagePath", "caption", "questions", "explanation" };
    private static readonly HashSet<string> SubKeys = new(StringComparer.Ordinal) { "topic", "data" };

    public string Topic => "case";

    public void Parse(QuizSpecParseContext ctx)
    {
        if (ctx.CaseDepth > 0)
        {
            ctx.Issues.Add(new(ctx.SpecPath, "Case.NestedCaseNotAllowed", "Nested 'case' sub-questions inside 'case' are not allowed.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var stem = GetRequiredString(d, "stem", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Case requires 'stem'.") ?? string.Empty;
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var caption = GetOptionalString(d, "caption", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);

        var subSpecs = new List<JsonQuestionSpec>();
        if (!d.TryGetProperty("questions", out var subsEl) || subsEl.ValueKind != JsonValueKind.Array)
        {
            ctx.Issues.Add(new($"{ctx.DataPath}.questions", "Json.InvalidQuestion", "Case requires a 'questions' array of 2+ sub-questions.", null, ctx.CompId, ctx.SpecId));
            return;
        }
        int sqIdx = 0;
        foreach (var sqEl in subsEl.EnumerateArray())
        {
            var sqPath = $"{ctx.DataPath}.questions[{sqIdx}]";
            if (sqEl.ValueKind != JsonValueKind.Object)
            {
                ctx.Issues.Add(new(sqPath, "Json.InvalidQuestion", "Case sub-question must be a JSON object ({ topic, data }).", null, ctx.CompId, ctx.SpecId));
                sqIdx++;
                continue;
            }
            CheckAllowedKeys(sqEl, sqPath, SubKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
            var subTopic = GetRequiredString(sqEl, "topic", sqPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Case sub-question requires 'topic'.");
            JsonElement? subData = null;
            if (sqEl.TryGetProperty("data", out var sdEl) && sdEl.ValueKind == JsonValueKind.Object)
                subData = sdEl.Clone();
            else
                ctx.Issues.Add(new($"{sqPath}.data", "Json.InvalidQuestion", "Case sub-question requires a 'data' object.", null, ctx.CompId, ctx.SpecId));

            if (subTopic is not null && subData is not null)
            {
                if (!ContentTopicCatalog.IsQuizTopic(subTopic) || !ctx.Registry.TryGetQuizParser(subTopic, out var subParser))
                {
                    ctx.Issues.Add(new($"{sqPath}.topic", "Json.InvalidQuestion", $"Invalid case sub-question topic '{subTopic}'.", null, ctx.CompId, ctx.SpecId));
                }
                else
                {
                    subParser.Parse(new QuizSpecParseContext(
                        Data: subData.Value,
                        LoadedBody: null,
                        RefKey: null,
                        LayoutOverrides: null,
                        SpecPath: sqPath,
                        DataPath: $"{sqPath}.data",
                        CompId: ctx.CompId,
                        SpecId: ctx.SpecId,
                        CaseDepth: ctx.CaseDepth + 1,
                        Questions: subSpecs,
                        Issues: ctx.Issues,
                        Registry: ctx.Registry));
                }
            }
            sqIdx++;
        }

        var payload = new CaseGroupPayload(title, stem, imgPath, caption, [], exp);
        ctx.Questions.Add(new JsonQuestionSpec("case", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload), SubQuestions: subSpecs));
    }
}
