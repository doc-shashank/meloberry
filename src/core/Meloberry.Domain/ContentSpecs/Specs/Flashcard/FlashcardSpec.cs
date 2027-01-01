using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Specs.Flashcard;

public sealed class FlashcardSpecDescriptor : IContentSpecDescriptor
{
    public static FlashcardSpecDescriptor Instance { get; } = new();

    public string Topic => "flashcard";
    public string Category => "question";
    public string DisplayName => "Flashcard";
    public QuestionType? QuestionType => Ir.QuestionType.Flashcard;
    public QuestionGradingKind GradingKind => QuestionGradingKind.Flashcard;
    public long EasyCeilingMs => 12_000;
    public long HardFloorMs => 45_000;

    public void CollectQuestionAssets(Question question, List<string> assets)
    {
        if (question is not FlashcardQuestion card) return;
        if (!string.IsNullOrWhiteSpace(card.Front.ImagePath)) assets.Add(card.Front.ImagePath);
        if (!string.IsNullOrWhiteSpace(card.Back.ImagePath)) assets.Add(card.Back.ImagePath);
    }

    public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question)
    {
        if (question is not FlashcardQuestion fc) return null;
        var front = string.IsNullOrWhiteSpace(fc.Front.Text) ? "(Image front)" : fc.Front.Text;
        var back = string.IsNullOrWhiteSpace(fc.Back.Text) ? null : fc.Back.Text;
        return (front, back);
    }

    public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
    {
        if (question is not FlashcardQuestion card) yield break;
        if (!string.IsNullOrWhiteSpace(card.Front.Text)) yield return card.Front.Text;
        if (!string.IsNullOrWhiteSpace(card.Back.Text)) yield return card.Back.Text;
    }

    public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
    {
        if (!HasFilledSide(dataObject, "front"))
            return (false, "Flashcard spec requires a 'front' face with 'text' or 'imagePath'.");
        if (!HasFilledSide(dataObject, "back"))
            return (false, "Flashcard spec requires a 'back' face with 'text' or 'imagePath'.");
        return (true, null);
    }

    public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
    {
        if (SpecDescriptorHelpers.HasToken(subtypeTokens, "diagram") ||
            SpecDescriptorHelpers.HasToken(subtypeTokens, "mixed"))
        {
            requiresPlaceholderImage = true;
            return new JsonObject
            {
                ["front"] = new JsonObject
                {
                    ["text"] = "Identify the highlighted structure",
                    ["imagePath"] = PathConfinement.PlaceholderAssetPath,
                    ["position"] = "belowImage"
                },
                ["back"] = new JsonObject { ["text"] = "Back answer" }
            };
        }

        return new JsonObject
        {
            ["front"] = new JsonObject { ["text"] = "Front prompt" },
            ["back"] = new JsonObject { ["text"] = "Back answer" }
        };
    }

    public JsonObject? ProjectQuestionToDataObject(Question question)
    {
        if (question is not FlashcardQuestion fc) return null;
        return new JsonObject
        {
            ["front"] = ProjectFlashcardSide(fc.Front),
            ["back"] = ProjectFlashcardSide(fc.Back)
        };
    }

    private static bool HasFilledSide(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var sideEl) &&
        sideEl.ValueKind == JsonValueKind.Object &&
        (SpecDescriptorHelpers.HasNonEmptyString(sideEl, "text") ||
         SpecDescriptorHelpers.HasNonEmptyString(sideEl, "imagePath"));

    private static JsonObject ProjectFlashcardSide(FlashcardSide side)
    {
        var obj = new JsonObject();
        if (!string.IsNullOrWhiteSpace(side.Text)) obj["text"] = side.Text;
        if (!string.IsNullOrWhiteSpace(side.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(side.ImagePath);
        if (side.IsPositionExplicit || side.Position == MediaPosition.TextAboveImage)
            obj["position"] = FlashcardSide.PositionToWireString(side.Position);
        return obj;
    }
}
