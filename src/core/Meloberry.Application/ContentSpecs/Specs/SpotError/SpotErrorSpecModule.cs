using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.SpotError;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.SpotError;

public sealed class SpotErrorSpecModule : IContentSpecModule
{
    public static SpotErrorSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => SpotErrorSpecDescriptor.Instance;
    public bool AllowsTopLevelQuestionImagePath => true;
    public bool SupportsImage => true;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("options", "Behavior", true,
        [
            new("requireFix", "Require fix", "spot-error-requireFix"),
            new("allowNoError", "Allow no-error", "spot-error-allowNoError")
        ])
    ];
    public string AuthoringHint => "Mark >=2 candidate spans in data.text with [valid] and faulty spans with [~~wrong~~ -> correction].";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "spot-error",
            CompactSignature: """
                // Quiz spec: spot-error (tappable [span] chips with [~~wrong~~ -> correction | alias] error spans)
                { id?:string, topic:"spot-error", data:{ text:string, imagePath?:string, requireFix?:bool, allowNoError?:bool, noError?:bool, explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Identify incorrect segment(s) in a statement, with optional image, correction input, and 'No error' trap.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("spot-error"),
                new("text", "string", true, "Statement with >=2 '[span]' segments; mark faulty spans as '[~~wrong~~ -> fix | alias]'."),
                new("imagePath", "string", false, "Optional prompt diagram image path."),
                new("requireFix", "boolean", false, "Require typing the correction for tapped error span(s) (default false)."),
                new("allowNoError", "boolean", false, "Display a 'No error in statement' button (default false; defaults true when noError=true)."),
                new("noError", "boolean", false, "Statement has zero error spans and 'No error' is the correct answer (default false)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                text = "In [primary hyperparathyroidism], serum calcium is [elevated] and phosphate is [~~elevated~~ -> decreased | low].",
                requireFix = false,
                allowNoError = true,
                explanation = "PTH decreases proximal tubular phosphate reabsorption."
            },
            Scope: "content",
            Category: "question");

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<SpotErrorPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Spot-the-error question requires valid 'text' payload data.", ErrorType.Validation);
        var segsRes = PayloadRules.ParseSpotErrorTemplate(parsed.Text);
        string? storedImg = null;
        if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(parsed.ImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImg = imgCopy.Value;
        }
        return PayloadCodec.Serialize(parsed with { Segments = segsRes.IsSuccess ? segsRes.Value : [], ImagePath = storedImg });
    }

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<SpotErrorPayload>(pq, "Spot-the-error", context, out var p)) return;
        if (string.IsNullOrWhiteSpace(p.Text))
        {
            context.AddError("Lint.EmptyQuestionPrompt", pq.Id, "Spot-the-error statement text is missing.");
            return;
        }
        var parsed = PayloadRules.ParseSpotErrorTemplate(p.Text);
        if (!parsed.IsSuccess)
        {
            var code = parsed.Error!.Code switch
            {
                "SpotError.EmptyCorrection" or "SpotError.EmptySpan" => "Lint.SpotErrorEmptyCorrection",
                _ => "Lint.InvalidQuestionPayload"
            };
            context.AddError(code, pq.Id, parsed.Error.Description);
            return;
        }

        if (p.Segments is null || p.Segments.Count == 0 || p.Segments.Any(s => s is null || s.Text is null))
        {
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Spot-the-error question has missing or invalid segments array in payload JSON.");
            return;
        }

        int candidateCount = parsed.Value.Count(s => s.IsCandidate);
        int errorCount = parsed.Value.Count(s => s.IsError);
        if (candidateCount < 2)
            context.AddError("Lint.InsufficientSpotErrorSpans", pq.Id, $"Spot-the-error statement has {candidateCount} candidate span(s); at least 2 '[span]' segments are required.");
        if (p.NoError && errorCount > 0)
            context.AddError("Lint.SpotErrorConflictingNoError", pq.Id, "Spot-the-error question has 'noError=true' but also marks error span(s) with '~~wrong~~ -> right'.");
        if (p.NoError && !p.AllowNoError)
            context.AddError("Lint.SpotErrorConflictingNoError", pq.Id, "Spot-the-error question has 'noError=true' with 'allowNoError=false'.");
        if (!p.NoError && errorCount == 0)
            context.AddError("Lint.SpotErrorMissingFault", pq.Id, "Spot-the-error question has no error span marked with '[~~wrong~~ -> right]' and 'noError' is false.");
        if (!string.IsNullOrWhiteSpace(p.ImagePath))
            await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
    }
}
