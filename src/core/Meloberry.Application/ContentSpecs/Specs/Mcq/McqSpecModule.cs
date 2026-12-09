using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Mcq;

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
}
