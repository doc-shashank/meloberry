using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Ir;

public enum QuizType { Mcq, Flashcard, Mixed }

public sealed class Quiz
{
    private readonly List<Question> _questions;

    private Quiz(
        string id,
        QuizType type,
        string workingDirectory,
        List<Question> questions,
        string? name = null,
        string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        Id = id;
        Type = type;
        WorkingDirectory = workingDirectory;
        Name = name?.Trim() ?? string.Empty;
        Description = description?.Trim() ?? string.Empty;
        _questions = questions;
        IndexedListReorderer.SortInPlace(_questions);
    }

    public string Id { get; private set; }
    public QuizType Type { get; private set; }
    public string WorkingDirectory { get; private set; }
    public string Name { get; private set; }
    public string Description { get; private set; }
    public IReadOnlyList<Question> Questions => _questions;

    public static Result<Quiz> Create(string id, string quizTypeText, string workingDirectory)
    {
        if (!TryParseQuizType(quizTypeText, out var quizType))
            return QuizErrors.InvalidType(quizTypeText);
        if (string.IsNullOrWhiteSpace(workingDirectory))
            return SessionErrors.InvalidWorkingDirectory(workingDirectory);
        return new Quiz(id, quizType, workingDirectory, []);
    }

    public static Quiz CreateForComponent(string componentId, QuizType quizType, string workingDirectory) =>
        new(componentId, quizType, workingDirectory, []);

    public static Quiz Rehydrate(
        string id,
        QuizType type,
        string workingDirectory,
        IEnumerable<Question> questions,
        string? name = null,
        string? description = null) =>
        new(id, type, workingDirectory, [.. questions], name, description);

    public Result SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return QuizErrors.EmptyName();
        Name = name.Trim();
        return Result.Success();
    }

    public Result SetDescription(string description)
    {
        Description = (description ?? string.Empty).Trim();
        return Result.Success();
    }

    public static bool TryParseQuizType(string? raw, out QuizType quizType)
    {
        (bool ok, quizType) = raw?.Trim().ToLowerInvariant() switch
        {
            "mcq" => (true, QuizType.Mcq),
            "flashcard" => (true, QuizType.Flashcard),
            "mixed" => (true, QuizType.Mixed),
            _ => (false, default(QuizType))
        };
        return ok;
    }

    public static bool TryParseQuestionType(string? raw, out QuestionType questionType)
    {
        (bool ok, questionType) = raw?.Trim().ToLowerInvariant() switch
        {
            "mcq" => (true, QuestionType.Mcq),
            "flashcard" => (true, QuestionType.Flashcard),
            "fill-blank" => (true, QuestionType.FillBlank),
            "assertion-reason" => (true, QuestionType.AssertionReason),
            "spot-error" => (true, QuestionType.SpotError),
            "diff" => (true, QuestionType.Differentiation),
            "mechanism" => (true, QuestionType.Mechanism),
            "relabel" => (true, QuestionType.RelabelImage),
            "classify" => (true, QuestionType.Classify),
            "match" => (true, QuestionType.Match),
            "numeric" => (true, QuestionType.Numeric),
            "free-recall" => (true, QuestionType.FreeRecall),
            _ => (false, default(QuestionType))
        };
        return ok;
    }

    public const int MaxQuestionsPerQuiz = 99;

    public Result<Question> InsertQuestion(Question question, int? targetIndex = null)
    {
        if (_questions.Count >= MaxQuestionsPerQuiz)
            return QuizErrors.TooManyQuestions(Id, MaxQuestionsPerQuiz);
        if (Type == QuizType.Mcq && question.Type != QuestionType.Mcq)
            return QuizErrors.QuestionTypeMismatch(Id, "mcq", Question.ToWireString(question.Type));
        if (Type == QuizType.Flashcard && question.Type != QuestionType.Flashcard)
            return QuizErrors.QuestionTypeMismatch(Id, "flashcard", Question.ToWireString(question.Type));

        var insertResult = IndexedListReorderer.InsertAt(_questions, question, targetIndex);
        return insertResult.IsSuccess ? question : insertResult.Error!;
    }

    public Result ReplaceQuestionAt(string existingQuestionId, Question replacement, int? targetIndex = null)
    {
        if (Type == QuizType.Mcq && replacement.Type != QuestionType.Mcq)
            return QuizErrors.QuestionTypeMismatch(Id, "mcq", Question.ToWireString(replacement.Type));
        if (Type == QuizType.Flashcard && replacement.Type != QuestionType.Flashcard)
            return QuizErrors.QuestionTypeMismatch(Id, "flashcard", Question.ToWireString(replacement.Type));

        int currentIdx = _questions.FindIndex(q => string.Equals(q.Id, existingQuestionId, StringComparison.Ordinal));
        if (currentIdx < 0) return QuestionErrors.NotFound(existingQuestionId);

        int preservedIndex = _questions[currentIdx].Index;
        int desiredIndex = targetIndex ?? preservedIndex;
        if (desiredIndex < 1 || desiredIndex > _questions.Count)
            return IndexErrors.OutOfIndexBounds(desiredIndex, 1, _questions.Count);

        replacement.ReassignContainerInternal(Id);
        ((IIndexedEntity)replacement).SetIndexInternal(preservedIndex);
        _questions[currentIdx] = replacement;
        if (desiredIndex != preservedIndex)
            return IndexedListReorderer.Reorder(_questions, replacement.Id, desiredIndex, ReorderMode.Shift, QuestionErrors.NotFound(replacement.Id));

        IndexedListReorderer.SortInPlace(_questions);
        return Result.Success();
    }

    public Result DeleteQuestion(string questionId) =>
        IndexedListReorderer.RemoveAndShiftUp(_questions, questionId, QuestionErrors.NotFound(questionId));

    internal Result<Question> DetachQuestion(string questionId)
    {
        var q = FindQuestion(questionId);
        if (q is null) return QuestionErrors.NotFound(questionId);
        var rm = IndexedListReorderer.RemoveAndShiftUp(_questions, questionId, QuestionErrors.NotFound(questionId));
        return rm.IsSuccess ? q : Result<Question>.Failure(rm.Error!);
    }

    public Result ReorderQuestion(string questionId, int targetIndex, ReorderMode mode) =>
        IndexedListReorderer.Reorder(_questions, questionId, targetIndex, mode, QuestionErrors.NotFound(questionId));

    public Result ReorderQuestionsExact(IReadOnlyList<string> orderedQuestionIds) =>
        IndexedListReorderer.ApplyExactOrder(_questions, orderedQuestionIds, "question");

    public Quiz CloneForComponent(
        string newComponentId,
        Func<string> newQuestionId,
        Func<Question, string?>? resolveQuestionRef = null)
    {
        var clonedQuestions = _questions
            .Select((q, idx) =>
            {
                var cloned = q.CloneWithNewId(newQuestionId(), newComponentId, resolveQuestionRef?.Invoke(q));
                ((IIndexedEntity)cloned).SetIndexInternal(idx + 1);
                return cloned;
            })
            .ToList();

        return Rehydrate(newComponentId, Type, WorkingDirectory, clonedQuestions, Name, Description);
    }

    public Question? FindQuestion(string questionId) =>
        _questions.FirstOrDefault(q => string.Equals(q.Id, questionId, StringComparison.Ordinal));
}
