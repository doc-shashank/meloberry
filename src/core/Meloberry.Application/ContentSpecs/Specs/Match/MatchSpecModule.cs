using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Match;

namespace Meloberry.Application.ContentSpecs.Specs.Match;

public sealed class MatchSpecModule : IContentSpecModule
{
    public static MatchSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => MatchSpecDescriptor.Instance;
    public string MarkdownHint => "Wrap in `:::match` ... `:::` with `- Left :: Right` pairs.";
    public string MarkdownStarter => ":::match\n- Receptor A :: Mechanism 1\n- Receptor B :: Mechanism 2\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "match",
            CompactSignature: """
                // Question: match (two-column pairing with optional distractor decoys)
                { type:"match", ref?:string, title?:string, pairs:[{left:string,right:string}], distractors?:string[], explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::match{title?="..."}\n- Left :: Right\n! Distractor\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::match{...} in Markdown",
            Summary: "Two-column matching question with optional unmatched distractors.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("match"),
                SpecModuleHelpers.RefField,
                new("title", "string", false, "Optional prompt/heading."),
                new("pairs", "array<matchPair>", true, "At least 2 {left, right} pairs."),
                new("distractors", "array<string>", false, "Optional right-column decoy choices."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "match",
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
        else if (p.Pairs.Count > Phase3PayloadRules.MaxMatchPairs)
            context.AddWarning("Lint.ExcessiveMatchPairs", pq.Id, $"Match question has {p.Pairs.Count} pairs (recommended max {Phase3PayloadRules.MaxMatchPairs}).");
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
            if ((p.Pairs is { Count: > 0 } && p.Distractors.Count > p.Pairs.Count) || p.Distractors.Count > Phase3PayloadRules.MaxMatchDistractors)
                context.AddWarning("Lint.ExcessiveMatchDistractors", pq.Id, $"Match question has {p.Distractors.Count} distractors (recommended max {Math.Min(p.Pairs?.Count ?? Phase3PayloadRules.MaxMatchDistractors, Phase3PayloadRules.MaxMatchDistractors)}).");
        }
        return Task.CompletedTask;
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<MatchPayload>(question.PayloadJson, out var mt) && mt is not null)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", mt.Title);
            var pairsArr = new JsonArray();
            foreach (var p in mt.Pairs ?? [])
            {
                pairsArr.Add(new JsonObject
                {
                    ["left"] = p.Left,
                    ["right"] = p.Right
                });
            }
            obj["pairs"] = pairsArr;
            if (mt.Distractors is { Count: > 0 })
                obj["distractors"] = SpecModuleHelpers.ToStringArray(mt.Distractors);
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", mt.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<MatchPayload>(question.PayloadJson, out var mt);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (!string.IsNullOrWhiteSpace(mt?.Title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(mt.Title)}\"");
        sb.AppendLine(attrs.Count == 0 ? $"{fence}match" : $"{fence}match{{{string.Join(' ', attrs)}}}");
        foreach (var p in mt?.Pairs ?? [])
            sb.AppendLine($"- {p.Left} :: {p.Right}");
        foreach (var d in mt?.Distractors ?? [])
            sb.AppendLine($"! {d}");
        SpecModuleHelpers.AppendExplanationAndLayout(sb, mt?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }
}
