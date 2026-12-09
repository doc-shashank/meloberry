using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Flashcard;

public sealed class FlashcardSpecDescriptor : IContentSpecDescriptor
{
    public static FlashcardSpecDescriptor Instance { get; } = new();

    public string Topic => "flashcard";
    public string Category => "question";
    public string DisplayName => "Flashcard";
    public QuestionType? QuestionType => Ir.QuestionType.Flashcard;

    public void CollectQuestionAssets(Question question, List<string> assets)
    {
        if (question is not FlashcardQuestion card) return;
        if (!string.IsNullOrWhiteSpace(card.Front.ImagePath)) assets.Add(card.Front.ImagePath);
        if (!string.IsNullOrWhiteSpace(card.Back.ImagePath)) assets.Add(card.Back.ImagePath);
    }
}
