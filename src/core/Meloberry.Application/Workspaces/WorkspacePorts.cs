using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed record SessionLookupContext(StudySession Session, string StorageDirectory);

public sealed record GuiPresenceHint(string? SessionId, int? ProcessId, DateTimeOffset UpdatedAtUtc);

public sealed record WorkspaceListItem(
    string Id,
    string Kind,
    string SubType,
    string StorageDirectory,
    int ItemCount,
    string? Title = null,
    string? Description = null,
    string Status = "Ready",
    string? LastError = null,
    int ArticleCount = 0,
    int QuestionCount = 0,
    DateTimeOffset? CreatedAtUtc = null,
    DateTimeOffset? UpdatedAtUtc = null,
    bool IsActiveInGui = false,
    string Subject = "",
    string Topic = "");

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

    Task<IReadOnlyList<WorkspaceListItem>> ListRecentSessionsAsync(int limit = 10, CancellationToken cancellationToken = default) =>
        ListWorkspacesAsync(directoryFilter: null, includeAll: true, cancellationToken: cancellationToken);

    Task<WorkspaceListItem?> GetCatalogEntryAsync(string sessionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<WorkspaceListItem?>(null);

    Task UpsertDraftSessionCatalogAsync(
        string sessionId,
        string? title,
        string? description,
        string storageDirectory,
        int articleCount,
        int questionCount,
        string? subject = null,
        string? topic = null,
        bool? forceDraftStatus = null,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    Task<Result<WorkspaceListItem>> RenameSessionAsync(
        string sessionId,
        string title,
        string? description = null,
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
