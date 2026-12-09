using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Drafting.Presets;

public enum PresetFileScope { Workflow, Component }

public sealed record WorkflowPreset(
    string Id,
    string Name,
    string Description,
    BlueprintContainerKind Container,
    IReadOnlyList<BlueprintSelection>? Selections = null,
    IReadOnlyList<BlueprintComponent>? Components = null,
    bool IsBuiltIn = false);

public sealed record MbyPresetFile(
    int FormatVersion,
    PresetFileScope Scope,
    string Name,
    string? Description = null,
    WorkflowPreset? WorkflowPreset = null,
    BlueprintComponent? ComponentPreset = null);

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

    public static Error ComponentKindMismatch(string componentId, BlueprintComponentKind expected, BlueprintComponentKind actual) =>
        new("Preset.ComponentKindMismatch",
            $"Component '{componentId}' is a {expected} component and cannot accept a {actual} component preset.",
            ErrorType.Validation);
}
