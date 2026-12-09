using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record FinalizeDraftCommand(
    string? WorkspacePath = null,
    bool AllowPlaceholders = false,
    string? OutputDirectory = null,
    string? OutputParentDirectory = null,
    bool IncludeAllThemes = false,
    bool VerifyWeb = false,
    bool StaticVerifyOnly = false,
    int VerifyTimeoutSeconds = 30,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    DraftExportTarget ExportTarget = DraftExportTarget.WebApp,
    string? PackageOutputPath = null,
    string TargetPlatform = "desktop",
    bool IncludeLayout = false,
    string? Source = null,
    bool SuppressSignal = false,
    string? ThemeOverride = null);

public sealed record FinalizeDraftResponse(
    string WorkspacePath,
    string TargetId,
    string WebAppDirectory,
    string IndexHtmlPath,
    ApplyLintSummary Lint,
    WebAppVerificationReport? Verify = null,
    IReadOnlyList<string>? PlaceholderSpecsUsed = null,
    IReadOnlyList<string>? Warnings = null,
    string? SignalPath = null,
    string? PackagePath = null,
    IReadOnlyList<string>? PackageWarnings = null,
    DraftExportTarget ExportTarget = DraftExportTarget.WebApp,
    string? Title = null);

public sealed class FinalizeDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    ScaffoldHandler scaffoldHandler,
    BuildWebAppHandler buildWebAppHandler,
    IChainTransactionManager transactionManager,
    ISignalPolicy? signalPolicy = null,
    ExportPackageHandler? exportPackageHandler = null,
    IWorkspaceEventBus? eventBus = null)
{
    public async Task<Result<FinalizeDraftResponse>> HandleAsync(
        FinalizeDraftCommand command,
        CancellationToken cancellationToken = default)
    {
        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var loadedDraft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        var snapshot = loadedDraft.ToSnapshot() with { WorkingDirectory = fullWs };

        // Pre-validate and normalize all referenced MarkdownFilePath and ImagePath values to workspace-relative forward-slash paths
        var activeIds = loadedDraft.ResolveActiveComponents()
            .Select(c => c.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var normSnapRes = DraftValidationHelpers.NormalizeSnapshotFilePaths(
            workingDirectoryProvider, fullWs, snapshot, requireExists: true, activeComponentIds: activeIds);
        if (!normSnapRes.IsSuccess) return normSnapRes.Error!;
        snapshot = normSnapRes.Value;

        var normalizedDraft = WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: fullWs);
        bool effectiveAllowPlaceholders = command.AllowPlaceholders || normalizedDraft.AllowPlaceholdersOnFinalize;

        var blueprintJson = JsonSerializer.Serialize(
            normalizedDraft.ToSnapshot(),
            DraftValidationHelpers.JsonOptions);

        var slug = ScaffoldGenerator.Slugify(normalizedDraft.Title, "study_module");
        string resolvedWebOut;
        if (!string.IsNullOrWhiteSpace(command.OutputDirectory))
        {
            var rawOut = command.OutputDirectory.Trim();
            resolvedWebOut = Path.IsPathRooted(rawOut)
                ? Path.GetFullPath(rawOut)
                : Path.GetFullPath(Path.Combine(fullWs, rawOut));
        }
        else if (!string.IsNullOrWhiteSpace(command.OutputParentDirectory))
        {
            var rawParent = command.OutputParentDirectory.Trim();
            var fullParent = Path.IsPathRooted(rawParent)
                ? Path.GetFullPath(rawParent)
                : Path.GetFullPath(Path.Combine(fullWs, rawParent));
            resolvedWebOut = Path.Combine(fullParent, $"{slug}_web");
        }
        else
        {
            resolvedWebOut = Path.Combine(fullWs, $"{slug}_web");
        }

        var applyWorkDir = Path.Combine(fullWs, ".meloberry", "workspaces");
        var stageDir = Path.Combine(fullWs, ".meloberry", "build-src", $"stage_{Guid.NewGuid():N}"[..14]);

        bool autoSignal = signalPolicy?.IsAutoSignalEnabled == true;
        var effectiveSignalDir = !command.SuppressSignal && (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || autoSignal)
            ? (command.SignalDirectory ?? signalPolicy?.DefaultSignalDirectory ?? fullWs)
            : null;

        bool buildWebApp = command.ExportTarget is DraftExportTarget.WebApp or DraftExportTarget.Both;
        bool exportPkg = command.ExportTarget is DraftExportTarget.Mbypkg or DraftExportTarget.Both;
        if (exportPkg && exportPackageHandler is null)
            return new Error("Draft.PackageExportUnavailable", "Package exporter is not configured.", ErrorType.Failure);

        string? resolvedPkgOut = null;
        if (exportPkg)
        {
            if (!string.IsNullOrWhiteSpace(command.PackageOutputPath))
            {
                var rawPkg = command.PackageOutputPath.Trim();
                resolvedPkgOut = Path.IsPathRooted(rawPkg)
                    ? Path.GetFullPath(rawPkg)
                    : Path.GetFullPath(Path.Combine(fullWs, rawPkg));
            }
            else if (!string.IsNullOrWhiteSpace(command.OutputParentDirectory))
            {
                var rawParent = command.OutputParentDirectory.Trim();
                var fullParent = Path.IsPathRooted(rawParent)
                    ? Path.GetFullPath(rawParent)
                    : Path.GetFullPath(Path.Combine(fullWs, rawParent));
                resolvedPkgOut = Path.Combine(fullParent, $"{slug}.mbypkg");
            }
            else
            {
                resolvedPkgOut = Path.Combine(fullWs, $"{slug}.mbypkg");
            }
        }

        bool succeeded = false;
        string? preservedStageBackup = null;
        try
        {
            using var tx = transactionManager.Begin();

            var scaffoldRes = await scaffoldHandler.HandleAsync(
                new ScaffoldCommand(
                    InputFilePath: null,
                    InlineJson: blueprintJson,
                    Format: "md",
                    OutputPath: stageDir,
                    Apply: true,
                    AllowPlaceholders: effectiveAllowPlaceholders,
                    ApplyWorkingDirectory: applyWorkDir,
                    BaseDirectoryOverride: fullWs),
                cancellationToken);

            if (!scaffoldRes.IsSuccess)
            {
                preservedStageBackup = BackupStageBeforeRollback(stageDir);
                return AttachStageHint(scaffoldRes.Error!, stageDir);
            }

            var applied = scaffoldRes.Value.Applied;
            if (applied is null || string.IsNullOrWhiteSpace(applied.TargetId))
            {
                preservedStageBackup = BackupStageBeforeRollback(stageDir);
                return AttachStageHint(new Error("Draft.FinalizeFailed", "Scaffold did not produce a target workspace ID.", ErrorType.Failure), stageDir);
            }

            bool deferWebBuiltEvent = buildWebApp && exportPkg;
            BuildWebAppResponse? webBuilt = null;
            if (buildWebApp)
            {
                var buildRes = await buildWebAppHandler.HandleAsync(
                    new BuildWebAppCommand(
                        Address: applied.TargetId,
                        OutputDirectory: resolvedWebOut,
                        Verify: command.VerifyWeb,
                        StaticVerifyOnly: command.StaticVerifyOnly,
                        VerifyTimeoutSeconds: command.VerifyTimeoutSeconds,
                        WorkspaceParentDirectory: fullWs,
                        IncludeAllThemes: command.IncludeAllThemes,
                        EmitSignal: command.EmitSignal,
                        SignalDirectory: effectiveSignalDir,
                        Source: command.Source,
                        SuppressSignal: command.SuppressSignal,
                        ThemeOverride: command.ThemeOverride,
                        PublishEventBus: !deferWebBuiltEvent),
                    cancellationToken);

                if (!buildRes.IsSuccess)
                {
                    preservedStageBackup = BackupStageBeforeRollback(stageDir);
                    return AttachStageHint(buildRes.Error!, stageDir);
                }
                webBuilt = buildRes.Value;
            }

            ExportPackageResponse? pkgExported = null;
            if (exportPkg)
            {
                var pkgRes = await exportPackageHandler!.HandleAsync(
                    new ExportPackageCommand(
                        Address: applied.TargetId,
                        OutputPath: resolvedPkgOut,
                        TargetPlatform: string.IsNullOrWhiteSpace(command.TargetPlatform) ? "desktop" : command.TargetPlatform,
                        IncludeLayout: command.IncludeLayout),
                    cancellationToken);

                if (!pkgRes.IsSuccess)
                {
                    preservedStageBackup = BackupStageBeforeRollback(stageDir);
                    return AttachStageHint(pkgRes.Error!, stageDir);
                }
                pkgExported = pkgRes.Value;
            }

            tx.Commit();
            succeeded = true;

            if (deferWebBuiltEvent && webBuilt is not null)
            {
                eventBus?.PublishWebAppBuilt(new WebAppBuiltEvent(
                    applied.TargetId,
                    applied.StorageDirectory,
                    webBuilt.OutputDirectory,
                    normalizedDraft.Title ?? applied.TargetId,
                    webBuilt.SignalPath,
                    command.Source));
            }

            var lintSummary = webBuilt?.Lint
                ?? (pkgExported is not null
                    ? new ApplyLintSummary(pkgExported.LintReport.IsClean, pkgExported.LintReport.ErrorCount, pkgExported.LintReport.WarningCount)
                    : applied.Lint ?? new ApplyLintSummary(true, 0, 0));

            return new FinalizeDraftResponse(
                WorkspacePath: fullWs,
                TargetId: applied.TargetId,
                WebAppDirectory: webBuilt?.OutputDirectory ?? string.Empty,
                IndexHtmlPath: webBuilt?.IndexHtmlPath ?? string.Empty,
                Lint: lintSummary,
                Verify: webBuilt?.Verify,
                PlaceholderSpecsUsed: scaffoldRes.Value.PlaceholderSpecsUsed,
                Warnings: scaffoldRes.Value.Warnings,
                SignalPath: webBuilt?.SignalPath,
                PackagePath: pkgExported?.PackagePath,
                PackageWarnings: pkgExported?.Warnings,
                ExportTarget: command.ExportTarget,
                Title: normalizedDraft.Title);
        }
        finally
        {
            if (succeeded)
            {
                TemporaryWorkspaceCleanup.TryDeleteDirectory(stageDir);
            }
            else
            {
                RestoreStageAfterRollback(preservedStageBackup, stageDir);
                PruneOldFailedStages(Path.GetDirectoryName(stageDir), maxKeep: 3);
            }
        }
    }

    private static string? BackupStageBeforeRollback(string stageDir)
    {
        if (!Directory.Exists(stageDir))
            return null;

        try
        {
            var tempBackup = Path.Combine(Path.GetTempPath(), $"mby_failed_stage_{Guid.NewGuid():N}");
            CopyDirectoryRecursive(stageDir, tempBackup);
            return tempBackup;
        }
        catch
        {
            return null;
        }
    }

    private static void RestoreStageAfterRollback(string? backupDir, string stageDir)
    {
        if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir))
            return;

        try
        {
            if (!Directory.Exists(stageDir))
                CopyDirectoryRecursive(backupDir, stageDir);
        }
        catch { }
        finally
        {
            try { Directory.Delete(backupDir, recursive: true); } catch { }
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dst = Path.Combine(targetDir, rel);
            var parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
            File.Copy(file, dst, overwrite: true);
        }
    }

    private static Error AttachStageHint(Error err, string stageDir)
    {
        if (!Directory.Exists(stageDir))
            return err;

        var stageNote = $"Preserved staging files for inspection at: {stageDir}";
        var combinedHint = string.IsNullOrWhiteSpace(err.Hint)
            ? stageNote
            : $"{err.Hint} {stageNote}";
        return err with { Hint = combinedHint };
    }

    private static void PruneOldFailedStages(string? buildSrcRoot, int maxKeep)
    {
        if (string.IsNullOrWhiteSpace(buildSrcRoot) || !Directory.Exists(buildSrcRoot))
            return;

        try
        {
            var oldStages = new DirectoryInfo(buildSrcRoot)
                .GetDirectories("stage_*", SearchOption.TopDirectoryOnly)
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .Skip(maxKeep)
                .ToList();

            foreach (var dir in oldStages)
            {
                try { dir.Delete(recursive: true); } catch { }
            }
        }
        catch { }
    }
}
