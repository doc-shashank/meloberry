using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

internal static class PresetNormalizationHelpers
{
    public static WorkflowPreset NormalizeWorkflowPreset(WorkflowPreset preset, bool isBuiltIn, bool stripContent = false)
    {
        var id = string.IsNullOrWhiteSpace(preset.Id)
            ? $"custom-{RefKeyValidator.Slugify(preset.Name, "preset")}-{Guid.NewGuid().ToString("N")[..6]}"
            : preset.Id.Trim();
        var name = string.IsNullOrWhiteSpace(preset.Name) ? "Untitled Preset" : preset.Name.Trim();
        var desc = (preset.Description ?? string.Empty).Trim();

        IReadOnlyList<BlueprintComponent> comps = preset.Components is { Count: > 0 }
            ? preset.Components.Select(c => stripContent ? StripContent(NormalizeComponent(c)) : NormalizeComponent(c)).ToList()
            : [];

        return new WorkflowPreset(
            Id: id,
            Name: name,
            Description: desc,
            Components: comps,
            IsBuiltIn: isBuiltIn);
    }

    public static BlueprintComponent NormalizeComponent(BlueprintComponent comp) =>
        comp with { OrderedItems = (comp.OrderedItems ?? []).ToList() };

    public static BlueprintComponent StripContent(BlueprintComponent comp) =>
        comp with
        {
            OrderedItems = (comp.OrderedItems ?? [])
                .Select(i => i with { Content = null })
                .ToList()
        };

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
