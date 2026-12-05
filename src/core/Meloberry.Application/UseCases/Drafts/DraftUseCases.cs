using System.Text.Json;
using System.Text.Json.Serialization;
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
    bool SuppressSignal = false);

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
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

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
        bool requireExists)
    {
        if (snapshot.Components is null || snapshot.Components.Count == 0)
            return snapshot;

        var updatedComponents = new List<BlueprintComponent>(snapshot.Components.Count);
        foreach (var comp in snapshot.Components)
        {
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

                if (content.Mode == BlueprintContentMode.MarkdownFile && !string.IsNullOrWhiteSpace(content.MarkdownFilePath))
                {
                    var mdRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, content.MarkdownFilePath, isImage: false, requireExists: requireExists);
                    if (!mdRes.IsSuccess) return mdRes.Error!;
                    normalizedMd = mdRes.Value;
                }

                if (content.Mode == BlueprintContentMode.ImageFile && !string.IsNullOrWhiteSpace(content.ImagePath))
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

        string? signalPath = null;
        bool autoSignal = signalPolicy?.IsAutoSignalEnabled == true;
        bool shouldEmit = !command.SuppressSignal && (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || autoSignal);
        if (shouldEmit && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: fullWs,
                    Op: "replace",
                    Summary: "Replaced workspace draft.",
                    Source: command.Source,
                    SignalDirectory: command.SignalDirectory ?? signalPolicy?.DefaultSignalDirectory ?? fullWs),
                cancellationToken);
        }

        eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
            WorkspacePath: fullWs,
            Op: "replace",
            Summary: "Replaced workspace draft.",
            Source: command.Source,
            SignalPath: signalPath));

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

        Result<DraftMutationOutcome> outcomeRes;
        switch (op)
        {
            case "patch-meta":
                outcomeRes = draft.PatchMetadata(
                    command.Title, command.HasTitle,
                    command.Description, command.HasDescription,
                    command.Container, command.AuthoringFormat, command.WorkflowMode,
                    command.UseMelomgForPdfs, command.AllowPlaceholdersOnFinalize,
                    command.SourceText, command.HasSourceText);
                break;

            case "rename-comp":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.Title))
                    return new Error("Cli.InvalidArgs", "'rename-comp' requires componentId and a non-empty title.", ErrorType.Validation);
                outcomeRes = draft.RenameComponent(command.ComponentId, command.Title);
                break;

            case "add-comp":
                outcomeRes = draft.AddComponent(command.ComponentKind ?? BlueprintComponentKind.Article, command.Title);
                break;

            case "rm-comp":
                if (string.IsNullOrWhiteSpace(command.ComponentId))
                    return new Error("Cli.InvalidArgs", "'rm-comp' requires componentId.", ErrorType.Validation);
                outcomeRes = draft.RemoveComponent(command.ComponentId);
                break;

            case "move-comp":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || !command.TargetIndex.HasValue)
                    return new Error("Cli.InvalidArgs", "'move-comp' requires componentId and targetIndex (0-based).", ErrorType.Validation);
                outcomeRes = draft.MoveComponent(command.ComponentId, command.TargetIndex.Value);
                break;

            case "add-spec":
            {
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.Topic))
                    return new Error("Cli.InvalidArgs", "'add-spec' requires componentId and topic.", ErrorType.Validation);

                BlueprintContentSource? content = null;
                if (command.ContentMode.HasValue)
                {
                    var contentRes = BuildValidatedContent(fullWs, command.ContentMode.Value, command);
                    if (!contentRes.IsSuccess) return contentRes.Error!;
                    content = contentRes.Value;
                }

                outcomeRes = draft.AddSpec(
                    command.ComponentId,
                    command.Topic,
                    command.Quantity,
                    command.Subtype,
                    command.Modes,
                    command.Notes,
                    content);
                break;
            }

            case "update-spec":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId))
                    return new Error("Cli.InvalidArgs", "'update-spec' requires componentId and specId.", ErrorType.Validation);
                outcomeRes = draft.UpdateSpec(
                    command.ComponentId,
                    command.SpecId,
                    command.Subtype, command.HasSubtype,
                    command.Notes, command.HasNotes,
                    command.Modes, command.HasModes);
                break;

            case "rm-spec":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId))
                    return new Error("Cli.InvalidArgs", "'rm-spec' requires componentId and specId.", ErrorType.Validation);
                outcomeRes = draft.RemoveSpec(command.ComponentId, command.SpecId);
                break;

            case "move-spec":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId) || !command.TargetIndex.HasValue)
                    return new Error("Cli.InvalidArgs", "'move-spec' requires componentId, specId, and targetIndex (0-based).", ErrorType.Validation);
                outcomeRes = draft.MoveSpec(command.ComponentId, command.SpecId, command.TargetIndex.Value);
                break;

            case "clone-spec":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId))
                    return new Error("Cli.InvalidArgs", "'clone-spec' requires componentId and specId.", ErrorType.Validation);
                outcomeRes = draft.CloneSpec(command.ComponentId, command.SpecId);
                break;

            case "move-spec-to":
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId) || string.IsNullOrWhiteSpace(command.TargetComponentId))
                    return new Error("Cli.InvalidArgs", "'move-spec-to' requires sourceComponentId, specId, and targetComponentId.", ErrorType.Validation);
                outcomeRes = draft.MoveSpecTo(command.ComponentId, command.SpecId, command.TargetComponentId, command.TargetIndex);
                break;

            case "set-content":
            {
                if (string.IsNullOrWhiteSpace(command.ComponentId) || string.IsNullOrWhiteSpace(command.SpecId))
                    return new Error("Cli.InvalidArgs", "'set-content' requires componentId and specId.", ErrorType.Validation);

                var mode = command.ContentMode ?? BlueprintContentMode.None;
                var contentRes = BuildValidatedContent(fullWs, mode, command);
                if (!contentRes.IsSuccess) return contentRes.Error!;
                outcomeRes = draft.SetSpecContent(command.ComponentId, command.SpecId, contentRes.Value);
                break;
            }

            default:
                return DraftErrors.InvalidOp(command.Op ?? string.Empty);
        }

        if (!outcomeRes.IsSuccess) return outcomeRes.Error!;

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        string? signalPath = null;
        bool autoSignal = signalPolicy?.IsAutoSignalEnabled == true;
        bool shouldEmit = !command.SuppressSignal && (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || autoSignal);
        if (shouldEmit && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: fullWs,
                    Op: outcomeRes.Value.Op,
                    Summary: outcomeRes.Value.Summary,
                    TargetComponentId: outcomeRes.Value.TargetComponentId,
                    TargetSpecId: outcomeRes.Value.TargetSpecId,
                    Source: command.Source,
                    SignalDirectory: command.SignalDirectory ?? signalPolicy?.DefaultSignalDirectory ?? fullWs),
                cancellationToken);
        }

        eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
            WorkspacePath: fullWs,
            Op: outcomeRes.Value.Op,
            Summary: outcomeRes.Value.Summary,
            TargetComponentId: outcomeRes.Value.TargetComponentId,
            TargetSpecId: outcomeRes.Value.TargetSpecId,
            Source: command.Source,
            SignalPath: signalPath));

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

    private Result<BlueprintContentSource> BuildValidatedContent(
        string fullWs,
        BlueprintContentMode mode,
        MutateDraftCommand command)
    {
        switch (mode)
        {
            case BlueprintContentMode.None:
                return new BlueprintContentSource(BlueprintContentMode.None);

            case BlueprintContentMode.RawText:
                return new BlueprintContentSource(
                    Mode: BlueprintContentMode.RawText,
                    RawText: command.RawText ?? string.Empty);

            case BlueprintContentMode.MarkdownFile:
            {
                var mdRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                    workingDirectoryProvider, fullWs, command.MarkdownFilePath, isImage: false, requireExists: true);
                if (!mdRes.IsSuccess) return mdRes.Error!;
                return new BlueprintContentSource(
                    Mode: BlueprintContentMode.MarkdownFile,
                    MarkdownFilePath: mdRes.Value);
            }

            case BlueprintContentMode.ImageFile:
            {
                var imgRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                    workingDirectoryProvider, fullWs, command.ImagePath, isImage: true, requireExists: true);
                if (!imgRes.IsSuccess) return imgRes.Error!;
                return new BlueprintContentSource(
                    Mode: BlueprintContentMode.ImageFile,
                    RawText: string.IsNullOrWhiteSpace(command.RawText) ? null : command.RawText,
                    ImagePath: imgRes.Value,
                    Caption: string.IsNullOrWhiteSpace(command.Caption) ? null : command.Caption.Trim(),
                    AltText: string.IsNullOrWhiteSpace(command.AltText) ? null : command.AltText.Trim());
            }

            default:
                return DraftErrors.InvalidDraft($"Unsupported content mode '{mode}'.");
        }
    }
}

