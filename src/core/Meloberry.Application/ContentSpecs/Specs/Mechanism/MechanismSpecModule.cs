using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Mechanism;

namespace Meloberry.Application.ContentSpecs.Specs.Mechanism;

public sealed class MechanismSpecModule : IContentSpecModule
{
    public static MechanismSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => MechanismSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("features", "Structure", true,
        [
            new("parallel", "Parallel steps", "mechanism-parallel"),
            new("distractors", "Distractors", "mechanism-distractors")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::mechanism` ... `:::` with numbered steps (`1.`, `2.`); repeat numbers for parallel steps.";
    public string MarkdownStarter => ":::mechanism\n1. Initial trigger\n2. Intermediate cascade\n3. Final physiological effect\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "mechanism",
            CompactSignature: """
                // Question: mechanism (pathway/cascade ordering with parallel orderGroup steps & optional distractors)
                { type:"mechanism", ref?:string, title?:string, steps:[{orderGroup?:int, text:string, isDistractor?:bool}], explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::mechanism{title="..."}\n1. Step one\n2a. Parallel A\n2b. Parallel B\n! Decoy step\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::mechanism{...} in Markdown",
            Summary: "Pathway and cascade sequencing question supporting parallel/commutative step groups and distractor decoys.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("mechanism"),
                SpecModuleHelpers.RefField,
                new("title", "string", false, "Optional mechanism prompt/title (Markdown/KaTeX supported)."),
                new("steps", "array<mechanismStep>", true, ">=2 ordered steps (orderGroup >= 1; equal orderGroup = parallel/commutative) plus optional distractors (isDistractor=true)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "mechanism",
                title = "RAAS Activation",
                steps = new object[]
                {
                    new { orderGroup = 1, text = "Renin cleaves angiotensinogen to Angiotensin I" },
                    new { orderGroup = 2, text = "ACE converts Angiotensin I to Angiotensin II" },
                    new { isDistractor = true, text = "ANP converts Angiotensin I to Angiotensin II" }
                }
            },
            Scope: "content",
            Category: "question");

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!Phase1PayloadCodec.TryDeserialize<MechanismPayload>(pq.PayloadJson, out var p) || p is null || p.Steps is null || p.Steps.Any(s => s is null))
        {
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Mechanism question has invalid or missing steps payload JSON.");
            return Task.CompletedTask;
        }
        int orderedCount = p.Steps.Count(s => !s.IsDistractor);
        int distractorCount = p.Steps.Count(s => s.IsDistractor);
        if (orderedCount < 2)
            context.AddError("Lint.InsufficientMechanismSteps", pq.Id, $"Mechanism question has {orderedCount} ordered step(s); at least 2 are required.");
        if (p.Steps.Any(s => !s.IsDistractor && s.OrderGroup < 1))
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Ordered mechanism steps must specify 'orderGroup' >= 1.");
        if (p.Steps.Any(s => string.IsNullOrWhiteSpace(s.Text)))
            context.AddError("Lint.EmptyMechanismStep", pq.Id, "Mechanism question contains a step with empty text.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in p.Steps)
        {
            var key = (s.Text ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(key) && !seen.Add(key))
            {
                context.AddError("Lint.DuplicateMechanismStep", pq.Id, $"Mechanism question contains duplicate step text '{key}'.");
                break;
            }
        }
        if (orderedCount > 0 && distractorCount > orderedCount)
            context.AddWarning("Lint.ExcessiveMechanismDistractors", pq.Id, $"Mechanism question has {distractorCount} distractors vs {orderedCount} ordered steps; excessive decoys may hurt clarity.");
        return Task.CompletedTask;
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<MechanismPayload>(question.PayloadJson, out var mech) && mech is not null)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", mech.Title);
            var stepsArr = new JsonArray();
            foreach (var s in mech.Steps ?? [])
            {
                stepsArr.Add(new JsonObject
                {
                    ["stepId"] = s.StepId,
                    ["orderGroup"] = s.OrderGroup,
                    ["text"] = s.Text,
                    ["isDistractor"] = s.IsDistractor
                });
            }
            obj["steps"] = stepsArr;
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", mech.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<MechanismPayload>(question.PayloadJson, out var mech);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (!string.IsNullOrWhiteSpace(mech?.Title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(mech.Title)}\"");
        sb.AppendLine(attrs.Count == 0 ? $"{fence}mechanism" : $"{fence}mechanism{{{string.Join(' ', attrs)}}}");
        var groups = (mech?.Steps ?? []).Where(s => !s.IsDistractor).GroupBy(s => s.OrderGroup).OrderBy(g => g.Key);
        foreach (var g in groups)
        {
            var items = g.ToList();
            if (items.Count == 1)
            {
                sb.AppendLine($"{g.Key}. {items[0].Text}");
            }
            else
            {
                for (int idx = 0; idx < items.Count; idx++)
                {
                    char letter = (char)('a' + (idx % 26));
                    sb.AppendLine($"{g.Key}{letter}. {items[idx].Text}");
                }
            }
        }
        foreach (var d in (mech?.Steps ?? []).Where(s => s.IsDistractor))
            sb.AppendLine($"! {d.Text}");
        SpecModuleHelpers.AppendExplanationAndLayout(sb, mech?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }
}
