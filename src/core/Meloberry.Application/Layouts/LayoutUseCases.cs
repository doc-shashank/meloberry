using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Layouts;

public sealed record GetLayoutBoundsQuery(string? TargetType = null);
public sealed record LayoutPropertyBoundDto(string TargetType, string Property, string ValueType, string CurrentValue, string DefaultValue, string AllowedBounds, string Description);
public sealed record LayoutBoundsResponse(IReadOnlyList<LayoutPropertyBoundDto> Properties);
public sealed record SetLayoutPropertyCommand(string TargetType, string Property, string Value);
public sealed record LayoutMutationResponse(string TargetIdOrType, string Property, string NormalizedValue);
public sealed record ResetLayoutProfileCommand(string TargetType, IReadOnlyList<string>? Keys = null);
public sealed record SaveLayoutProfilesCommand(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Profiles);
public sealed record SaveLayoutProfilesResponse(bool Saved, IReadOnlyList<string> UpdatedTargets, IReadOnlyList<string> Errors);
public sealed record GetLayoutEditorHtmlQuery(string InitialComponent = "text", LayoutEditorTransportMode TransportMode = LayoutEditorTransportMode.HostBridge, string? AppTheme = null);
public sealed record GetLayoutEditorHtmlResult(string Html, string InitialComponent);

public sealed class GetLayoutBoundsHandler(ILayoutRepository layoutRepository)
{
    public async Task<Result<LayoutBoundsResponse>> HandleAsync(GetLayoutBoundsQuery query, CancellationToken cancellationToken = default)
    {
        var targets = string.IsNullOrWhiteSpace(query.TargetType)
            ? LayoutBoundsCatalog.AllValidTargets
            : [query.TargetType.Trim().ToLowerInvariant()];

        foreach (var target in targets)
            if (!LayoutBoundsCatalog.IsValidTargetType(target)) return LayoutErrors.InvalidTargetType(target);

        var allProfiles = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        var items = new List<LayoutPropertyBoundDto>();
        foreach (var target in targets)
        {
            var profile = ResolveEffectiveProfile(allProfiles, target);
            foreach (var spec in LayoutBoundsCatalog.GetSpecsForTarget(target))
            {
                var (valueTypeText, boundsText) = spec.ValueType switch
                {
                    LayoutPropertyType.Integer => ("integer", $"{spec.MinValue}..{spec.MaxValue}"),
                    LayoutPropertyType.Boolean => ("boolean", "true | false"),
                    LayoutPropertyType.Color => ("color", "theme | #RRGGBB"),
                    _ => ("enum", string.Join(" | ", spec.AllowedValues))
                };
                items.Add(new LayoutPropertyBoundDto(target, spec.Name, valueTypeText,
                    profile.GetValue(spec.Name), spec.DefaultValue, boundsText, spec.Description));
            }
        }
        return new LayoutBoundsResponse(items);
    }

    internal static LayoutProfile ResolveEffectiveProfile(IReadOnlyDictionary<string, LayoutProfile> allProfiles, string target)
    {
        if (allProfiles.TryGetValue(target, out var existing))
            return existing;

        if (!LayoutBoundsCatalog.IsGlobalTarget(target) && !LayoutBoundsCatalog.IsBaseProfileTarget(target))
        {
            var baseTarget = LayoutBoundsCatalog.GetBaseProfileForTarget(target);
            if (allProfiles.TryGetValue(baseTarget, out var baseProfile))
                return LayoutProfile.Rehydrate(target, new Dictionary<string, string>(), baseProfile);
        }

        return LayoutProfile.CreateDefault(target).Value;
    }
}

