using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public bool SupportsImage => true;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("options", "Behavior", true,
        [
            new("requireFix", "Require fix", "spot-error-requireFix"),
            new("allowNoError", "Allow no-error", "spot-error-allowNoError")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::spot-error` ... `:::` with >=2 spans (`[valid span]` and `[~~wrong~~ -> correction]`).";
    public string MarkdownStarter => ":::spot-error\nThe [left ventricle] pumps blood into the [~~pulmonary artery~~ -> aorta].\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "spot-error",
            CompactSignature: """
                // Question: spot-error (tappable [span] chips with [~~wrong~~ -> correction | alias] error spans)
                { type:"spot-error", ref?:string, text:string, imagePath?:string, requireFix?:bool, allowNoError?:bool, noError?:bool, explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::spot-error{image?="assets/fig.png" requireFix=false allowNoError=true}\nIn [condition], calcium is [high] and phosphate is [~~high~~ -> low].\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::spot-error{...} in Markdown",
            Summary: "Identify incorrect segment(s) in a statement, with optional image, correction input, and 'No error' trap.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("spot-error"),
                SpecModuleHelpers.RefField,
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
                type = "spot-error",
                text = "In [primary hyperparathyroidism], serum calcium is [elevated] and phosphate is [~~elevated~~ -> decreased | low].",
                requireFix = false,
                allowNoError = true,
                explanation = "PTH decreases proximal tubular phosphate reabsorption."
            },
            Scope: "content",
            Category: "question");

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<SpotErrorPayload>(pq, "Spot-the-error", context, out var p)) return;
        if (string.IsNullOrWhiteSpace(p.Template))
        {
            context.AddError("Lint.EmptyQuestionPrompt", pq.Id, "Spot-the-error statement text is missing.");
            return;
        }
        var parsed = Phase1PayloadRules.ParseSpotErrorTemplate(p.Template);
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

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<SpotErrorPayload>(question.PayloadJson, out var se) && se is not null)
        {
            obj["text"] = se.Template;
            SpecModuleHelpers.AddIfNotEmpty(obj, "imagePath", se.ImagePath);
            obj["requireFix"] = se.RequireFix;
            obj["allowNoError"] = se.AllowNoError;
            obj["noError"] = se.NoError;
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", se.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<SpotErrorPayload>(question.PayloadJson, out var se);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (se is not null)
        {
            if (!string.IsNullOrWhiteSpace(se.ImagePath)) attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(se.ImagePath)}\"");
            if (se.RequireFix) attrs.Add("requireFix=true");
            if (se.AllowNoError) attrs.Add("allowNoError=true");
            if (se.NoError) attrs.Add("noError=true");
        }
        sb.AppendLine(attrs.Count == 0 ? $"{fence}spot-error" : $"{fence}spot-error{{{string.Join(' ', attrs)}}}");
        sb.AppendLine(se?.Template ?? string.Empty);
        SpecModuleHelpers.AppendExplanationAndLayout(sb, se?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "imagePath", "requireFix", "allowNoError", "noError", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public bool TryParsePatchSetValue(string topKeyLower, string rawValue, out JsonNode? parsedValue)
    {
        if (topKeyLower is "requirefix" or "allownoerror" or "noerror" && !string.Equals(rawValue.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            return SpecPatchHelpers.TryParseBoolSetValue(rawValue, out parsedValue);
        parsedValue = null;
        return false;
    }

    public async Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<SpotErrorPayload>(pq.PayloadJson, out var current) || current is null)
            return new Error("Patch.InvalidValue", "Existing spot-error question has corrupted payload JSON.", ErrorType.Validation);

        var template = current.Template;
        var segments = current.Segments ?? [];
        var requireFix = current.RequireFix;
        var allowNoError = current.AllowNoError;
        var noError = current.NoError;
        var explanation = current.Explanation;
        var imagePath = current.ImagePath;

        if (SpecPatchHelpers.TryGetProp(patch, "text", out var textNode))
        {
            if (textNode is null || textNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'text' must be a non-empty string.", ErrorType.Validation, Path: "text");
            template = textNode.GetValue<string>();
            var segsRes = Phase1PayloadRules.ParseSpotErrorTemplate(template);
            if (!segsRes.IsSuccess) return segsRes.Error!;
            segments = segsRes.Value;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "imagePath", out var imgNode))
        {
            var imgRes = await context.CopyPatchedImageAsync(imgNode, "imagePath", allowNull: true, "'imagePath' must be a string or null.", ct);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            imagePath = imgRes.Value;
        }
        if (SpecPatchHelpers.TryReadBool(patch, "requireFix", out var rfVal, out var rfErr)) requireFix = rfVal;
        else if (rfErr is not null) return rfErr;
        bool allowNoErrorExplicit = SpecPatchHelpers.TryReadBool(patch, "allowNoError", out var aneVal, out var aneErr);
        if (aneErr is not null) return aneErr;
        if (allowNoErrorExplicit) allowNoError = aneVal;
        if (SpecPatchHelpers.TryReadBool(patch, "noError", out var neVal, out var neErr))
        {
            noError = neVal;
            if (noError && !allowNoErrorExplicit) allowNoError = true;
        }
        else if (neErr is not null) return neErr;
        if (noError && !allowNoError)
            return new Error("Patch.InvalidValue", "Spot-the-error question cannot have 'noError=true' with 'allowNoError=false'.", ErrorType.Validation, Path: "allowNoError");
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return expErr;

        return pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new SpotErrorPayload(template, segments, requireFix, allowNoError, noError, explanation, imagePath)));
    }
}
