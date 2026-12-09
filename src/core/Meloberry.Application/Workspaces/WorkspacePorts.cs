using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.Workspaces;

public sealed record SessionLookupContext(StudySession Session, string StorageDirectory);
public sealed record ComponentLookupContext(StudySession Session, SessionComponent Component, string StorageDirectory);
public sealed record ArticleBlockLookupContext(StudySession Session, SessionComponent Component, ArticleBlock Block, string StorageDirectory);
public sealed record QuizOwnerContext(StudySession? Session, SessionComponent? Component, Quiz Quiz, string StorageDirectory);
public sealed record QuestionOwnerContext(StudySession? Session, SessionComponent? Component, Quiz Quiz, Question Question, string StorageDirectory);

public sealed record WorkspaceListItem(string Id, string Kind, string SubType, string StorageDirectory, int ItemCount);

public interface IWorkspaceRepository
{
    Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task CreateQuizAsync(Quiz quiz, CancellationToken cancellationToken = default);
    Task SaveQuizAsync(Quiz quiz, CancellationToken cancellationToken = default);
    Task DeleteQuizAsync(string quizId, CancellationToken cancellationToken = default);
    Task<SessionLookupContext?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> FindEntityWorkspaceIdsAsync(string entityId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
    Task<ComponentLookupContext?> FindComponentAsync(string componentId, CancellationToken cancellationToken = default);
    Task<ArticleBlockLookupContext?> FindArticleBlockAsync(string artCompId, CancellationToken cancellationToken = default);
    Task<QuizOwnerContext?> FindQuizContainerAsync(string quizOrComponentId, CancellationToken cancellationToken = default);
    Task<QuestionOwnerContext?> FindQuestionOwnerAsync(string questionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkspaceListItem>> ListWorkspacesAsync(string? directoryFilter = null, bool includeAll = false, CancellationToken cancellationToken = default);

    Task UpdateSessionMetadataAsync(StudySession session, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateQuizMetadataAsync(Quiz quiz, CancellationToken cancellationToken = default) =>
        SaveQuizAsync(quiz, cancellationToken);

    Task UpdateArticleBlockAsync(StudySession session, ArticleBlock block, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateQuestionAsync(QuizOwnerContext owner, Question question, CancellationToken cancellationToken = default);

    Task UpdateComponentAsync(StudySession session, SessionComponent component, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);
}
