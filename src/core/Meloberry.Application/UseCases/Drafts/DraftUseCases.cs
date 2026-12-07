using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Application.UseCases.Json;
using Meloberry.Application.UseCases.Packaging;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Application.UseCases.Drafts;

public sealed record GetDraftQuery(string? WorkspacePath = null);
public sealed record GetDraftResponse(string WorkspacePath, WorkspaceDraftSnapshot Draft);

public sealed record ReplaceDraftCommand(
    string? WorkspacePath = null,
    string? InputFilePath = null,
    string? InlineJson = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false);

public sealed record MutateDraftCommand(
    string Op,
    string? WorkspacePath = null,
    string? Title = null,
    bool HasTitle = false,
    string? Description = null,
    bool HasDescription = false,
    BlueprintContainerKind? Container = null,
    DraftAuthoringFormat? AuthoringFormat = null,
    DraftWorkflowMode? WorkflowMode = null,
    bool? UseMelomgForPdfs = null,
    bool? AllowPlaceholdersOnFinalize = null,
    string? SourceText = null,
    bool HasSourceText = false,
    BlueprintComponentKind? ComponentKind = null,
    string? ComponentId = null,
    string? TargetComponentId = null,
    int? TargetIndex = null,
    string? SpecId = null,
    string? Topic = null,
    int Quantity = 1,
    string? Subtype = null,
    bool HasSubtype = false,
    string? Notes = null,
    bool HasNotes = false,
    IReadOnlyList<string>? Modes = null,
    bool HasModes = false,
    BlueprintContentMode? ContentMode = null,
    string? RawText = null,
    string? MarkdownFilePath = null,
    string? ImagePath = null,
    string? Caption = null,
    string? AltText = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false);

public sealed record MutateDraftResponse(
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId,
    WorkspaceDraftSnapshot Draft,
    string? SignalPath = null);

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

internal static class DraftValidationHelpers
{
    public static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.LenientCamelCase;

    private static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"
    };

    public static Result<string> ResolveExistingWorkspace(IWorkingDirectoryProvider wd, string? explicitPath)
    {
        var fullWs = Path.TrimEndingDirectorySeparator(wd.NormalizeDirectoryPath(explicitPath));
        if (!wd.DirectoryExists(fullWs))
            return DraftErrors.WorkspaceNotFound(fullWs);
        return fullWs;
    }

    public static Result<string> ValidateAndNormalizeWorkspaceFile(
        IWorkingDirectoryProvider wd,
        string fullWs,
        string? rawPath,
        bool isImage,
        bool requireExists)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return DraftErrors.InvalidPath(rawPath ?? string.Empty, "Path cannot be empty.");

        if (!PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawPath, out var resolvedFull))
            return DraftErrors.InvalidPath(rawPath, "Path escapes the active workspace directory.");

        var ext = Path.GetExtension(resolvedFull);
        var allowed = isImage ? ImageExtensions : MarkdownExtensions;
        if (string.IsNullOrWhiteSpace(ext) || !allowed.Contains(ext))
        {
            var expected = isImage
                ? ".png, .jpg, .jpeg, .gif, .webp, .bmp, or .svg"
                : ".md or .markdown";
            return DraftErrors.InvalidExtension(rawPath, expected);
        }

        if (requireExists && !wd.FileExists(resolvedFull))
            return DraftErrors.FileNotFound(rawPath);

        var rel = Path.GetRelativePath(fullWs, resolvedFull).Replace('\\', '/');
        return rel;
    }

    public static Result<WorkspaceDraftSnapshot> NormalizeSnapshotFilePaths(
        IWorkingDirectoryProvider wd,
        string fullWs,
        WorkspaceDraftSnapshot snapshot,
        bool requireExists,
        IReadOnlySet<string>? activeComponentIds = null)
    {
        if (snapshot.Components is null || snapshot.Components.Count == 0)
            return snapshot;

        var updatedComponents = new List<BlueprintComponent>(snapshot.Components.Count);
        foreach (var comp in snapshot.Components)
        {
            bool shouldValidate = activeComponentIds is null || activeComponentIds.Contains(comp.Id);
            if (comp.OrderedItems is null || comp.OrderedItems.Count == 0)
            {
                updatedComponents.Add(comp);
                continue;
            }

            var updatedItems = new List<BlueprintSpecInstance>(comp.OrderedItems.Count);
            foreach (var inst in comp.OrderedItems)
            {
                var content = inst.Content;
                if (content is null)
                {
                    updatedItems.Add(inst);
                    continue;
                }

                string? normalizedMd = content.MarkdownFilePath;
                string? normalizedImg = content.ImagePath;

                if (shouldValidate && content.Mode == BlueprintContentMode.MarkdownFile && !string.IsNullOrWhiteSpace(content.MarkdownFilePath))
                {
                    var mdRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, content.MarkdownFilePath, isImage: false, requireExists: requireExists);
                    if (!mdRes.IsSuccess) return mdRes.Error!;
                    normalizedMd = mdRes.Value;
                }

                if (shouldValidate && content.Mode == BlueprintContentMode.ImageFile && !string.IsNullOrWhiteSpace(content.ImagePath))
                {
                    var imgRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, content.ImagePath, isImage: true, requireExists: requireExists);
                    if (!imgRes.IsSuccess) return imgRes.Error!;
                    normalizedImg = imgRes.Value;
                }

                if (!string.Equals(normalizedMd, content.MarkdownFilePath, StringComparison.Ordinal) ||
                    !string.Equals(normalizedImg, content.ImagePath, StringComparison.Ordinal))
                {
                    updatedItems.Add(inst with
                    {
                        Content = content with
                        {
                            MarkdownFilePath = normalizedMd,
                            ImagePath = normalizedImg
                        }
                    });
                }
                else
                {
                    updatedItems.Add(inst);
                }
            }

            updatedComponents.Add(comp with { OrderedItems = updatedItems });
        }

        return snapshot with { Components = updatedComponents };
    }
}

