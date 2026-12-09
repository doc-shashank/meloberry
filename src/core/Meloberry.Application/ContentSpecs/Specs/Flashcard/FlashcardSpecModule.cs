using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Flashcard;

namespace Meloberry.Application.ContentSpecs.Specs.Flashcard;

public sealed class FlashcardSpecModule : IContentSpecModule
{
    public static FlashcardSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => FlashcardSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("variant", "Style", false,
        [
            new("text", "Text", "flashcard-text"),
            new("diagram", "Diagram/Masked", "flashcard-diagram"),
            new("mixed", "Mixed", "flashcard-mixed")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::flashcard` ... `:::` with `:::front` and `:::back` inline dividers (single closing `:::`).";
    public string MarkdownStarter => ":::flashcard\n:::front\nPrompt or structure to recall\n:::back\nConcise high-yield answer\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "flashcard",
            CompactSignature: """
                // Question: flashcard (ref max 32, ^[a-z0-9][a-z0-9_-]{0,31}$)
                { type:"flashcard", ref?:string, front:{text?:string,imagePath?:string,position?:"belowImage"|"aboveImage"}, back:{text?:string,imagePath?:string,position?:"belowImage"|"aboveImage"}, layoutOverrides?:Record<string,string> }
                // Ex: {"type":"flashcard","front":{"text":"H2O"},"back":{"text":"Water"}}
                """,
            Command: "Inside quiz.questions[]",
            Summary: "Two-sided flashcard with text and/or image per face.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("flashcard"),
                SpecModuleHelpers.RefField,
                new("front", "flashcardSide", true, "Front face: text and/or imagePath + position."),
                new("back", "flashcardSide", true, "Back face: text and/or imagePath + position."),
                new("layoutOverrides", "object<string,string>", false, "Bounded flashcard layout overrides.")
            ],
            Example: new
            {
                type = "flashcard",
                front = new { text = "Binary search worst case?", position = "belowImage" },
                back = new { text = "$O(\\log n)$" }
            },
            Scope: "content",
            Category: "question");

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not FlashcardQuestion card) return;
        if (string.IsNullOrWhiteSpace(card.Front.Text) && string.IsNullOrWhiteSpace(card.Front.ImagePath))
            context.AddError("Lint.EmptyFlashcardSide", card.Id, "Flashcard Front has neither text nor image.");
        if (string.IsNullOrWhiteSpace(card.Back.Text) && string.IsNullOrWhiteSpace(card.Back.ImagePath))
            context.AddError("Lint.EmptyFlashcardSide", card.Id, "Flashcard Back has neither text nor image.");
        if (!string.IsNullOrWhiteSpace(card.Front.ImagePath))
            await context.CheckImageAssetAsync(card.Front.ImagePath, $"{card.Id}:front", ct);
        if (!string.IsNullOrWhiteSpace(card.Back.ImagePath))
            await context.CheckImageAssetAsync(card.Back.ImagePath, $"{card.Id}:back", ct);
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (question is not FlashcardQuestion card) return;
        obj["front"] = ProjectFlashcardSide(card.Front);
        obj["back"] = ProjectFlashcardSide(card.Back);
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        if (question is not FlashcardQuestion card) return string.Empty;
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        attrs.Add($"frontPosition=\"{FlashcardSide.PositionToWireString(card.Front.Position)}\"");
        attrs.Add($"backPosition=\"{FlashcardSide.PositionToWireString(card.Back.Position)}\"");

        sb.AppendLine($"{fence}flashcard{{{string.Join(' ', attrs)}}}");
        sb.AppendLine($"{fence}front");
        if (!string.IsNullOrWhiteSpace(card.Front.ImagePath))
            sb.AppendLine($"![]({MarkdownSmartWrapper.FormatMarkdownImageTarget(card.Front.ImagePath)})");
        if (!string.IsNullOrWhiteSpace(card.Front.Text))
            sb.AppendLine(card.Front.Text);

        sb.AppendLine($"{fence}back");
        if (!string.IsNullOrWhiteSpace(card.Back.ImagePath))
            sb.AppendLine($"![]({MarkdownSmartWrapper.FormatMarkdownImageTarget(card.Back.ImagePath)})");
        if (!string.IsNullOrWhiteSpace(card.Back.Text))
            sb.AppendLine(card.Back.Text);

        if (fence == ":::") SpecModuleHelpers.AppendLayoutSubSection(sb, card.LayoutOverrides, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static JsonObject ProjectFlashcardSide(FlashcardSide side)
    {
        var obj = new JsonObject();
        SpecModuleHelpers.AddIfNotEmpty(obj, "text", side.Text);
        SpecModuleHelpers.AddIfNotEmpty(obj, "imagePath", side.ImagePath);
        obj["position"] = FlashcardSide.PositionToWireString(side.Position);
        return obj;
    }
}
