using Meloberry.Application.Analytics;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed class WebAppAnalysisIngestor(IAnalysisReportStore reportStore) : IWebAppAnalysisIngestor
{
    public async Task<Result<CapturedAnalysisResult>> SaveReportToWebAppDirectoryAsync(
        string webAppDirectory,
        string rawReportJson,
        string? rawMarkdown = null,
        CancellationToken cancellationToken = default)
    {
        var res = await reportStore.SaveReportToWebAppDirectoryAsync(webAppDirectory, rawReportJson, rawMarkdown, cancellationToken);
        if (!res.IsSuccess) return res.Error!;
        var saved = res.Value;
        return new CapturedAnalysisResult(
            saved.JsonPath,
            saved.MarkdownPath,
            saved.Report.ToMarkdownReport(),
            saved.Report);
    }
}
