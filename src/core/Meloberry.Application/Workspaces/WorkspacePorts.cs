using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.Workspaces;

public sealed record SessionLookupContext(StudySession Session, string StorageDirectory);

public sealed record WorkspaceListItem(string Id, string Kind, string SubType, string StorageDirectory, int ItemCount);

public interface IWorkspaceRepository
{
    Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<SessionLookupContext?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkspaceListItem>> ListWorkspacesAsync(string? directoryFilter = null, bool includeAll = false, CancellationToken cancellationToken = default);

    Task UpdateSessionMetadataAsync(StudySession session, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateArticleBlockAsync(StudySession session, ArticleBlock block, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateQuestionAsync(StudySession session, Question question, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task UpdateComponentAsync(StudySession session, SessionComponent component, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);
}
