using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Drafting.Drafts;

public enum DraftWorkflowMode { Direct, LiveAgent, ClassicPrompt }

public enum DraftAuthoringFormat { MarkdownDirectory, SingleMarkdown, Json }

public enum DraftExportTarget { WebApp, Mbypkg, Both }

public sealed record DraftSourceAttachment(
    string Name,
    string RelativePath,
    string? Kind = null,
    long? SizeBytes = null);

public sealed record DraftSpecReadinessItem(
    string ComponentId,
    string ComponentTitle,
    string SpecId,
    string Topic,
    int InstanceNumber,
    string? Subtype,
    bool IsFilled,
    BlueprintContentMode ContentMode,
    string? Reason = null,
    bool IsValid = true,
    string? ValidationErrorCode = null);

public sealed record DraftComponentReadiness(
    string ComponentId,
    string Title,
    BlueprintComponentKind Kind,
    int TotalSpecs,
    int FilledSpecs,
    bool IsReady,
    IReadOnlyList<DraftSpecReadinessItem> Specs);

public sealed record DraftReadinessReport(
    bool IsReady,
    int TotalSpecs,
    int FilledSpecs,
    int MissingSpecs,
    IReadOnlyList<DraftComponentReadiness> Components,
    int InvalidSpecs = 0);

public sealed record WorkspaceDraftSnapshot(
    BlueprintContainerKind Container = BlueprintContainerKind.Session,
    string? Title = null,
    string? Description = null,
    DraftWorkflowMode WorkflowMode = DraftWorkflowMode.Direct,
    DraftAuthoringFormat AuthoringFormat = DraftAuthoringFormat.MarkdownDirectory,
    string? WorkingDirectory = null,
    string? SourceText = null,
    IReadOnlyList<DraftSourceAttachment>? Attachments = null,
    IReadOnlyList<string>? CopiedFolders = null,
    IReadOnlyList<BlueprintComponent>? Components = null,
    bool UseMelomgForPdfs = false,
    bool AllowPlaceholdersOnFinalize = false,
    bool AgentsMdExists = false,
    IReadOnlyList<BlueprintSelection>? Selections = null);

public sealed record DraftMutationOutcome(
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId,
    WorkspaceDraftSnapshot Draft);

public static class DraftErrors
{
    public static Error WorkspaceNotFound(string path) =>
        new("Draft.WorkspaceNotFound", $"Workspace directory '{path}' does not exist.", ErrorType.NotFound);

    public static Error ComponentNotFound(string componentId) =>
        new("Draft.ComponentNotFound", $"Draft component '{componentId}' was not found.", ErrorType.NotFound);

    public static Error SpecNotFound(string componentId, string specId) =>
        new("Draft.SpecNotFound", $"Spec '{specId}' was not found in component '{componentId}'.", ErrorType.NotFound);

    public static Error InvalidOp(string op) =>
        new("Draft.InvalidOp", $"Unsupported draft mutation operation '{op}'.", ErrorType.Validation);

    public static Error InvalidTopic(
        string topic,
        BlueprintComponentKind kind,
        string? componentId = null,
        string? componentTitle = null)
    {
        var normalized = (topic ?? string.Empty).Trim().ToLowerInvariant();
        var compLabel = !string.IsNullOrWhiteSpace(componentId) && !string.IsNullOrWhiteSpace(componentTitle)
            ? $"{kind} component '{componentId}' ('{componentTitle}')"
            : !string.IsNullOrWhiteSpace(componentId)
                ? $"{kind} component '{componentId}'"
                : $"a {kind} component";

        var oppositeKind = kind == BlueprintComponentKind.Article
            ? BlueprintComponentKind.Quiz
            : BlueprintComponentKind.Article;
        var oppositeLabel = oppositeKind.ToString().ToLowerInvariant();

        string hint;
        if (ContentTopicCatalog.IsValidTopicForKind(oppositeKind, normalized))
        {
            hint = $"Topic '{normalized}' is a {oppositeLabel}-only topic. Add it to a '{oppositeLabel}' component instead.";
        }
        else
        {
            var validTopics = kind == BlueprintComponentKind.Article
                ? ContentTopicCatalog.ArticleTopics
                : ContentTopicCatalog.QuizTopics;
            hint = $"Valid {kind.ToString().ToLowerInvariant()} topics: {string.Join(", ", validTopics)}.";
        }

        return new("Draft.InvalidTopic", $"Topic '{topic}' is not valid for {compLabel}.", ErrorType.Validation, Hint: hint);
    }

    public static Error ComponentKindMismatch(string sourceId, BlueprintComponentKind sourceKind, string targetId, BlueprintComponentKind targetKind) =>
        new("Draft.ComponentKindMismatch",
            $"Cannot move spec from {sourceKind} component '{sourceId}' to {targetKind} component '{targetId}'.",
            ErrorType.Validation);

    public static Error InvalidIndex(int index, int maxExclusive) =>
        new("Draft.InvalidIndex",
            maxExclusive <= 0
                ? $"Target index {index} is out of range for an empty collection."
                : $"Target index {index} is out of range. Expected 0..{maxExclusive - 1}.",
            ErrorType.Validation);

    public static Error InvalidPath(string path, string reason) =>
        new("Draft.InvalidPath", $"Invalid workspace file path '{path}': {reason}", ErrorType.Validation);

    public static Error InvalidExtension(string path, string expected) =>
        new("Draft.InvalidExtension", $"File '{path}' has an unsupported extension. Expected {expected}.", ErrorType.Validation);

    public static Error FileNotFound(string path) =>
        new("Draft.FileNotFound", $"Referenced workspace file '{path}' was not found.", ErrorType.NotFound);

    public static Error InvalidDraft(string reason) =>
        new("Draft.InvalidDraft", reason, ErrorType.Validation);
}

public static class DraftDisplayLabels
{
    public static string FormatContainerLabel(BlueprintContainerKind kind, bool includeStudySubtitle = false) =>
        includeStudySubtitle ? "Study Session (Articles + Quizzes)" : "Study Session";

    public static string FormatAuthoringLabel(DraftAuthoringFormat fmt, bool includePaths = false) => fmt switch
    {
        DraftAuthoringFormat.SingleMarkdown => includePaths ? "Single Markdown File (`./study.md`)" : "Single Markdown",
        DraftAuthoringFormat.Json => includePaths ? "JSON (`./spec.json`)" : "JSON",
        _ => includePaths ? "Modular Markdown Directory (`./study_src/`)" : "Modular Markdown Directory"
    };

    public static string FormatWorkflowLabel(DraftWorkflowMode mode) => mode switch
    {
        DraftWorkflowMode.LiveAgent => "Live Agent",
        DraftWorkflowMode.ClassicPrompt => "Classic Prompt",
        _ => "Direct Build"
    };
}
