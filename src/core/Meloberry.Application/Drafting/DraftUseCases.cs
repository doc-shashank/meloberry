using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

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
    JsonElement? Data = null,
    string? BodyFile = null,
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

internal static class DraftValidationHelpers
{
    public static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.StrictCamelCase;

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

    public static Result<JsonElement> NormalizeDataObjectFilePaths(
        IWorkingDirectoryProvider wd,
        string fullWs,
        JsonElement data,
        bool requireExists)
    {
        var node = JsonNode.Parse(data.GetRawText());
        if (node is not JsonObject rootObj)
            return DraftErrors.InvalidDraft("Spec content 'data' must be a JSON object.");

        var normRes = NormalizeNodePathsRecursive(wd, fullWs, rootObj, requireExists);
        if (!normRes.IsSuccess) return normRes.Error!;

        using var doc = JsonDocument.Parse(rootObj.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static Result NormalizeNodePathsRecursive(
        IWorkingDirectoryProvider wd,
        string fullWs,
        JsonNode? node,
        bool requireExists)
    {
        if (node is JsonObject obj)
        {
            var keys = obj.Select(kv => kv.Key).ToList();
            foreach (var key in keys)
            {
                var child = obj[key];
                if (key == "imagePath" && child is JsonValue jv && jv.TryGetValue<string>(out var rawImg) && !string.IsNullOrWhiteSpace(rawImg))
                {
                    if (PathConfinement.IsPlaceholderAssetPath(rawImg))
                    {
                        obj[key] = PathConfinement.PlaceholderAssetPath;
                        continue;
                    }
                    var imgRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, rawImg, isImage: true, requireExists: requireExists);
                    if (!imgRes.IsSuccess) return imgRes.Error!;
                    obj[key] = imgRes.Value;
                }
                else if (key == "masksPath" && child is JsonValue mv && mv.TryGetValue<string>(out var rawMask) && !string.IsNullOrWhiteSpace(rawMask))
                {
                    if (!PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, rawMask, out var resolvedMask))
                        return DraftErrors.InvalidPath(rawMask, "Masks sidecar path escapes the active workspace directory.");
                    if (!resolvedMask.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        return DraftErrors.InvalidExtension(rawMask, ".meta.json or .json");
                    if (requireExists && !wd.FileExists(resolvedMask))
                        return DraftErrors.FileNotFound(rawMask);
                    obj[key] = Path.GetRelativePath(fullWs, resolvedMask).Replace('\\', '/');
                }
                else
                {
                    var sub = NormalizeNodePathsRecursive(wd, fullWs, child, requireExists);
                    if (!sub.IsSuccess) return sub.Error!;
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var sub = NormalizeNodePathsRecursive(wd, fullWs, item, requireExists);
                if (!sub.IsSuccess) return sub.Error!;
            }
        }

        return Result.Success();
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
                if (content is null || !shouldValidate)
                {
                    updatedItems.Add(inst);
                    continue;
                }

                string? normalizedBody = content.BodyFile;
                JsonElement? normalizedData = content.Data;

                if (content.Mode == BlueprintContentMode.BodyFile && !string.IsNullOrWhiteSpace(content.BodyFile))
                {
                    var mdRes = ValidateAndNormalizeWorkspaceFile(wd, fullWs, content.BodyFile, isImage: false, requireExists: requireExists);
                    if (!mdRes.IsSuccess) return mdRes.Error!;
                    normalizedBody = mdRes.Value;
                }

                if (content.Data is { ValueKind: JsonValueKind.Object } dataObj)
                {
                    var dataRes = NormalizeDataObjectFilePaths(wd, fullWs, dataObj, requireExists: requireExists);
                    if (!dataRes.IsSuccess) return dataRes.Error!;
                    normalizedData = dataRes.Value;
                }

                updatedItems.Add(inst with
                {
                    Content = content with
                    {
                        BodyFile = normalizedBody,
                        Data = normalizedData
                    }
                });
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
                    command.Data,
                    command.BodyFile);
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
            Quantity: command.Quantity <= 0 ? 1 : command.Quantity,
            Subtype: command.Subtype,
            HasSubtype: command.HasSubtype,
            Notes: command.Notes,
            HasNotes: command.HasNotes,
            Modes: command.Modes,
            HasModes: command.HasModes,
            Content: content));

        if (!outcomeRes.IsSuccess)
            return outcomeRes.Error!;

        var outcome = outcomeRes.Value;
        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        var signalPath = await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: outcome.Op,
            summary: outcome.Summary,
            targetComponentId: outcome.TargetComponentId,
            targetSpecId: outcome.TargetSpecId,
            source: command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            cancellationToken: cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var finalSnap = outcome.Draft with { WorkingDirectory = fullWs, AgentsMdExists = agentsExists };
        return new MutateDraftResponse(
            fullWs,
            outcome.Op,
            outcome.Summary,
            outcome.TargetComponentId,
            outcome.TargetSpecId,
            finalSnap,
            signalPath);
    }
}
