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
        var idCheck = SessionIdValidator.Validate(session.Id);
        if (!idCheck.IsSuccess)
            throw new ArgumentException(idCheck.Error!.Description, nameof(session));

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
        var idCheck = SessionIdValidator.Validate(sessionId);
        if (!idCheck.IsSuccess)
            throw new ArgumentException(idCheck.Error!.Description, nameof(sessionId));

        if (!PathConfinement.TryResolveInside(storageOptions.SessionsDirectory, idCheck.Value, out var confinedDefaultDir))
            throw new ArgumentException($"Session ID '{sessionId}' resolves outside the sessions directory.", nameof(sessionId));

        var row = await catalogStore.GetRowAsync(idCheck.Value, cancellationToken);
        var candidateDir = row?.StorageDirectory ?? confinedDefaultDir;
        bool dirConfined = PathConfinement.TryResolveInsideAllowingAbsolute(
            storageOptions.SessionsDirectory,
            candidateDir,
            out var safeStorageDir);

        if (dirConfined)
            transactionManager.NotifyWorkspaceDeleting(safeStorageDir);

        await catalogStore.DeleteEntryAsync(idCheck.Value, cancellationToken);

        if (uploadVaultStore is not null)
            await uploadVaultStore.UnlinkSessionAsync(idCheck.Value, pruneOrphans: false, cancellationToken);

        var candidateDbPath = row?.DbPath ?? (dirConfined ? Path.Combine(safeStorageDir, $"{idCheck.Value}.db") : null);
        string safeDbPath = string.Empty;
        bool dbConfined = !string.IsNullOrWhiteSpace(candidateDbPath) &&
            PathConfinement.TryResolveInsideAllowingAbsolute(
                storageOptions.SessionsDirectory,
                candidateDbPath,
                out safeDbPath);
        if (dbConfined)
            SqlitePoolCleaner.ClearPoolForDatabase(safeDbPath);

        if (dirConfined)
        {
            SqlitePoolCleaner.ClearPoolsInDirectory(safeStorageDir);
            if (Directory.Exists(safeStorageDir))
                Directory.Delete(safeStorageDir, recursive: true);
        }

        if (dbConfined && File.Exists(safeDbPath))
        {
            try { File.Delete(safeDbPath); } catch { /* Best-effort cleanup of orphaned confined DB */ }
        }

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
        var idCheck = SessionIdValidator.Validate(sessionId);
        if (!idCheck.IsSuccess)
            return null;

        var row = await catalogStore.GetRowAsync(idCheck.Value, cancellationToken);
        string? defaultDir = PathConfinement.TryResolveInside(storageOptions.SessionsDirectory, idCheck.Value, out var confinedDir)
            ? confinedDir
            : null;
        var storageDir = row?.StorageDirectory ?? defaultDir;
        if (string.IsNullOrWhiteSpace(storageDir))
            return null;

        var dbPath = row?.DbPath ?? Path.Combine(storageDir, $"{idCheck.Value}.db");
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
        var idCheck = SessionIdValidator.Validate(sessionId);
        if (!idCheck.IsSuccess)
            return idCheck.Error!;
        sessionId = idCheck.Value;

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

        string? trimmedDescription = row.Description;
        if (hasDescription)
        {
            var descRes = SessionDescriptionValidator.ValidateOptional(description);
            if (!descRes.IsSuccess)
                return descRes.Error!;
            trimmedDescription = string.IsNullOrEmpty(descRes.Value) ? null : descRes.Value;
        }
        string? updatedSubject = null;
        string? updatedTopic = null;
        if (subject is not null || topic is not null)
        {
            if (subject is not null && topic is null)
            {
                var incomingSubCheck = TaxonomyNameValidator.ValidateRequired(subject, "Subject");
                if (!incomingSubCheck.IsSuccess)
                    return incomingSubCheck.Error!;

                if (!string.Equals(
                        TaxonomyNameValidator.NormalizeKey(incomingSubCheck.Value),
                        TaxonomyNameValidator.NormalizeKey(row.Subject ?? string.Empty),
                        StringComparison.Ordinal))
                {
                    return new Error(
                        "Taxonomy.TopicRequiredForSubjectChange",
                        "Changing '--subject' requires specifying '--topic' as well so topics are not silently cloned across subjects.",
                        ErrorType.Validation,
                        Hint: "Pass both '--subject <Subject>' and '--topic <Topic>' together.");
                }
            }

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
