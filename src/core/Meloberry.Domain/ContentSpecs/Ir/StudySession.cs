using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Ir;

public sealed class StudySession
{
    private readonly List<SessionComponent> _components;

    private StudySession(
        string id,
        string workingDirectory,
        string? activeComponentId,
        List<SessionComponent> components,
        string? name = null,
        string? description = null,
        string? subject = null,
        string? topic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        Id = id;
        WorkingDirectory = workingDirectory;
        ActiveComponentId = activeComponentId;
        Name = string.IsNullOrWhiteSpace(name) ? id : name.Trim();
        Description = description?.Trim() ?? string.Empty;
        Subject = subject?.Trim() ?? string.Empty;
        Topic = topic?.Trim() ?? string.Empty;
        _components = components;
        IndexedListReorderer.SortInPlace(_components);
    }

    public string Id { get; private set; }
    public string WorkingDirectory { get; private set; }
    public string? ActiveComponentId { get; private set; }
    public string Name { get; private set; }
    public string Description { get; private set; }
    public string Subject { get; private set; }
    public string Topic { get; private set; }
    public IReadOnlyList<SessionComponent> Components => _components;

    public static Result<StudySession> Create(
        string id,
        string workingDirectory,
        string? subject = null,
        string? topic = null)
    {
        var idCheck = SessionIdValidator.Validate(id);
        if (!idCheck.IsSuccess)
            return idCheck.Error!;

        if (string.IsNullOrWhiteSpace(workingDirectory))
            return SessionErrors.InvalidWorkingDirectory(workingDirectory);

        return new StudySession(idCheck.Value, workingDirectory, null, [], idCheck.Value, string.Empty, subject, topic);
    }

    public static StudySession Rehydrate(
        string id,
        string workingDirectory,
        string? activeComponentId,
        IEnumerable<SessionComponent> components,
        string? name = null,
        string? description = null,
        string? subject = null,
        string? topic = null) =>
        new(id, workingDirectory, activeComponentId, [.. components], name, description, subject, topic);

