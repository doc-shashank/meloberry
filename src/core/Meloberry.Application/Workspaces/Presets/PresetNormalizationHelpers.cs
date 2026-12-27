using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

internal static class PresetNormalizationHelpers
{
    public static WorkflowPreset NormalizeWorkflowPreset(WorkflowPreset preset, bool isBuiltIn)
    {
        var id = string.IsNullOrWhiteSpace(preset.Id)
            ? $"custom-{RefKeyValidator.Slugify(preset.Name, "preset")}-{Guid.NewGuid().ToString("N")[..6]}"
            : preset.Id.Trim();
        var name = string.IsNullOrWhiteSpace(preset.Name) ? "Untitled Preset" : preset.Name.Trim();
        var desc = (preset.Description ?? string.Empty).Trim();

        IReadOnlyList<PresetComponent> comps = preset.Components is { Count: > 0 }
            ? preset.Components.Select(NormalizeComponent).ToList()
            : [];

        return new WorkflowPreset(
            Id: id,
            Name: name,
            Description: desc,
            Components: comps,
            IsBuiltIn: isBuiltIn);
    }

    public static PresetComponent NormalizeComponent(PresetComponent comp) =>
        comp with { OrderedItems = (comp.OrderedItems ?? []).ToList() };

    public static bool IsSameDirectory(string filePath, string targetDirectory)
    {
        var fileDir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (string.IsNullOrWhiteSpace(fileDir)) return false;
        var normFileDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fileDir));
        var normTargetDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(normFileDir, normTargetDir, cmp);
    }
}
