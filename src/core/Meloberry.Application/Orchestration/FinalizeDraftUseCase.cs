using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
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
    DraftExportTarget ExportTarget = DraftExportTarget.WebApp,
    string? PackageOutputPath = null,
    string TargetPlatform = "desktop",
    bool IncludeLayout = false,
    string? ThemeOverride = null,
    string? SessionId = null,
    bool SingleFile = false,
    bool ForceNewSession = false,
    IReadOnlyList<string>? AttachSourcePaths = null);

public sealed record FinalizeDraftResponse(
    string WorkspacePath,
    string TargetId,
    string WebAppDirectory,
    string IndexHtmlPath,
    ApplyLintSummary Lint,
    WebAppVerificationReport? Verify = null,
    IReadOnlyList<string>? PlaceholderSpecsUsed = null,
    IReadOnlyList<DiagnosticWarning>? Warnings = null,
    string? PackagePath = null,
    IReadOnlyList<string>? PackageWarnings = null,
    DraftExportTarget ExportTarget = DraftExportTarget.WebApp,
    string? Title = null,
    IReadOnlyList<string>? AttachedSources = null);

public sealed class FinalizeDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    GenerateScaffoldHandler generateScaffoldHandler,
    ISessionIrLoader sessionIrLoader,
    ApplySpecHandler applySpecHandler,
    BuildWebAppHandler buildWebAppHandler,
    IChainTransactionManager transactionManager,
    ExportPackageHandler? exportPackageHandler = null,
    IStoragePathProvider? storagePathProvider = null,
    IWorkspaceRepository? workspaceRepository = null,
    ReconcileRefKeyWorkflow? reconcileRefKeyWorkflow = null,
    UploadSessionAssetHandler? uploadSessionAssetHandler = null)
{
    public async Task<Result<FinalizeDraftResponse>> HandleAsync(
        FinalizeDraftCommand command,
        CancellationToken cancellationToken = default)
    {
        var themeRes = ThemeTokens.ValidateOptionalTheme(command.ThemeOverride);
        if (!themeRes.IsSuccess) return themeRes.Error!;
        var validatedThemeOverride = themeRes.Value;

        if (!string.IsNullOrWhiteSpace(command.OutputDirectory) && !string.IsNullOrWhiteSpace(command.OutputParentDirectory))
        {
            return new Error(
                "Draft.InvalidOptions",
                "Cannot specify both '-o / --out' and '--out-parent' together.",
                ErrorType.Validation);
        }

        var normalizedPlatform = string.IsNullOrWhiteSpace(command.TargetPlatform)
            ? "desktop"
            : command.TargetPlatform.Trim().ToLowerInvariant();
        if (normalizedPlatform is not ("desktop" or "android"))
        {
            return new Error(
                "Draft.InvalidOptions",
                $"Invalid '--target-platform' value '{command.TargetPlatform}'. Allowed values: 'desktop', 'android'.",
                ErrorType.Validation);
        }

        if (command.ExportTarget == DraftExportTarget.WebApp && !string.IsNullOrWhiteSpace(command.PackageOutputPath))
        {
            return new Error(
                "Draft.InvalidOptions",
                "Option '--package-out' cannot be used when '--export-target' is 'webApp'. Use '--export-target mbypkg' or 'both'.",
                ErrorType.Validation);
        }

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

        if (!workingDirectoryProvider.FileExists(Path.Combine(fullWs, ".meloberry", "draft.json")) &&
            workspaceRepository is not null)
        {
            var pointerPath = Path.Combine(fullWs, ManagedSessionResolver.PointerFileName);
            var ptrId = ManagedSessionResolver.ReadPointerSessionIdFromFile(pointerPath);
            if (!string.IsNullOrWhiteSpace(ptrId))
            {
                var ptrEntry = await workspaceRepository.GetCatalogEntryAsync(ptrId, cancellationToken);
                if (ptrEntry is not null &&
                    !string.IsNullOrWhiteSpace(ptrEntry.StorageDirectory) &&
                    workingDirectoryProvider.DirectoryExists(ptrEntry.StorageDirectory))
                {
                    fullWs = ptrEntry.StorageDirectory;
                    resolvedExplicitSessionId ??= ptrEntry.Id;
                }
            }
        }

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
            resolvedWebOut = workingDirectoryProvider.ResolvePath(command.OutputDirectory.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(command.OutputParentDirectory))
        {
            var fullParent = workingDirectoryProvider.ResolvePath(command.OutputParentDirectory.Trim());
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

        string? existingSessionId = null;
        if (!command.ForceNewSession)
        {
            existingSessionId = resolvedExplicitSessionId;

            if (existingSessionId is null)
            {
                var pointerPath = Path.Combine(fullWs, ManagedSessionResolver.PointerFileName);
                var ptrId = ManagedSessionResolver.ReadPointerSessionIdFromFile(pointerPath);
                if (!string.IsNullOrWhiteSpace(ptrId) && workspaceRepository is not null &&
                    await workspaceRepository.GetCatalogEntryAsync(ptrId, cancellationToken) is not null)
                {
                    existingSessionId = ptrId;
                }
            }

            if (existingSessionId is null && !string.IsNullOrWhiteSpace(loadedDraft.PublishedSessionId))
            {
                var pubId = loadedDraft.PublishedSessionId.Trim();
                if (workspaceRepository is not null &&
                    await workspaceRepository.GetCatalogEntryAsync(pubId, cancellationToken) is not null)
                {
                    existingSessionId = pubId;
                }
            }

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
        }

        var fullWsDirName = Path.GetFileName(fullWs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var applyWorkDir = existingSessionId is not null && string.Equals(fullWsDirName, existingSessionId, StringComparison.Ordinal)
            ? fullWs
            : (storagePathProvider?.SessionsDirectory ?? Path.Combine(fullWs, ".meloberry", "workspaces"));
        var stageDir = Path.Combine(fullWs, ".meloberry", "build-src", $"stage_{Guid.NewGuid():N}"[..14]);

        bool buildWebApp = command.ExportTarget is DraftExportTarget.WebApp or DraftExportTarget.Both;
        bool exportPkg = command.ExportTarget is DraftExportTarget.Mbypkg or DraftExportTarget.Both;
        if (exportPkg && exportPackageHandler is null)
            return new Error("Draft.PackageExportUnavailable", "Package exporter is not configured.", ErrorType.Failure);

        string? resolvedPkgOut = null;
        if (exportPkg)
        {
            if (!string.IsNullOrWhiteSpace(command.PackageOutputPath))
            {
                resolvedPkgOut = workingDirectoryProvider.ResolvePath(command.PackageOutputPath.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(command.OutputParentDirectory))
            {
                var fullParent = workingDirectoryProvider.ResolvePath(command.OutputParentDirectory.Trim());
                resolvedPkgOut = Path.Combine(fullParent, $"{slug}.mbypkg");
            }
            else
            {
                resolvedPkgOut = Path.Combine(fullWs, $"{slug}.mbypkg");
            }
        }

        // Pre-validate all --attach-source paths BEFORE creating or committing any session (VER-06)
        var resolvedAttachSources = new List<string>();
        if (command.AttachSourcePaths is { Count: > 0 })
        {
            if (uploadSessionAssetHandler is null)
                return new Error("Draft.UploadUnavailable", "Media Vault upload handler is not configured for '--attach-source'.", ErrorType.Failure);

            foreach (var rawSrc in command.AttachSourcePaths)
            {
                var srcCheck = await uploadSessionAssetHandler.ValidateAttachSourceAsync(rawSrc, cancellationToken);
                if (!srcCheck.IsSuccess)
                    return srcCheck.Error!;
                resolvedAttachSources.Add(workingDirectoryProvider.ResolvePath(rawSrc.Trim()));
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

            BuildWebAppResponse? webBuilt = null;
            if (buildWebApp)
            {
                var buildRes = await buildWebAppHandler.HandleAsync(
                    new BuildWebAppCommand(
                        Address: applied.TargetId,
                        OutputDirectory: resolvedWebOut,
                        Verify: command.VerifyWeb,
                        Verbose: true,
                        StaticVerifyOnly: command.StaticVerifyOnly,
                        VerifyTimeoutSeconds: command.VerifyTimeoutSeconds,
                        WorkspaceParentDirectory: fullWs,
                        IncludeAllThemes: command.IncludeAllThemes,
                        ThemeOverride: validatedThemeOverride,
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
                        TargetPlatform: normalizedPlatform,
                        IncludeLayout: command.IncludeLayout),
                    cancellationToken);

                if (!pkgRes.IsSuccess)
                    return AttachStageHint(pkgRes.Error!, stageDir);
                pkgExported = pkgRes.Value;
            }

            tx.Commit();
            succeeded = true;

            if (!string.Equals(loadedDraft.PublishedSessionId, applied.TargetId, StringComparison.Ordinal))
            {
                loadedDraft.BindPublishedSession(applied.TargetId);
                await draftRepository.SaveAsync(fullWs, loadedDraft, cancellationToken);
            }

            List<string>? attachedSources = null;
            if (resolvedAttachSources.Count > 0)
            {
                attachedSources = [];
                foreach (var resolvedSrc in resolvedAttachSources)
                {
                    var upRes = await uploadSessionAssetHandler!.HandleAsync(
                        new UploadSessionAssetCommand(applied.TargetId, resolvedSrc, Role: "source"),
                        cancellationToken);
                    if (!upRes.IsSuccess)
                        return upRes.Error!;
                    attachedSources.Add(upRes.Value.DisplayName);
                }
            }

            var lintSummary = webBuilt?.Lint
                ?? (pkgExported is not null
                    ? new ApplyLintSummary(pkgExported.LintReport.IsClean, pkgExported.LintReport.ErrorCount, pkgExported.LintReport.WarningCount)
                    : applied.Lint ?? new ApplyLintSummary(true, 0, 0));

            var warningSet = new List<DiagnosticWarning>();
            var seenWarnings = new HashSet<string>(StringComparer.Ordinal);
            void AddWarning(DiagnosticWarning w)
            {
                var key = $"{w.Code}|{w.TargetId}|{w.ComponentId}|{w.SpecId}|{w.Message}";
                if (seenWarnings.Add(key))
                    warningSet.Add(w);
            }

            if (generatedScaffold.Warnings is { Count: > 0 })
            {
                foreach (var w in generatedScaffold.Warnings)
                    AddWarning(new DiagnosticWarning("Draft.ScaffoldWarning", w));
            }
            if (webBuilt?.Warnings is { Count: > 0 })
            {
                foreach (var w in webBuilt.Warnings)
                    AddWarning(new DiagnosticWarning("Build.Warning", w));
            }
            var lintIssues = webBuilt?.LintReport?.Issues ?? pkgExported?.LintReport?.Issues;
            if (lintIssues is { Count: > 0 })
            {
                foreach (var li in lintIssues)
                {
                    if (string.Equals(li.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                        AddWarning(new DiagnosticWarning(li.Code, li.Message, "Warning", TargetId: li.TargetId));
                }
            }
            List<DiagnosticWarning>? combinedWarnings = warningSet.Count > 0 ? warningSet : null;

            return new FinalizeDraftResponse(
                WorkspacePath: fullWs,
                TargetId: applied.TargetId,
                WebAppDirectory: webBuilt?.OutputDirectory ?? string.Empty,
                IndexHtmlPath: webBuilt?.IndexHtmlPath ?? string.Empty,
                Lint: lintSummary,
                Verify: webBuilt?.Verify,
                PlaceholderSpecsUsed: generatedScaffold.PlaceholderSpecsUsed,
                Warnings: combinedWarnings,
                PackagePath: pkgExported?.PackagePath,
                PackageWarnings: pkgExported?.Warnings,
                ExportTarget: command.ExportTarget,
                Title: normalizedDraft.Title,
                AttachedSources: attachedSources);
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
