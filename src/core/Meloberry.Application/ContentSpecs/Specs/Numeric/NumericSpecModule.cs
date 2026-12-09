using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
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
    public bool SupportsImage => true;
    public string MarkdownHint => "Wrap in `:::numeric{answer=42 tolerance=\"5%\" unit=\"mL\"}` ... `:::`.";
    public string MarkdownStarter => ":::numeric{answer=42 tolerance=\"5%\" unit=\"units\"}\nCalculate the expected value.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "numeric",
            CompactSignature: """
                // Question: numeric (quantitative free-recall with absolute or percentage tolerance)
                { type:"numeric", ref?:string, text?:string, prompt?:string, answer:number, tolerance?:number|string /* e.g. 5 or "5%" */, toleranceMode?:"absolute"|"percent", unit?:string, placeholder?:string, imagePath?:string, explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::numeric{answer=125 tolerance="5%" unit="mL/min" placeholder?="..." image?="..."}\nPrompt...\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::numeric{...} in Markdown",
            Summary: "Quantitative calculation question graded against an absolute or percentage tolerance range.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("numeric"),
                SpecModuleHelpers.RefField,
                new("text", "string", false, "Question prompt (alias for 'prompt'; provide either 'text' or 'prompt')."),
                new("prompt", "string", false, "Question prompt (alias for 'text'; provide either 'prompt' or 'text')."),
                new("answer", "number", true, "Exact finite numeric answer."),
                new("tolerance", "number|string", false, "Non-negative tolerance (number or 'X%' percentage; default 0)."),
                new("toleranceMode", "string", false, "Tolerance interpretation (default 'absolute').", ["absolute", "percent"]),
                new("unit", "string", false, "Optional displayed unit badge."),
                new("placeholder", "string", false, "Optional input placeholder."),
                new("imagePath", "string", false, "Optional diagram/figure image."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "numeric",
                text = "Calculate MAP for BP 120/80 mmHg.",
                answer = 93.3,
                tolerance = "5%",
                unit = "mmHg"
            },
            Scope: "content",
            Category: "question");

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
        if (!Phase3PayloadRules.IsValidToleranceMode(p.ToleranceMode))
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"Invalid toleranceMode '{p.ToleranceMode}'. Use 'absolute' or 'percent'.");
        if (!string.IsNullOrWhiteSpace(p.ImagePath))
            await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<NumericPayload>(question.PayloadJson, out var nm) && nm is not null)
        {
            obj["prompt"] = nm.Prompt;
            obj["answer"] = nm.Answer;
            obj["tolerance"] = nm.Tolerance;
            obj["toleranceMode"] = nm.ToleranceMode;
            SpecModuleHelpers.AddIfNotEmpty(obj, "unit", nm.Unit);
            SpecModuleHelpers.AddIfNotEmpty(obj, "placeholder", nm.Placeholder);
            SpecModuleHelpers.AddIfNotEmpty(obj, "imagePath", nm.ImagePath);
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", nm.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<NumericPayload>(question.PayloadJson, out var nm);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        attrs.Add(FormattableString.Invariant($"answer={nm?.Answer ?? 0}"));
        if (nm is not null)
        {
            if (nm.Tolerance > 0)
            {
                var tolStr = string.Equals(nm.ToleranceMode, "percent", StringComparison.OrdinalIgnoreCase)
                    ? FormattableString.Invariant($"{nm.Tolerance}%")
                    : FormattableString.Invariant($"{nm.Tolerance}");
                attrs.Add($"tolerance=\"{tolStr}\"");
            }
            if (!string.IsNullOrWhiteSpace(nm.ToleranceMode)) attrs.Add($"toleranceMode=\"{nm.ToleranceMode}\"");
            if (!string.IsNullOrWhiteSpace(nm.Unit)) attrs.Add($"unit=\"{SpecModuleHelpers.EscapeAttr(nm.Unit)}\"");
            if (!string.IsNullOrWhiteSpace(nm.Placeholder)) attrs.Add($"placeholder=\"{SpecModuleHelpers.EscapeAttr(nm.Placeholder)}\"");
            if (!string.IsNullOrWhiteSpace(nm.ImagePath)) attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(nm.ImagePath)}\"");
        }
        sb.AppendLine($"{fence}numeric{{{string.Join(' ', attrs)}}}");
        sb.AppendLine(nm?.Prompt ?? string.Empty);
        SpecModuleHelpers.AppendExplanationAndLayout(sb, nm?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "prompt", "answer", "tolerance", "toleranceMode", "unit", "placeholder", "imagePath", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public bool TryParsePatchSetValue(string topKeyLower, string rawValue, out JsonNode? parsedValue)
    {
        var trimmed = rawValue.Trim();
        if (topKeyLower == "answer" && !string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
        {
            parsedValue = double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal)
                ? JsonValue.Create(dVal)
                : JsonValue.Create(rawValue);
            return true;
        }
        parsedValue = null;
        return false;
    }

    public async Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<NumericPayload>(pq.PayloadJson, out var current) || current is null)
            return new Error("Patch.InvalidValue", "Existing numeric question has corrupted payload JSON.", ErrorType.Validation);

        var prompt = current.Prompt;
        var answer = current.Answer;
        var tolerance = current.Tolerance;
        var tolMode = current.ToleranceMode;
        var unit = current.Unit;
        var placeholder = current.Placeholder;
        var explanation = current.Explanation;
        var imagePath = current.ImagePath;

        if (SpecPatchHelpers.TryGetProp(patch, "prompt", out var prN) || SpecPatchHelpers.TryGetProp(patch, "text", out prN))
        {
            if (prN is null || prN.GetValueKind() != System.Text.Json.JsonValueKind.String || string.IsNullOrWhiteSpace(prN.GetValue<string>()))
                return new Error("Patch.InvalidValue", "'prompt'/'text' must be a non-empty string.", ErrorType.Validation, Path: "prompt");
            prompt = prN.GetValue<string>().Trim();
        }
        if (SpecPatchHelpers.TryReadDouble(patch, "answer", out var ansVal, out var ansErr)) answer = ansVal;
        else if (ansErr is not null) return ansErr;
        if (SpecPatchHelpers.TryGetProp(patch, "tolerance", out var tolN))
        {
            if (tolN is JsonValue tv && tv.GetValueKind() == System.Text.Json.JsonValueKind.Number && tv.TryGetValue<double>(out double dblTol) && double.IsFinite(dblTol) && dblTol >= 0)
            {
                tolerance = dblTol;
            }
            else if (tolN is JsonValue sv && sv.GetValueKind() == System.Text.Json.JsonValueKind.String &&
                     Phase3PayloadRules.TryParseToleranceSpec(sv.GetValue<string>(), tolMode, out double parsedTol, out string parsedMode))
            {
                tolerance = parsedTol;
                tolMode = parsedMode;
            }
            else
            {
                return new Error("Patch.InvalidValue", "'tolerance' must be a non-negative number or percentage like '5%'.", ErrorType.Validation, Path: "tolerance");
            }
        }
        if (SpecPatchHelpers.TryGetProp(patch, "toleranceMode", out var tmN))
        {
            if (tmN is null || tmN.GetValueKind() != System.Text.Json.JsonValueKind.String || !Phase3PayloadRules.IsValidToleranceMode(tmN.GetValue<string>()))
                return new Error("Patch.InvalidValue", "'toleranceMode' must be 'absolute' or 'percent'.", ErrorType.Validation, Path: "toleranceMode");
            tolMode = Phase3PayloadRules.NormalizeToleranceMode(tmN.GetValue<string>());
        }
        if (SpecPatchHelpers.TryReadNullableString(patch, "unit", out var uVal, out var uErr)) unit = uVal;
        else if (uErr is not null) return uErr;
        if (SpecPatchHelpers.TryReadNullableString(patch, "placeholder", out var phVal, out var phErr)) placeholder = phVal;
        else if (phErr is not null) return phErr;
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return expErr;
        if (SpecPatchHelpers.TryGetProp(patch, "imagePath", out var imgN))
        {
            var imgRes = await context.CopyPatchedImageAsync(imgN, "imagePath", allowNull: true, "'imagePath' must be a string or null.", ct, treatWhitespaceAsNull: false);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            imagePath = imgRes.Value;
        }

        return pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new NumericPayload(prompt, answer, tolerance, tolMode, unit, placeholder, explanation, imagePath)));
    }
}
