using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.FreeRecall;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.FreeRecall;

public sealed class FreeRecallSpecModule : IContentSpecModule
{
    public static FreeRecallSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => FreeRecallSpecDescriptor.Instance;
    public bool AllowsTopLevelQuestionImagePath => true;
    public bool SupportsImage => true;
    public string AuthoringHint => "Provide a Markdown prompt (may include inline (a)/(b)/(c) parts), a Markdown modelAnswer, and optional keyPoints[] rubric checklist, placeholder, imagePath, and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "free-recall",
            CompactSignature: """
                // Quiz spec: free-recall (open-ended written recall with collapsible prompt, Model Answer toggle & 4-tier self-rating)
                { id?:string, topic:"free-recall", data:{ prompt:string, modelAnswer:string, keyPoints?:string[], placeholder?:string, imagePath?:string, imagePosition?:"above"|"below", explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Open-ended free-recall question with a collapsible prompt card, separate auto-saving answer card, Model Answer toggle, optional rubric key points, and 4-tier self-rating.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("free-recall"),
                new("prompt", "string", true, "Question prompt Markdown/KaTeX (may include inline parts such as (a), (b), (c))."),
                new("modelAnswer", "string", true, "Reference model answer Markdown/KaTeX shown when toggling 'Model Answer'."),
                new("keyPoints", "array<string>", false, "Optional rubric key points displayed inside the Model Answer view and hydrated for AI review."),
                new("placeholder", "string", false, "Optional placeholder hint inside the answer textarea."),
                new("imagePath", "string", false, "Optional diagram/figure image on the question card."),
                new("imagePosition", "string", false, "Render diagram 'above' (default) or 'below' the prompt.", ["above", "below"]),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                prompt = "Explain the Frank-Starling mechanism.\n\n(a) What initiates the response?\n(b) How does it affect stroke volume?",
                modelAnswer = "(a) Increased venous return raises left ventricular end-diastolic volume (preload), stretching cardiac myocytes.\n\n(b) Optimal actin-myosin overlap and increased Ca²⁺ sensitivity generate greater contractile force and stroke volume.",
                keyPoints = new[]
                {
                    "Links increased venous return / preload to myocyte stretch",
                    "Explains optimal actin-myosin overlap & Ca2+ sensitivity",
                    "Connects to increased stroke volume"
                }
            },
            Scope: "content",
            Category: "question");

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<FreeRecallPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Free Recall question requires valid 'prompt' and 'modelAnswer' payload data.", ErrorType.Validation);

        string? storedImg = null;
        if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(parsed.ImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImg = imgCopy.Value;
        }

        var keyPoints = (parsed.KeyPoints ?? [])
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToList();

        return PayloadCodec.Serialize(new FreeRecallPayload(
            (parsed.Prompt ?? string.Empty).Trim(),
            (parsed.ModelAnswer ?? string.Empty).Trim(),
            keyPoints.Count > 0 ? keyPoints : null,
            string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim(),
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            storedImg,
            PayloadRules.NormalizeFreeRecallImagePosition(parsed.ImagePosition)));
    }

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<FreeRecallPayload>(pq, "FreeRecall", context, out var p)) return;

        if (string.IsNullOrWhiteSpace(p.Prompt))
            context.AddError("Lint.EmptyQuestionPrompt", pq.Id, "Free Recall question prompt is empty.");
        if (string.IsNullOrWhiteSpace(p.ModelAnswer))
            context.AddError("Lint.EmptyModelAnswer", pq.Id, "Free Recall question requires a non-empty modelAnswer.");
        if (p.KeyPoints is { Count: > 0 } && p.KeyPoints.Any(string.IsNullOrWhiteSpace))
            context.AddWarning("Lint.EmptyKeyPoint", pq.Id, "Free Recall question contains one or more blank keyPoints entries.");
        if (!string.IsNullOrWhiteSpace(p.ImagePath))
            await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
    }
}
