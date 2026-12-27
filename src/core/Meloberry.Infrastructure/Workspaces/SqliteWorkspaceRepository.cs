using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Workspaces;

public sealed class SqliteWorkspaceRepository(
    WorkspaceSessionDbStore sessionDbStore,
    SqliteWorkspaceCatalogStore catalogStore,
    ChainTransactionManager transactionManager,
    MeloberryStorageOptions storageOptions,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IUploadVaultStore? uploadVaultStore = null,
    ITaxonomyRegistryStore? taxonomyRegistryStore = null) : IWorkspaceRepository
{
    public Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default) =>
        SaveSessionAsync(session, cancellationToken);

    public Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default) =>
        SaveSessionDocumentAsync(session, pendingSpecs: [], studioMeta: null, cancellationToken);

    public async Task SaveSessionDocumentAsync(
        StudySession session,
        IReadOnlyList<PendingSpecItem> pendingSpecs,
        SessionStudioMetadata? studioMeta = null,
        CancellationToken cancellationToken = default)
    {
        if (taxonomyRegistryStore is not null &&
            !string.IsNullOrWhiteSpace(session.Subject) &&
            !string.IsNullOrWhiteSpace(session.Topic))
        {
            var taxRes = await taxonomyRegistryStore.EnsureSubjectAndTopicAsync(session.Subject, session.Topic, cancellationToken);
            if (taxRes.IsSuccess)
                session.SetTaxonomy(taxRes.Value.SubjectName, taxRes.Value.TopicName);
        }

        transactionManager.NotifyWorkspaceMutating(session.WorkingDirectory);
        await sessionDbStore.SaveSessionDocumentAsync(session, pendingSpecs, studioMeta, cancellationToken);
        var dbPath = Path.Combine(session.WorkingDirectory, $"{session.Id}.db");
        await catalogStore.UpsertSessionAsync(session, dbPath, pendingSpecs.Count, cancellationToken);

        if (taxonomyRegistryStore is not null)
            await taxonomyRegistryStore.RefreshOrphanStatesAsync(cancellationToken);
    }

    public async Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        var storageDirectory = row?.StorageDirectory ?? Path.Combine(storageOptions.SessionsDirectory, sessionId);

        transactionManager.NotifyWorkspaceDeleting(storageDirectory);
        await catalogStore.DeleteEntryAsync(sessionId, cancellationToken);

        if (uploadVaultStore is not null)
            await uploadVaultStore.UnlinkSessionAsync(sessionId, pruneOrphans: false, cancellationToken);

        var dbPath = row?.DbPath ?? Path.Combine(storageDirectory, $"{sessionId}.db");
        SqlitePoolCleaner.ClearPoolForDatabase(dbPath);
        SqlitePoolCleaner.ClearPoolsInDirectory(storageDirectory);

        if (Directory.Exists(storageDirectory))
            Directory.Delete(storageDirectory, recursive: true);

        if (taxonomyRegistryStore is not null)
            await taxonomyRegistryStore.RefreshOrphanStatesAsync(cancellationToken);
    }

    public async Task<SessionLookupContext?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null || !File.Exists(row.DbPath))
            return null;

        var session = await sessionDbStore.LoadSessionAsync(row.DbPath, row.StorageDirectory, cancellationToken);
        return session is null ? null : new SessionLookupContext(session, row.StorageDirectory);
    }

    public async Task<SessionDocumentContext?> LoadSessionDocumentAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        var dbPath = row?.DbPath ?? Path.Combine(storageOptions.SessionsDirectory, sessionId, $"{sessionId}.db");
        var storageDir = row?.StorageDirectory ?? Path.Combine(storageOptions.SessionsDirectory, sessionId);
        if (!File.Exists(dbPath))
            return null;

        var loaded = await sessionDbStore.LoadSessionWithPendingAsync(dbPath, storageDir, cancellationToken);
        return loaded is null
            ? null
            : new SessionDocumentContext(loaded.Value.Session, loaded.Value.PendingSpecs, loaded.Value.StudioMeta, storageDir);
    }

    public async Task<SessionDocumentContext?> LoadSessionDocumentByDirectoryAsync(string storageDirectory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory))
            return null;

        var fullDir = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(storageDirectory));
        if (!Directory.Exists(fullDir))
            return null;

        var dirName = Path.GetFileName(fullDir);
        var directDb = Path.Combine(fullDir, $"{dirName}.db");
        if (File.Exists(directDb))
        {
            var loaded = await sessionDbStore.LoadSessionWithPendingAsync(directDb, fullDir, cancellationToken);
            if (loaded is not null)
                return new SessionDocumentContext(loaded.Value.Session, loaded.Value.PendingSpecs, loaded.Value.StudioMeta, fullDir);
        }

        var candidateDb = Directory.EnumerateFiles(fullDir, "Session_*.db", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (candidateDb is not null)
        {
            var loaded = await sessionDbStore.LoadSessionWithPendingAsync(candidateDb, fullDir, cancellationToken);
            if (loaded is not null)
                return new SessionDocumentContext(loaded.Value.Session, loaded.Value.PendingSpecs, loaded.Value.StudioMeta, fullDir);
        }

        return null;
    }

    public async Task<IReadOnlyList<PendingSpecItem>> GetPendingSpecsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null || !File.Exists(row.DbPath))
            return [];

        return await sessionDbStore.LoadPendingSpecsAsync(row.DbPath, cancellationToken);
    }

    public async Task<Result<SessionLookupContext>> FindSessionWithDiagnosticsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null)
            return SessionErrors.NotFound(sessionId);

        if (!File.Exists(row.DbPath))
        {
            var missingMessage = $"Session '{sessionId}' metadata database is missing at '{row.DbPath}'.";
            await catalogStore.MarkDamagedAsync(sessionId, missingMessage, cancellationToken);
            return new Error("Session.MetadataDamaged", missingMessage, ErrorType.Failure);
        }

        try
        {
            var session = await sessionDbStore.LoadSessionAsync(row.DbPath, row.StorageDirectory, cancellationToken);
            if (session is null)
            {
                var emptyMessage = $"Session '{sessionId}' metadata database is empty or missing WorkspaceMeta.";
                await catalogStore.MarkDamagedAsync(sessionId, emptyMessage, cancellationToken);
                return new Error("Session.MetadataDamaged", emptyMessage, ErrorType.Failure);
            }

            return new SessionLookupContext(session, row.StorageDirectory);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException or JsonException)
        {
            var damagedMessage = $"Session '{sessionId}' metadata is damaged or unreadable: {ex.Message}";
            await catalogStore.MarkDamagedAsync(sessionId, damagedMessage, cancellationToken);
            return new Error("Session.MetadataDamaged", damagedMessage, ErrorType.Failure);
        }
    }

    public async Task<IReadOnlyList<WorkspaceListItem>> ListWorkspacesAsync(
        string? directoryFilter = null,
        bool includeAll = false,
        CancellationToken cancellationToken = default)
    {
        var rows = await catalogStore.ListRowsAsync(limit: null, cancellationToken);
        var liveGuiSessionId = await catalogStore.GetLiveGuiActiveSessionIdAsync(cancellationToken);

        bool applyDirectoryFilter = !string.IsNullOrWhiteSpace(directoryFilter);
        string? normalizedFilter = applyDirectoryFilter
            ? workingDirectoryProvider.NormalizeDirectoryPath(directoryFilter!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : null;

        var items = new List<WorkspaceListItem>(rows.Count);
        foreach (var row in rows)
        {
            if (applyDirectoryFilter && normalizedFilter is not null)
            {
                var normStorage = Path.GetFullPath(row.StorageDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(normStorage, normalizedFilter, StringComparison.OrdinalIgnoreCase) &&
                    !normStorage.StartsWith(normalizedFilter + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            items.Add(SqliteWorkspaceCatalogStore.ToListItem(row, liveGuiSessionId));
        }

        return items;
    }

    public async Task<IReadOnlyList<WorkspaceListItem>> ListRecentSessionsAsync(
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var rows = await catalogStore.ListRowsAsync(Math.Max(1, limit), cancellationToken);
        var liveGuiSessionId = await catalogStore.GetLiveGuiActiveSessionIdAsync(cancellationToken);
        return rows.Select(r => SqliteWorkspaceCatalogStore.ToListItem(r, liveGuiSessionId)).ToList();
    }

    public async Task<WorkspaceListItem?> GetCatalogEntryAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null)
            return null;

        var liveGuiSessionId = await catalogStore.GetLiveGuiActiveSessionIdAsync(cancellationToken);
        return SqliteWorkspaceCatalogStore.ToListItem(row, liveGuiSessionId);
    }

    public async Task<Result<WorkspaceListItem>> UpdateSessionMetadataAsync(
        string sessionId,
        string? title = null,
        string? description = null,
        bool hasDescription = false,
        string? subject = null,
        string? topic = null,
        CancellationToken cancellationToken = default)
    {
        string? trimmedTitle = null;
        if (title is not null)
        {
            var titleRes = SessionTitleValidator.ValidateOptional(title, string.Empty);
            if (!titleRes.IsSuccess)
                return titleRes.Error!;
            trimmedTitle = titleRes.Value;
        }

        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null)
            return SessionErrors.NotFound(sessionId);

        if (!Directory.Exists(row.StorageDirectory))
        {
            var missingMsg = $"Session '{sessionId}' storage directory '{row.StorageDirectory}' is missing on disk.";
            await catalogStore.MarkDamagedAsync(sessionId, missingMsg, cancellationToken);
            return new Error("Session.StorageMissing", missingMsg, ErrorType.NotFound);
        }

        string? trimmedDescription = hasDescription
            ? (string.IsNullOrWhiteSpace(description) ? null : description.Trim())
            : row.Description;
        string? updatedSubject = null;
        string? updatedTopic = null;
        if (subject is not null || topic is not null)
        {
            var targetSubject = subject ?? row.Subject;
            var targetTopic = topic ?? row.Topic;
            var subRes = TaxonomyNameValidator.ValidateRequired(targetSubject, "Subject");
            if (!subRes.IsSuccess)
                return subRes.Error!;
            var topRes = TaxonomyNameValidator.ValidateRequired(targetTopic, "Topic");
            if (!topRes.IsSuccess)
                return topRes.Error!;

            updatedSubject = subRes.Value;
            updatedTopic = topRes.Value;
            if (taxonomyRegistryStore is not null)
            {
                var taxRes = await taxonomyRegistryStore.EnsureSubjectAndTopicAsync(updatedSubject, updatedTopic, cancellationToken);
                if (!taxRes.IsSuccess)
                    return taxRes.Error!;
                updatedSubject = taxRes.Value.SubjectName;
                updatedTopic = taxRes.Value.TopicName;
            }
        }

        string? dbLastWriteUtc = row.DbLastWriteUtc;

        if (File.Exists(row.DbPath))
        {
            try
            {
                transactionManager.NotifyWorkspaceMutating(row.StorageDirectory);
                await sessionDbStore.UpdateSessionMetadataAsync(
                    row.DbPath,
                    sessionId,
                    trimmedTitle,
                    trimmedDescription,
                    hasDescription,
                    updatedSubject,
                    updatedTopic,
                    cancellationToken);
                dbLastWriteUtc = File.GetLastWriteTimeUtc(row.DbPath).ToString("O");
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException)
            {
                var damagedMessage = $"Session '{sessionId}' metadata is damaged and could not be updated: {ex.Message}";
                await catalogStore.MarkDamagedAsync(sessionId, damagedMessage, cancellationToken);
                return new Error("Session.MetadataDamaged", damagedMessage, ErrorType.Failure);
            }
        }

        await catalogStore.UpdateTitleAndDescriptionAsync(
            sessionId,
            trimmedTitle,
            trimmedDescription,
            hasDescription,
            dbLastWriteUtc,
            subject: updatedSubject,
            topic: updatedTopic,
            cancellationToken: cancellationToken);

        if (taxonomyRegistryStore is not null && (updatedSubject is not null || updatedTopic is not null))
            await taxonomyRegistryStore.RefreshOrphanStatesAsync(cancellationToken);

        var updated = await GetCatalogEntryAsync(sessionId, cancellationToken);
        return updated is null ? SessionErrors.NotFound(sessionId) : updated;
    }

    public Task MarkSessionDamagedAsync(
        string sessionId,
        string errorMessage,
        CancellationToken cancellationToken = default) =>
        catalogStore.MarkDamagedAsync(sessionId, errorMessage, cancellationToken);

    public Task SetGuiActiveSessionHintAsync(
        string? sessionId,
        int processId,
        CancellationToken cancellationToken = default) =>
        catalogStore.SetGuiPresenceHintAsync(sessionId, processId, cancellationToken);

    public Task<GuiPresenceHint?> GetGuiActiveSessionHintAsync(CancellationToken cancellationToken = default) =>
        catalogStore.GetGuiPresenceHintAsync(cancellationToken);
}
