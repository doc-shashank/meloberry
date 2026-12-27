using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Application.Workspaces;

public sealed record SessionLookupContext(StudySession Session, string StorageDirectory);

public sealed record SessionDocumentContext(
    StudySession Session,
    IReadOnlyList<PendingSpecItem> PendingSpecs,
    SessionStudioMetadata StudioMeta,
    string StorageDirectory);

public sealed record GuiPresenceHint(string? SessionId, int? ProcessId, DateTimeOffset UpdatedAtUtc);

public sealed record WorkspaceListItem(
    string Id,
    string Kind,
    string SubType,
    string StorageDirectory,
    int ItemCount,
    string? Title = null,
    string? Description = null,
    string Status = "Active",
    string? LastError = null,
    int ArticleCount = 0,
    int QuestionCount = 0,
    DateTimeOffset? CreatedAtUtc = null,
    DateTimeOffset? UpdatedAtUtc = null,
    bool IsActiveInGui = false,
    string Subject = "",
    string Topic = "",
    int PendingSpecCount = 0);

public interface IWorkspaceRepository
{
    Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default);
    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<SessionLookupContext?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkspaceListItem>> ListWorkspacesAsync(string? directoryFilter = null, bool includeAll = false, CancellationToken cancellationToken = default);

    async Task<Result<SessionLookupContext>> FindSessionWithDiagnosticsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var found = await FindSessionAsync(sessionId, cancellationToken);
        return found is null
            ? SessionErrors.NotFound(sessionId)
            : found;
    }

    async Task<SessionDocumentContext?> LoadSessionDocumentAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var found = await FindSessionAsync(sessionId, cancellationToken);
        return found is null
            ? null
            : new SessionDocumentContext(found.Session, [], new SessionStudioMetadata(), found.StorageDirectory);
    }

    Task<SessionDocumentContext?> LoadSessionDocumentByDirectoryAsync(string storageDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult<SessionDocumentContext?>(null);

    Task SaveSessionDocumentAsync(
        StudySession session,
        IReadOnlyList<PendingSpecItem> pendingSpecs,
        SessionStudioMetadata? studioMeta = null,
        CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    Task<IReadOnlyList<PendingSpecItem>> GetPendingSpecsAsync(string sessionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PendingSpecItem>>([]);

    Task<IReadOnlyList<WorkspaceListItem>> ListRecentSessionsAsync(int limit = 10, CancellationToken cancellationToken = default) =>
        ListWorkspacesAsync(directoryFilter: null, includeAll: true, cancellationToken: cancellationToken);

    Task<WorkspaceListItem?> GetCatalogEntryAsync(string sessionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<WorkspaceListItem?>(null);

    Task<Result<WorkspaceListItem>> UpdateSessionMetadataAsync(
        string sessionId,
        string? title = null,
        string? description = null,
        bool hasDescription = false,
        string? subject = null,
        string? topic = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<WorkspaceListItem>.Failure(SessionErrors.NotFound(sessionId)));

    Task MarkSessionDamagedAsync(
        string sessionId,
        string errorMessage,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    Task SetGuiActiveSessionHintAsync(
        string? sessionId,
        int processId,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    Task<GuiPresenceHint?> GetGuiActiveSessionHintAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<GuiPresenceHint?>(null);
}
