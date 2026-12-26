using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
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

    public async Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default)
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
        await sessionDbStore.SaveSessionAsync(session, cancellationToken);
        var dbPath = Path.Combine(session.WorkingDirectory, $"{session.Id}.db");
        await catalogStore.UpsertPublishedSessionAsync(session, dbPath, cancellationToken);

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

    public async Task<Result<SessionLookupContext>> FindSessionWithDiagnosticsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null)
            return SessionErrors.NotFound(sessionId);

        if (string.Equals(row.Status, "Draft", StringComparison.OrdinalIgnoreCase) && !File.Exists(row.DbPath))
        {
            return new Error(
                "Session.NotPublished",
                $"Session '{sessionId}' is currently a draft and has not been built yet.",
                ErrorType.Validation);
        }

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

    public async Task UpsertDraftSessionCatalogAsync(
        string sessionId,
        string? title,
        string? description,
        string storageDirectory,
        int articleCount,
        int questionCount,
        string? subject = null,
        string? topic = null,
        bool? forceDraftStatus = null,
        CancellationToken cancellationToken = default)
    {
        string? resolvedSubject = subject;
        string? resolvedTopic = topic;
        if (taxonomyRegistryStore is not null &&
            !string.IsNullOrWhiteSpace(subject) &&
            !string.IsNullOrWhiteSpace(topic))
        {
            var taxRes = await taxonomyRegistryStore.EnsureSubjectAndTopicAsync(subject, topic, cancellationToken);
            if (taxRes.IsSuccess)
            {
                resolvedSubject = taxRes.Value.SubjectName;
                resolvedTopic = taxRes.Value.TopicName;
            }
        }

        await catalogStore.UpsertDraftSessionAsync(
            sessionId,
            title,
            description,
            storageDirectory,
            articleCount,
            questionCount,
            subject: resolvedSubject,
            topic: resolvedTopic,
            forceDraftStatus: forceDraftStatus,
            cancellationToken: cancellationToken);

        if (taxonomyRegistryStore is not null)
            await taxonomyRegistryStore.RefreshOrphanStatesAsync(cancellationToken);
    }

    public async Task<Result<WorkspaceListItem>> RenameSessionAsync(
        string sessionId,
        string title,
        string? description = null,
        string? subject = null,
        string? topic = null,
        CancellationToken cancellationToken = default)
    {
        var titleRes = SessionTitleValidator.ValidateOptional(title, string.Empty);
        if (!titleRes.IsSuccess)
            return titleRes.Error!;

        var row = await catalogStore.GetRowAsync(sessionId, cancellationToken);
        if (row is null)
            return SessionErrors.NotFound(sessionId);

        if (!Directory.Exists(row.StorageDirectory))
        {
            var missingMsg = $"Session '{sessionId}' storage directory '{row.StorageDirectory}' is missing on disk.";
            await catalogStore.MarkDamagedAsync(sessionId, missingMsg, cancellationToken);
            return new Error("Session.StorageMissing", missingMsg, ErrorType.NotFound);
        }

        string trimmedTitle = titleRes.Value;
        string? trimmedDescription = description is null ? row.Description : (string.IsNullOrWhiteSpace(description) ? null : description.Trim());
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
                    updatedSubject,
                    updatedTopic,
                    cancellationToken);
                dbLastWriteUtc = File.GetLastWriteTimeUtc(row.DbPath).ToString("O");
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException)
            {
                var damagedMessage = $"Session '{sessionId}' metadata is damaged and could not be renamed: {ex.Message}";
                await catalogStore.MarkDamagedAsync(sessionId, damagedMessage, cancellationToken);
                return new Error("Session.MetadataDamaged", damagedMessage, ErrorType.Failure);
            }
        }

        await catalogStore.UpdateTitleAndDescriptionAsync(
            sessionId,
            trimmedTitle,
            trimmedDescription,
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
