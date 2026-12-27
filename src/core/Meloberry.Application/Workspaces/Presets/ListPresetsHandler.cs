using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public sealed record ListPresetsResponse(IReadOnlyList<WorkflowPreset> Presets);

public sealed class ListPresetsHandler(IPresetRepository presetRepository)
{
    public async Task<Result<ListPresetsResponse>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var custom = await presetRepository.ListCustomPresetsAsync(cancellationToken);
        var normalizedCustom = custom
            .Where(p => !BuiltInPresetsCatalog.IsBuiltInId(p.Id))
            .Select(p => PresetNormalizationHelpers.NormalizeWorkflowPreset(p, isBuiltIn: false))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var all = new List<WorkflowPreset>(BuiltInPresetsCatalog.All.Count + normalizedCustom.Count);
        all.AddRange(BuiltInPresetsCatalog.All);
        all.AddRange(normalizedCustom);

        return new ListPresetsResponse(all);
    }
}
