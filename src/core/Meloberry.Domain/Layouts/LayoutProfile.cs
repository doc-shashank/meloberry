using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Layouts;

public sealed class LayoutProfile
{
    private readonly Dictionary<string, string> _values;
    private readonly Dictionary<string, string> _overrides;

    private LayoutProfile(string targetType, Dictionary<string, string> values, Dictionary<string, string> overrides)
    {
        TargetType = targetType;
        _values = values;
        _overrides = overrides;
    }

    public string TargetType { get; private set; }
    public IReadOnlyDictionary<string, string> Values => _values;
    public IReadOnlyDictionary<string, string> ExplicitOverrides => _overrides;

    public static Result<LayoutProfile> CreateDefault(string targetType)
    {
        var normalized = targetType.Trim().ToLowerInvariant();
        if (!LayoutBoundsCatalog.IsValidTargetType(normalized))
            return LayoutErrors.InvalidTargetType(targetType);

        var defaults = LayoutBoundsCatalog.GetSpecsForTarget(normalized)
            .ToDictionary(s => s.Name, s => s.DefaultValue, StringComparer.OrdinalIgnoreCase);
        return new LayoutProfile(normalized, defaults, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    public static LayoutProfile Rehydrate(string targetType, IReadOnlyDictionary<string, string> storedValues, LayoutProfile? baseProfile = null)
    {
        var profile = CreateDefault(targetType).Value;
        if (baseProfile is not null)
        {
            foreach (var (key, value) in baseProfile.Values)
            {
                var resolved = LayoutBoundsCatalog.ValidateAndResolve(profile.TargetType, key, value);
                if (resolved.IsSuccess)
                    profile._values[resolved.Value.CanonicalName] = resolved.Value.Value;
            }
        }
        foreach (var (key, value) in storedValues)
            profile.SetProperty(key, value);
        return profile;
    }

    public Result<string> SetProperty(string propertyName, string rawValue)
    {
        var resolved = LayoutBoundsCatalog.ValidateAndResolve(TargetType, propertyName, rawValue);
        if (!resolved.IsSuccess) return resolved.Error!;
        _values[resolved.Value.CanonicalName] = resolved.Value.Value;
        _overrides[resolved.Value.CanonicalName] = resolved.Value.Value;
        return resolved.Value.Value;
    }

    public void ClearOverride(string canonicalKey, string inheritedValue)
    {
        _overrides.Remove(canonicalKey);
        _values[canonicalKey] = inheritedValue;
    }

    public string GetValue(string propertyName) =>
        _values.TryGetValue(propertyName, out var val) ? val : string.Empty;
}
