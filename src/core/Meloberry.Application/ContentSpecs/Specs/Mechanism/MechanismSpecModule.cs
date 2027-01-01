using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Mechanism;
using Meloberry.Domain.Kernel;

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
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["mechanismStep"] =
            [
                new("orderGroup", "integer", false, "1-based sequence group; equal values are parallel/commutative (required when isDistractor is false).", null, null, null, 1, null),
                new("text", "string", true, "Step Markdown/KaTeX text."),
                new("isDistractor", "boolean", false, "Marks a decoy step excluded from the correct sequence (default false).")
            ]
        };
    public string AuthoringHint => "Provide steps [{orderGroup, text, isDistractor?}]; equal orderGroup marks parallel/commutative steps.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "mechanism",
            CompactSignature: """
                // Quiz spec: mechanism (pathway/cascade ordering with parallel orderGroup steps, optional imagePath & distractors)
                { id?:string, topic:"mechanism", data:{ title?:string, imagePath?:string, showTargetCount?:bool, shuffleBank?:bool, steps:[{orderGroup?:int, text:string, isDistractor?:bool}], explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Pathway and cascade sequencing question supporting parallel/commutative step groups, prompt image, and distractor decoys.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("mechanism"),
                new("title", "string", false, "Optional mechanism prompt/title (Markdown/KaTeX supported)."),
                new("imagePath", "string", false, "Optional prompt diagram image path."),
                new("showTargetCount", "boolean", false, "When distractors exist, show how many steps belong in the target sequence (default false)."),
                new("shuffleBank", "boolean", false, "Shuffle available steps on each WebApp opening (default true)."),
                new("steps", "array<mechanismStep>", true, ">=2 ordered steps (orderGroup >= 1; equal orderGroup = parallel/commutative) plus optional distractors (isDistractor=true)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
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

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<MechanismPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Mechanism question requires a 'steps' array.", ErrorType.Validation);

        string? storedImg = null;
        if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(parsed.ImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImg = imgCopy.Value;
        }
        var rawSteps = parsed.Steps ?? [];
        var normalizedSteps = new List<MechanismStep>(rawSteps.Count);
        for (int idx = 0; idx < rawSteps.Count; idx++)
        {
            var s = rawSteps[idx];
            if (s is null)
                return new Error("Json.InvalidQuestion", $"Mechanism step at index {idx} cannot be null.", ErrorType.Validation);
            normalizedSteps.Add(new MechanismStep(
                idx + 1,
                s.IsDistractor ? 0 : s.OrderGroup,
                s.Text?.Trim() ?? string.Empty,
                s.IsDistractor));
        }
        return PayloadCodec.Serialize(new MechanismPayload(
            string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
            normalizedSteps,
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            storedImg,
            parsed.ShowTargetCount,
            parsed.ShuffleBank));
    }

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!PayloadCodec.TryDeserialize<MechanismPayload>(pq.PayloadJson, out var p) || p is null || p.Steps is null || p.Steps.Any(s => s is null))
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
}
