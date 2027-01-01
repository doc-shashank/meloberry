using Meloberry.Domain.Layouts;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal static class WebLayoutResolver
{
    internal static Dictionary<string, Dictionary<string, string>> BuildProfilesMap(IReadOnlyDictionary<string, LayoutProfile> layouts)
    {
        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in LayoutBoundsCatalog.SupportedTargets)
        {
            var profile = layouts.TryGetValue(target, out var p) ? p : LayoutProfile.CreateDefault(target).Value;
            map[target] = new Dictionary<string, string>(profile.Values, StringComparer.OrdinalIgnoreCase);
        }
        foreach (var (target, profile) in layouts)
        {
            if (LayoutBoundsCatalog.IsGlobalTarget(target) || LayoutBoundsCatalog.IsBaseProfileTarget(target) || !LayoutBoundsCatalog.IsValidTargetType(target))
                continue;
            map[target.ToLowerInvariant()] = new Dictionary<string, string>(profile.Values, StringComparer.OrdinalIgnoreCase);
        }
        return map;
    }

    internal static void CopyValidOverrides(
        string targetType,
        IReadOnlyDictionary<string, string>? source,
        Dictionary<string, string> destination)
    {
        if (source is null) return;
        foreach (var kv in source)
        {
            if (LayoutBoundsCatalog.IsValidPropertyForTarget(targetType, kv.Key) && !LayoutBoundsCatalog.IsGlobalProperty(kv.Key))
                destination[LayoutBoundsCatalog.GetCanonicalPropertyName(targetType, kv.Key)] = kv.Value;
        }
    }

    internal static Dictionary<string, string> MergeSparseOverrides(
        string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides,
        IReadOnlyDictionary<string, string>? questionOverrides)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CopyValidOverrides(targetType, componentOverrides, result);
        CopyValidOverrides(targetType, questionOverrides, result);
        return result;
    }

    internal static Dictionary<string, string> FilterOverridesForTarget(
        string targetType,
        IReadOnlyDictionary<string, string> overrides)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CopyValidOverrides(targetType, overrides, result);
        return result;
    }

    internal static Dictionary<string, string>? MergeArticleComponentOverrides(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides)
    {
        if (componentOverrides is not { Count: > 0 })
            return null;

        string[] articleTargets = ["article", .. LayoutBoundsCatalog.ArticleSpecTargets];
        var pruned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawKey, val) in componentOverrides)
        {
            if (LayoutBoundsCatalog.IsGlobalProperty(rawKey) ||
                string.Equals(rawKey, "defaultTextPosition", StringComparison.OrdinalIgnoreCase))
                continue;

            string? canonicalKey = null;
            bool differsFromAnyTarget = false;
            foreach (var target in articleTargets)
            {
                if (!LayoutBoundsCatalog.IsValidPropertyForTarget(target, rawKey))
                    continue;
                canonicalKey ??= LayoutBoundsCatalog.GetCanonicalPropertyName(target, rawKey);
                var effective = ResolveEffectiveProfile(layouts, target);
                if (!string.Equals(val, effective.GetValue(canonicalKey), StringComparison.OrdinalIgnoreCase))
                {
                    differsFromAnyTarget = true;
                    break;
                }
            }

            if (canonicalKey is not null && differsFromAnyTarget)
                pruned[canonicalKey] = val;
        }

        return pruned.Count == 0 ? null : pruned;
    }

    internal static Dictionary<string, string>? MergeProfile(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides,
        IReadOnlyDictionary<string, string>? questionOverrides) =>
        PruneLayoutForWire(targetType, layouts, MergeProfileRaw(layouts, targetType, componentOverrides, questionOverrides));

    internal static LayoutProfile ResolveEffectiveProfile(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string targetType)
    {
        if (layouts.TryGetValue(targetType, out var exact))
            return exact;

        if (!LayoutBoundsCatalog.IsBaseProfileTarget(targetType))
        {
            var baseTarget = LayoutBoundsCatalog.GetBaseProfileForTarget(targetType);
            if (layouts.TryGetValue(baseTarget, out var baseProfile))
                return LayoutProfile.Rehydrate(targetType, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), baseProfile);
        }

        return LayoutProfile.CreateDefault(targetType).Value;
    }

    internal static Dictionary<string, string> MergeProfileRaw(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides,
        IReadOnlyDictionary<string, string>? questionOverrides)
    {
        var baseProfile = ResolveEffectiveProfile(layouts, targetType);
        var result = new Dictionary<string, string>(baseProfile.Values, StringComparer.OrdinalIgnoreCase);
        CopyValidOverrides(targetType, componentOverrides, result);
        CopyValidOverrides(targetType, questionOverrides, result);
        return result;
    }

    internal static Dictionary<string, string>? PruneLayoutForWire(
        string targetType,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        Dictionary<string, string> merged)
    {
        var baseProfile = ResolveEffectiveProfile(layouts, targetType);
        var pruned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, val) in merged)
        {
            if (LayoutBoundsCatalog.IsGlobalProperty(key) ||
                string.Equals(key, "defaultTextPosition", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(val, baseProfile.GetValue(key), StringComparison.OrdinalIgnoreCase))
                continue;
            pruned[key] = val;
        }
        return pruned.Count == 0 ? null : pruned;
    }
}
