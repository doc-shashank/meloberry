using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Mcq;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Mcq;

public sealed class McqSpecModule : IContentSpecModule
{
    public static McqSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => McqSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("variant", "Selection", false,
        [
            new("single", "Single", "mcq"),
            new("multi", "Multi-correct", "mcq-multi"),
            new("mixed", "Mixed", "mcq-mixed")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::mcq` (add `{multi=true}` for multi-correct) ... `:::`. Use `- [x]`/`- [ ]` options and `:::explanation` (never `> Explanation`); close once with `:::`.";
    public string MarkdownStarter => ":::mcq\nWhich mechanism best explains this finding?\n- [x] Correct option\n- [ ] Distractor A\n- [ ] Distractor B\n- [ ] Distractor C\n:::explanation\nBrief rationale.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "mcq",
            CompactSignature: """
                // Question: mcq (ref max 32 ^[a-z0-9][a-z0-9_-]*$; options: 2..26, >=1 isCorrect)
                { type:"mcq", ref?:string, text:string, imagePath?:string, explanation?:string, isMultiCorrect?:bool, maxOptions?:2..26, options:[{index?:int,text?:string,imagePath?:string,isCorrect?:bool}], layoutOverrides?:Record<string,string> }
                // Ex: {"type":"mcq","text":"Prime?","options":[{"text":"2","isCorrect":true},{"text":"4","isCorrect":false}]}
                """,
            Command: "Inside quiz.questions[]",
            Summary: "MCQ question with optional image & explanation.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("mcq"),
                SpecModuleHelpers.RefField,
                new("text", "string", true, "Prompt Markdown."),
                new("imagePath", "string", false, "Optional prompt image."),
                new("explanation", "string", false, "Optional explanation Markdown."),
                new("isMultiCorrect", "boolean", false, "Multiple correct answers (default false)."),
                new("maxOptions", "integer", false, "Option slot cap (2..26, default 4; auto-expands up to 26 when omitted and >4 options provided; Markdown auto-sizes).", null, null, null, 2, 26),
                new("options", "array<mcqOption>", true, "2..26 options with text/imagePath + isCorrect (enforced by check/build/pkg; >=2 enforced on patch)."),
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "mcq",
                text = "Which are prime?",
                isMultiCorrect = true,
                explanation = "2 and 3 are prime.",
                options = new object[]
                {
                    new { text = "2", isCorrect = true },
                    new { text = "3", isCorrect = true },
                    new { text = "4", isCorrect = false }
                }
            },
            Scope: "content",
            Category: "question");

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not McqQuestion mcq) return;
        if (string.IsNullOrWhiteSpace(mcq.Text))
            context.AddError("Lint.EmptyQuestionPrompt", mcq.Id, "MCQ prompt text is missing.");
        if (!string.IsNullOrWhiteSpace(mcq.ImagePath))
            await context.CheckImageAssetAsync(mcq.ImagePath, $"{mcq.Id}:prompt", ct);
        if (mcq.Options.Count < 2)
            context.AddError("Lint.InsufficientOptions", mcq.Id, $"MCQ has {mcq.Options.Count} populated option(s); at least 2 are required.");
        if (mcq.Options.Count < mcq.MaxOptions)
            context.AddWarning("Lint.UnfilledOptionSlot", mcq.Id, $"MCQ has {mcq.Options.Count} of {mcq.MaxOptions} option slots filled.");

        int correctCount = mcq.Options.Count(o => o.IsCorrect);
        if (correctCount == 0)
            context.AddError("Lint.NoCorrectOption", mcq.Id, "MCQ has no option marked correct.");
        else if (!mcq.IsMultiCorrect && correctCount > 1)
            context.AddError("Lint.MultipleCorrectInSingle", mcq.Id, $"Single-select MCQ has {correctCount} correct options.");

        foreach (var opt in mcq.Options)
        {
            if (string.IsNullOrWhiteSpace(opt.Text) && string.IsNullOrWhiteSpace(opt.ImagePath))
                context.AddError("Lint.EmptyOption", mcq.Id, $"Option {opt.Index} has neither text nor image.");
            if (!string.IsNullOrWhiteSpace(opt.ImagePath))
                await context.CheckImageAssetAsync(opt.ImagePath, $"{mcq.Id}:option-{opt.Index}", ct);
        }
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (question is not McqQuestion mcq) return;
        obj["text"] = mcq.Text;
        SpecModuleHelpers.AddIfNotEmpty(obj, "imagePath", mcq.ImagePath);
        SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", mcq.Explanation);
        obj["maxOptions"] = mcq.MaxOptions;
        obj["isMultiCorrect"] = mcq.IsMultiCorrect;
        var optsArr = new JsonArray();
        foreach (var o in mcq.Options)
        {
            var optObj = new JsonObject { ["index"] = o.Index };
            SpecModuleHelpers.AddIfNotEmpty(optObj, "text", o.Text);
            SpecModuleHelpers.AddIfNotEmpty(optObj, "imagePath", o.ImagePath);
            optObj["isCorrect"] = o.IsCorrect;
            optsArr.Add(optObj);
        }
        obj["options"] = optsArr;
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        if (question is not McqQuestion mcq) return string.Empty;
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (mcq.IsMultiCorrect) attrs.Add("multi=true");
        if (mcq.MaxOptions != McqQuestion.DefaultMaxOptions) attrs.Add($"maxOptions={mcq.MaxOptions}");
        if (!string.IsNullOrWhiteSpace(mcq.ImagePath)) attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(mcq.ImagePath)}\"");

        sb.AppendLine(attrs.Count == 0 ? $"{fence}mcq" : $"{fence}mcq{{{string.Join(' ', attrs)}}}");
        if (!string.IsNullOrWhiteSpace(mcq.Text)) sb.AppendLine(mcq.Text);
        foreach (var opt in mcq.Options)
        {
            var mark = opt.IsCorrect ? "x" : " ";
            var imgPart = !string.IsNullOrWhiteSpace(opt.ImagePath)
                ? $"![]({MarkdownSmartWrapper.FormatMarkdownImageTarget(opt.ImagePath)})"
                : string.Empty;
            var txtPart = opt.Text ?? string.Empty;
            var lineBody = string.IsNullOrEmpty(imgPart)
                ? txtPart
                : (string.IsNullOrEmpty(txtPart) ? imgPart : $"{imgPart} {txtPart}");
            var optLines = lineBody.Replace("\r\n", "\n").Split('\n');
            sb.AppendLine($"- [{mark}] {optLines[0]}");
            for (int k = 1; k < optLines.Length; k++)
                sb.AppendLine($"  {optLines[k]}");
        }
        SpecModuleHelpers.AppendExplanationAndLayout(sb, mcq.Explanation, fence == ":::" ? mcq.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "imagePath", "explanation", "isMultiCorrect", "maxOptions", "options", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public bool TryParsePatchSetValue(string topKeyLower, string rawValue, out JsonNode? parsedValue)
    {
        var trimmed = rawValue.Trim();
        if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
        {
            parsedValue = null;
            return false;
        }
        if (topKeyLower == "ismulticorrect")
            return SpecPatchHelpers.TryParseBoolSetValue(rawValue, out parsedValue);
        if (topKeyLower == "maxoptions")
        {
            parsedValue = int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intVal)
                ? JsonValue.Create(intVal)
                : JsonValue.Create(rawValue);
            return true;
        }
        parsedValue = null;
        return false;
    }

    public async Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not McqQuestion mcq)
            return new Error("Patch.UnsupportedTarget", $"Unsupported question type '{question.Type}'.", ErrorType.Validation);

        if (SpecPatchHelpers.TryGetProp(patch, "text", out var textNode))
        {
            if (textNode is null || textNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'text' must be a non-empty string.", ErrorType.Validation, Path: "text");
            var res = mcq.SetText(textNode.GetValue<string>());
            if (!res.IsSuccess) return res.Error!;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "imagePath", out var imgNode))
        {
            var copyRes = await context.CopyPatchedImageAsync(imgNode, "imagePath", allowNull: true, "'imagePath' must be a string or null.", ct, treatWhitespaceAsNull: false);
            if (!copyRes.IsSuccess) return copyRes.Error!;
            mcq.SetImage(copyRes.Value);
        }
        if (SpecPatchHelpers.TryGetProp(patch, "explanation", out var expNode))
        {
            if (expNode is not null && expNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'explanation' must be a string or null.", ErrorType.Validation, Path: "explanation");
            mcq.SetExplanation(expNode?.GetValue<string>());
        }
        bool hasMaxOptions = SpecPatchHelpers.TryGetProp(patch, "maxOptions", out var maxNode);
        int maxVal = 0;
        if (hasMaxOptions)
        {
            if (maxNode is not JsonValue maxJsonVal || !maxJsonVal.TryGetValue<int>(out maxVal))
                return new Error("Patch.InvalidValue", "'maxOptions' must be an integer.", ErrorType.Validation, Path: "maxOptions");
        }

        bool hasMulti = SpecPatchHelpers.TryGetProp(patch, "isMultiCorrect", out var multiNode);
        bool multiVal = false;
        if (hasMulti)
        {
            if (multiNode is not JsonValue multiJsonVal || !multiJsonVal.TryGetValue<bool>(out multiVal))
                return new Error("Patch.InvalidValue", "'isMultiCorrect' must be a boolean.", ErrorType.Validation, Path: "isMultiCorrect");
        }

        if (SpecPatchHelpers.TryGetProp(patch, "options", out var optsNode))
        {
            if (optsNode is not JsonArray optsArr)
                return new Error("Patch.InvalidValue", "'options' must be an array.", ErrorType.Validation, Path: "options");
            if (optsArr.Count < 2)
                return new Error("Patch.InvalidValue", "'options' must contain at least 2 options.", ErrorType.Validation, Path: "options");
            if (optsArr.Count > 26)
                return QuestionErrors.InvalidMaxOptions(optsArr.Count);

            var parsedOpts = new List<PatchOptionDto>(optsArr.Count);
            for (int i = 0; i < optsArr.Count; i++)
            {
                if (optsArr[i] is null)
                    return new Error("Json.InvalidQuestion", "MCQ 'options' cannot contain null entries.", ErrorType.Validation, Path: $"options[{i}]");
                try
                {
                    var optDto = optsArr[i]!.Deserialize<PatchOptionDto>(SpecPatchHelpers.OptionReadOptions);
                    if (optDto is null)
                        return new Error("Json.InvalidQuestion", $"Invalid option at index {i}.", ErrorType.Validation, Path: $"options[{i}]");
                    parsedOpts.Add(optDto);
                }
                catch (JsonException ex)
                {
                    return new Error("Json.ParseError", ex.Message, ErrorType.Validation, Path: $"options[{i}]");
                }
            }

            bool effectiveMulti = hasMulti ? multiVal : mcq.IsMultiCorrect;
            var seenIndices = new HashSet<int>();
            int correctCount = 0;
            for (int i = 0; i < parsedOpts.Count; i++)
            {
                var o = parsedOpts[i];
                int idx = o.Index > 0 ? o.Index : i + 1;
                if (o.Index < 0)
                    return new Error("Patch.InvalidValue", $"Option index {o.Index} must be >= 1.", ErrorType.Validation, Path: $"options[{i}]");
                if (!seenIndices.Add(idx))
                    return new Error("Json.DuplicateOptionIndex", $"MCQ contains duplicate option index {idx}.", ErrorType.Validation, Path: $"options[{i}]");
                if (o.IsCorrect) correctCount++;
            }
            if (!effectiveMulti && correctCount > 1)
                return new Error("Question.MultipleCorrectInSingle", $"Single-select MCQ specifies {correctCount} correct options. Set 'isMultiCorrect': true or mark only one option correct.", ErrorType.Validation, Path: "options");

            int highestIndex = seenIndices.Max();
            if (hasMaxOptions)
            {
                if (maxVal is < 2 or > 26)
                    return QuestionErrors.InvalidMaxOptions(maxVal);
                if (highestIndex > maxVal)
                    return new Error("Question.OptionIndexExceedsMaxOptions", $"Option index {highestIndex} exceeds maxOptions ({maxVal}).", ErrorType.Validation, Path: "options");
            }
            else if (highestIndex > 26)
            {
                return QuestionErrors.InvalidMaxOptions(highestIndex);
            }

            var materialized = new List<(int Index, string? Text, string? Img, bool IsCorrect)>(parsedOpts.Count);
            for (int i = 0; i < parsedOpts.Count; i++)
            {
                var o = parsedOpts[i];
                int idx = o.Index > 0 ? o.Index : i + 1;
                var imgRes = await context.CopyRawImagePathAsync(o.ImagePath, ct);
                if (!imgRes.IsSuccess) return imgRes.Error!;
                materialized.Add((idx, o.Text, imgRes.Value, o.IsCorrect));
            }

            mcq.ClearOptions();
            if (hasMaxOptions)
            {
                var maxRes = mcq.SetMaxOptions(maxVal);
                if (!maxRes.IsSuccess) return maxRes.Error!;
            }
            else if (highestIndex > mcq.MaxOptions)
            {
                var maxRes = mcq.SetMaxOptions(highestIndex);
                if (!maxRes.IsSuccess) return maxRes.Error!;
            }
            if (hasMulti)
            {
                if (multiVal) mcq.ConvertToMultiple();
                else
                {
                    var singleRes = mcq.ConvertToSingle();
                    if (!singleRes.IsSuccess) return singleRes.Error!;
                }
            }

            foreach (var (idx, txt, img, isCorrect) in materialized)
            {
                var optRes = mcq.SetOption(idx, txt, img);
                if (!optRes.IsSuccess) return optRes.Error!;
                if (isCorrect)
                {
                    var markRes = mcq.MarkCorrect(idx);
                    if (!markRes.IsSuccess) return markRes.Error!;
                }
            }
        }
        else
        {
            if (hasMaxOptions)
            {
                var res = mcq.SetMaxOptions(maxVal);
                if (!res.IsSuccess) return res.Error!;
            }
            if (hasMulti)
            {
                if (multiVal) mcq.ConvertToMultiple();
                else
                {
                    var res = mcq.ConvertToSingle();
                    if (!res.IsSuccess) return res.Error!;
                }
            }
        }
        return Result.Success();
    }

    private sealed class PatchOptionDto
    {
        public int Index { get; set; }
        public string? Text { get; set; }
        public string? ImagePath { get; set; }
        public bool IsCorrect { get; set; }
    }
}
