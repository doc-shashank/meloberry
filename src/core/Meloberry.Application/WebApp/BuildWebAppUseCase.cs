using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.WebApp;

public sealed record BuildWebAppCommand(
    string Address,
    string? OutputDirectory = null,
    bool Verify = false,
    bool Verbose = false,
    bool Quiet = false,
    bool StaticVerifyOnly = false,
    int VerifyTimeoutSeconds = 30,
    string? WorkspaceParentDirectory = null,
    bool IncludeAllThemes = false,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false,
    string? ThemeOverride = null,
    bool PublishEventBus = true);
public sealed record BuildWebAppResponse(string TargetId, string OutputDirectory, string IndexHtmlPath, ApplyLintSummary Lint, LintReportResponse? LintReport = null, WebAppVerificationReport? Verify = null, string? SignalPath = null);

public sealed class BuildWebAppHandler(
    ILayoutRepository layoutRepository,
    LintHandler lintHandler,
    IWebAppGenerator webAppGenerator,
    VerifyWebAppHandler? verifyHandler = null,
    IWorkspaceRepository? workspaceRepository = null,
    IBuildSignalWriter? signalWriter = null,
    ISignalPolicy? signalPolicy = null,
    IWorkspaceEventBus? eventBus = null)
{
    public async Task<Result<BuildWebAppResponse>> HandleAsync(BuildWebAppCommand command, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(command.WorkspaceParentDirectory) && workspaceRepository is not null)
            await workspaceRepository.ListWorkspacesAsync(command.WorkspaceParentDirectory, includeAll: false, cancellationToken);

        var resolved = await lintHandler.LintAndResolveWorkspaceAsync(
            command.Address, "BuildWeb.TargetNotFound", $"Target '{command.Address}' must be a valid Session or Quiz ID.", cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;

        return await BuildResolvedCoreAsync(resolved.Value, command, forceIncludeLintReport: false, cancellationToken);
    }

    internal async Task<Result<BuildWebAppResponse>> BuildResolvedWorkspaceAsync(
        StudySession? session,
        Quiz? quiz,
        string storageDirectory,
        BuildWebAppCommand command,
        bool includeLintReport = false,
        CancellationToken cancellationToken = default)
    {
        if (session is null && quiz is null)
            return new Error("BuildWeb.TargetNotFound", $"Target '{command.Address}' must be a valid Session or Quiz ID.", ErrorType.NotFound);

        var report = session is not null
            ? await lintHandler.LintSessionInMemoryAsync(session, storageDirectory, cancellationToken)
            : await lintHandler.LintQuizInMemoryAsync(quiz!, storageDirectory, cancellationToken);
        var wsId = session?.Id ?? quiz!.Id;
        if (report.ErrorCount > 0)
            return LintHandler.FailLint(wsId, report);

        return await BuildResolvedCoreAsync(new ResolvedWorkspaceLint(session, quiz, storageDirectory, report), command, includeLintReport, cancellationToken);
    }

    private async Task<Result<BuildWebAppResponse>> BuildResolvedCoreAsync(
        ResolvedWorkspaceLint ws,
        BuildWebAppCommand command,
        bool forceIncludeLintReport,
        CancellationToken cancellationToken)
    {
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        var wsId = ws.Session?.Id ?? ws.Quiz!.Id;
        var webRes = ws.Session is not null
            ? await webAppGenerator.GenerateForSessionAsync(ws.Session, ws.StorageDirectory, layouts, command.OutputDirectory, command.IncludeAllThemes, command.ThemeOverride, cancellationToken)
            : await webAppGenerator.GenerateForQuizAsync(ws.Quiz!, ws.StorageDirectory, layouts, command.OutputDirectory, command.IncludeAllThemes, command.ThemeOverride, cancellationToken);

        if (!webRes.IsSuccess) return webRes.Error!;
        var webDir = Path.GetDirectoryName(webRes.Value) ?? webRes.Value;
        var lintSummary = new ApplyLintSummary(ws.Report.IsClean, ws.Report.ErrorCount, ws.Report.WarningCount);
        LintReportResponse? detailedLint = (command.Verbose || forceIncludeLintReport) ? ws.Report : null;

        WebAppVerificationReport? verifyReport = null;
        if (command.Verify || command.StaticVerifyOnly)
        {
            if (verifyHandler is null)
                return new Error("Verify.Unavailable", "Headless WebApp verifier is not configured.", ErrorType.Validation);

            var verRes = await verifyHandler.HandleAsync(
                new VerifyWebAppCommand(webDir, command.StaticVerifyOnly, command.VerifyTimeoutSeconds),
                cancellationToken);
            if (!verRes.IsSuccess) return verRes.Error!;

            verifyReport = verRes.Value;
            if (!verifyReport.Passed)
            {
                return new Error(
                    "Verify.Failed",
                    $"WebApp runtime verification failed: {verifyReport.BrokenAssets.Count} broken asset(s), {verifyReport.ConsoleErrors.Count} console error(s), {verifyReport.OverflowIssues.Count} overflow issue(s), {verifyReport.KatexErrors.Count} KaTeX error(s).",
                    ErrorType.Validation,
                    Hint: string.IsNullOrWhiteSpace(verifyReport.ReportPath) ? null : $"Inspect verification details at '{verifyReport.ReportPath}'.",
                    Data: verifyReport);
            }
        }

        var title = ws.Session is not null
            ? (string.IsNullOrWhiteSpace(ws.Session.Name) ? ws.Session.Id : ws.Session.Name)
            : (string.IsNullOrWhiteSpace(ws.Quiz!.Name) ? ws.Quiz.Id : ws.Quiz.Name);

        string? signalPath = null;
        bool shouldEmitSignal = !command.SuppressSignal && (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || signalPolicy?.IsAutoSignalEnabled == true);
        if (shouldEmitSignal && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteWebAppBuiltSignalAsync(
                new BuildSignalRequest(wsId, ws.StorageDirectory, webDir, title, command.SignalDirectory ?? signalPolicy?.DefaultSignalDirectory, command.Source),
                cancellationToken);
        }

        if (command.PublishEventBus)
            eventBus?.PublishWebAppBuilt(new WebAppBuiltEvent(wsId, ws.StorageDirectory, webDir, title, signalPath, command.Source));

        return new BuildWebAppResponse(wsId, webDir, webRes.Value, lintSummary, detailedLint, verifyReport, signalPath);
    }
}