public sealed class FinalizeDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    ScaffoldHandler scaffoldHandler,
    BuildWebAppHandler buildWebAppHandler,
    IChainTransactionManager transactionManager,
    ISignalPolicy? signalPolicy = null,
    ExportPackageHandler? exportPackageHandler = null)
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

        if (snapshot.Components is { Count: > 0 })
        {
            var normalizedComponents = new List<BlueprintComponent>(snapshot.Components.Count);
            foreach (var comp in snapshot.Components)
            {
                bool isActive = activeIds.Contains(comp.Id);
                if (comp.OrderedItems is null || comp.OrderedItems.Count == 0)
                {
                    normalizedComponents.Add(comp);
                    continue;
                }

                var normalizedItems = new List<BlueprintSpecInstance>(comp.OrderedItems.Count);
                foreach (var inst in comp.OrderedItems)
                {
                    var content = inst.Content;
                    if (content is null)
                    {
                        normalizedItems.Add(inst);
                        continue;
                    }

                    string? relMd = content.MarkdownFilePath;
                    string? relImg = content.ImagePath;

                    if (isActive && content.Mode == BlueprintContentMode.MarkdownFile && !string.IsNullOrWhiteSpace(content.MarkdownFilePath))
                    {
                        var mdRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                            workingDirectoryProvider, fullWs, content.MarkdownFilePath, isImage: false, requireExists: true);
                        if (!mdRes.IsSuccess) return mdRes.Error!;
                        relMd = mdRes.Value;
                    }

                    if (isActive && content.Mode == BlueprintContentMode.ImageFile && !string.IsNullOrWhiteSpace(content.ImagePath))
                    {
                        var imgRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                            workingDirectoryProvider, fullWs, content.ImagePath, isImage: true, requireExists: true);
                        if (!imgRes.IsSuccess) return imgRes.Error!;
                        relImg = imgRes.Value;
                    }

                    normalizedItems.Add(inst with
                    {
                        Content = content with
                        {
                            MarkdownFilePath = relMd,
                            ImagePath = relImg
                        }
                    });
                }

                normalizedComponents.Add(comp with { OrderedItems = normalizedItems });
            }

            snapshot = snapshot with { Components = normalizedComponents };
        }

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
                        SuppressSignal: command.SuppressSignal),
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
                if (Directory.Exists(stageDir))
                {
                    try { Directory.Delete(stageDir, recursive: true); } catch { }
                }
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
