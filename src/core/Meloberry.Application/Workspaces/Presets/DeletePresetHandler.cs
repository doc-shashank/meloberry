using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public sealed record DeletePresetCommand(string PresetId);
public sealed record DeletePresetResponse(string PresetId, bool Deleted);

public sealed class DeletePresetHandler(IPresetRepository presetRepository)
{
    public async Task<Result<DeletePresetResponse>> HandleAsync(DeletePresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.PresetId))
            return PresetErrors.InvalidInput("Preset ID is required.");

        var id = command.PresetId.Trim();
        if (BuiltInPresetsCatalog.IsBuiltInId(id))
            return PresetErrors.BuiltInProtected(id);

        bool deleted = await presetRepository.DeleteCustomPresetAsync(id, cancellationToken);
        if (!deleted)
            return PresetErrors.NotFound(id);

        return new DeletePresetResponse(id, true);
    }
}