public sealed class GetDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository)
{
    public async Task<Result<GetDraftResponse>> HandleAsync(GetDraftQuery query, CancellationToken cancellationToken = default)
    {
        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, query.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var draft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var snapshot = draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs };
        return new GetDraftResponse(fullWs, snapshot);
    }
}

public sealed class ReplaceDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    ISignalPolicy? signalPolicy = null)
{
    public async Task<Result<GetDraftResponse>> HandleAsync(ReplaceDraftCommand command, CancellationToken cancellationToken = default)
    {
        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        string rawJson;
        if (command.InlineJson is not null)
        {
            rawJson = command.InlineJson.TrimStart('\uFEFF');
        }
        else if (!string.IsNullOrWhiteSpace(command.InputFilePath))
        {
            if (!workingDirectoryProvider.FileExists(command.InputFilePath))
                return new Error("Json.FileNotFound", $"Draft JSON file '{command.InputFilePath}' was not found.", ErrorType.NotFound);
            rawJson = (await File.ReadAllTextAsync(command.InputFilePath, cancellationToken)).TrimStart('\uFEFF');
        }
        else
        {
            return new Error("Cli.InvalidArgs", "Provide a draft JSON file path or '-' for stdin.", ErrorType.Validation);
        }

        WorkspaceDraftSnapshot? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<WorkspaceDraftSnapshot>(rawJson, DraftValidationHelpers.JsonOptions);
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid draft JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }

        if (parsed is null)
            return DraftErrors.InvalidDraft("Draft JSON payload cannot be null.");

        var normalizedRes = DraftValidationHelpers.NormalizeSnapshotFilePaths(
            workingDirectoryProvider, fullWs, parsed, requireExists: false);
        if (!normalizedRes.IsSuccess) return normalizedRes.Error!;

        var draft = WorkspaceDraft.Rehydrate(normalizedRes.Value, workingDirectoryOverride: fullWs);
        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: "replace",
            summary: "Replaced workspace draft.",
            source: command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            cancellationToken: cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        return new GetDraftResponse(fullWs, draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs });
    }
}

public sealed class MutateDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    ISignalPolicy? signalPolicy = null)
{
    public async Task<Result<MutateDraftResponse>> HandleAsync(MutateDraftCommand command, CancellationToken cancellationToken = default)
    {
        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var draft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        var op = (command.Op ?? string.Empty).Trim().ToLowerInvariant();

        BlueprintContentSource? content = null;
        if (op == "add-spec")
        {
            if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.Topic))
                return new Error("Cli.InvalidArgs", "'add-spec' requires componentId and topic.", ErrorType.Validation);
        }
        else if (op == "set-content")
        {
            if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId))
                return new Error("Cli.InvalidArgs", "'set-content' requires componentId and specId.", ErrorType.Validation);
        }

        if (op is "add-spec" or "set-content")
        {
            if (op == "set-content" || command.ContentMode.HasValue)
            {
                var mode = command.ContentMode ?? BlueprintContentMode.None;
                var contentRes = DraftMutationDispatcher.BuildValidatedContent(
                    workingDirectoryProvider,
                    fullWs,
                    mode,
                    command.RawText,
                    command.MarkdownFilePath,
                    command.ImagePath,
                    command.Caption,
                    command.AltText);
                if (!contentRes.IsSuccess) return contentRes.Error!;
                content = contentRes.Value;
            }
        }

        var outcomeRes = DraftMutationDispatcher.Dispatch(draft, new DraftMutationRequest(
            Op: op,
            Title: command.Title,
            HasTitle: command.HasTitle,
            Description: command.Description,
            HasDescription: command.HasDescription,
            Container: command.Container,
            AuthoringFormat: command.AuthoringFormat,
            WorkflowMode: command.WorkflowMode,
            UseMelomgForPdfs: command.UseMelomgForPdfs,
            AllowPlaceholdersOnFinalize: command.AllowPlaceholdersOnFinalize,
            SourceText: command.SourceText,
            HasSourceText: command.HasSourceText,
            ComponentKind: command.ComponentKind,
            ComponentId: command.ComponentId,
            TargetComponentId: command.TargetComponentId,
            TargetIndex: command.TargetIndex,
            SpecId: command.SpecId,
            Topic: command.Topic,
            Quantity: command.Quantity,
            Subtype: command.Subtype,
            HasSubtype: command.HasSubtype,
            Notes: command.Notes,
            HasNotes: command.HasNotes,
            Modes: command.Modes,
            HasModes: command.HasModes,
            Content: content));

        if (!outcomeRes.IsSuccess) return outcomeRes.Error!;

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        var signalPath = await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: outcomeRes.Value.Op,
            summary: outcomeRes.Value.Summary,
            targetComponentId: outcomeRes.Value.TargetComponentId,
            targetSpecId: outcomeRes.Value.TargetSpecId,
            source: command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            cancellationToken: cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var snapshot = outcomeRes.Value.Draft with { WorkingDirectory = fullWs, AgentsMdExists = agentsExists };

        return new MutateDraftResponse(
            fullWs,
            outcomeRes.Value.Op,
            outcomeRes.Value.Summary,
            outcomeRes.Value.TargetComponentId,
            outcomeRes.Value.TargetSpecId,
            snapshot,
            signalPath);
    }
}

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
