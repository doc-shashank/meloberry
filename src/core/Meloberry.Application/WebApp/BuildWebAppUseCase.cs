using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Layouts;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.WebApp;

public sealed record CompileWebAppCommand(
    string Address,
    string? OutputDirectory = null,
    bool Verbose = false,
    bool Quiet = false,
    bool IncludeAllThemes = true,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false,
    string? ThemeOverride = null,
    bool PublishEventBus = true,
    IReadOnlyDictionary<string, SlideOriginMetadata>? SlideOrigins = null,
    bool SingleFile = false,
    string SessionMode = "standard");

public sealed record CompileWebAppResponse(
    string TargetId,
    string OutputDirectory,
    string IndexHtmlPath,
    ApplyLintSummary Lint,
    LintReportResponse? LintReport = null,
    string? SignalPath = null,
    bool SingleFile = false,
    IReadOnlyList<string>? Warnings = null);

public sealed class CompileWebAppHandler(
    ILayoutRepository layoutRepository,
    LintHandler lintHandler,
    IWebAppGenerator webAppGenerator,
    IBuildSignalWriter? signalWriter = null,
    ISignalPolicy? signalPolicy = null,
    IWorkspaceEventBus? eventBus = null)
{
    public async Task<Result<CompileWebAppResponse>> HandleAsync(
        CompileWebAppCommand command,
        CancellationToken cancellationToken = default)
    {
        var resolved = await lintHandler.LintAndResolveWorkspaceAsync(
            command.Address, "BuildWeb.TargetNotFound", $"Target '{command.Address}' must be a valid Session ID.", cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;

        return await CompileResolvedCoreAsync(resolved.Value, command, forceIncludeLintReport: false, cancellationToken);
    }

    internal async Task<Result<CompileWebAppResponse>> CompileResolvedWorkspaceAsync(
        StudySession? session,
        string storageDirectory,
        CompileWebAppCommand command,
        bool includeLintReport = false,
        CancellationToken cancellationToken = default)
    {
        if (session is null)
            return new Error("BuildWeb.TargetNotFound", $"Target '{command.Address}' must be a valid Session ID.", ErrorType.NotFound);

        var report = await lintHandler.LintSessionInMemoryAsync(session, storageDirectory, cancellationToken);
        if (report.ErrorCount > 0)
            return LintHandler.FailLint(session.Id, report);

        return await CompileResolvedCoreAsync(
            new ResolvedWorkspaceLint(session, storageDirectory, report),
            command,
            includeLintReport,
            cancellationToken);
    }

    private const long SingleFileWarningThresholdBytes = 25L * 1024 * 1024;

    private async Task<Result<CompileWebAppResponse>> CompileResolvedCoreAsync(
        ResolvedWorkspaceLint ws,
        CompileWebAppCommand command,
        bool forceIncludeLintReport,
        CancellationToken cancellationToken)
    {
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        var wsId = ws.Session.Id;
        var webRes = await webAppGenerator.GenerateForSessionAsync(
            ws.Session, ws.StorageDirectory, layouts, command.OutputDirectory,
            includeAllThemes: true, command.ThemeOverride, cancellationToken, command.SlideOrigins,
            singleFile: command.SingleFile,
            sessionMode: command.SessionMode);

        if (!webRes.IsSuccess) return webRes.Error!;
        var webDir = Path.GetDirectoryName(webRes.Value) ?? webRes.Value;
        var lintSummary = new ApplyLintSummary(ws.Report.IsClean, ws.Report.ErrorCount, ws.Report.WarningCount);
        LintReportResponse? detailedLint = (command.Verbose || forceIncludeLintReport) ? ws.Report : null;

        List<string>? warnings = null;
        if (command.SingleFile && File.Exists(webRes.Value))
        {
            var sizeBytes = new FileInfo(webRes.Value).Length;
            if (sizeBytes > SingleFileWarningThresholdBytes)
            {
                double sizeMb = sizeBytes / (1024.0 * 1024.0);
                warnings = [$"Single-file HTML output is {sizeMb:F1} MB (exceeds 25 MB). Consider exporting as a standard WebApp folder bundle for smaller sharing size and faster browser loading."];
            }
        }

        var title = string.IsNullOrWhiteSpace(ws.Session.Name) ? ws.Session.Id : ws.Session.Name;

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

        return new CompileWebAppResponse(wsId, webDir, webRes.Value, lintSummary, detailedLint, signalPath, command.SingleFile, warnings);
    }
}
