using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Numeric;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Numeric;

public sealed class NumericSpecModule : IContentSpecModule
{
    public static NumericSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => NumericSpecDescriptor.Instance;
    public bool AllowsTopLevelQuestionImagePath => true;
    public bool SupportsImage => true;
    public string AuthoringHint => "Provide prompt, finite numeric answer, optional numeric tolerance + toleranceMode ('absolute'|'percent'), and unit.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "numeric",
            CompactSignature: """
                // Quiz spec: numeric (quantitative free-recall with absolute or percentage tolerance, unit aliases & imagePosition)
                { id?:string, topic:"numeric", data:{ prompt:string, answer:number, tolerance?:number, toleranceMode?:"absolute"|"percent", unit?:string, unitAliases?:string[], placeholder?:string, imagePath?:string, imagePosition?:"above"|"below", explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Quantitative calculation question graded against an absolute or percentage tolerance range.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("numeric"),
                new("prompt", "string", true, "Question prompt."),
                new("answer", "number", true, "Exact finite numeric answer."),
                new("tolerance", "number", false, "Non-negative numeric tolerance (default 0)."),
                new("toleranceMode", "string", false, "Tolerance interpretation (default 'absolute').", ["absolute", "percent"]),
                new("unit", "string", false, "Optional displayed unit badge."),
                new("unitAliases", "array<string>", false, "Optional alternative unit strings accepted/stripped when grading."),
                new("placeholder", "string", false, "Optional input placeholder."),
                new("imagePath", "string", false, "Optional diagram/figure image."),
                new("imagePosition", "string", false, "Render diagram 'above' (default) or 'below' the prompt.", ["above", "below"]),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                prompt = "Calculate MAP for BP 120/80 mmHg.",
                answer = 93.3,
                tolerance = 5,
                toleranceMode = "percent",
                unit = "mmHg"
            },
            Scope: "content",
            Category: "question");

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<NumericPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Numeric question requires valid 'answer' and prompt payload data.", ErrorType.Validation);

        if (!PayloadRules.IsValidToleranceMode(parsed.ToleranceMode))
            return new Error("Json.InvalidQuestion", $"Invalid numeric toleranceMode '{parsed.ToleranceMode}'. Use 'absolute' or 'percent'.", ErrorType.Validation);

        string? storedImg = null;
        if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(parsed.ImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImg = imgCopy.Value;
        }

        var unitAliases = (parsed.UnitAliases ?? [])
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return PayloadCodec.Serialize(new NumericPayload(
            (parsed.Prompt ?? string.Empty).Trim(),
            parsed.Answer,
            parsed.Tolerance,
            PayloadRules.NormalizeToleranceMode(parsed.ToleranceMode),
            string.IsNullOrWhiteSpace(parsed.Unit) ? null : parsed.Unit.Trim(),
            string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim(),
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            storedImg,
            unitAliases.Count > 0 ? unitAliases : null,
            PayloadRules.NormalizeNumericImagePosition(parsed.ImagePosition)));
    }

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<NumericPayload>(pq, "Numeric", context, out var p)) return;
        if (string.IsNullOrWhiteSpace(p.Prompt))
            context.AddError("Lint.EmptyQuestionPrompt", pq.Id, "Numeric question prompt is empty.");
        if (!double.IsFinite(p.Answer))
            context.AddError("Lint.InvalidNumericAnswer", pq.Id, "Numeric answer must be a finite number.");
        if (!double.IsFinite(p.Tolerance) || p.Tolerance < 0)
            context.AddError("Lint.InvalidNumericTolerance", pq.Id, $"Numeric tolerance '{p.Tolerance}' must be a finite number >= 0.");
        else if (string.Equals(p.ToleranceMode, "percent", StringComparison.OrdinalIgnoreCase) &&
                 double.IsFinite(p.Answer) &&
                 !double.IsFinite(Math.Abs(p.Answer) * (p.Tolerance / 100.0)))
            context.AddError("Lint.InvalidNumericTolerance", pq.Id, "Numeric percentage tolerance overflows finite numeric bounds.");
        if (!PayloadRules.IsValidToleranceMode(p.ToleranceMode))
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"Invalid toleranceMode '{p.ToleranceMode}'. Use 'absolute' or 'percent'.");
        if (!string.IsNullOrWhiteSpace(p.ImagePath))
            await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
    }
}
