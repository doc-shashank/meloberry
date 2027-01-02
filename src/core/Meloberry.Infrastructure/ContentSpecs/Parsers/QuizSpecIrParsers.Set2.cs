using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using static Meloberry.Infrastructure.ContentSpecs.Parsers.SessionIrJsonReader;

namespace Meloberry.Infrastructure.ContentSpecs.Parsers;

internal sealed class MechanismSpecIrParser : IQuizSpecIrParser
{
    public static MechanismSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "imagePath", "showTargetCount", "shuffleBank", "steps", "explanation" };
    private static readonly HashSet<string> StepKeys = new(StringComparer.Ordinal) { "orderGroup", "text", "isDistractor" };

    public string Topic => "mechanism";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var showTargetCount = GetOptionalBool(d, "showTargetCount", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var shuffleBank = GetOptionalBool(d, "shuffleBank", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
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
            var orderGroup = GetOptionalInt(stEl, "orderGroup", stPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? 0;
            var text = GetRequiredString(stEl, "text", stPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Mechanism step requires 'text'.") ?? string.Empty;
            var isDist = GetOptionalBool(stEl, "isDistractor", stPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
            steps.Add(new MechanismStep(stIdx + 1, isDist ? 0 : orderGroup, text, isDist));
            stIdx++;
        }
        var payload = new MechanismPayload(title, steps, exp, imgPath, showTargetCount, shuffleBank);
        ctx.Questions.Add(new JsonQuestionSpec("mechanism", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class RelabelSpecIrParser : IQuizSpecIrParser
{
    public static RelabelSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "imagePath", "prompt", "mode", "style", "masksPath", "include", "boxes", "distractors", "fuzzy", "caseSensitive", "uniformMaskWidth", "shuffleBank", "explanation" };
    private static readonly HashSet<string> BoxKeys = new(StringComparer.Ordinal) { "label", "aliases", "rect", "rects" };
    private static readonly HashSet<string> IncludeGroupKeys = new(StringComparer.Ordinal) { "label", "masks" };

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
        List<RelabelIncludeEntry>? include = null;
        if (d.TryGetProperty("include", out var incEl) && incEl.ValueKind != JsonValueKind.Null)
        {
            if (incEl.ValueKind != JsonValueKind.Array)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.include", "Json.InvalidType", "Relabel 'include' must be an array.", null, ctx.CompId, ctx.SpecId));
            }
            else
            {
                include = [];
                int iIdx = 0;
                foreach (var itemEl in incEl.EnumerateArray())
                {
                    var itemPath = $"{ctx.DataPath}.include[{iIdx}]";
                    if (itemEl.ValueKind == JsonValueKind.String)
                    {
                        var s = itemEl.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(s))
                            include.Add(RelabelIncludeEntry.Single(s));
                    }
                    else if (itemEl.ValueKind == JsonValueKind.Array)
                    {
                        var ms = new List<string>();
                        foreach (var sub in itemEl.EnumerateArray())
                        {
                            if (sub.ValueKind == JsonValueKind.String)
                            {
                                var s = sub.GetString()?.Trim();
                                if (!string.IsNullOrEmpty(s)) ms.Add(s);
                            }
                            else
                            {
                                ctx.Issues.Add(new(itemPath, "Json.InvalidType", "Relabel linked include array must contain only strings.", null, ctx.CompId, ctx.SpecId));
                            }
                        }
                        if (ms.Count == 0)
                            ctx.Issues.Add(new(itemPath, "Json.InvalidQuestion", "Relabel linked include array cannot be empty.", null, ctx.CompId, ctx.SpecId));
                        else
                            include.Add(new RelabelIncludeEntry(null, ms));
                    }
                    else if (itemEl.ValueKind == JsonValueKind.Object)
                    {
                        CheckAllowedKeys(itemEl, itemPath, IncludeGroupKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
                        var grpLabel = GetOptionalString(itemEl, "label", itemPath, ctx.Issues, ctx.CompId, ctx.SpecId);
                        var grpMasks = GetOptionalStringArray(itemEl, "masks", itemPath, ctx.Issues, ctx.CompId, ctx.SpecId);
                        if (grpMasks is null || grpMasks.Count == 0)
                            ctx.Issues.Add(new($"{itemPath}.masks", "Json.InvalidQuestion", "Relabel include group requires a non-empty 'masks' string array.", null, ctx.CompId, ctx.SpecId));
                        else
                            include.Add(new RelabelIncludeEntry(grpLabel, grpMasks));
                    }
                    else
                    {
                        ctx.Issues.Add(new(itemPath, "Json.InvalidType", "Relabel 'include' entry must be a string, string array, or {label?, masks:[...]} object.", null, ctx.CompId, ctx.SpecId));
                    }
                    iIdx++;
                }
            }
        }
        var distractors = GetOptionalStringArray(d, "distractors", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
        var fuzzy = GetOptionalBool(d, "fuzzy", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
        var cs = GetOptionalBool(d, "caseSensitive", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var uniformMaskWidth = GetOptionalBool(d, "uniformMaskWidth", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
        var shuffleBank = GetOptionalBool(d, "shuffleBank", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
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
                    bool hasRects = bEl.TryGetProperty("rects", out var rectsEl) && rectsEl.ValueKind != JsonValueKind.Null;
                    IReadOnlyList<IReadOnlyList<double>>? rects = null;
                    double[] rect;
                    if (hasRects)
                    {
                        var parsedRects = ReadNormalizedRectsArray(rectsEl, $"{bPath}.rects", ctx.Issues, ctx.CompId, ctx.SpecId);
                        rect = parsedRects.Count > 0 ? parsedRects[0] : [];
                        if (parsedRects.Count > 1)
                            rects = parsedRects.Select(r => (IReadOnlyList<double>)r).ToList();
                    }
                    else
                    {
                        rect = ReadNormalizedRect(bEl, bPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? [];
                    }
                    boxes.Add(new RelabelBox(bIdx + 1, label, aliases, rect, rects));
                    bIdx++;
                }
            }
        }

        var payload = new RelabelImagePayload(imgPath, prompt, mode, style, boxes, distractors, fuzzy, cs, exp, masksPath, include, null, uniformMaskWidth, shuffleBank);
        ctx.Questions.Add(new JsonQuestionSpec("relabel", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }

    internal static List<double[]> ReadNormalizedRectsArray(
        JsonElement rectsEl,
        string path,
        List<SessionIrValidationIssue> issues,
        string compId,
        string specId)
    {
        var result = new List<double[]>();
        if (rectsEl.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new(path, "Json.InvalidType", "'rects' must be an array of [x, y, w, h] normalized rectangles.", null, compId, specId));
            return result;
        }
        int idx = 0;
        foreach (var rEl in rectsEl.EnumerateArray())
        {
            var rPath = $"{path}[{idx}]";
            if (rEl.ValueKind != JsonValueKind.Array || rEl.GetArrayLength() != 4)
            {
                issues.Add(new(rPath, "Json.InvalidSpec", "Each entry in 'rects' must be a 4-number [x, y, w, h] array in 0..1.", null, compId, specId));
                idx++;
                continue;
            }
            var vals = new double[4];
            bool ok = true;
            for (int i = 0; i < 4; i++)
            {
                if (rEl[i].ValueKind != JsonValueKind.Number || !rEl[i].TryGetDouble(out vals[i]))
                {
                    ok = false;
                    break;
                }
            }
            if (!ok || !PayloadRules.HasValidNormalizedBox(vals[0], vals[1], vals[2], vals[3]))
                issues.Add(new(rPath, "Json.InvalidSpec", "Each entry in 'rects' must be normalized [x, y, w, h] in 0..1 with x+w<=1 and y+h<=1.", null, compId, specId));
            else
                result.Add(vals);
            idx++;
        }
        if (result.Count == 0 && idx == 0)
            issues.Add(new(path, "Json.InvalidSpec", "'rects' must contain at least one [x, y, w, h] rectangle.", null, compId, specId));
        return result;
    }
}

internal sealed class ClassifySpecIrParser : IQuizSpecIrParser
{
    public static ClassifySpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "buckets", "items", "shuffleBank", "explanation" };
    private static readonly HashSet<string> ItemKeys = new(StringComparer.Ordinal) { "bucket", "text", "imagePath", "isDistractor" };

    public string Topic => "classify";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var shuffleBank = GetOptionalBool(d, "shuffleBank", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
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
            var isDistractor = GetOptionalBool(itEl, "isDistractor", itPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? false;
            var bName = GetOptionalString(itEl, "bucket", itPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var text = GetOptionalString(itEl, "text", itPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var imgPath = GetOptionalString(itEl, "imagePath", itPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(imgPath))
                ctx.Issues.Add(new(itPath, "Json.InvalidQuestion", "Classify item requires non-empty 'text' or 'imagePath'.", null, ctx.CompId, ctx.SpecId));
            int? bid = null;
            if (!isDistractor)
            {
                if (string.IsNullOrWhiteSpace(bName))
                    ctx.Issues.Add(new($"{itPath}.bucket", "Json.InvalidQuestion", "Non-distractor classify item requires 'bucket'.", null, ctx.CompId, ctx.SpecId));
                else
                    bid = buckets.FirstOrDefault(b => string.Equals(b.Name, bName, StringComparison.OrdinalIgnoreCase))?.BucketId ?? -1;
            }
            items.Add(new ClassifyItem(itIdx, bid, text, imgPath, isDistractor));
            itIdx++;
        }
        var payload = new ClassifyPayload(title, buckets, items, exp, shuffleBank);
        ctx.Questions.Add(new JsonQuestionSpec("classify", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class MatchSpecIrParser : IQuizSpecIrParser
{
    public static MatchSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal) { "title", "leftHeader", "rightHeader", "pairs", "distractors", "shuffleBank", "explanation" };
    private static readonly HashSet<string> PairKeys = new(StringComparer.Ordinal) { "left", "right", "leftImagePath", "rightImagePath" };
    private static readonly HashSet<string> DistractorKeys = new(StringComparer.Ordinal) { "text", "imagePath" };

    public string Topic => "match";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var title = GetOptionalString(d, "title", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var leftHeader = GetOptionalString(d, "leftHeader", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var rightHeader = GetOptionalString(d, "rightHeader", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var shuffleBank = GetOptionalBool(d, "shuffleBank", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? true;
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var distractors = new List<MatchDistractor>();
        if (d.TryGetProperty("distractors", out var distEl) && distEl.ValueKind != JsonValueKind.Null)
        {
            if (distEl.ValueKind != JsonValueKind.Array)
            {
                ctx.Issues.Add(new($"{ctx.DataPath}.distractors", "Json.InvalidType", "Match 'distractors' must be an array of strings or {text?, imagePath?} objects.", null, ctx.CompId, ctx.SpecId));
            }
            else
            {
                int dIdx = 0;
                foreach (var item in distEl.EnumerateArray())
                {
                    var dPath = $"{ctx.DataPath}.distractors[{dIdx}]";
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var s = item.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) distractors.Add(MatchDistractor.FromText(s.Trim()));
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        CheckAllowedKeys(item, dPath, DistractorKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
                        var dText = GetOptionalString(item, "text", dPath, ctx.Issues, ctx.CompId, ctx.SpecId);
                        var dImg = GetOptionalString(item, "imagePath", dPath, ctx.Issues, ctx.CompId, ctx.SpecId);
                        if (string.IsNullOrWhiteSpace(dText) && string.IsNullOrWhiteSpace(dImg))
                            ctx.Issues.Add(new(dPath, "Json.InvalidQuestion", "Match distractor object requires 'text' or 'imagePath'.", null, ctx.CompId, ctx.SpecId));
                        else
                            distractors.Add(new MatchDistractor(dText, dImg));
                    }
                    else
                    {
                        ctx.Issues.Add(new(dPath, "Json.InvalidType", "Match distractor must be a string or {text?, imagePath?} object.", null, ctx.CompId, ctx.SpecId));
                    }
                    dIdx++;
                }
            }
        }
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
            var left = GetOptionalString(pEl, "left", pPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var leftImg = GetOptionalString(pEl, "leftImagePath", pPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var right = GetOptionalString(pEl, "right", pPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            var rightImg = GetOptionalString(pEl, "rightImagePath", pPath, ctx.Issues, ctx.CompId, ctx.SpecId);
            if (string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(leftImg))
                ctx.Issues.Add(new(pPath, "Json.InvalidQuestion", "Match pair requires 'left' or 'leftImagePath'.", null, ctx.CompId, ctx.SpecId));
            if (string.IsNullOrWhiteSpace(right) && string.IsNullOrWhiteSpace(rightImg))
                ctx.Issues.Add(new(pPath, "Json.InvalidQuestion", "Match pair requires 'right' or 'rightImagePath'.", null, ctx.CompId, ctx.SpecId));
            pairs.Add(new MatchPair(pIdx, left, right, leftImg, rightImg));
            pIdx++;
        }
        var payload = new MatchPayload(title, pairs, distractors, exp, leftHeader, rightHeader, shuffleBank);
        ctx.Questions.Add(new JsonQuestionSpec("match", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class NumericSpecIrParser : IQuizSpecIrParser
{
    public static NumericSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "prompt", "answer", "tolerance", "toleranceMode", "unit", "unitAliases", "placeholder", "imagePath", "imagePosition", "explanation" };

    public string Topic => "numeric";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var prompt = GetRequiredString(d, "prompt", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Numeric requires 'prompt'.") ?? string.Empty;
        var answer = GetRequiredDouble(d, "answer", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Numeric requires a finite numeric 'answer'.") ?? 0.0;
        var tol = GetOptionalDouble(d, "tolerance", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId) ?? 0.0;
        var tolModeRaw = GetOptionalString(d, "toleranceMode", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        if (!PayloadRules.IsValidToleranceMode(tolModeRaw))
            ctx.Issues.Add(new($"{ctx.DataPath}.toleranceMode", "Json.InvalidQuestion", $"Invalid toleranceMode '{tolModeRaw}'. Use 'absolute' or 'percent'.", null, ctx.CompId, ctx.SpecId));
        if (!double.IsFinite(tol) || tol < 0)
            ctx.Issues.Add(new($"{ctx.DataPath}.tolerance", "Json.InvalidQuestion", "Numeric 'tolerance' must be a finite number >= 0.", null, ctx.CompId, ctx.SpecId));
        var safeAnswer = double.IsFinite(answer) ? answer : 0.0;
        var safeTol = double.IsFinite(tol) ? tol : 0.0;
        var unit = GetOptionalString(d, "unit", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var unitAliases = GetOptionalStringArray(d, "unitAliases", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var ph = GetOptionalString(d, "placeholder", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPos = PayloadRules.NormalizeNumericImagePosition(GetOptionalString(d, "imagePosition", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId));
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var payload = new NumericPayload(prompt, safeAnswer, safeTol, PayloadRules.NormalizeToleranceMode(tolModeRaw), unit, ph, exp, imgPath, unitAliases, imgPos);
        ctx.Questions.Add(new JsonQuestionSpec("numeric", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}

internal sealed class FreeRecallSpecIrParser : IQuizSpecIrParser
{
    public static FreeRecallSpecIrParser Instance { get; } = new();
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "prompt", "modelAnswer", "keyPoints", "placeholder", "imagePath", "imagePosition", "explanation" };

    public string Topic => "free-recall";

    public void Parse(QuizSpecParseContext ctx)
    {
        var d = ctx.Data;
        CheckAllowedKeys(d, ctx.DataPath, AllowedKeys, ctx.Issues, ctx.CompId, ctx.SpecId);
        var prompt = GetRequiredString(d, "prompt", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Free Recall requires a non-empty 'prompt'.") ?? string.Empty;
        var modelAnswer = GetRequiredString(d, "modelAnswer", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId, "Free Recall requires a non-empty 'modelAnswer'.") ?? string.Empty;
        var keyPoints = GetOptionalStringArray(d, "keyPoints", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var ph = GetOptionalString(d, "placeholder", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPath = GetOptionalString(d, "imagePath", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var imgPos = PayloadRules.NormalizeFreeRecallImagePosition(GetOptionalString(d, "imagePosition", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId));
        var exp = GetOptionalString(d, "explanation", ctx.DataPath, ctx.Issues, ctx.CompId, ctx.SpecId);
        var payload = new FreeRecallPayload(prompt, modelAnswer, keyPoints, ph, exp, imgPath, imgPos);
        ctx.Questions.Add(new JsonQuestionSpec("free-recall", null, null, false, [], null, null, ctx.LayoutOverrides, null, null, ctx.RefKey, PayloadCodec.Serialize(payload)));
    }
}
