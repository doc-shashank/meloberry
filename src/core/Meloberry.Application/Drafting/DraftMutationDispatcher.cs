using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

internal sealed record DraftMutationRequest(
    string Op,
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
    BlueprintContentSource? Content = null);

internal static class DraftMutationDispatcher
{
    public static Result<DraftMutationOutcome> Dispatch(
        WorkspaceDraft draft,
        DraftMutationRequest req)
    {
        var op = (req.Op ?? string.Empty).Trim().ToLowerInvariant();
        switch (op)
        {
            case "patch-meta":
                return draft.PatchMetadata(
                    req.Title, req.HasTitle,
                    req.Description, req.HasDescription,
                    req.WorkflowMode,
                    req.UseMelomgForPdfs, req.AllowPlaceholdersOnFinalize,
                    req.SourceText, req.HasSourceText);

            case "rename-comp":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.Title))
                    return new Error("Cli.InvalidArgs", "'rename-comp' requires componentId and a non-empty title.", ErrorType.Validation);
                return draft.RenameComponent(req.ComponentId, req.Title);

            case "add-comp":
                return draft.AddComponent(req.ComponentKind ?? BlueprintComponentKind.Article, req.Title);

            case "rm-comp":
                if (string.IsNullOrWhiteSpace(req.ComponentId))
                    return new Error("Cli.InvalidArgs", "'rm-comp' requires componentId.", ErrorType.Validation);
                return draft.RemoveComponent(req.ComponentId);

            case "move-comp":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || !req.TargetIndex.HasValue)
                    return new Error("Cli.InvalidArgs", "'move-comp' requires componentId and targetIndex (0-based).", ErrorType.Validation);
                return draft.MoveComponent(req.ComponentId, req.TargetIndex.Value);

            case "add-spec":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.Topic))
                    return new Error("Cli.InvalidArgs", "'add-spec' requires componentId and topic.", ErrorType.Validation);
                return draft.AddSpec(
                    req.ComponentId,
                    req.Topic,
                    req.Quantity,
                    req.Subtype,
                    req.Modes,
                    req.Notes,
                    req.Content,
                    req.SpecId);

            case "update-spec":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.SpecId))
                    return new Error("Cli.InvalidArgs", "'update-spec' requires componentId and specId.", ErrorType.Validation);
                return draft.UpdateSpec(
                    req.ComponentId,
                    req.SpecId,
                    req.Subtype, req.HasSubtype,
                    req.Notes, req.HasNotes,
                    req.Modes, req.HasModes);

            case "rm-spec":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.SpecId))
                    return new Error("Cli.InvalidArgs", "'rm-spec' requires componentId and specId.", ErrorType.Validation);
                return draft.RemoveSpec(req.ComponentId, req.SpecId);

            case "move-spec":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.SpecId) || !req.TargetIndex.HasValue)
                    return new Error("Cli.InvalidArgs", "'move-spec' requires componentId, specId, and targetIndex (0-based).", ErrorType.Validation);
                return draft.MoveSpec(req.ComponentId, req.SpecId, req.TargetIndex.Value);

            case "clone-spec":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.SpecId))
                    return new Error("Cli.InvalidArgs", "'clone-spec' requires componentId and specId.", ErrorType.Validation);
                return draft.CloneSpec(req.ComponentId, req.SpecId);

            case "move-spec-to":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.SpecId) || string.IsNullOrWhiteSpace(req.TargetComponentId))
                    return new Error("Cli.InvalidArgs", "'move-spec-to' requires sourceComponentId, specId, and targetComponentId.", ErrorType.Validation);
                return draft.MoveSpecTo(req.ComponentId, req.SpecId, req.TargetComponentId, req.TargetIndex);

            case "set-content":
                if (string.IsNullOrWhiteSpace(req.ComponentId) || string.IsNullOrWhiteSpace(req.SpecId))
                    return new Error("Cli.InvalidArgs", "'set-content' requires componentId and specId.", ErrorType.Validation);
                return draft.SetSpecContent(req.ComponentId, req.SpecId, req.Content ?? new BlueprintContentSource(BlueprintContentMode.None));

            default:
                return DraftErrors.InvalidOp(req.Op ?? string.Empty);
        }
    }

    public static Result<BlueprintContentSource> BuildValidatedContent(
        IWorkingDirectoryProvider workingDirectoryProvider,
        string fullWs,
        BlueprintContentMode mode,
        JsonElement? data,
        string? bodyFile,
        bool requireFileExists = true)
    {
        switch (mode)
        {
            case BlueprintContentMode.None:
                return new BlueprintContentSource(BlueprintContentMode.None);

            case BlueprintContentMode.Data:
            {
                if (data is not { ValueKind: JsonValueKind.Object })
                    return DraftErrors.InvalidDraft("Content mode 'data' requires a JSON object in 'data'.");

                var normDataRes = DraftValidationHelpers.NormalizeDataObjectFilePaths(
                    workingDirectoryProvider, fullWs, data.Value, requireExists: requireFileExists);
                if (!normDataRes.IsSuccess) return normDataRes.Error!;

                return new BlueprintContentSource(
                    Mode: BlueprintContentMode.Data,
                    Data: normDataRes.Value);
            }

            case BlueprintContentMode.BodyFile:
            {
                var mdRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                    workingDirectoryProvider, fullWs, bodyFile, isImage: false, requireExists: requireFileExists);
                if (!mdRes.IsSuccess) return mdRes.Error!;

                JsonElement? normalizedMeta = null;
                if (data is { ValueKind: JsonValueKind.Object })
                {
                    var normMetaRes = DraftValidationHelpers.NormalizeDataObjectFilePaths(
                        workingDirectoryProvider, fullWs, data.Value, requireExists: requireFileExists);
                    if (!normMetaRes.IsSuccess) return normMetaRes.Error!;
                    normalizedMeta = normMetaRes.Value;
                }

                return new BlueprintContentSource(
                    Mode: BlueprintContentMode.BodyFile,
                    Data: normalizedMeta,
                    BodyFile: mdRes.Value);
            }

            default:
                return DraftErrors.InvalidDraft($"Unsupported content mode '{mode}'.");
        }
    }
}
