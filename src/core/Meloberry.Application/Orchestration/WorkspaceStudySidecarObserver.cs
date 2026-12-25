using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;

namespace Meloberry.Application.Orchestration;

public sealed record WorkspaceStudySummarySidecar(
    string SchemaVersion,
    string WorkspaceId,
    string UpdatedAtUtc,
    string LastStudiedAtUtc,
    string LastSessionMode,
    int TotalTrackedCards,
    int DueCount,
    int OverdueCount,
    int LeechCount,
    int CurrentStreakDays,
    int BestStreakDays,
    double RecentFirstTryAccuracyPercent,
    double RecentFinalAccuracyPercent,
    IReadOnlyList<string> TopWeakRefKeys,
    IReadOnlyList<string> TopWeakQuestionIds);

public sealed class WorkspaceStudySidecarObserver(
    IReviewScheduleStore scheduleStore,
    IWorkspaceRepository workspaceRepository,
    IBuildSignalWriter? signalWriter = null) : IStudySidecarObserver
{
    public const string StudySummaryRelativePath = ".meloberry/study-summary.json";

    public async Task OnAnalysisRecordedAsync(
        SessionAnalysisReport report,
        IReadOnlyCollection<string> affectedWorkspaceIds,
        CancellationToken cancellationToken = default)
    {
        if (affectedWorkspaceIds is not { Count: > 0 })
            return;

        var sessionMode = SessionModes.Normalize(report.SessionMode);
        var completedAt = string.IsNullOrWhiteSpace(report.CompletedAtUtc)
            ? DateTimeOffset.UtcNow.ToString("O")
            : report.CompletedAtUtc.Trim();

        foreach (var wsId in affectedWorkspaceIds)
        {
            if (string.IsNullOrWhiteSpace(wsId))
                continue;

            var storageDir = await ResolveWorkspaceDirectoryAsync(wsId, cancellationToken);
            if (string.IsNullOrWhiteSpace(storageDir) || !Directory.Exists(storageDir))
                continue;

            var dash = await scheduleStore.GetDashboardSnapshotAsync(
                workspaceIdFilter: wsId,
                windowDays: 30,
                asOfUtc: DateTimeOffset.UtcNow,
                cancellationToken: cancellationToken);

            var topWeakRefKeys = dash.WeakCards
                .Where(c => !string.IsNullOrWhiteSpace(c.RefKey) && (c.Lapses > 0 || c.IsLeech))
                .Select(c => c.RefKey!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();

            var topWeakQIds = dash.WeakCards
                .Where(c => c.Lapses > 0 || c.IsLeech)
                .Select(c => c.QuestionId)
                .Distinct(StringComparer.Ordinal)
                .Take(10)
                .ToList();

            var sidecar = new WorkspaceStudySummarySidecar(
                SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
                WorkspaceId: wsId,
                UpdatedAtUtc: DateTimeOffset.UtcNow.ToString("O"),
                LastStudiedAtUtc: completedAt,
                LastSessionMode: sessionMode,
                TotalTrackedCards: dash.Kpis.TotalTrackedCards,
                DueCount: dash.Kpis.DueTodayCount,
                OverdueCount: dash.Kpis.OverdueCount,
                LeechCount: dash.Kpis.ActiveLeechCount,
                CurrentStreakDays: dash.Kpis.CurrentStreakDays,
                BestStreakDays: dash.Kpis.BestStreakDays,
                RecentFirstTryAccuracyPercent: dash.Kpis.RecentFirstTryAccuracyPercent,
                RecentFinalAccuracyPercent: dash.Kpis.RecentFinalAccuracyPercent,
                TopWeakRefKeys: topWeakRefKeys,
                TopWeakQuestionIds: topWeakQIds);

            var sidecarPath = Path.Combine(storageDir, ".meloberry", "study-summary.json");
            var sidecarDir = Path.GetDirectoryName(sidecarPath);
            if (!string.IsNullOrWhiteSpace(sidecarDir))
                Directory.CreateDirectory(sidecarDir);

            var json = JsonSerializer.Serialize(sidecar, MeloberryJsonOptions.IndentedCamelCase);
            await File.WriteAllTextAsync(sidecarPath, json, cancellationToken);

            if (signalWriter is not null)
            {
                await signalWriter.WriteStudySessionCompletedSignalAsync(
                    new StudySessionSignalRequest(
                        WorkspacePath: storageDir,
                        WorkspaceId: wsId,
                        SessionMode: sessionMode,
                        GradedAccuracyPercent: report.Summary?.GradedAccuracyPercent ?? dash.Kpis.RecentFinalAccuracyPercent,
                        DueCount: dash.Kpis.DueTodayCount,
                        LeechCount: dash.Kpis.ActiveLeechCount,
                        WeakRefKeys: topWeakRefKeys.Count > 0 ? topWeakRefKeys : topWeakQIds,
                        Source: report.SourceOrigin),
                    cancellationToken);
            }
        }
    }

    private async Task<string?> ResolveWorkspaceDirectoryAsync(string workspaceId, CancellationToken ct)
    {
        var catalogEntry = await workspaceRepository.GetCatalogEntryAsync(workspaceId, ct);
        if (!string.IsNullOrWhiteSpace(catalogEntry?.StorageDirectory) && Directory.Exists(catalogEntry.StorageDirectory))
            return catalogEntry.StorageDirectory;

        var found = await workspaceRepository.FindSessionAsync(workspaceId, ct);
        return found?.StorageDirectory;
    }
}
