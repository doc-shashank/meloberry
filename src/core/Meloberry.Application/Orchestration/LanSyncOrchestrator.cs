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
    private sealed record DeckRequestPayload(string? Mode, int? Limit, string? WorkspaceId, bool? LeechesOnly);
    private sealed record ExamTargetRequestPayload(string? ExamName, DateTimeOffset? TargetDateUtc, int? DailyCap);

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
        foreach (var item in listRes.Value)
        {
            if (!string.Equals(item.Status, "Active", StringComparison.OrdinalIgnoreCase))
                continue;

            var found = await workspaceRepository.FindSessionAsync(item.Id, cancellationToken);
            var contentHash = ComputeSessionContentHash(item, found?.Session);

            sessions.Add(new LanCatalogSessionDto(
                SessionId: item.Id,
                Name: !string.IsNullOrWhiteSpace(found?.Session.Name)
                    ? found.Session.Name
                    : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Id),
                Description: found?.Session.Description ?? item.Description,
                Subject: found?.Session.Subject ?? item.Subject,
                Topic: found?.Session.Topic ?? item.Topic,
                ArticleCount: item.ArticleCount,
                QuestionCount: item.QuestionCount,
                UpdatedAtUtc: item.UpdatedAtUtc,
                ContentHashSha256: contentHash));
        }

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
            found.Session);

        var cacheDir = GetPackageCacheDirectory();
        Directory.CreateDirectory(cacheDir);

        var safeId = SanitizeFileNameSegment(trimmedId);
        var cachedPath = Path.Combine(cacheDir, $"{safeId}_{contentHash}.mbypkg");

        if (File.Exists(cachedPath))
        {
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

    public static (string Mode, int Limit, string? WorkspaceId, bool LeechesOnly) ParseDeckRequest(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return ("review", 30, null, false);

        var parsed = JsonSerializer.Deserialize<DeckRequestPayload>(rawJson, WebReadOptions);
        return (
            parsed?.Mode ?? "review",
            parsed?.Limit ?? 30,
            parsed?.WorkspaceId,
            parsed?.LeechesOnly ?? false);
    }

    private string GetPackageCacheDirectory() =>
        Path.Combine(storagePathProvider.AppDataDirectory, "lan_sync", "pkg_cache");

    private static string ComputeSessionContentHash(WorkspaceListItem item, StudySession? session)
    {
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

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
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