    public Result SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return SessionErrors.EmptyName();
        Name = name.Trim();
        return Result.Success();
    }

    public Result SetDescription(string description)
    {
        var descCheck = SessionDescriptionValidator.ValidateOptional(description);
        if (!descCheck.IsSuccess)
            return descCheck.Error!;

        Description = descCheck.Value;
        return Result.Success();
    }

    public Result SetTaxonomy(string? subject, string? topic)
    {
        Subject = (subject ?? string.Empty).Trim();
        Topic = (topic ?? string.Empty).Trim();
        return Result.Success();
    }

    public Result<SessionComponent> AddComponent(
        string componentId,
        ComponentKind kind,
        QuizType? quizType = null,
        int? targetIndex = null)
    {
        SessionComponent component = kind switch
        {
            ComponentKind.Article => SessionComponent.CreateArticle(componentId, Id, 1),
            ComponentKind.Quiz => SessionComponent.CreateQuiz(componentId, Id, 1, quizType ?? QuizType.Mixed, WorkingDirectory),
            ComponentKind.CaseStudy => SessionComponent.CreateCaseStudy(componentId, Id, 1, WorkingDirectory),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported component kind.")
        };

        var insertResult = IndexedListReorderer.InsertAt(_components, component, targetIndex);
        if (!insertResult.IsSuccess) return insertResult.Error!;
        ActiveComponentId = component.Id;
        return component;
    }

    public Result ReorderComponent(string componentId, int targetIndex, ReorderMode mode) =>
        IndexedListReorderer.Reorder(_components, componentId, targetIndex, mode, ComponentErrors.NotFound(componentId));

    public Result ReorderComponentsExact(IReadOnlyList<string> orderedComponentIds) =>
        IndexedListReorderer.ApplyExactOrder(_components, orderedComponentIds, "component");

    public Result<int> AttachComponent(SessionComponent component, int? targetIndex = null)
    {
        var insertResult = IndexedListReorderer.InsertAt(_components, component, targetIndex);
        if (!insertResult.IsSuccess) return insertResult.Error!;
        ActiveComponentId = component.Id;
        return insertResult.Value;
    }

    public Result<int> TransferBlock(string blockId, string sourceCompId, string targetCompId, int? targetIndex = null)
    {
        var src = FindComponent(sourceCompId);
        var dst = FindComponent(targetCompId);
        if (src is null) return ComponentErrors.NotFound(sourceCompId);
        if (dst is null) return ComponentErrors.NotFound(targetCompId);
        if (!src.SupportsArticleBlocks) return ComponentErrors.WrongKind(src.Id, "article");
        if (!dst.SupportsArticleBlocks) return ComponentErrors.WrongKind(dst.Id, "article");

        if (src.Id == dst.Id)
        {
            if (src.FindBlock(blockId) is null) return ArticleErrors.BlockNotFound(blockId);
            int maxSame = src.ArticleBlocks.Count;
            if (targetIndex is int req && (req < 1 || req > maxSame + 1))
                return IndexErrors.OutOfIndexBounds(req, 1, maxSame + 1);
            int idx = Math.Clamp(targetIndex ?? maxSame, 1, maxSame);
            var same = src.ReorderBlock(blockId, idx, ReorderMode.Shift);
            return same.IsSuccess ? idx : Result<int>.Failure(same.Error!);
        }

        if (src.FindBlock(blockId) is null) return ArticleErrors.BlockNotFound(blockId);
        int maxIdx = dst.ArticleBlocks.Count + 1;
        int insertIdx = targetIndex ?? maxIdx;
        if (insertIdx < 1 || insertIdx > maxIdx) return IndexErrors.OutOfIndexBounds(insertIdx, 1, maxIdx);

        var detached = src.DetachBlock(blockId);
        if (!detached.IsSuccess) return detached.Error!;
        return dst.InsertBlockAt(detached.Value, insertIdx);
    }

    public Result<int> TransferQuestion(string questionId, string sourceCompId, string targetCompId, int? targetIndex = null)
    {
        var src = FindComponent(sourceCompId);
        var dst = FindComponent(targetCompId);
        if (src is null) return ComponentErrors.NotFound(sourceCompId);
        if (dst is null) return ComponentErrors.NotFound(targetCompId);
        if (!src.SupportsQuestions || src.Quiz is null) return ComponentErrors.WrongKind(src.Id, "quiz");
        if (!dst.SupportsQuestions || dst.Quiz is null) return ComponentErrors.WrongKind(dst.Id, "quiz");

        var existing = src.Quiz.FindQuestion(questionId);
        if (existing is null) return QuestionErrors.NotFound(questionId);

        if (src.Id == dst.Id)
        {
            int maxSame = src.Quiz.Questions.Count;
            if (targetIndex is int req && (req < 1 || req > maxSame + 1))
                return IndexErrors.OutOfIndexBounds(req, 1, maxSame + 1);
            int idx = Math.Clamp(targetIndex ?? maxSame, 1, maxSame);
            var same = src.Quiz.ReorderQuestion(questionId, idx, ReorderMode.Shift);
            return same.IsSuccess ? idx : Result<int>.Failure(same.Error!);
        }

        if (dst.Quiz.Type == QuizType.Mcq && existing.Type != QuestionType.Mcq)
            return QuizErrors.QuestionTypeMismatch(dst.Quiz.Id, "mcq", Question.ToWireString(existing.Type));
        if (dst.Quiz.Type == QuizType.Flashcard && existing.Type != QuestionType.Flashcard)
            return QuizErrors.QuestionTypeMismatch(dst.Quiz.Id, "flashcard", Question.ToWireString(existing.Type));

        int maxIdx = dst.Quiz.Questions.Count + 1;
        int insertIdx = targetIndex ?? maxIdx;
        if (insertIdx < 1 || insertIdx > maxIdx) return IndexErrors.OutOfIndexBounds(insertIdx, 1, maxIdx);

        var detached = src.Quiz.DetachQuestion(questionId);
        if (!detached.IsSuccess) return detached.Error!;
        detached.Value.ReassignContainerInternal(dst.Quiz.Id);
        var ins = dst.Quiz.InsertQuestion(detached.Value, insertIdx);
        return ins.IsSuccess ? insertIdx : Result<int>.Failure(ins.Error!);
    }

    public Result DeleteComponent(string componentId)
    {
        var result = IndexedListReorderer.RemoveAndShiftUp(_components, componentId, ComponentErrors.NotFound(componentId));
        if (!result.IsSuccess) return result;
        if (string.Equals(ActiveComponentId, componentId, StringComparison.Ordinal))
            ActiveComponentId = _components.FirstOrDefault()?.Id;
        return Result.Success();
    }

    public SessionComponent? FindComponent(string componentId) =>
        _components.FirstOrDefault(c => string.Equals(c.Id, componentId, StringComparison.Ordinal));
}
