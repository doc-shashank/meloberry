namespace Meloberry.Domain.Kernel;

public enum QuestionGradingKind
{
    NonQuestion = 0,
    Graded = 1,
    Flashcard = 2
}

public sealed record QuestionKindDescriptor(
    string Kind,
    QuestionGradingKind GradingKind,
    bool IsComposite,
    long EasyCeilingMs,
    long HardFloorMs);

public interface IQuestionKindCatalog
{
    bool TryGet(string? kind, out QuestionKindDescriptor descriptor);
    bool IsQuestionKind(string? kind);
    bool IsGradedKind(string? kind);
    bool IsFlashcardKind(string? kind);
    IReadOnlyList<QuestionKindDescriptor> GetAll();
}

/// <summary>
/// Decoupled domain hook registered explicitly at startup by <c>DomainContentSpecRegistry.RegisterQuestionKindCatalog()</c>
/// (invoked by <c>AddContentSpecsDomain()</c>) so <c>Analytics</c> can inspect question-kind grading capabilities and
/// timing thresholds without hardcoding spec lists or taking a vertical dependency on <c>ContentSpecs</c>.
/// </summary>
public static class QuestionKindRegistry
{
    private static IQuestionKindCatalog? _catalog;

    public static void Register(IQuestionKindCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public static bool TryGet(string? kind, out QuestionKindDescriptor descriptor) =>
        GetCatalog().TryGet(kind, out descriptor);

    public static bool IsQuestionKind(string? kind) =>
        GetCatalog().IsQuestionKind(kind);

    public static bool IsGradedKind(string? kind) =>
        GetCatalog().IsGradedKind(kind);

    public static bool IsFlashcardKind(string? kind) =>
        GetCatalog().IsFlashcardKind(kind);

    public static IReadOnlyList<QuestionKindDescriptor> GetAll() =>
        GetCatalog().GetAll();

    private static IQuestionKindCatalog GetCatalog() =>
        _catalog ?? throw new InvalidOperationException(
            "No IQuestionKindCatalog has been registered in QuestionKindRegistry. Call DomainContentSpecRegistry.RegisterQuestionKindCatalog() or AddContentSpecsDomain() at startup.");
}
