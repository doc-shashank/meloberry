using System.Text.Json;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Workspaces;

public enum SessionWorkflowMode
{
    Direct,
    LiveAgent
}

public sealed record SessionSpecContent(
    SpecContentMode Mode = SpecContentMode.None,
    JsonElement? Data = null,
    string? BodyFile = null);

public sealed record SessionEditorSpecItem(
    string Id,
    string Topic,
    int InstanceNumber,
    string? Subtype = null,
    SessionSpecContent? Content = null,
    string? Notes = null,
    int StageIndex = 0,
    string? RefKey = null,
    bool IsValid = true,
    string? ValidationErrorCode = null,
    string? ValidationError = null);

public sealed record SessionEditorComponent(
    string Id,
    ComponentKind Kind,
    string Title,
    IReadOnlyList<SessionEditorSpecItem> OrderedItems);

public sealed record SessionStudioMetadata(
    string? SourceText = null,
    bool UsePdfExtraction = false,
    SessionWorkflowMode WorkflowMode = SessionWorkflowMode.Direct);

public sealed record SessionEditorSnapshot(
    string SessionId,
    string? Title = null,
    string? Description = null,
    SessionWorkflowMode WorkflowMode = SessionWorkflowMode.Direct,
    string? WorkingDirectory = null,
    string? SourceText = null,
    IReadOnlyList<SessionEditorComponent>? Components = null,
    bool UsePdfExtraction = false,
    bool AgentsMdExists = false,
    string? Subject = null,
    string? Topic = null,
    int PendingSpecCount = 0);

public sealed record SessionSpecReadinessItem(
    string ComponentId,
    string ComponentTitle,
    string SpecId,
    string Topic,
    int InstanceNumber,
    string? Subtype,
    bool IsFilled,
    SpecContentMode ContentMode,
    string? Reason = null,
    bool IsValid = true,
    string? ValidationErrorCode = null);

public sealed record SessionComponentReadiness(
    string ComponentId,
    string Title,
    ComponentKind Kind,
    int TotalSpecs,
    int FilledSpecs,
    bool IsReady,
    IReadOnlyList<SessionSpecReadinessItem> Specs);

public sealed record SessionReadinessIssue(
    string Path,
    string Code,
    string Message,
    string? ComponentId = null,
    string? SpecId = null,
    string? Hint = null);

public sealed record SessionReadinessReport(
    bool IsReady,
    int TotalSpecs,
    int FilledSpecs,
    int MissingSpecs,
    IReadOnlyList<SessionComponentReadiness> Components,
    int InvalidSpecs = 0,
    IReadOnlyList<DiagnosticWarning>? Warnings = null,
    IReadOnlyList<SessionReadinessIssue>? Issues = null);

public sealed record SessionMutationOutcome(
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId,
    SessionEditorSnapshot Session,
    SessionReadinessReport? Readiness = null);

public static class SessionAuthoringErrors
{
    public const string DefaultTitle = "Untitled Study Session";

    public static Error WorkspaceNotFound(string path) =>
        new("Session.WorkspaceNotFound", $"Workspace directory '{path}' does not exist.", ErrorType.NotFound);

    public static Error ComponentNotFound(string componentId) =>
        new("Session.ComponentNotFound", $"Component '{componentId}' was not found.", ErrorType.NotFound);

    public static Error SpecNotFound(string componentId, string specId) =>
        new("Session.SpecNotFound", $"Spec '{specId}' was not found in component '{componentId}'.", ErrorType.NotFound);

    public static Error InvalidOp(string op) =>
        new("Session.InvalidOp", $"Unsupported session mutation operation '{op}'.", ErrorType.Validation);

    public static Error InvalidInput(string reason) =>
        new("Session.InvalidInput", reason, ErrorType.Validation);

    public static Error InvalidEnumValue(string fieldName, string rawValue, string allowedValues) =>
        new("Session.InvalidEnumValue", $"Invalid {fieldName} '{rawValue}'. Allowed values: {allowedValues}.", ErrorType.Validation);

    public static Error InvalidTopic(
        string topic,
        ComponentKind kind,
        string? componentId = null,
        string? componentTitle = null)
    {
        var normalized = (topic ?? string.Empty).Trim().ToLowerInvariant();
        var compLabel = !string.IsNullOrWhiteSpace(componentId) && !string.IsNullOrWhiteSpace(componentTitle)
            ? $"{kind} component '{componentId}' ('{componentTitle}')"
            : !string.IsNullOrWhiteSpace(componentId)
                ? $"{kind} component '{componentId}'"
                : $"a {kind} component";

        string hint;
        if (kind == ComponentKind.CaseStudy)
        {
            hint = $"Valid case-study topics: {string.Join(", ", ContentTopicCatalog.AllTopics)}.";
        }
        else
        {
            var oppositeKind = kind == ComponentKind.Article ? ComponentKind.Quiz : ComponentKind.Article;
            var oppositeLabel = oppositeKind.ToString().ToLowerInvariant();
            if (IsValidTopicForKind(normalized, oppositeKind))
            {
                hint = $"Topic '{normalized}' is a {oppositeLabel}-only topic. Add it to a '{oppositeLabel}' component instead.";
            }
            else
            {
                var validTopics = kind == ComponentKind.Article
                    ? ContentTopicCatalog.ArticleTopics
                    : ContentTopicCatalog.QuizTopics;
                hint = $"Valid {kind.ToString().ToLowerInvariant()} topics: {string.Join(", ", validTopics)}.";
            }
        }

        return new("Session.InvalidTopic", $"Topic '{topic}' is not valid for {compLabel}.", ErrorType.Validation, Hint: hint);
    }

    public static Error ComponentKindMismatch(string sourceId, ComponentKind sourceKind, string targetId, ComponentKind targetKind) =>
        new("Session.ComponentKindMismatch",
            $"Cannot move spec from {sourceKind} component '{sourceId}' to {targetKind} component '{targetId}'.",
            ErrorType.Validation);

    public static Error InvalidIndex(int index, int maxExclusive) =>
        new("Session.InvalidIndex",
            maxExclusive <= 0
                ? $"Target index {index} is out of range for an empty collection."
                : $"Target index {index} is out of range. Expected 0..{maxExclusive - 1}.",
            ErrorType.Validation);

    public static Error InvalidPath(string path, string reason) =>
        new("Session.InvalidPath", $"Invalid workspace file path '{path}': {reason}", ErrorType.Validation);

    public static Error InvalidExtension(string path, string expected) =>
        new("Session.InvalidExtension", $"File '{path}' has an unsupported extension. Expected {expected}.", ErrorType.Validation);

    public static Error FileNotFound(string path) =>
        new("File.NotFound", $"Referenced workspace file '{path}' was not found.", ErrorType.NotFound);

    public static bool IsValidTopicForKind(string? topic, ComponentKind kind)
    {
        if (string.IsNullOrWhiteSpace(topic)) return false;
        var norm = topic.Trim().ToLowerInvariant();
        return kind switch
        {
            ComponentKind.Article => ContentTopicCatalog.IsArticleTopic(norm),
            ComponentKind.Quiz => ContentTopicCatalog.IsQuizTopic(norm),
            ComponentKind.CaseStudy => ContentTopicCatalog.IsArticleTopic(norm) || ContentTopicCatalog.IsQuizTopic(norm),
            _ => false
        };
    }
}
