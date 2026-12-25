using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record BuildWebAppCommand(
    string Address,
    string? OutputDirectory = null,
    bool Verify = false,
    bool Verbose = false,
    bool Quiet = false,
    bool StaticVerifyOnly = false,
    int VerifyTimeoutSeconds = 30,
    string? WorkspaceParentDirectory = null,
    bool IncludeAllThemes = true,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false,
    string? ThemeOverride = null,
    bool PublishEventBus = true,
    bool SingleFile = false);

public sealed record BuildWebAppResponse(
    string TargetId,
    string OutputDirectory,
    string IndexHtmlPath,
    ApplyLintSummary Lint,
    LintReportResponse? LintReport = null,
    WebAppVerificationReport? Verify = null,
    string? SignalPath = null,
    bool SingleFile = false,
    IReadOnlyList<string>? Warnings = null);

public sealed class BuildWebAppHandler(
    CompileWebAppHandler compileHandler,
    VerifyWebAppHandler? verifyHandler = null)
{
    public async Task<Result<BuildWebAppResponse>> HandleAsync(BuildWebAppCommand command, CancellationToken cancellationToken = default)
    {
        var compileRes = await compileHandler.HandleAsync(ToCompileCommand(command), cancellationToken);
        if (!compileRes.IsSuccess) return compileRes.Error!;

        return await FinalizeWithOptionalVerifyAsync(compileRes.Value, command, cancellationToken);
    }

    internal async Task<Result<BuildWebAppResponse>> BuildResolvedWorkspaceAsync(
        StudySession? session,
        string storageDirectory,
        BuildWebAppCommand command,
        bool includeLintReport = false,
        CancellationToken cancellationToken = default)
    {
        var compileRes = await compileHandler.CompileResolvedWorkspaceAsync(
            session,
            storageDirectory,
            ToCompileCommand(command),
            includeLintReport,
            cancellationToken);
        if (!compileRes.IsSuccess) return compileRes.Error!;

        return await FinalizeWithOptionalVerifyAsync(compileRes.Value, command, cancellationToken);
    }

    private async Task<Result<BuildWebAppResponse>> FinalizeWithOptionalVerifyAsync(
        CompileWebAppResponse compiled,
        BuildWebAppCommand command,
        CancellationToken cancellationToken)
    {
        WebAppVerificationReport? verifyReport = null;
        if (command.Verify || command.StaticVerifyOnly)
        {
            if (verifyHandler is null)
                return new Error("Verify.Unavailable", "Headless WebApp verifier is not configured.", ErrorType.Validation);

            var verifyTarget = compiled.SingleFile ? compiled.IndexHtmlPath : compiled.OutputDirectory;
            var verRes = await verifyHandler.HandleAsync(
                new VerifyWebAppCommand(verifyTarget, command.StaticVerifyOnly, command.VerifyTimeoutSeconds),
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

        return new BuildWebAppResponse(
            compiled.TargetId,
            compiled.OutputDirectory,
            compiled.IndexHtmlPath,
            compiled.Lint,
            compiled.LintReport,
            verifyReport,
            compiled.SignalPath,
            compiled.SingleFile,
            compiled.Warnings);
    }

    private static CompileWebAppCommand ToCompileCommand(BuildWebAppCommand command) =>
        new(
            Address: command.Address,
            OutputDirectory: command.OutputDirectory,
            Verbose: command.Verbose,
            Quiet: command.Quiet,
            IncludeAllThemes: command.IncludeAllThemes,
            EmitSignal: command.EmitSignal,
            SignalDirectory: command.SignalDirectory,
            Source: command.Source,
            SuppressSignal: command.SuppressSignal,
            ThemeOverride: command.ThemeOverride,
            PublishEventBus: command.PublishEventBus,
            SingleFile: command.SingleFile);
}
