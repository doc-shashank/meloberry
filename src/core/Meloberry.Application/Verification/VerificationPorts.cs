using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Verification;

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
