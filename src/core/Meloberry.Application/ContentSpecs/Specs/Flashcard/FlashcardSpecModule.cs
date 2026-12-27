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
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["flashcardSide"] =
            [
                new("text", "string", false, "Face Markdown/KaTeX text (provide text and/or imagePath)."),
                new("imagePath", "string", false, "Optional face image path (provide text and/or imagePath)."),
                new("position", "string", false, "Text placement relative to image (default 'belowImage').", ["belowImage", "aboveImage"])
            ]
        };
    public string AuthoringHint => "Provide front and back objects ({text?, imagePath?, position?}).";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "flashcard",
            CompactSignature: """
                // Quiz spec: flashcard
                { id?:string, topic:"flashcard", data:{ front:{text?:string,imagePath?:string,position?:"belowImage"|"aboveImage"}, back:{text?:string,imagePath?:string,position?:"belowImage"|"aboveImage"} }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Two-sided flashcard with text and/or image per face.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("flashcard"),
                new("front", "flashcardSide", true, "Front face: text and/or imagePath + position."),
                new("back", "flashcardSide", true, "Back face: text and/or imagePath + position."),
                new("layoutOverrides", "object<string,string>", false, "Bounded flashcard layout overrides.")
            ],
            Example: new
            {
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
}
