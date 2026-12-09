using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed record DiscoveredWebAppDto(
    string Path,
    string Name,
    int ReportCount,
    string? LatestCompletedAtUtc);

public sealed record SavedAnalysisFiles(string JsonPath, string MarkdownPath, SessionAnalysisReport Report);

public sealed record WebAppVerificationReport(
    bool Passed,
    string WebDir,
    string Engine,
    int SlidesChecked,
    int ImagesChecked,
    IReadOnlyList<string> ConsoleErrors,
    IReadOnlyList<string> BrokenAssets,
    IReadOnlyList<string> OverflowIssues,
    IReadOnlyList<string> KatexErrors,
    string? ReportPath,
    IReadOnlyList<string>? OverlayScreenshots = null);

public interface IHeadlessWebAppVerifier
{
    Task<Result<WebAppVerificationReport>> VerifyAsync(
        string webDirectory,
        bool staticOnly = false,
        int timeoutSeconds = 30,
        CancellationToken cancellationToken = default);
}

public interface IAnalysisReportStore
{
    Task<Result<IReadOnlyList<SessionAnalysisReport>>> LoadReportsAsync(string webAppOrReportPath, CancellationToken cancellationToken = default);
    Task<Result<SavedAnalysisFiles>> SaveReportToWebAppDirectoryAsync(string webAppDirectory, string rawReportJson, string? rawMarkdown = null, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> DiscoverWebAppsAsync(string directory, CancellationToken cancellationToken = default);
}
