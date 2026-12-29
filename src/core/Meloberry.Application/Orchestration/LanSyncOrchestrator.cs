using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;

namespace Meloberry.Application.Orchestration;

public sealed class LanSyncOrchestrator(
    ListWorkspacesHandler listWorkspacesHandler,
    IWorkspaceRepository workspaceRepository,
    ExportPackageHandler exportPackageHandler,
    GetAnalyticsDashboardHandler dashboardHandler,
    GetDueReviewQueueHandler dueQueueHandler,
    RecordAnalysisToScheduleHandler recordAnalysisHandler,
    ManageExamTargetsHandler examTargetsHandler,
    BuildReviewDeckWorkflow reviewDeckWorkflow,
    BuildCramDeckWorkflow cramDeckWorkflow,
    ILanSyncDeviceStore deviceStore,
    IStoragePathProvider storagePathProvider,
    IHostMetadataProvider hostMetadataProvider,
    TimeProvider timeProvider) : ILanSyncOrchestrator
{
    private sealed record TelemetryBatchPayload(IReadOnlyList<SessionAnalysisReport>? Reports);
    private sealed record ExamTargetRequestPayload(string? ExamName, DateTimeOffset? TargetDateUtc, int? DailyCap);
    private sealed record CachedSessionHashEntry(
        string StorageFingerprint,
        string Name,
        string? Description,
        string Subject,
        string Topic,
        string ContentHashSha256);

    private static readonly ConcurrentDictionary<string, CachedSessionHashEntry> SessionHashCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan RacyCleanGuardWindow = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions WebReadOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<Result<LanPingResponse>> GetPingAsync(CancellationToken cancellationToken = default)
    {
        var config = await deviceStore.GetConfigurationAsync(cancellationToken);
        var dueRes = await dueQueueHandler.HandleAsync(new GetDueReviewQueueQuery(Limit: 1), cancellationToken);
        int dueCount = dueRes.IsSuccess ? dueRes.Value.DueCount : 0;
        var version = hostMetadataProvider.GetMetadata().Version;
        long epoch = timeProvider.GetUtcNow().ToUnixTimeSeconds();

        return new LanPingResponse(config.ServerName, version, dueCount, epoch);
    }

    public async Task<Result<LanCatalogResponse>> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        var listRes = await listWorkspacesHandler.HandleAsync(new ListWorkspacesQuery(IncludeAll: true), cancellationToken);
        if (!listRes.IsSuccess)
            return listRes.Error!;

        var sessions = new List<LanCatalogSessionDto>();
        var activeSafeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        foreach (var item in listRes.Value)
        {
            if (!string.Equals(item.Status, "Active", StringComparison.OrdinalIgnoreCase))
                continue;

            activeSafeIds.Add(SanitizeFileNameSegment(item.Id));

            var snapshot = BuildStorageSnapshot(item.Id, item.StorageDirectory, item.UpdatedAtUtc, nowUtc);
            var cacheKey = $"{item.Id}\0{item.StorageDirectory}";

            if (snapshot.CanUseCache &&
                SessionHashCache.TryGetValue(cacheKey, out var cached) &&
                string.Equals(cached.StorageFingerprint, snapshot.Fingerprint, StringComparison.Ordinal))
            {
                sessions.Add(new LanCatalogSessionDto(
                    SessionId: item.Id,
                    Name: cached.Name,
                    Description: cached.Description,
                    Subject: cached.Subject,
                    Topic: cached.Topic,
                    ArticleCount: item.ArticleCount,
                    QuestionCount: item.QuestionCount,
                    UpdatedAtUtc: item.UpdatedAtUtc,
                    ContentHashSha256: cached.ContentHashSha256));
                continue;
            }

            var found = await workspaceRepository.FindSessionAsync(item.Id, cancellationToken);
            var resolvedStorageDir = !string.IsNullOrWhiteSpace(found?.StorageDirectory)
                ? found.StorageDirectory
                : item.StorageDirectory;
            var contentHash = ComputeSessionContentHash(item, found?.Session, resolvedStorageDir);

            var resolvedName = !string.IsNullOrWhiteSpace(found?.Session.Name)
                ? found.Session.Name
                : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Id);
            var resolvedDescription = found?.Session.Description ?? item.Description;
            var resolvedSubject = found?.Session.Subject ?? item.Subject;
            var resolvedTopic = found?.Session.Topic ?? item.Topic;

            if (snapshot.CanUseCache)
            {
                if (SessionHashCache.Count > 2048)
                    SessionHashCache.Clear();

                SessionHashCache[cacheKey] = new CachedSessionHashEntry(
                    snapshot.Fingerprint,
                    resolvedName,
                    resolvedDescription,
                    resolvedSubject,
                    resolvedTopic,
                    contentHash);
            }

            sessions.Add(new LanCatalogSessionDto(
                SessionId: item.Id,
                Name: resolvedName,
                Description: resolvedDescription,
                Subject: resolvedSubject,
                Topic: resolvedTopic,
                ArticleCount: item.ArticleCount,
                QuestionCount: item.QuestionCount,
                UpdatedAtUtc: item.UpdatedAtUtc,
                ContentHashSha256: contentHash));
        }

        PruneOrphanedPackageCacheEntries(GetPackageCacheDirectory(), activeSafeIds);

        return new LanCatalogResponse(sessions, timeProvider.GetUtcNow());
    }

    public async Task<Result<LanPackageStreamResult>> ExportSessionPackageAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return LanSyncErrors.InvalidInput("Session ID is required.");

        var trimmedId = sessionId.Trim();
        var found = await workspaceRepository.FindSessionAsync(trimmedId, cancellationToken);
        if (found is null)
            return SessionErrors.NotFound(trimmedId);

        var catalogEntry = await workspaceRepository.GetCatalogEntryAsync(trimmedId, cancellationToken);
        var contentHash = ComputeSessionContentHash(
            catalogEntry ?? new WorkspaceListItem(trimmedId, "session", "session", found.StorageDirectory, 0),
            found.Session,
            found.StorageDirectory);

        var cacheDir = GetPackageCacheDirectory();
        Directory.CreateDirectory(cacheDir);

        var safeId = SanitizeFileNameSegment(trimmedId);
        var cachedPath = Path.Combine(cacheDir, $"{safeId}_{contentHash}.mbypkg");

        if (File.Exists(cachedPath))
        {
            EvictStaleSessionCacheEntries(cacheDir, safeId, cachedPath);
            var info = new FileInfo(cachedPath);
            return new LanPackageStreamResult(cachedPath, $"{safeId}.mbypkg", $"\"{contentHash}\"", info.Length, DeleteAfterSend: false);
        }

        var tempPath = Path.Combine(cacheDir, $"{safeId}_{contentHash}.{Guid.NewGuid():N}.tmp.mbypkg");
        try
        {
            var exportRes = await exportPackageHandler.HandleAsync(
                new ExportPackageCommand(
                    Address: trimmedId,
                    OutputPath: tempPath,
                    TargetPlatform: "android",
                    IncludeLayout: false,
                    SkipInvalid: true),
                cancellationToken);

            if (!exportRes.IsSuccess)
                return exportRes.Error!;

            var actualPath = exportRes.Value.PackagePath;
            try
            {
                File.Move(actualPath, cachedPath, overwrite: true);
            }
            catch (IOException) when (File.Exists(cachedPath))
            {
                // Another concurrent export completed and populated the same content-hashed cache entry.
                TryDeleteFile(actualPath);
            }

            EvictStaleSessionCacheEntries(cacheDir, safeId, cachedPath);

            var finalInfo = new FileInfo(cachedPath);
            return new LanPackageStreamResult(cachedPath, $"{safeId}.mbypkg", $"\"{contentHash}\"", finalInfo.Length, DeleteAfterSend: false);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    public async Task<Result<string>> GetReviewDashboardJsonAsync(
        string? workspaceId,
        int? windowDays,
        CancellationToken cancellationToken = default)
    {
        var dashRes = await dashboardHandler.HandleAsync(
            new GetAnalyticsDashboardQuery(
                WorkspaceId: string.IsNullOrWhiteSpace(workspaceId) ? null : workspaceId.Trim(),
                WindowDays: windowDays ?? 30),
            cancellationToken);
        if (!dashRes.IsSuccess)
            return dashRes.Error!;

        return JsonSerializer.Serialize(dashRes.Value, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
    }

    public async Task<Result<LanPackageStreamResult>> BuildAndExportReviewDeckAsync(
        string mode,
        int limit,
        string? workspaceId,
        bool leechesOnly,
        CancellationToken cancellationToken = default)
    {
        var normalizedMode = (mode ?? SessionModes.Review).Trim().ToLowerInvariant();
        if (normalizedMode is not ("review" or "cram"))
            return LanSyncErrors.InvalidInput($"Unsupported deck mode '{mode}'. Use 'review' or 'cram'.");

        int clampedLimit = Math.Clamp(limit <= 0 ? 30 : limit, 1, 500);
        var wsFilter = string.IsNullOrWhiteSpace(workspaceId) ? null : workspaceId.Trim();

        var decksDir = Path.Combine(GetPackageCacheDirectory(), "decks");
        Directory.CreateDirectory(decksDir);
        var tempPath = Path.Combine(decksDir, $"{normalizedMode}_{Guid.NewGuid():N}.mbypkg");

        try
        {
            Result<ExportReviewDeckResponse> exportRes = normalizedMode == "cram"
                ? await cramDeckWorkflow.ExportPackageAsync(
                    new ExportCramDeckCommand(
                        TargetPlatform: "android",
                        OutputPath: tempPath,
                        Limit: clampedLimit,
                        WorkspaceId: wsFilter,
                        LeechesOnly: leechesOnly),
                    cancellationToken)
                : await reviewDeckWorkflow.ExportPackageAsync(
                    new ExportReviewDeckCommand(
                        TargetPlatform: "android",
                        OutputPath: tempPath,
                        Limit: clampedLimit,
                        WorkspaceId: wsFilter),
                    cancellationToken);

            if (!exportRes.IsSuccess)
                return exportRes.Error!;

            var pkgPath = exportRes.Value.PackagePath;
            var fileBytes = await File.ReadAllBytesAsync(pkgPath, cancellationToken);
            var etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(fileBytes))}\"";
            var fileName = $"{normalizedMode}_{timeProvider.GetUtcNow():yyyyMMdd}.mbypkg";

            return new LanPackageStreamResult(pkgPath, fileName, etag, fileBytes.LongLength, DeleteAfterSend: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public async Task<Result<LanTelemetryBatchResponse>> IngestTelemetryBatchJsonAsync(
        string rawRequestBodyJson,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawRequestBodyJson))
            return LanSyncErrors.InvalidInput("Telemetry request body is empty.");

        TelemetryBatchPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<TelemetryBatchPayload>(rawRequestBodyJson, WebReadOptions);
        }
        catch (JsonException ex)
        {
            return LanSyncErrors.InvalidInput($"Malformed telemetry JSON: {ex.Message}");
        }

        if (payload?.Reports is null)
            return LanSyncErrors.InvalidInput("Telemetry payload must include a 'reports' array.");

        var results = new List<LanTelemetryItemResult>(payload.Reports.Count);
        int ingested = 0;
        int alreadyIngested = 0;

        foreach (var report in payload.Reports)
        {
            if (report is null)
            {
                results.Add(new LanTelemetryItemResult(string.Empty, string.Empty, false, 0, 0, 0, false, "Null report entry."));
                continue;
            }

            var res = await recordAnalysisHandler.HandleAsync(new RecordAnalysisToScheduleCommand(report), cancellationToken);
            if (!res.IsSuccess)
            {
                results.Add(new LanTelemetryItemResult(
                    report.WorkspaceId ?? string.Empty,
                    report.CompletedAtUtc ?? string.Empty,
                    AlreadyIngested: false,
                    CardsUpdated: 0,
                    SlidesSkipped: 0,
                    ReconciledRefKeys: 0,
                    ScheduleModified: false,
                    Error: res.Error!.Description));
                continue;
            }

            var r = res.Value;
            if (r.AlreadyIngested)
                alreadyIngested++;
            else
                ingested++;

            results.Add(new LanTelemetryItemResult(
                r.ReportWorkspaceId,
                r.CompletedAtUtc,
                r.AlreadyIngested,
                r.CardsUpdated,
                r.SlidesSkipped,
                r.ReconciledRefKeys,
                r.ScheduleModified));
        }

        var dueRes = await dueQueueHandler.HandleAsync(new GetDueReviewQueueQuery(Limit: 1), cancellationToken);
        return new LanTelemetryBatchResponse(
            Results: results,
            TotalIngested: ingested,
            TotalAlreadyIngested: alreadyIngested,
            DueCount: dueRes.IsSuccess ? dueRes.Value.DueCount : 0,
            TotalTrackedCards: dueRes.IsSuccess ? dueRes.Value.TotalTrackedCards : 0);
    }

    public async Task<Result<string>> UpsertExamTargetJsonAsync(
        string workspaceId,
        string rawRequestBodyJson,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return LanSyncErrors.InvalidInput("Workspace ID is required.");
        if (string.IsNullOrWhiteSpace(rawRequestBodyJson))
            return LanSyncErrors.InvalidInput("Exam target payload is empty.");

        ExamTargetRequestPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ExamTargetRequestPayload>(rawRequestBodyJson, WebReadOptions);
        }
        catch (JsonException ex)
        {
            return LanSyncErrors.InvalidInput($"Malformed exam target JSON: {ex.Message}");
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.ExamName) || payload.TargetDateUtc is null)
            return LanSyncErrors.InvalidInput("Exam target requires 'examName' and 'targetDateUtc'.");

        var res = await examTargetsHandler.SetAsync(
            new SetExamTargetCommand(
                workspaceId.Trim(),
                payload.ExamName,
                payload.TargetDateUtc.Value,
                payload.DailyCap ?? 40),
            cancellationToken);

        if (!res.IsSuccess)
            return res.Error!;

        return JsonSerializer.Serialize(res.Value, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
    }

    public async Task<Result<LanExamTargetDeleteResponse>> DeleteExamTargetAsync(
        string workspaceId,
        CancellationToken cancellationToken = default)
    {
        var res = await examTargetsHandler.DeleteAsync(new DeleteExamTargetCommand(workspaceId), cancellationToken);
        if (!res.IsSuccess)
            return res.Error!;

        return new LanExamTargetDeleteResponse(workspaceId.Trim(), res.Value);
    }

    private string GetPackageCacheDirectory() =>
        Path.Combine(storagePathProvider.AppDataDirectory, "lan_sync", "pkg_cache");

    private readonly record struct StorageSnapshot(string Fingerprint, bool CanUseCache);

    private static StorageSnapshot BuildStorageSnapshot(
        string sessionId,
        string? storageDirectory,
        DateTimeOffset? catalogUpdatedAtUtc,
        DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory) || !Directory.Exists(storageDirectory))
            return new StorageSnapshot(string.Empty, CanUseCache: false);

        var sb = new StringBuilder();
        sb.Append(catalogUpdatedAtUtc?.UtcTicks ?? 0).Append('|');

        bool canUseCache = true;
        var dbPath = Path.Combine(storageDirectory, $"{sessionId}.db");
        AppendFileStamp(sb, "db", dbPath, nowUtc, ref canUseCache);
        AppendFileStamp(sb, "wal", dbPath + "-wal", nowUtc, ref canUseCache);

        foreach (var (relativePath, fullPath) in EnumerateConfinedAssetFiles(storageDirectory))
        {
            AppendFileStamp(sb, relativePath, fullPath, nowUtc, ref canUseCache);
        }

        return new StorageSnapshot(sb.ToString(), canUseCache);
    }

    private static void AppendFileStamp(
        StringBuilder sb,
        string label,
        string fullPath,
        DateTime nowUtc,
        ref bool canUseCache)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                sb.Append(label).Append(":missing;");
                return;
            }

            var lastWriteUtc = info.LastWriteTimeUtc;
            if ((nowUtc - lastWriteUtc).Duration() < RacyCleanGuardWindow)
                canUseCache = false;

            sb.Append(label)
                .Append(':')
                .Append(info.Length)
                .Append(':')
                .Append(lastWriteUtc.Ticks)
                .Append(';');
        }
        catch
        {
            canUseCache = false;
        }
    }

    private static string ComputeSessionContentHash(
        WorkspaceListItem item,
        StudySession? session,
        string? storageDirectory)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        string material;
        if (session is not null)
        {
            var irJson = WorkspaceIrProjector.ProjectSessionToIrJson(session);
            material = $"{session.Id}\n{session.Name}\n{session.Description}\n{session.Subject}\n{session.Topic}\n{irJson}";
        }
        else
        {
            material = $"{item.Id}\n{item.Title}\n{item.Description}\n{item.Subject}\n{item.Topic}\n{item.ArticleCount}\n{item.QuestionCount}\n{item.UpdatedAtUtc:O}";
        }

        AppendUtf8(hash, material);

        if (!string.IsNullOrWhiteSpace(storageDirectory) && Directory.Exists(storageDirectory))
        {
            byte[] buffer = new byte[16 * 1024];
            foreach (var (relativePath, fullPath) in EnumerateConfinedAssetFiles(storageDirectory))
            {
                try
                {
                    using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    AppendUtf8(hash, $"\nasset:{relativePath}:{stream.Length}:");
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                    }
                }
                catch
                {
                    // Skip transiently inaccessible files without failing catalog enumeration.
                }
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static List<(string RelativePath, string FullPath)> EnumerateConfinedAssetFiles(string storageDirectory)
    {
        var results = new List<(string RelativePath, string FullPath)>();
        var fullRoot = Path.GetFullPath(storageDirectory);
        var rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        try
        {
            foreach (var fullPath in Directory.EnumerateFiles(fullRoot, "*", options))
            {
                var normalizedFull = Path.GetFullPath(fullPath);
                if (!normalizedFull.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var fileName = Path.GetFileName(normalizedFull);
                if (IsExcludedStorageFile(fileName))
                    continue;

                var relative = Path.GetRelativePath(fullRoot, normalizedFull).Replace('\\', '/');
                results.Add((relative, normalizedFull));
            }
        }
        catch
        {
            // Directory removed or inaccessible concurrently.
        }

        results.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        return results;
    }

    private static bool IsExcludedStorageFile(string fileName) =>
        fileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase);

    private static void AppendUtf8(IncrementalHash hash, string text) =>
        hash.AppendData(Encoding.UTF8.GetBytes(text));

    private static void EvictStaleSessionCacheEntries(string cacheDir, string safeId, string currentCachedPath)
    {
        if (!Directory.Exists(cacheDir))
            return;

        try
        {
            var normalizedCurrent = Path.GetFullPath(currentCachedPath);
            foreach (var file in Directory.EnumerateFiles(cacheDir, "*.mbypkg", SearchOption.TopDirectoryOnly))
            {
                if (!TryExtractCacheSessionPrefix(Path.GetFileName(file), out var prefix))
                    continue;

                if (!string.Equals(prefix, safeId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.Equals(Path.GetFullPath(file), normalizedCurrent, StringComparison.OrdinalIgnoreCase))
                    TryDeleteFile(file);
            }
        }
        catch
        {
            // Best-effort cache eviction.
        }
    }

    private static void PruneOrphanedPackageCacheEntries(string cacheDir, HashSet<string> activeSafeIds)
    {
        if (!Directory.Exists(cacheDir))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(cacheDir, "*.mbypkg", SearchOption.TopDirectoryOnly))
            {
                if (!TryExtractCacheSessionPrefix(Path.GetFileName(file), out var prefix))
                    continue;

                if (!activeSafeIds.Contains(prefix))
                    TryDeleteFile(file);
            }
        }
        catch
        {
            // Best-effort orphan cleanup.
        }
    }

    private static bool TryExtractCacheSessionPrefix(string fileName, out string safeSessionPrefix)
    {
        safeSessionPrefix = string.Empty;
        const string suffix = ".mbypkg";
        const int hashHexLength = 64;

        if (!fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return false;

        var stem = fileName.AsSpan(0, fileName.Length - suffix.Length);
        if (stem.Length <= hashHexLength + 1)
            return false;

        int sepIndex = stem.Length - hashHexLength - 1;
        if (stem[sepIndex] != '_')
            return false;

        var hexPart = stem[(sepIndex + 1)..];
        for (int i = 0; i < hexPart.Length; i++)
        {
            if (!Uri.IsHexDigit(hexPart[i]))
                return false;
        }

        safeSessionPrefix = stem[..sepIndex].ToString();
        return safeSessionPrefix.Length > 0;
    }

    private static string SanitizeFileNameSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        }
        var sanitized = sb.ToString();
        return string.IsNullOrWhiteSpace(sanitized) ? "session" : sanitized;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of transient package export files.
        }
    }
}