public sealed class SetLayoutPropertyHandler(ILayoutRepository layoutRepository)
{
    public async Task<Result<LayoutMutationResponse>> HandleAsync(SetLayoutPropertyCommand command, CancellationToken cancellationToken = default)
    {
        var normalizedType = command.TargetType.Trim().ToLowerInvariant();
        if (!LayoutBoundsCatalog.IsValidTargetType(normalizedType)) return LayoutErrors.InvalidTargetType(command.TargetType);

        var resolved = LayoutBoundsCatalog.ValidateAndResolve(normalizedType, command.Property, command.Value);
        if (!resolved.IsSuccess) return resolved.Error!;

        var allProfiles = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        var profile = GetLayoutBoundsHandler.ResolveEffectiveProfile(allProfiles, normalizedType);
        profile.SetProperty(resolved.Value.CanonicalName, resolved.Value.Value);

        await layoutRepository.SaveProfilesAsync([profile], cancellationToken);
        return new LayoutMutationResponse(normalizedType, resolved.Value.CanonicalName, resolved.Value.Value);
    }
}

public sealed class SaveLayoutProfilesHandler(ILayoutRepository layoutRepository)
{
    public async Task<Result<SaveLayoutProfilesResponse>> HandleAsync(SaveLayoutProfilesCommand command, CancellationToken cancellationToken = default)
    {
        if (command.Profiles is null || command.Profiles.Count == 0)
            return new Error("Layout.EmptyUpdate", "Provide at least one profile update.", ErrorType.Validation);

        var errors = new List<string>();
        var validatedUpdates = new List<(string Target, string CanonicalKey, string NormalizedValue)>();

        foreach (var (rawTarget, propMap) in command.Profiles)
        {
            var normalizedTarget = rawTarget.Trim().ToLowerInvariant();
            if (!LayoutBoundsCatalog.IsValidTargetType(normalizedTarget))
            {
                errors.Add($"{rawTarget}: {LayoutErrors.InvalidTargetType(rawTarget).Description}");
                continue;
            }

            if (propMap is null)
            {
                errors.Add($"{normalizedTarget}: Profile update must be a key/value object.");
                continue;
            }

            foreach (var (propName, rawVal) in propMap)
            {
                var res = LayoutBoundsCatalog.ValidateAndResolve(normalizedTarget, propName, rawVal ?? string.Empty);
                if (!res.IsSuccess)
                    errors.Add($"{normalizedTarget}.{propName}: {res.Error!.Description}");
                else
                    validatedUpdates.Add((normalizedTarget, res.Value.CanonicalName, res.Value.Value));
            }
        }

        if (errors.Count > 0)
            return new SaveLayoutProfilesResponse(Saved: false, UpdatedTargets: [], Errors: errors);

        if (validatedUpdates.Count == 0)
            return new SaveLayoutProfilesResponse(Saved: true, UpdatedTargets: [], Errors: []);

        var allProfiles = new Dictionary<string, LayoutProfile>(
            await layoutRepository.GetAllProfilesAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        var modifiedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var orderedUpdates = validatedUpdates
            .OrderBy(u => LayoutBoundsCatalog.IsGlobalTarget(u.Target) || LayoutBoundsCatalog.IsBaseProfileTarget(u.Target) ? 0 : 1);

        foreach (var (target, canonicalKey, normalizedValue) in orderedUpdates)
        {
            if (!allProfiles.TryGetValue(target, out var profile))
            {
                profile = GetLayoutBoundsHandler.ResolveEffectiveProfile(allProfiles, target);
                allProfiles[target] = profile;
            }

            profile.SetProperty(canonicalKey, normalizedValue);
            modifiedTargets.Add(target);
        }

        var toSave = modifiedTargets.Select(t => allProfiles[t]).ToList();
        await layoutRepository.SaveProfilesAsync(toSave, cancellationToken);
        return new SaveLayoutProfilesResponse(Saved: true, UpdatedTargets: [.. modifiedTargets], Errors: []);
    }
}

public sealed class GetLayoutEditorHtmlHandler(
    ILayoutEditorPageBuilder pageBuilder,
    IHostMetadataProvider metadataProvider)
{
    public Task<Result<GetLayoutEditorHtmlResult>> HandleAsync(
        GetLayoutEditorHtmlQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var initial = string.IsNullOrWhiteSpace(query.InitialComponent) ? "text" : query.InitialComponent.Trim();
        var html = pageBuilder.BuildHtml(initial, metadataProvider.GetMetadata(), csrfToken: null, query.TransportMode, query.AppTheme);
        return Task.FromResult(Result<GetLayoutEditorHtmlResult>.Success(new GetLayoutEditorHtmlResult(html, initial)));
    }
}

public sealed class ResetLayoutProfileHandler(ILayoutRepository layoutRepository)
{
    public async Task<Result<LayoutProfile>> HandleAsync(ResetLayoutProfileCommand command, CancellationToken cancellationToken = default)
    {
        var normalizedType = command.TargetType.Trim().ToLowerInvariant();
        if (!LayoutBoundsCatalog.IsValidTargetType(normalizedType)) return LayoutErrors.InvalidTargetType(command.TargetType);

        var defaults = LayoutProfile.CreateDefault(normalizedType).Value;
        var canonicalKeysToReset = new List<string>();

        if (command.Keys is not null)
        {
            if (command.Keys.Count == 0)
                return new Error("Layout.EmptyResetKeys", "Specify at least one property key to reset, or omit 'keys' to reset the entire profile.", ErrorType.Validation);

            foreach (var key in command.Keys)
            {
                if (string.IsNullOrWhiteSpace(key) || !LayoutBoundsCatalog.IsValidPropertyForTarget(normalizedType, key))
                    return LayoutErrors.UnknownProperty(normalizedType, key ?? string.Empty);

                var canonical = LayoutBoundsCatalog.GetCanonicalPropertyName(normalizedType, key);
                if (!canonicalKeysToReset.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                    canonicalKeysToReset.Add(canonical);
            }
        }
        else
        {
            canonicalKeysToReset.AddRange(defaults.Values.Keys);
        }

        var allProfiles = new Dictionary<string, LayoutProfile>(
            await layoutRepository.GetAllProfilesAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        bool isTier2 = !LayoutBoundsCatalog.IsGlobalTarget(normalizedType) &&
                       !LayoutBoundsCatalog.IsBaseProfileTarget(normalizedType);

        LayoutProfile inheritedProfile;
        if (isTier2)
        {
            var baseTarget = LayoutBoundsCatalog.GetBaseProfileForTarget(normalizedType);
            allProfiles.TryGetValue(baseTarget, out var baseProfile);
            inheritedProfile = LayoutProfile.Rehydrate(normalizedType, new Dictionary<string, string>(), baseProfile);
        }
        else
        {
            inheritedProfile = defaults;
        }

        if (command.Keys is null)
        {
            if (isTier2)
            {
                await layoutRepository.DeleteProfileAsync(normalizedType, cancellationToken);
                return inheritedProfile;
            }

            await layoutRepository.SaveProfilesAsync([defaults], cancellationToken);
            return defaults;
        }

        var updated = allProfiles.TryGetValue(normalizedType, out var existing)
            ? existing
            : GetLayoutBoundsHandler.ResolveEffectiveProfile(allProfiles, normalizedType);
        allProfiles[normalizedType] = updated;

        foreach (var canonical in canonicalKeysToReset)
            updated.SetProperty(canonical, inheritedProfile.GetValue(canonical));

        if (isTier2 && ProfilesMatch(updated, inheritedProfile))
        {
            await layoutRepository.DeleteProfileAsync(normalizedType, cancellationToken);
            return inheritedProfile;
        }

        await layoutRepository.SaveProfilesAsync([updated], cancellationToken);
        return updated;
    }

    private static bool ProfilesMatch(LayoutProfile a, LayoutProfile b)
    {
        if (a.Values.Count != b.Values.Count)
            return false;
        foreach (var (key, val) in a.Values)
        {
            if (!string.Equals(val, b.GetValue(key), StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
