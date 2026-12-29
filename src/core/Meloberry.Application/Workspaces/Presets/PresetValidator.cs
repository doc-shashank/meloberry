using System.Text.RegularExpressions;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public sealed partial class PresetValidator(IContentSpecRegistry contentSpecRegistry)
{
    public const int MaxPresetNameLength = 120;

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentIdRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex SpecIdRegex();

    public Result ValidateWorkflowPreset(WorkflowPreset? preset, bool requireCustomIdProtection)
    {
        if (preset is null)
            return PresetErrors.ValidationFailed("Workflow preset payload is required.");

        if (string.IsNullOrWhiteSpace(preset.Name))
            return PresetErrors.ValidationFailed("Workflow preset requires a non-empty 'name'.");

        var trimmedName = preset.Name.Trim();
        if (trimmedName.Length > MaxPresetNameLength)
            return PresetErrors.ValidationFailed($"Workflow preset 'name' exceeds maximum length of {MaxPresetNameLength} characters.");

        if (requireCustomIdProtection &&
            !string.IsNullOrWhiteSpace(preset.Id) &&
            BuiltInPresetsCatalog.IsBuiltInId(preset.Id))
        {
            return PresetErrors.BuiltInProtected(preset.Id.Trim());
        }

        if (preset.Components is null || preset.Components.Count == 0)
            return PresetErrors.ValidationFailed("Workflow preset must contain at least one component.");

        var usedComponentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < preset.Components.Count; i++)
        {
            var component = preset.Components[i];
            var compRes = ValidateComponentPreset(component);
            if (!compRes.IsSuccess)
                return compRes.Error!;

            if (!string.IsNullOrWhiteSpace(component.Id))
            {
                var compId = component.Id.Trim();
                if (!usedComponentIds.Add(compId))
                    return PresetErrors.ValidationFailed($"Duplicate component id '{compId}' in workflow preset '{trimmedName}'.");
            }
        }

        return Result.Success();
    }

    public Result ValidateComponentPreset(PresetComponent? component)
    {
        if (component is null)
            return PresetErrors.ValidationFailed("Component preset payload is required.");

        if (!Enum.IsDefined(typeof(ComponentKind), component.Kind))
            return PresetErrors.ValidationFailed($"Invalid component kind '{component.Kind}'.");

        if (string.IsNullOrWhiteSpace(component.Title))
            return PresetErrors.ValidationFailed("Component preset requires a non-empty 'title'.");

        if (!string.IsNullOrWhiteSpace(component.Id))
        {
            var compId = component.Id.Trim();
            if (!ComponentIdRegex().IsMatch(compId))
            {
                return PresetErrors.ValidationFailed(
                    $"Invalid component id '{compId}'. Expected pattern ^[a-zA-Z0-9][a-zA-Z0-9_-]{{0,63}}$.");
            }
        }

        var items = component.OrderedItems;
        if (items is null || items.Count == 0)
            return Result.Success();

        var usedSpecIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item is null)
                return PresetErrors.ValidationFailed($"Preset component '{component.Title}' contains a null spec item at index {i}.");

            if (string.IsNullOrWhiteSpace(item.Topic))
                return PresetErrors.ValidationFailed($"Spec item at index {i} in component '{component.Title}' requires a non-empty 'topic'.");

            var topic = item.Topic.Trim();
            if (!contentSpecRegistry.TryGetByTopic(topic, out var module))
                return PresetErrors.ValidationFailed($"Unknown content spec topic '{topic}' in component '{component.Title}'.");

            if (component.Kind == ComponentKind.Article && !string.Equals(module.Category, "block", StringComparison.OrdinalIgnoreCase))
            {
                return PresetErrors.ValidationFailed(
                    $"Topic '{module.Topic}' (category '{module.Category}') is not permitted inside an article component.");
            }

            if (component.Kind == ComponentKind.Quiz && !string.Equals(module.Category, "question", StringComparison.OrdinalIgnoreCase))
            {
                return PresetErrors.ValidationFailed(
                    $"Topic '{module.Topic}' (category '{module.Category}') is not permitted inside a quiz component.");
            }

            if (item.StageIndex < 0)
            {
                return PresetErrors.ValidationFailed(
                    $"Invalid stageIndex '{item.StageIndex}' for topic '{module.Topic}' in component '{component.Title}'. Stage index must be >= 0.");
            }

            if (!string.IsNullOrWhiteSpace(item.Id))
            {
                var normSpecId = item.Id.Trim().ToLowerInvariant();
                if (!SpecIdRegex().IsMatch(normSpecId))
                {
                    return PresetErrors.ValidationFailed(
                        $"Invalid spec id '{item.Id}' in component '{component.Title}'. Expected pattern {RefKeyValidator.Pattern}.");
                }

                if (RefKeyValidator.IsReservedPositionalSlug(normSpecId))
                {
                    return PresetErrors.ValidationFailed(
                        $"Spec id '{item.Id}' in component '{component.Title}' is a reserved positional slug (c<n> or q<n>).");
                }

                if (!usedSpecIds.Add(normSpecId))
                {
                    return PresetErrors.ValidationFailed(
                        $"Duplicate spec id '{item.Id}' in component '{component.Title}'.");
                }
            }

            var subtypeRes = ValidateSubtype(module, item.Subtype, component.Title);
            if (!subtypeRes.IsSuccess)
                return subtypeRes.Error!;
        }

        return Result.Success();
    }

    public Result ValidatePresetFile(MbyPresetFile? file, bool requireCustomIdProtection)
    {
        if (file is null)
            return PresetErrors.InvalidFile("Preset file payload is required.");

        if (file.FormatVersion != 0)
            return PresetErrors.InvalidFile($"Unsupported formatVersion '{file.FormatVersion}'. Expected 0.");

        if (string.IsNullOrWhiteSpace(file.Name))
            return PresetErrors.ValidationFailed("Preset requires a non-empty 'name'.");

        if (file.Name.Trim().Length > MaxPresetNameLength)
            return PresetErrors.ValidationFailed($"Preset 'name' exceeds maximum length of {MaxPresetNameLength} characters.");

        return file.Scope switch
        {
            PresetFileScope.Component => file.ComponentPreset is null
                ? PresetErrors.InvalidFile("Component preset requires 'componentPreset'.")
                : ValidateComponentPreset(file.ComponentPreset),
            PresetFileScope.Workflow => file.WorkflowPreset is null
                ? PresetErrors.InvalidFile("Workflow preset requires 'workflowPreset'.")
                : ValidateWorkflowPreset(file.WorkflowPreset, requireCustomIdProtection),
            _ => PresetErrors.InvalidFile($"Unsupported preset scope '{file.Scope}'.")
        };
    }

    private static Result ValidateSubtype(IContentSpecModule module, string? subtype, string componentTitle)
    {
        if (string.IsNullOrWhiteSpace(subtype))
            return Result.Success();

        var tokens = subtype.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return Result.Success();

        if (module.ModeGroups.Count == 0)
        {
            return PresetErrors.ValidationFailed(
                $"Topic '{module.Topic}' in component '{componentTitle}' does not accept subtype tokens, but received '{subtype.Trim()}'.");
        }

        var tokenToGroup = new Dictionary<string, (int GroupIndex, SchemaModeGroupSpec Group)>(StringComparer.OrdinalIgnoreCase);
        for (int g = 0; g < module.ModeGroups.Count; g++)
        {
            var group = module.ModeGroups[g];
            foreach (var option in group.Options)
                tokenToGroup[option.Key] = (g, group);
        }

        var selectedBySingleGroup = new Dictionary<int, string>();
        foreach (var token in tokens)
        {
            if (!tokenToGroup.TryGetValue(token, out var match))
            {
                return PresetErrors.ValidationFailed(
                    $"Unknown subtype token '{token}' for topic '{module.Topic}' in component '{componentTitle}'.");
            }

            if (!match.Group.MultiSelect)
            {
                if (selectedBySingleGroup.TryGetValue(match.GroupIndex, out var previous) &&
                    !string.Equals(previous, token, StringComparison.OrdinalIgnoreCase))
                {
                    return PresetErrors.ValidationFailed(
                        $"Conflicting subtype tokens '{previous}' and '{token}' in single-select group '{match.Group.FieldName}' for topic '{module.Topic}'.");
                }

                selectedBySingleGroup[match.GroupIndex] = token;
            }
        }

        return Result.Success();
    }
}
