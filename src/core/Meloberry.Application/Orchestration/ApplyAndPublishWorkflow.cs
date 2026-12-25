using System.Text.Json.Serialization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Packaging;
using Meloberry.Application.Verification;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ApplySpecCommand(
    string? JsonFilePath,
    string? InlineJson = null,
    string? WorkingDirectory = null,
    bool DryRun = false,
    string? BuildOutDir = null,
    string? ExportSpec = null,
    bool Quiet = false,
    bool Verbose = false,
    bool VerifyWeb = false,
    bool StaticVerifyOnly = false,
    int VerifyTimeoutSeconds = 30,
    bool Ephemeral = false,
    string? AssetBaseDirectoryOverride = null,
    bool IncludeAllThemes = false,
    bool SyncDraft = false,
    DeclarativeApplySpec? PreParsedSpec = null,
    string? ExistingSessionId = null,
    bool DeferPostPersistLint = false,
    bool SingleFile = false);

public sealed record ApplySpecResponse(
    string TargetId,
    string EntityKind,
    string StorageDirectory,
    bool CreatedWorkspace,
    bool DryRun,
    IReadOnlyList<AppliedComponentSummary>? Components = null,
    IReadOnlyList<string>? AddedBlockIds = null,
    IReadOnlyList<string>? AddedQuestionIds = null,
    ApplyLintSummary? Lint = null,
    string? WebOutputPath = null,
    string? PackagePath = null,
    WebAppVerificationReport? Verify = null,
    [property: JsonIgnore] StudySession? InMemorySession = null,
    IReadOnlyList<DiagnosticWarning>? Warnings = null);

