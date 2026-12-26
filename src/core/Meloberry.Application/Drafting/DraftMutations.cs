using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public abstract record DraftMutation
{
    private DraftMutation() { }

    public abstract string Op { get; }

    public sealed record PatchMeta(
        string? Title = null,
        bool HasTitle = false,
        string? Description = null,
        bool HasDescription = false,
        DraftWorkflowMode? WorkflowMode = null,
        bool? UsePdfExtraction = null,
        bool? AllowPlaceholdersOnFinalize = null,
        string? SourceText = null,
        bool HasSourceText = false,
        string? Subject = null,
        bool HasSubject = false,
        string? Topic = null,
        bool HasTopic = false) : DraftMutation
    {
        public override string Op => "patch-meta";
    }

    public sealed record AddComponent(
        BlueprintComponentKind Kind,
        string? Title = null) : DraftMutation
    {
        public override string Op => "add-comp";
    }

    public sealed record RenameComponent(
        string ComponentId,
        string Title) : DraftMutation
    {
        public override string Op => "rename-comp";
    }

    public sealed record RemoveComponent(string ComponentId) : DraftMutation
    {
        public override string Op => "rm-comp";
    }

    public sealed record MoveComponent(
        string ComponentId,
        int TargetIndex) : DraftMutation
    {
        public override string Op => "move-comp";
    }

    public sealed record AddSpec(
        string ComponentId,
        string Topic,
        int Quantity = 1,
        string? Subtype = null,
        IReadOnlyList<string>? Modes = null,
        string? Notes = null,
        BlueprintContentMode? ContentMode = null,
        JsonElement? Data = null,
        string? BodyFile = null,
        string? SpecId = null) : DraftMutation
    {
        public override string Op => "add-spec";
    }

    public sealed record UpdateSpec(
        string ComponentId,
        string SpecId,
        string? Subtype = null,
        bool HasSubtype = false,
        string? Notes = null,
        bool HasNotes = false,
        IReadOnlyList<string>? Modes = null,
        bool HasModes = false) : DraftMutation
    {
        public override string Op => "update-spec";
    }

    public sealed record RemoveSpec(
        string ComponentId,
        string SpecId) : DraftMutation
    {
        public override string Op => "rm-spec";
    }

    public sealed record MoveSpec(
        string ComponentId,
        string SpecId,
        int TargetIndex) : DraftMutation
    {
        public override string Op => "move-spec";
    }

    public sealed record CloneSpec(
        string ComponentId,
        string SpecId) : DraftMutation
    {
        public override string Op => "clone-spec";
    }

    public sealed record MoveSpecTo(
        string SourceComponentId,
        string SpecId,
        string TargetComponentId,
        int? TargetIndex = null) : DraftMutation
    {
        public override string Op => "move-spec-to";
    }

    public sealed record SetSpecContent(
        string ComponentId,
        string SpecId,
        BlueprintContentMode ContentMode,
        JsonElement? Data = null,
        string? BodyFile = null) : DraftMutation
    {
        public override string Op => "set-content";
    }
}

internal static class DraftMutationExecutor
{
    public static Result<DraftMutationOutcome> Execute(
        WorkspaceDraft draft,
        IWorkingDirectoryProvider workingDirectoryProvider,
        string fullWs,
        DraftMutation mutation)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(mutation);

