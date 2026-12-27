using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Match;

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
                new("left", "string", true, "Left-column prompt item."),
                new("right", "string", true, "Right-column matching item.")
            ]
        };
    public string AuthoringHint => "Provide >=2 pairs [{left, right}] with optional distractors[], title, and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "match",
            CompactSignature: """
                // Quiz spec: match (two-column pairing with optional distractor decoys)
                { id?:string, topic:"match", data:{ title?:string, pairs:[{left:string,right:string}], distractors?:string[], explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Two-column matching question with optional unmatched distractors.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("match"),
                new("title", "string", false, "Optional prompt/heading."),
                new("pairs", "array<matchPair>", true, "At least 2 {left, right} pairs."),
                new("distractors", "array<string>", false, "Optional right-column decoy choices."),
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
                if (pair is null || string.IsNullOrWhiteSpace(pair.Left) || string.IsNullOrWhiteSpace(pair.Right))
                {
                    context.AddError("Lint.EmptyMatchItem", pq.Id, "Match pair must have non-empty left and right text.");
                    continue;
                }
                if (!seenLeft.Add(pair.Left.Trim()))
                    context.AddError("Lint.DuplicateMatchItem", pq.Id, $"Duplicate left item '{pair.Left.Trim()}' in match question.");
                if (!seenRight.Add(pair.Right.Trim()))
                    context.AddError("Lint.DuplicateMatchItem", pq.Id, $"Duplicate right item '{pair.Right.Trim()}' in match question.");
            }
        }
        if (p.Distractors is not null)
        {
            foreach (var d in p.Distractors)
            {
                if (string.IsNullOrWhiteSpace(d))
                    context.AddError("Lint.EmptyMatchItem", pq.Id, "Match distractor cannot be empty.");
                else if (!seenRight.Add(d.Trim()))
                    context.AddError("Lint.DuplicateMatchItem", pq.Id, $"Match distractor '{d.Trim()}' duplicates an existing right-side option.");
            }
            if ((p.Pairs is { Count: > 0 } && p.Distractors.Count > p.Pairs.Count) || p.Distractors.Count > PayloadRules.MaxMatchDistractors)
                context.AddWarning("Lint.ExcessiveMatchDistractors", pq.Id, $"Match question has {p.Distractors.Count} distractors (recommended max {Math.Min(p.Pairs?.Count ?? PayloadRules.MaxMatchDistractors, PayloadRules.MaxMatchDistractors)}).");
        }
        return Task.CompletedTask;
    }
}
