using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Match;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Match;

public sealed class MatchSpecModule : IContentSpecModule
{
    public static MatchSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => MatchSpecDescriptor.Instance;
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["matchPair"] =
            [
                new("left", "string", false, "Left-column prompt text (left or leftImagePath required)."),
                new("leftImagePath", "string", false, "Optional left-column image path."),
                new("right", "string", false, "Right-column matching text (right or rightImagePath required)."),
                new("rightImagePath", "string", false, "Optional right-column image path.")
            ]
        };
    public string AuthoringHint => "Provide >=2 pairs [{left?, leftImagePath?, right?, rightImagePath?}] with optional leftHeader, rightHeader, distractors[], shuffleBank, title, and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "match",
            CompactSignature: """
                // Quiz spec: match (two-column text/image pairing with optional column headers & distractors)
                { id?:string, topic:"match", data:{ title?:string, leftHeader?:string, rightHeader?:string, pairs:[{left?:string,leftImagePath?:string,right?:string,rightImagePath?:string}], distractors?:(string|{text?:string,imagePath?:string})[], shuffleBank?:bool, explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Two-column matching question supporting text, image-to-text, and image-to-image pairs, column headers, and distractors.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("match"),
                new("title", "string", false, "Optional prompt/heading."),
                new("leftHeader", "string", false, "Optional header for the left column."),
                new("rightHeader", "string", false, "Optional header for the right column."),
                new("pairs", "array<matchPair>", true, "At least 2 pairs."),
                new("distractors", "array<string|{text?,imagePath?}>", false, "Optional right-column decoy choices (text or image)."),
                new("shuffleBank", "boolean", false, "Shuffle right-side choice bank on each WebApp opening (default true)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                title = "Match Receptors",
                pairs = new object[]
                {
                    new { left = "Alpha-1", right = "$G_q$" },
                    new { left = "Beta-2", right = "$G_s$" }
                },
                distractors = new[] { "$G_i$" }
            },
            Scope: "content",
            Category: "question");

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<MatchPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Match question requires valid 'pairs' payload data.", ErrorType.Validation);

        var pairs = new List<MatchPair>();
        int pIdx = 0;
        foreach (var p in (parsed.Pairs ?? []).Where(x => x is not null))
        {
            string? leftImg = null, rightImg = null;
            if (!string.IsNullOrWhiteSpace(p.LeftImagePath))
            {
                var imgCopy = await context.ResolveImageAsync(p.LeftImagePath, ct);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                leftImg = imgCopy.Value;
            }
            if (!string.IsNullOrWhiteSpace(p.RightImagePath))
            {
                var imgCopy = await context.ResolveImageAsync(p.RightImagePath, ct);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                rightImg = imgCopy.Value;
            }
            pairs.Add(new MatchPair(
                pIdx++,
                string.IsNullOrWhiteSpace(p.Left) ? null : p.Left.Trim(),
                string.IsNullOrWhiteSpace(p.Right) ? null : p.Right.Trim(),
                leftImg,
                rightImg));
        }
        var distractors = new List<MatchDistractor>();
        foreach (var d in (parsed.Distractors ?? []).Where(x => x is not null))
        {
            string? dImg = null;
            if (!string.IsNullOrWhiteSpace(d.ImagePath))
            {
                var imgCopy = await context.ResolveImageAsync(d.ImagePath, ct);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                dImg = imgCopy.Value;
            }
            var dText = string.IsNullOrWhiteSpace(d.Text) ? null : d.Text.Trim();
            if (dText is not null || dImg is not null)
                distractors.Add(new MatchDistractor(dText, dImg));
        }
        return PayloadCodec.Serialize(new MatchPayload(
            string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
            pairs,
            distractors,
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            string.IsNullOrWhiteSpace(parsed.LeftHeader) ? null : parsed.LeftHeader.Trim(),
            string.IsNullOrWhiteSpace(parsed.RightHeader) ? null : parsed.RightHeader.Trim(),
            parsed.ShuffleBank));
    }

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<MatchPayload>(pq, "Match", context, out var p)) return Task.CompletedTask;
        if (p.Pairs is null || p.Pairs.Count < 2)
            context.AddError("Lint.InsufficientMatchPairs", pq.Id, $"Match question has {p.Pairs?.Count ?? 0} pair(s); at least 2 are required.");
        else if (p.Pairs.Count > PayloadRules.MaxMatchPairs)
            context.AddWarning("Lint.ExcessiveMatchPairs", pq.Id, $"Match question has {p.Pairs.Count} pairs (recommended max {PayloadRules.MaxMatchPairs}).");
        var seenLeft = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenRight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (p.Pairs is not null)
        {
            foreach (var pair in p.Pairs)
            {
                if (pair is null ||
                    (string.IsNullOrWhiteSpace(pair.Left) && string.IsNullOrWhiteSpace(pair.LeftImagePath)) ||
                    (string.IsNullOrWhiteSpace(pair.Right) && string.IsNullOrWhiteSpace(pair.RightImagePath)))
                {
                    context.AddError("Lint.EmptyMatchItem", pq.Id, "Match pair must have non-empty left (text or image) and right (text or image).");
                    continue;
                }
                var leftKey = $"{pair.Left?.Trim() ?? string.Empty}|{pair.LeftImagePath?.Trim() ?? string.Empty}";
                var rightKey = $"{pair.Right?.Trim() ?? string.Empty}|{pair.RightImagePath?.Trim() ?? string.Empty}";
                if (!seenLeft.Add(leftKey))
                    context.AddError("Lint.DuplicateMatchItem", pq.Id, $"Duplicate left item '{pair.Left?.Trim() ?? pair.LeftImagePath}' in match question.");
                if (!seenRight.Add(rightKey))
                    context.AddError("Lint.DuplicateMatchItem", pq.Id, $"Duplicate right item '{pair.Right?.Trim() ?? pair.RightImagePath}' in match question.");
            }
        }
        if (p.Distractors is not null)
        {
            foreach (var d in p.Distractors)
            {
                if (d is null || (string.IsNullOrWhiteSpace(d.Text) && string.IsNullOrWhiteSpace(d.ImagePath)))
                    context.AddError("Lint.EmptyMatchItem", pq.Id, "Match distractor cannot be empty.");
                else
                {
                    var dKey = $"{d.Text?.Trim() ?? string.Empty}|{d.ImagePath?.Trim() ?? string.Empty}";
                    if (!seenRight.Add(dKey))
                        context.AddError("Lint.DuplicateMatchItem", pq.Id, $"Match distractor '{d.Text?.Trim() ?? d.ImagePath}' duplicates an existing right-side option.");
                }
            }
            if ((p.Pairs is { Count: > 0 } && p.Distractors.Count > p.Pairs.Count) || p.Distractors.Count > PayloadRules.MaxMatchDistractors)
                context.AddWarning("Lint.ExcessiveMatchDistractors", pq.Id, $"Match question has {p.Distractors.Count} distractors (recommended max {Math.Min(p.Pairs?.Count ?? PayloadRules.MaxMatchDistractors, PayloadRules.MaxMatchDistractors)}).");
        }
        return Task.CompletedTask;
    }
}