        switch (mutation)
        {
            case DraftMutation.PatchMeta m:
                return draft.PatchMetadata(
                    m.Title, m.HasTitle,
                    m.Description, m.HasDescription,
                    m.WorkflowMode,
                    m.UsePdfExtraction, m.AllowPlaceholdersOnFinalize,
                    m.SourceText, m.HasSourceText,
                    m.Subject, m.HasSubject,
                    m.Topic, m.HasTopic);

            case DraftMutation.AddComponent m:
                return draft.AddComponent(m.Kind, m.Title);

            case DraftMutation.RenameComponent m:
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.Title))
                    return DraftErrors.InvalidInput("'rename-comp' requires componentId and a non-empty title.");
                return draft.RenameComponent(m.ComponentId, m.Title);

            case DraftMutation.RemoveComponent m:
                if (string.IsNullOrWhiteSpace(m.ComponentId))
                    return DraftErrors.InvalidInput("'rm-comp' requires componentId.");
                return draft.RemoveComponent(m.ComponentId);

            case DraftMutation.MoveComponent m:
                if (string.IsNullOrWhiteSpace(m.ComponentId))
                    return DraftErrors.InvalidInput("'move-comp' requires componentId.");
                return draft.MoveComponent(m.ComponentId, m.TargetIndex);

            case DraftMutation.AddSpec m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.Topic))
                    return DraftErrors.InvalidInput("'add-spec' requires componentId and topic.");

                BlueprintContentSource? content = null;
                if (m.ContentMode.HasValue)
                {
                    var contentRes = BuildValidatedContent(
                        workingDirectoryProvider, fullWs, m.ContentMode.Value, m.Data, m.BodyFile, topic: m.Topic);
                    if (!contentRes.IsSuccess) return contentRes.Error!;
                    content = contentRes.Value;
                }

                return draft.AddSpec(
                    m.ComponentId,
                    m.Topic,
                    m.Quantity <= 0 ? 1 : m.Quantity,
                    m.Subtype,
                    m.Modes,
                    m.Notes,
                    content,
                    m.SpecId);
            }

            case DraftMutation.UpdateSpec m:
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return DraftErrors.InvalidInput("'update-spec' requires componentId and specId.");
                return draft.UpdateSpec(
                    m.ComponentId,
                    m.SpecId,
                    m.Subtype, m.HasSubtype,
                    m.Notes, m.HasNotes,
                    m.Modes, m.HasModes);

            case DraftMutation.RemoveSpec m:
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return DraftErrors.InvalidInput("'rm-spec' requires componentId and specId.");
                return draft.RemoveSpec(m.ComponentId, m.SpecId);

            case DraftMutation.MoveSpec m:
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return DraftErrors.InvalidInput("'move-spec' requires componentId and specId.");
                return draft.MoveSpec(m.ComponentId, m.SpecId, m.TargetIndex);

            case DraftMutation.CloneSpec m:
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return DraftErrors.InvalidInput("'clone-spec' requires componentId and specId.");
                return draft.CloneSpec(m.ComponentId, m.SpecId);

            case DraftMutation.MoveSpecTo m:
                if (string.IsNullOrWhiteSpace(m.SourceComponentId) || string.IsNullOrWhiteSpace(m.SpecId) || string.IsNullOrWhiteSpace(m.TargetComponentId))
                    return DraftErrors.InvalidInput("'move-spec-to' requires sourceComponentId, specId, and targetComponentId.");
                return draft.MoveSpecTo(m.SourceComponentId, m.SpecId, m.TargetComponentId, m.TargetIndex);

            case DraftMutation.SetSpecContent m:
            {
                if (string.IsNullOrWhiteSpace(m.ComponentId) || string.IsNullOrWhiteSpace(m.SpecId))
                    return DraftErrors.InvalidInput("'set-content' requires componentId and specId.");

                var targetComp = draft.Components.FirstOrDefault(c => string.Equals(c.Id, m.ComponentId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (targetComp is null)
                    return DraftErrors.ComponentNotFound(m.ComponentId);
                var targetSpec = (targetComp.OrderedItems ?? []).FirstOrDefault(s => string.Equals(s.Id, m.SpecId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (targetSpec is null)
                    return DraftErrors.SpecNotFound(m.ComponentId, m.SpecId);

                var contentRes = BuildValidatedContent(
                    workingDirectoryProvider, fullWs, m.ContentMode, m.Data, m.BodyFile, topic: targetSpec.Topic);
                if (!contentRes.IsSuccess) return contentRes.Error!;
                return draft.SetSpecContent(m.ComponentId, m.SpecId, contentRes.Value);
            }

            default:
                return DraftErrors.InvalidOp(mutation.Op);
        }
    }

    private static readonly HashSet<string> BodyFileConflictingDataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "markdown", "body", "bodyFile", "content"
    };

    public static Result<BlueprintContentSource> BuildValidatedContent(
        IWorkingDirectoryProvider workingDirectoryProvider,
        string fullWs,
        BlueprintContentMode mode,
        JsonElement? data,
        string? bodyFile,
        bool requireFileExists = true,
        string? topic = null)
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
                if (!string.IsNullOrWhiteSpace(topic) && !Meloberry.Domain.ContentSpecs.ContentTopicCatalog.SupportsBodyFile(topic))
                {
                    return DraftErrors.InvalidInput(
                        $"Topic '{topic}' does not support '--body-file'. Markdown body files are only supported for: text, callout, table, link, diff.");
                }

                var mdRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                    workingDirectoryProvider, fullWs, bodyFile, isImage: false, requireExists: requireFileExists);
                if (!mdRes.IsSuccess) return mdRes.Error!;

                JsonElement? normalizedMeta = null;
                if (data is { ValueKind: JsonValueKind.Object } metaObj)
                {
                    foreach (var prop in metaObj.EnumerateObject())
                    {
                        if (BodyFileConflictingDataKeys.Contains(prop.Name))
                        {
                            return DraftErrors.InvalidInput(
                                $"Cannot combine inline body field '{prop.Name}' in '--data' with '--body-file'. Keep only non-body metadata in '--data' or omit '--body-file'.");
                        }
                    }

                    var normMetaRes = DraftValidationHelpers.NormalizeDataObjectFilePaths(
                        workingDirectoryProvider, fullWs, metaObj, requireExists: requireFileExists);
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
