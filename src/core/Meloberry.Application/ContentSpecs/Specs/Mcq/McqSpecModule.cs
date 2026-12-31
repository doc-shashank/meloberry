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
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["mcqOption"] =
            [
                new("index", "integer", false, "Optional 1-based option slot index (auto-assigned if omitted).", null, null, null, 1, 26),
                new("text", "string", false, "Option Markdown/KaTeX text (provide text and/or imagePath)."),
                new("imagePath", "string", false, "Optional option image path (provide text and/or imagePath)."),
                new("isCorrect", "boolean", false, "Marks this option as a correct answer (default false)."),
                new("explanation", "string", false, "Optional per-option explanation shown inline after grading.")
            ]
        };
    public string AuthoringHint => "Provide prompt text and/or imagePath, 2..26 options [{text?, imagePath?, isCorrect, explanation?}], optional isMultiCorrect, shuffleOptions, maxOptions, and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "mcq",
            CompactSignature: """
                // Quiz spec: mcq (options: 2..26, >=1 isCorrect; stem requires text and/or imagePath)
                { id?:string, topic:"mcq", data:{ text?:string, imagePath?:string, explanation?:string, isMultiCorrect?:bool, shuffleOptions?:bool, maxOptions?:2..26, options:[{index?:int,text?:string,imagePath?:string,isCorrect?:bool,explanation?:string}] }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "MCQ question with optional image, per-option explanations, and author-controlled option shuffling.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("mcq"),
                new("text", "string", false, "Prompt Markdown (provide text and/or imagePath)."),
                new("imagePath", "string", false, "Optional prompt image (provide text and/or imagePath)."),
                new("explanation", "string", false, "Optional explanation Markdown."),
                new("isMultiCorrect", "boolean", false, "Multiple correct answers (default false)."),
                new("shuffleOptions", "boolean", false, "Shuffle options on each WebApp opening (default false)."),
                new("maxOptions", "integer", false, "Option slot cap (2..26, default 4; auto-expands up to 26 when omitted and >4 options provided).", null, null, null, 2, 26),
                new("options", "array<mcqOption>", true, "2..26 options with text/imagePath + isCorrect + optional explanation."),
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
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
        if (string.IsNullOrWhiteSpace(mcq.Text) && string.IsNullOrWhiteSpace(mcq.ImagePath))
            context.AddError("Lint.EmptyQuestionPrompt", mcq.Id, "MCQ prompt requires text or an image.");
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
        else if (mcq.IsMultiCorrect && correctCount < 2)
            context.AddWarning("Lint.MultiCorrectSingleAnswer", mcq.Id, $"Multi-select MCQ has only {correctCount} correct option; set isMultiCorrect to false or mark additional correct options.");

        var seenOptionTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var opt in mcq.Options)
        {
            if (string.IsNullOrWhiteSpace(opt.Text) && string.IsNullOrWhiteSpace(opt.ImagePath))
                context.AddError("Lint.EmptyOption", mcq.Id, $"Option {opt.Index} has neither text nor image.");
            if (!string.IsNullOrWhiteSpace(opt.Text) && string.IsNullOrWhiteSpace(opt.ImagePath) && !seenOptionTexts.Add(opt.Text.Trim()))
                context.AddWarning("Lint.DuplicateMcqOption", mcq.Id, $"MCQ contains duplicate option text '{opt.Text.Trim()}'.");
            if (!string.IsNullOrWhiteSpace(opt.ImagePath))
                await context.CheckImageAssetAsync(opt.ImagePath, $"{mcq.Id}:option-{opt.Index}", ct);
        }
    }
}
