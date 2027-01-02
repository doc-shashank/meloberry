namespace Meloberry.Domain.Kernel;

public enum QuestionGradingKind
{
    NonQuestion = 0,
    Graded = 1,
    Flashcard = 2,
    FreeRecall = 3
}

public sealed record QuestionKindDescriptor(
    string Kind,
    QuestionGradingKind GradingKind,
    bool IsComposite,
    long EasyCeilingMs,
    long HardFloorMs);

/// <summary>
/// Decoupled domain contract implemented by <c>DomainContentSpecRegistry.QuestionKindCatalog</c>
/// and registered in DI by <c>AddContentSpecsDomain()</c> so <c>Analytics</c> can inspect question-kind
/// grading capabilities and timing thresholds without hardcoding spec lists or taking a vertical
/// dependency on <c>ContentSpecs</c>.
/// </summary>
public interface IQuestionKindCatalog
{
    bool TryGet(string? kind, out QuestionKindDescriptor descriptor);
    bool IsQuestionKind(string? kind);
    bool IsGradedKind(string? kind);
    bool IsFlashcardKind(string? kind);
    bool IsFreeRecallKind(string? kind);
    bool IsSelfRatedKind(string? kind);
    IReadOnlyList<QuestionKindDescriptor> GetAll();
}
