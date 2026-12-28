using System.Text.Json.Serialization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Verification;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ApplySpecCommand(
    string? JsonFilePath,
    string? InlineJson = null,
    string? WorkingDirectory = null,
    bool DryRun = false,
    string? BuildOutDir = null,
    bool Quiet = false,
    bool Verbose = false,
    bool VerifyWeb = false,
    bool StaticVerifyOnly = false,
    int VerifyTimeoutSeconds = 30,
    bool Ephemeral = false,
    string? AssetBaseDirectoryOverride = null,
    bool IncludeAllThemes = false,
    string? ThemeOverride = null,
    DeclarativeApplySpec? PreParsedSpec = null,
    string? ExistingSessionId = null,
    bool DeferPostPersistLint = false,
    bool SingleFile = false,
    bool SkipInvalid = false,
    IReadOnlyList<string>? AttachSourcePaths = null,
    bool FailOnLintErrors = false);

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
    WebAppVerificationReport? Verify = null,
    [property: JsonIgnore] StudySession? InMemorySession = null,
    IReadOnlyList<DiagnosticWarning>? Warnings = null,
    IReadOnlyList<SkippedSessionItem>? SkippedItems = null,
    IReadOnlyList<string>? AttachedSources = null);

public sealed class ApplySpecHandler(
    IWorkspaceRepository repository,
    WorkspaceApplyHandler workspaceApplyHandler,
    BuildWebAppHandler buildWebHandler,
    UploadSessionAssetHandler? uploadSessionAssetHandler = null,
    ReconcileRefKeyWorkflow? reconcileRefKeyWorkflow = null)
{
    public async Task<Result<ApplySpecResponse>> HandleAsync(ApplySpecCommand command, CancellationToken cancellationToken = default)
    {
        if ((command.VerifyWeb || command.StaticVerifyOnly) && string.IsNullOrWhiteSpace(command.BuildOutDir))
            return new Error("Cli.InvalidArgs", "Options '--verify' and '--static-only' require '--build <webDir>'.", ErrorType.Validation);

        if (command.IncludeAllThemes && string.IsNullOrWhiteSpace(command.BuildOutDir))
            return new Error("Cli.InvalidArgs", "Option '--all-themes' requires '--build <webDir>'.", ErrorType.Validation);

        if (command.AttachSourcePaths is { Count: > 0 } && uploadSessionAssetHandler is not null && !command.DryRun)
        {
            foreach (var attachPath in command.AttachSourcePaths)
            {
                var valRes = await uploadSessionAssetHandler.ValidateAttachSourceAsync(attachPath, cancellationToken);
                if (!valRes.IsSuccess) return valRes.Error!;
            }
        }

        bool deferLintToBuild = !command.DryRun &&
            (command.DeferPostPersistLint || !string.IsNullOrWhiteSpace(command.BuildOutDir));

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
                DeferPostPersistLint: deferLintToBuild,
                Quiet: command.Quiet,
                Verbose: command.Verbose,
                AssetBaseDirectoryOverride: command.AssetBaseDirectoryOverride,
                PreParsedSpec: command.PreParsedSpec,
                ExistingSessionId: command.ExistingSessionId,
                FailOnLintErrors: command.FailOnLintErrors),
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
            ApplyLintSummary? lintSummary = res.Lint;
            LintReportResponse? cachedLintReport = res.LintReport;
            WebAppVerificationReport? verifyReport = null;
            IReadOnlyList<SkippedSessionItem>? skippedItems = null;
            List<string>? attachedSources = null;
            var warningList = new List<DiagnosticWarning>();
            var seenWarnings = new HashSet<string>(StringComparer.Ordinal);
            void AddWarning(DiagnosticWarning w)
            {
                var key = $"{w.Code}|{w.TargetId}|{w.ComponentId}|{w.SpecId}|{w.Message}";
                if (seenWarnings.Add(key))
                    warningList.Add(w);
            }

            var ownerWorkspaceId = res.InMemorySession?.Id ?? res.TargetId;

            if (!command.Ephemeral && !command.DryRun)
            {
                if (reconcileRefKeyWorkflow is not null)
                    await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(ownerWorkspaceId, res.InMemorySession, cancellationToken);

                if (command.AttachSourcePaths is { Count: > 0 } && uploadSessionAssetHandler is not null)
                {
                    attachedSources = [];
                    foreach (var attachPath in command.AttachSourcePaths)
                    {
                        var upRes = await uploadSessionAssetHandler.HandleAsync(
                            new UploadSessionAssetCommand(ownerWorkspaceId, attachPath, Role: "source"),
                            cancellationToken);
                        if (!upRes.IsSuccess) return upRes.Error!;
                        attachedSources.Add(upRes.Value.DisplayName);
                    }
                }
            }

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
                    ThemeOverride: command.ThemeOverride,
                    SingleFile: command.SingleFile,
                    SkipInvalid: command.SkipInvalid);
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
                skippedItems = buildRes.Value.SkippedItems;
                if (buildRes.Value.Warnings is { Count: > 0 })
                {
                    foreach (var w in buildRes.Value.Warnings)
                        AddWarning(new DiagnosticWarning("Build.Warning", w));
                }
            }

            if (cachedLintReport?.Issues is { Count: > 0 })
            {
                foreach (var li in cachedLintReport.Issues)
                {
                    if (string.Equals(li.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                        AddWarning(new DiagnosticWarning(li.Code, li.Message, "Warning", TargetId: li.TargetId));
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
                Verify: verifyReport,
                InMemorySession: null,
                Warnings: warningList.Count > 0 ? warningList : null,
                SkippedItems: skippedItems,
                AttachedSources: attachedSources is { Count: > 0 } ? attachedSources : null);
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
