using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Application.Packaging;
using Meloberry.Application.Verification;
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
    string? ThemeOverride = null,
    string? SessionId = null,
    bool SingleFile = false);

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
    ISessionIrLoader sessionIrLoader,
    ApplySpecHandler applySpecHandler,
    BuildWebAppHandler buildWebAppHandler,
    IChainTransactionManager transactionManager,
    ISignalPolicy? signalPolicy = null,
    ExportPackageHandler? exportPackageHandler = null,
    IWorkspaceEventBus? eventBus = null,
    IStoragePathProvider? storagePathProvider = null,
    IWorkspaceRepository? workspaceRepository = null,
    ReconcileRefKeyWorkflow? reconcileRefKeyWorkflow = null)
{
    public async Task<Result<FinalizeDraftResponse>> HandleAsync(
        FinalizeDraftCommand command,
        CancellationToken cancellationToken = default)
    {
        string? resolvedExplicitSessionId = string.IsNullOrWhiteSpace(command.SessionId) ? null : command.SessionId.Trim();
        string? rawWorkspacePath = command.WorkspacePath;

        if (string.IsNullOrWhiteSpace(rawWorkspacePath) && resolvedExplicitSessionId is not null)
        {
            var entry = workspaceRepository is not null
                ? await workspaceRepository.GetCatalogEntryAsync(resolvedExplicitSessionId, cancellationToken)
                : null;
            rawWorkspacePath = entry?.StorageDirectory
                ?? (storagePathProvider is not null
                    ? Path.Combine(storagePathProvider.SessionsDirectory, resolvedExplicitSessionId)
                    : null);
        }

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, rawWorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var loadedDraftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!loadedDraftRes.IsSuccess) return loadedDraftRes.Error!;
        var loadedDraft = loadedDraftRes.Value;
        var snapshot = loadedDraft.ToSnapshot() with { WorkingDirectory = fullWs };

        var activeIds = loadedDraft.Components
            .Select(c => c.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var normSnapRes = DraftValidationHelpers.NormalizeSnapshotFilePaths(
            workingDirectoryProvider, fullWs, snapshot, requireExists: true, activeComponentIds: activeIds);
        if (!normSnapRes.IsSuccess) return normSnapRes.Error!;
        snapshot = normSnapRes.Value;

        var normalizedDraft = WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: fullWs);
        bool effectiveAllowPlaceholders = command.AllowPlaceholders || normalizedDraft.AllowPlaceholdersOnFinalize;

        var slug = RefKeyValidator.Slugify(normalizedDraft.Title, "study_module");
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
            resolvedWebOut = command.SingleFile
                ? Path.Combine(fullParent, $"{slug}.html")
                : Path.Combine(fullParent, $"{slug}_web");
        }
        else
        {
            resolvedWebOut = command.SingleFile
                ? Path.Combine(fullWs, $"{slug}.html")
                : Path.Combine(fullWs, $"{slug}_web");
        }

        string? existingSessionId = resolvedExplicitSessionId;
        if (existingSessionId is null)
        {
            var dirName = Path.GetFileName(fullWs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (dirName.StartsWith("Session_", StringComparison.Ordinal))
            {
                bool isUnderManagedSessions = storagePathProvider is not null &&
                    fullWs.StartsWith(
                        Path.GetFullPath(storagePathProvider.SessionsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase);
                bool isInCatalog = !isUnderManagedSessions && workspaceRepository is not null &&
                    await workspaceRepository.GetCatalogEntryAsync(dirName, cancellationToken) is not null;
                if (isUnderManagedSessions || isInCatalog)
                    existingSessionId = dirName;
            }
        }

        var applyWorkDir = existingSessionId is not null
            ? fullWs
            : (storagePathProvider?.SessionsDirectory ?? Path.Combine(fullWs, ".meloberry", "workspaces"));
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

            // 1. Compile draft directly in memory into canonical Session IR JSON (no JSON round-trip)
            var scaffoldRes = await generateScaffoldHandler.HandleAsync(
                new GenerateScaffoldCommand(
                    AllowPlaceholders: effectiveAllowPlaceholders,
                    BaseDirectoryOverride: fullWs,
                    Blueprint: normalizedDraft.ToBlueprint(effectiveAllowPlaceholders)),
                cancellationToken);

            if (!scaffoldRes.IsSuccess)
                return scaffoldRes.Error!;

            generatedScaffold = scaffoldRes.Value;
            if (string.IsNullOrWhiteSpace(generatedScaffold.RawJson))
                return new Error("Draft.FinalizeFailed", "In-memory scaffold produced empty Session IR JSON.", ErrorType.Failure);

            // Only create a lightweight temp asset overlay when placeholder.png is needed and missing in workspace
            string assetBaseDir = fullWs;
            if (generatedScaffold.RequiresPlaceholderImage &&
                !File.Exists(Path.Combine(fullWs, "assets", "placeholder.png")))
            {
                tempAssetOverlayDir = Path.Combine(Path.GetTempPath(), $"mby_finalize_assets_{Guid.NewGuid():N}");
                await DraftAssetMaterializer.MaterializeReferencedAssetsAsync(
                    tempAssetOverlayDir,
                    fullWs,
                    generatedScaffold.ReferencedAssetPaths,
                    requiresPlaceholderImage: true,
                    cancellationToken);
                assetBaseDir = tempAssetOverlayDir;
            }

            // 2. Parse canonical Session IR JSON directly in memory
            var irLoadRes = await sessionIrLoader.LoadJsonAsync(
                generatedScaffold.RawJson,
                assetBaseDir,
                sourceLabel: "draft-session.json",
                cancellationToken);

            if (!irLoadRes.IsSuccess)
            {
                var first = irLoadRes.Issues[0];
                return AttachStageHint(new Error(first.ErrorCode, $"{first.Path}: {first.Message}", ErrorType.Validation, Path: first.Path, Hint: first.Hint), stageDir);
            }

            // 3. Apply in-memory spec directly to workspace store (in-place when editing an existing managed session)
            var applyRes = await applySpecHandler.HandleAsync(
                new ApplySpecCommand(
                    JsonFilePath: null,
                    WorkingDirectory: applyWorkDir,
                    AssetBaseDirectoryOverride: assetBaseDir,
                    PreParsedSpec: irLoadRes.Spec,
                    ExistingSessionId: existingSessionId,
                    DeferPostPersistLint: buildWebApp || exportPkg),
                cancellationToken);

            if (!applyRes.IsSuccess)
                return AttachStageHint(applyRes.Error!, stageDir);

            var applied = applyRes.Value;
            if (string.IsNullOrWhiteSpace(applied.TargetId))
                return AttachStageHint(new Error("Draft.FinalizeFailed", "Scaffold did not produce a target workspace ID.", ErrorType.Failure), stageDir);

            if (reconcileRefKeyWorkflow is not null)
            {
                await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(applied.TargetId, applied.InMemorySession, cancellationToken);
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
                        PublishEventBus: !deferWebBuiltEvent,
                        SingleFile: command.SingleFile),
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

            List<string>? combinedWarnings = null;
            if (generatedScaffold.Warnings is { Count: > 0 } || webBuilt?.Warnings is { Count: > 0 })
            {
                combinedWarnings = [];
                if (generatedScaffold.Warnings is { Count: > 0 }) combinedWarnings.AddRange(generatedScaffold.Warnings);
                if (webBuilt?.Warnings is { Count: > 0 }) combinedWarnings.AddRange(webBuilt.Warnings);
            }

            return new FinalizeDraftResponse(
                WorkspacePath: fullWs,
                TargetId: applied.TargetId,
                WebAppDirectory: webBuilt?.OutputDirectory ?? string.Empty,
                IndexHtmlPath: webBuilt?.IndexHtmlPath ?? string.Empty,
                Lint: lintSummary,
                Verify: webBuilt?.Verify,
                PlaceholderSpecsUsed: generatedScaffold.PlaceholderSpecsUsed,
                Warnings: combinedWarnings,
                SignalPath: webBuilt?.SignalPath,
                PackagePath: pkgExported?.PackagePath,
                PackageWarnings: pkgExported?.Warnings,
                ExportTarget: command.ExportTarget,
                Title: normalizedDraft.Title);
        }
        finally
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(tempAssetOverlayDir);

            if (!succeeded && !string.IsNullOrWhiteSpace(generatedScaffold?.RawJson))
            {
                TryWriteFailedStage(stageDir, fullWs, generatedScaffold);
                PruneOldFailedStages(Path.GetDirectoryName(stageDir), maxKeep: 3);
            }
        }
    }

    private static void TryWriteFailedStage(string stageDir, string fullWs, GeneratedScaffoldResult scaffold)
    {
        try
        {
            Directory.CreateDirectory(stageDir);
            File.WriteAllText(Path.Combine(stageDir, "session.json"), scaffold.RawJson);
            DraftAssetMaterializer.MaterializeReferencedAssetsSync(
                stageDir,
                fullWs,
                scaffold.ReferencedAssetPaths,
                scaffold.RequiresPlaceholderImage);
        }
        catch { }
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
