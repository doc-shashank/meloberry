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
    GenerateScaffoldHandler generateScaffoldHandler,
    IDeclarativeSpecLoader specLoader,
    ApplySpecHandler applySpecHandler,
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
        GeneratedScaffoldResult? generatedScaffold = null;
        string? tempAssetOverlayDir = null;
        try
        {
            using var tx = transactionManager.Begin();

            // 1. Compile draft into in-memory Markdown files without writing a temp stage_* folder on disk
            var scaffoldRes = await generateScaffoldHandler.HandleAsync(
                new GenerateScaffoldCommand(
                    InputFilePath: null,
                    InlineJson: blueprintJson,
                    Format: "md",
                    OutputPath: null,
                    StageForApply: false,
                    AllowPlaceholders: effectiveAllowPlaceholders,
                    BaseDirectoryOverride: fullWs),
                cancellationToken);

            if (!scaffoldRes.IsSuccess)
                return scaffoldRes.Error!;

            generatedScaffold = scaffoldRes.Value;
            if (generatedScaffold.MarkdownFiles is not { Count: > 0 })
                return new Error("Draft.FinalizeFailed", "In-memory scaffold produced no Markdown files.", ErrorType.Failure);

            // Only create a lightweight temp asset overlay when placeholder.png is needed and missing in workspace
            string assetBaseDir = fullWs;
            if (generatedScaffold.RequiresPlaceholderImage &&
                !File.Exists(Path.Combine(fullWs, "assets", "placeholder.png")))
            {
                tempAssetOverlayDir = Path.Combine(Path.GetTempPath(), $"mby_finalize_assets_{Guid.NewGuid():N}");
                await MaterializeAssetsOverlayAsync(
                    tempAssetOverlayDir,
                    fullWs,
                    generatedScaffold.ReferencedAssetPaths,
                    requiresPlaceholderImage: true,
                    cancellationToken);
                assetBaseDir = tempAssetOverlayDir;
            }

            // 2. Parse Markdown bundle directly in-memory into DeclarativeApplySpec
            var parsedSpecRes = await specLoader.LoadFromMarkdownFilesAsync(
                generatedScaffold.MarkdownFiles,
                assetBaseDir,
                cancellationToken);

            if (!parsedSpecRes.IsSuccess)
                return AttachStageHint(parsedSpecRes.Error!, stageDir);

            // 3. Apply in-memory spec directly to workspace store
            var applyRes = await applySpecHandler.HandleAsync(
                new ApplySpecCommand(
                    TargetAddress: null,
                    JsonFilePath: null,
                    WorkingDirectory: applyWorkDir,
                    AssetBaseDirectoryOverride: assetBaseDir,
                    PreParsedSpec: parsedSpecRes.Value),
                cancellationToken);

            if (!applyRes.IsSuccess)
                return AttachStageHint(applyRes.Error!, stageDir);

            var applied = applyRes.Value;
            if (string.IsNullOrWhiteSpace(applied.TargetId))
                return AttachStageHint(new Error("Draft.FinalizeFailed", "Scaffold did not produce a target workspace ID.", ErrorType.Failure), stageDir);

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
                    return AttachStageHint(buildRes.Error!, stageDir);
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
                    return AttachStageHint(pkgRes.Error!, stageDir);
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
                PlaceholderSpecsUsed: generatedScaffold.PlaceholderSpecsUsed,
                Warnings: generatedScaffold.Warnings,
                SignalPath: webBuilt?.SignalPath,
                PackagePath: pkgExported?.PackagePath,
                PackageWarnings: pkgExported?.Warnings,
                ExportTarget: command.ExportTarget,
                Title: normalizedDraft.Title);
        }
        finally
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(tempAssetOverlayDir);

            // Preserve failed staging files on disk ONLY when finalization fails after scaffold generation
            if (!succeeded && generatedScaffold?.MarkdownFiles is { Count: > 0 })
            {
                TryWriteFailedStage(stageDir, fullWs, generatedScaffold);
                PruneOldFailedStages(Path.GetDirectoryName(stageDir), maxKeep: 3);
            }
        }
    }

    private static async Task MaterializeAssetsOverlayAsync(
        string destDir,
        string sourceBaseDir,
        IReadOnlyList<string>? relativeAssets,
        bool requiresPlaceholderImage,
        CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        if (requiresPlaceholderImage)
        {
            var phPath = Path.Combine(destDir, "assets", "placeholder.png");
            Directory.CreateDirectory(Path.GetDirectoryName(phPath)!);
            if (!File.Exists(phPath))
                await File.WriteAllBytesAsync(phPath, ScaffoldGenerator.PlaceholderPngBytes, ct);
        }

        if (relativeAssets is null) return;
        foreach (var rel in relativeAssets)
        {
            if (PathConfinement.TryResolveInside(sourceBaseDir, rel, out var srcFull) && File.Exists(srcFull) &&
                PathConfinement.TryResolveInside(destDir, rel, out var dstFull))
            {
                if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dstFull)!);
                File.Copy(srcFull, dstFull, overwrite: true);
            }
        }
    }

    private static void TryWriteFailedStage(string stageDir, string fullWs, GeneratedScaffoldResult scaffold)
    {
        try
        {
            Directory.CreateDirectory(stageDir);
            foreach (var (fileName, content) in scaffold.MarkdownFiles!)
                File.WriteAllText(Path.Combine(stageDir, fileName), content);

            if (scaffold.RequiresPlaceholderImage)
            {
                var phPath = Path.Combine(stageDir, "assets", "placeholder.png");
                Directory.CreateDirectory(Path.GetDirectoryName(phPath)!);
                if (!File.Exists(phPath))
                    File.WriteAllBytes(phPath, ScaffoldGenerator.PlaceholderPngBytes);
            }

            if (scaffold.ReferencedAssetPaths is { Count: > 0 })
            {
                foreach (var rel in scaffold.ReferencedAssetPaths)
                {
                    if (PathConfinement.TryResolveInside(fullWs, rel, out var srcFull) && File.Exists(srcFull) &&
                        PathConfinement.TryResolveInside(stageDir, rel, out var dstFull))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dstFull)!);
                        File.Copy(srcFull, dstFull, overwrite: true);
                    }
                }
            }
        }
        catch
        {
            // Best-effort failure-stage preservation for user/agent inspection.
        }
    }

    private static Error AttachStageHint(Error err, string stageDir)
    {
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
