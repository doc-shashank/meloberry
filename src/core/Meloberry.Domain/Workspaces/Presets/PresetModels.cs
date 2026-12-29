using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Workspaces.Presets;

public enum PresetFileScope
{
    Workflow,
    Component
}

public sealed record PresetSpecItem(
    string Id,
    string Topic,
    int InstanceNumber,
    string? Subtype = null,
    string? Notes = null,
    int StageIndex = 0);

public sealed record PresetComponent(
    string Id,
    ComponentKind Kind,
    string Title,
    IReadOnlyList<PresetSpecItem>? OrderedItems = null);

public sealed record WorkflowPreset(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<PresetComponent>? Components = null,
    bool IsBuiltIn = false);

public sealed record MbyPresetFile(
    int FormatVersion,
    PresetFileScope Scope,
    string Name,
    string? Description = null,
    WorkflowPreset? WorkflowPreset = null,
    PresetComponent? ComponentPreset = null);

public static class PresetErrors
{
    public static Error NotFound(string idOrPath) =>
        new("Preset.NotFound", $"Preset '{idOrPath}' was not found.", ErrorType.NotFound);

    public static Error BuiltInProtected(string id) =>
        new("Preset.BuiltInProtected", $"Built-in preset '{id}' cannot be modified or deleted.", ErrorType.Conflict);

    public static Error InvalidFile(string reason) =>
        new("Preset.InvalidFile", $"Invalid '.mbypreset' file: {reason}", ErrorType.Validation);

    public static Error InvalidInput(string reason) =>
        new("Preset.InvalidInput", reason, ErrorType.Validation);

    public static Error ScopeMismatch(string reason) =>
        new("Preset.ScopeMismatch", reason, ErrorType.Validation);

    public static Error ComponentKindMismatch(string componentId, ComponentKind expected, ComponentKind actual) =>
        new("Preset.ComponentKindMismatch",
            $"Component '{componentId}' is a {expected} component and cannot accept a {actual} component preset.",
            ErrorType.Validation);

    public static Error OverwriteRequiresForce(string targetDescription) =>
        new("Preset.OverwriteRequiresForce",
            $"Applying this preset to {targetDescription} will permanently replace existing authored content with empty PendingSpecs placeholders, which may lead to unintended outcomes.",
            ErrorType.Conflict,
            Hint: "Re-run with '--force' (CLI) or 'force: true' (Studio RPC) only if you intend to discard and replace existing authored content.");

    public static Error ValidationFailed(string reason) =>
        new("Preset.ValidationFailed", reason, ErrorType.Validation);
}
