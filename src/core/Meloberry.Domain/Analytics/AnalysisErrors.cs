using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Analytics;

public static class AnalysisErrors
{
    public static Error WebAppOrReportNotFound(string path) => new("Analytics.TargetNotFound", $"WebApp directory or analysis report '{path}' was not found.", ErrorType.NotFound);
    public static Error NoReportsFound(string webAppDir) => new("Analytics.NoReportsFound", $"No completed session analysis reports (*.analysis.json) were found in '{webAppDir}'. Capture a live analysis run or place a downloaded .analysis.json in '{Path.Combine(webAppDir, "reports")}'.", ErrorType.NotFound);
    public static Error InvalidReportFormat(string path, string reason) => new("Analytics.InvalidReport", $"Invalid session analysis report '{path}': {reason}", ErrorType.Validation);
}
