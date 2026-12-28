using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed record DiscoveredWebAppDto(
    string Path,
    string Name,
    int ReportCount,
    string? LatestCompletedAtUtc);

public sealed record SavedAnalysisFiles(
    string JsonPath,
    string MarkdownPath,
    SessionAnalysisReport Report,
    RecordAnalysisToScheduleResponse? ScheduleResult = null);

public interface IAnalysisReportStore
{
    Result<SessionAnalysisReport> ParseAndValidateReport(string rawReportJson, string sourceLabel = "analysis.json");
    Task<Result<IReadOnlyList<SessionAnalysisReport>>> LoadReportsAsync(string webAppOrReportPath, CancellationToken cancellationToken = default);
    Task<Result<SavedAnalysisFiles>> SaveReportToWebAppDirectoryAsync(string webAppDirectory, string rawReportJson, string? rawMarkdown = null, CancellationToken cancellationToken = default, string sourceLabel = "POST /api/analysis");
    Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> DiscoverWebAppsAsync(string directory, CancellationToken cancellationToken = default);
}
