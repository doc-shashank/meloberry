using System.Text.Json.Serialization;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ApplySpecCommand(
    string? TargetAddress,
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
    int? InsertAtIndex = null,
    bool IncludeAllThemes = false,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    bool SyncDraft = false,
    bool SuppressSignal = false,
    DeclarativeApplySpec? PreParsedSpec = null);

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
    [property: JsonIgnore] Quiz? InMemoryQuiz = null,
    string? SignalPath = null);

public sealed class ApplySpecHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceRepository repository,
    WorkspaceApplyHandler workspaceApplyHandler,
    BuildWebAppHandler buildWebHandler,
    ExportPackageHandler exportHandler,
    SyncDraftFromSourceHandler? syncDraftHandler = null)
{
    public async Task<Result<ApplySpecResponse>> HandleAsync(ApplySpecCommand command, CancellationToken cancellationToken = default)
    {
        if ((command.VerifyWeb || command.StaticVerifyOnly) && string.IsNullOrWhiteSpace(command.BuildOutDir))
            return new Error("Cli.InvalidArgs", "Options '--verify' and '--static-only' require '--build <webDir>'.", ErrorType.Validation);

        if ((command.IncludeAllThemes || command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory)) &&
            string.IsNullOrWhiteSpace(command.BuildOutDir))
        {
            return new Error("Cli.InvalidArgs", "Options '--all-themes', '--signal', and '--signal-dir' require '--build <webDir>'.", ErrorType.Validation);
        }

        if (command.Ephemeral && !string.IsNullOrWhiteSpace(command.TargetAddress))
            return new Error("Cli.InvalidArgs", "Option '--ephemeral' cannot be used when appending to an existing workspace.", ErrorType.Validation);

        if (command.InsertAtIndex.HasValue && string.IsNullOrWhiteSpace(command.TargetAddress))
            return new Error("Cli.InvalidArgs", "Option '--at' requires a target address.", ErrorType.Validation);

        if (command.InsertAtIndex is int requestedAt && requestedAt < 1)
            return IndexErrors.OutOfIndexBounds(requestedAt, 1, 1);

        var cwd = workingDirectoryProvider.GetCurrentDirectory();
        bool deferLintToBuildOrExport = !command.DryRun &&
            (!string.IsNullOrWhiteSpace(command.BuildOutDir) || !string.IsNullOrWhiteSpace(command.ExportSpec));

        string? ephemeralRoot = command.Ephemeral && !command.DryRun
            ? Path.Combine(Path.GetTempPath(), $"mby_ephemeral_{Guid.NewGuid():N}")
            : null;
        var effectiveWorkingDir = ephemeralRoot ?? command.WorkingDirectory;

        var applyRes = await workspaceApplyHandler.HandleAsync(
            new ApplyWorkspaceSpecCommand(
                TargetAddress: command.TargetAddress,
                JsonFilePath: command.JsonFilePath,
                InlineJson: command.InlineJson,
                WorkingDirectory: effectiveWorkingDir,
                DryRun: command.DryRun,
                DeferPostPersistLint: deferLintToBuildOrExport,
                Quiet: command.Quiet,
                Verbose: command.Verbose,
                AssetBaseDirectoryOverride: command.AssetBaseDirectoryOverride,
                InsertAtIndex: command.InsertAtIndex,
                PreParsedSpec: command.PreParsedSpec),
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
            string? signalOut = null;
            string? pkgOut = null;
            ApplyLintSummary? lintSummary = res.Lint;
            LintReportResponse? cachedLintReport = null;
            WebAppVerificationReport? verifyReport = null;

            var ownerWorkspaceId = res.InMemorySession?.Id ?? res.InMemoryQuiz?.Id ?? res.TargetId;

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
                    EmitSignal: command.EmitSignal,
                    SignalDirectory: command.SignalDirectory,
                    SuppressSignal: command.SuppressSignal);
                var buildRes = (res.InMemorySession is not null || res.InMemoryQuiz is not null)
                    ? await buildWebHandler.BuildResolvedWorkspaceAsync(
                        res.InMemorySession,
                        res.InMemoryQuiz,
                        res.StorageDirectory,
                        buildCmd,
                        includeLintReport: !string.IsNullOrWhiteSpace(command.ExportSpec),
                        cancellationToken)
                    : await buildWebHandler.HandleAsync(buildCmd, cancellationToken);
                if (!buildRes.IsSuccess) return buildRes.Error!;
                webOut = buildRes.Value.IndexHtmlPath;
                signalOut = buildRes.Value.SignalPath;
                lintSummary = buildRes.Value.Lint;
                cachedLintReport = buildRes.Value.LintReport;
                verifyReport = buildRes.Value.Verify;
            }

            if (!string.IsNullOrWhiteSpace(command.ExportSpec))
            {
                var colonIdx = command.ExportSpec.IndexOf(':');
                var platform = colonIdx >= 0 ? command.ExportSpec[..colonIdx] : command.ExportSpec;
                var outPath = colonIdx >= 0 && colonIdx + 1 < command.ExportSpec.Length ? command.ExportSpec[(colonIdx + 1)..] : null;
                var expCmd = new ExportPackageCommand(ownerWorkspaceId, outPath, platform);
                var expRes = (res.InMemorySession is not null || res.InMemoryQuiz is not null)
                    ? await exportHandler.ExportResolvedWorkspaceAsync(
                        res.InMemorySession,
                        res.InMemoryQuiz,
                        res.StorageDirectory,
                        expCmd,
                        cachedLintReport,
                        cancellationToken)
                    : await exportHandler.HandleAsync(expCmd, cancellationToken);
                if (!expRes.IsSuccess) return expRes.Error!;
                pkgOut = expRes.Value.PackagePath;
                lintSummary = new ApplyLintSummary(expRes.Value.LintReport.IsClean, expRes.Value.LintReport.ErrorCount, expRes.Value.LintReport.WarningCount);
            }

            if (command.SyncDraft && !command.DryRun && syncDraftHandler is not null)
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
                                WorkspacePath: syncWsDir,
                                EmitSignal: command.EmitSignal,
                                SignalDirectory: command.SignalDirectory,
                                Source: "apply",
                                SuppressSignal: command.SuppressSignal),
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
                InMemoryQuiz: null,
                SignalPath: signalOut);
        }
        finally
        {
            if (command.Ephemeral)
            {
                try
                {
                    if (string.Equals(res.EntityKind, "session", StringComparison.OrdinalIgnoreCase))
                        await repository.DeleteSessionAsync(res.TargetId, CancellationToken.None);
                    else if (string.Equals(res.EntityKind, "quiz", StringComparison.OrdinalIgnoreCase))
                        await repository.DeleteQuizAsync(res.TargetId, CancellationToken.None);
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
            InMemorySession: res.InMemorySession,
            InMemoryQuiz: res.InMemoryQuiz);
}
