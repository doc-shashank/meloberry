using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.FillBlank;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.FillBlank;

public sealed class FillBlankSpecModule : IContentSpecModule
{
    public static FillBlankSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => FillBlankSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("matching", "Matching", true,
        [
            new("fuzzy", "Fuzzy", "fill-blank-fuzzy"),
            new("caseSensitive", "Case-sensitive", "fill-blank-caseSensitive")
        ])
    ];
    public string AuthoringHint => "Mark inline blanks inside data.text using {{primary | alias}}.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "fill-blank",
            CompactSignature: """
                // Quiz spec: fill-blank (free recall with {{primary | alias}} slots and optional prompt imagePath)
                { id?:string, topic:"fill-blank", data:{ text:string, imagePath?:string, fuzzy?:bool, caseSensitive?:bool, placeholder?:string, explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Free-recall fill-in-the-blank question with optional image, aliases, Greek/fuzzy tolerance, and self-grade override.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("fill-blank"),
                new("text", "string", true, "Prompt containing >=1 '{{primary | alias}}' blank slot."),
                new("imagePath", "string", false, "Optional prompt diagram image path."),
                new("fuzzy", "boolean", false, "Allow Levenshtein distance <= 1 for answers >= 6 chars (default true)."),
                new("caseSensitive", "boolean", false, "Require exact letter case match (default false)."),
                new("placeholder", "string", false, "Optional blank input placeholder text."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                text = "Rate-limiting enzyme of glycolysis is {{phosphofructokinase-1 | PFK-1}}.",
                fuzzy = true,
                caseSensitive = false,
                explanation = "PFK-1 catalyzes the committed step."
            },
            Scope: "content",
            Category: "question");

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<FillBlankPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Fill-in-the-blank question requires valid 'text' payload data.", ErrorType.Validation);
        var slotsRes = PayloadRules.ParseFillBlankTemplate(parsed.Text);
        var placeholder = string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim();
        string? storedImg = null;
        if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(parsed.ImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImg = imgCopy.Value;
        }
        return PayloadCodec.Serialize(parsed with { Blanks = slotsRes.IsSuccess ? slotsRes.Value : [], Placeholder = placeholder, ImagePath = storedImg });
    }

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<FillBlankPayload>(pq, "Fill-in-the-blank", context, out var p)) return;
        if (!string.IsNullOrWhiteSpace(p.ImagePath))
            await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
        if (string.IsNullOrWhiteSpace(p.Text))
        {
            context.AddError("Lint.EmptyQuestionPrompt", pq.Id, "Fill-in-the-blank prompt text is missing.");
            return;
        }
        var parsed = PayloadRules.ParseFillBlankTemplate(p.Text);
        if (!parsed.IsSuccess)
        {
            var code = parsed.Error!.Code switch
            {
                "FillBlank.UnbalancedDelimiters" => "Lint.UnbalancedBlankDelimiters",
                "FillBlank.NoBlanks" => "Lint.NoFillBlanks",
                "FillBlank.EmptyAnswer" => "Lint.EmptyBlankAnswer",
                _ => "Lint.InvalidQuestionPayload"
            };
            context.AddError(code, pq.Id, parsed.Error.Description);
        }
        else if (p.Blanks is null ||
                 p.Blanks.Count != parsed.Value.Count ||
                 p.Blanks.Any(b => b is null || b.Answers is null || b.Answers.Count == 0))
        {
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Fill-in-the-blank question has missing or out-of-sync blanks array in payload JSON.");
        }
    }
}