public sealed class ApplySpecHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceRepository repository,
    WorkspaceApplyHandler workspaceApplyHandler,
    BuildWebAppHandler buildWebHandler,
    ExportPackageHandler exportHandler,
    SyncDraftFromSourceHandler syncDraftHandler)
{
    public async Task<Result<ApplySpecResponse>> HandleAsync(ApplySpecCommand command, CancellationToken cancellationToken = default)
    {
        if ((command.VerifyWeb || command.StaticVerifyOnly) && string.IsNullOrWhiteSpace(command.BuildOutDir))
            return new Error("Cli.InvalidArgs", "Options '--verify' and '--static-only' require '--build <webDir>'.", ErrorType.Validation);

        if (command.IncludeAllThemes && string.IsNullOrWhiteSpace(command.BuildOutDir))
        {
            return new Error("Cli.InvalidArgs", "Option '--all-themes' requires '--build <webDir>'.", ErrorType.Validation);
        }

        var cwd = workingDirectoryProvider.GetCurrentDirectory();
        bool deferLintToBuildOrExport = !command.DryRun &&
            (command.DeferPostPersistLint || !string.IsNullOrWhiteSpace(command.BuildOutDir) || !string.IsNullOrWhiteSpace(command.ExportSpec));

        string? ephemeralRoot = command.Ephemeral && !command.DryRun
            ? Path.Combine(Path.GetTempPath(), $"mby_ephemeral_{Guid.NewGuid():N}")
            : null;
        var effectiveWorkingDir = ephemeralRoot ?? command.WorkingDirectory;

        var applyRes = await workspaceApplyHandler.HandleAsync(
            new ApplyWorkspaceSpecCommand(
                JsonFilePath: command.JsonFilePath,
                InlineJson: command.InlineJson,
                WorkingDirectory: effectiveWorkingDir,
                DryRun: command.DryRun,
                DeferPostPersistLint: deferLintToBuildOrExport,
                Quiet: command.Quiet,
                Verbose: command.Verbose,
                AssetBaseDirectoryOverride: command.AssetBaseDirectoryOverride,
                PreParsedSpec: command.PreParsedSpec,
                ExistingSessionId: command.ExistingSessionId),
            cancellationToken);

        if (!applyRes.IsSuccess || command.DryRun)
        {
            if (ephemeralRoot is not null) TemporaryWorkspaceCleanup.TryDeleteDirectory(ephemeralRoot);
            return applyRes.IsSuccess ? ToResponse(applyRes.Value) : applyRes.Error!;
        }

        var res = applyRes.Value;
        try
        {
            string? webOut = null;
            string? pkgOut = null;
            ApplyLintSummary? lintSummary = res.Lint;
            LintReportResponse? cachedLintReport = null;
            WebAppVerificationReport? verifyReport = null;
            var warningList = new List<DiagnosticWarning>();
            var seenWarnings = new HashSet<string>(StringComparer.Ordinal);
            void AddWarning(DiagnosticWarning w)
            {
                var key = $"{w.Code}|{w.TargetId}|{w.ComponentId}|{w.SpecId}|{w.Message}";
                if (seenWarnings.Add(key))
                    warningList.Add(w);
            }

            var ownerWorkspaceId = res.InMemorySession?.Id ?? res.TargetId;

            if (!string.IsNullOrWhiteSpace(command.BuildOutDir))
            {
                var buildCmd = new BuildWebAppCommand(
                    ownerWorkspaceId,
                    command.BuildOutDir,
                    command.VerifyWeb,
                    command.Verbose,
                    command.Quiet,
                    command.StaticVerifyOnly,
                    command.VerifyTimeoutSeconds,
                    IncludeAllThemes: command.IncludeAllThemes,
                    SingleFile: command.SingleFile);
                var buildRes = res.InMemorySession is not null
                    ? await buildWebHandler.BuildResolvedWorkspaceAsync(
                        res.InMemorySession,
                        res.StorageDirectory,
                        buildCmd,
                        includeLintReport: true,
                        cancellationToken)
                    : await buildWebHandler.HandleAsync(buildCmd, cancellationToken);
                if (!buildRes.IsSuccess) return buildRes.Error!;
                webOut = buildRes.Value.IndexHtmlPath;
                lintSummary = buildRes.Value.Lint;
                cachedLintReport = buildRes.Value.LintReport;
                verifyReport = buildRes.Value.Verify;
                if (buildRes.Value.Warnings is { Count: > 0 })
                {
                    foreach (var w in buildRes.Value.Warnings)
                        AddWarning(new DiagnosticWarning("Build.Warning", w));
                }
                if (cachedLintReport?.Issues is { Count: > 0 })
                {
                    foreach (var li in cachedLintReport.Issues)
                    {
                        if (string.Equals(li.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                            AddWarning(new DiagnosticWarning(li.Code, li.Message, "Warning", TargetId: li.TargetId));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(command.ExportSpec))
            {
                var colonIdx = command.ExportSpec.IndexOf(':');
                var platform = colonIdx >= 0 ? command.ExportSpec[..colonIdx] : command.ExportSpec;
                var outPath = colonIdx >= 0 && colonIdx + 1 < command.ExportSpec.Length ? command.ExportSpec[(colonIdx + 1)..] : null;
                var expCmd = new ExportPackageCommand(ownerWorkspaceId, outPath, platform);
                var expRes = res.InMemorySession is not null
                    ? await exportHandler.ExportResolvedWorkspaceAsync(
                        res.InMemorySession,
                        res.StorageDirectory,
                        expCmd,
                        cachedLintReport,
                        cancellationToken)
                    : await exportHandler.HandleAsync(expCmd, cancellationToken);
                if (!expRes.IsSuccess) return expRes.Error!;
                pkgOut = expRes.Value.PackagePath;
                lintSummary = new ApplyLintSummary(expRes.Value.LintReport.IsClean, expRes.Value.LintReport.ErrorCount, expRes.Value.LintReport.WarningCount);
                if (expRes.Value.LintReport.Issues is { Count: > 0 })
                {
                    foreach (var li in expRes.Value.LintReport.Issues)
                    {
                        if (string.Equals(li.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                            AddWarning(new DiagnosticWarning(li.Code, li.Message, "Warning", TargetId: li.TargetId));
                    }
                }
            }

            if (command.SyncDraft && !command.DryRun)
            {
                var syncWsDir = !string.IsNullOrWhiteSpace(command.WorkingDirectory)
                    ? workingDirectoryProvider.NormalizeDirectoryPath(command.WorkingDirectory)
                    : cwd;
                if (workingDirectoryProvider.DirectoryExists(syncWsDir))
                {
                    var syncTarget = !command.Ephemeral && !string.IsNullOrWhiteSpace(ownerWorkspaceId)
                        ? ownerWorkspaceId
                        : (command.JsonFilePath ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(syncTarget))
                    {
                        var syncRes = await syncDraftHandler.HandleAsync(
                            new SyncDraftFromSourceCommand(
                                Target: syncTarget,
                                WorkspacePath: syncWsDir),
                            cancellationToken);
                        if (!syncRes.IsSuccess) return syncRes.Error!;
                    }
                }
            }

            return new ApplySpecResponse(
                TargetId: res.TargetId,
                EntityKind: res.EntityKind,
                StorageDirectory: res.StorageDirectory,
                CreatedWorkspace: command.Ephemeral ? false : res.CreatedWorkspace,
                DryRun: res.DryRun,
                Components: res.Components,
                AddedBlockIds: res.AddedBlockIds,
                AddedQuestionIds: res.AddedQuestionIds,
                Lint: lintSummary,
                WebOutputPath: webOut,
                PackagePath: pkgOut,
                Verify: verifyReport,
                InMemorySession: null,
                Warnings: warningList.Count > 0 ? warningList : null);
        }
        finally
        {
            if (command.Ephemeral)
            {
                try
                {
                    await repository.DeleteSessionAsync(res.TargetId, CancellationToken.None);
                }
                catch { }
                if (ephemeralRoot is not null) TemporaryWorkspaceCleanup.TryDeleteDirectory(ephemeralRoot);
            }
        }
    }

    private static ApplySpecResponse ToResponse(ApplyWorkspaceSpecResponse res) =>
        new(
            TargetId: res.TargetId,
            EntityKind: res.EntityKind,
            StorageDirectory: res.StorageDirectory,
            CreatedWorkspace: res.CreatedWorkspace,
            DryRun: res.DryRun,
            Components: res.Components,
            AddedBlockIds: res.AddedBlockIds,
            AddedQuestionIds: res.AddedQuestionIds,
            Lint: res.Lint,
            InMemorySession: res.InMemorySession);
}
