namespace Meloberry.Domain.Kernel;

public sealed record LayoutPropertyDescriptor(
    string Name,
    string ValueType,
    string DefaultValue,
    int? MinValue,
    int? MaxValue,
    IReadOnlyList<string>? AllowedValues,
    IReadOnlyList<string> ApplicableTargets,
    string Description);

/// <summary>
/// Decoupled domain contract implemented by <c>LayoutBoundsCatalog.EntityOverrideValidator</c>
/// and registered in DI by <c>AddLayoutsDomain()</c> so <c>ContentSpecs</c> IR entities and
/// application handlers can validate layout overrides without a vertical dependency on <c>Layouts</c>.
/// </summary>
public interface IEntityLayoutOverrideValidator
{
    Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(
        string targetType,
        string propertyName,
        string rawValue);

    Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(
        IReadOnlyList<string> targetTypes,
        string propertyName,
        string rawValue);

    IReadOnlyList<LayoutPropertyDescriptor> GetAllLayoutPropertyDescriptors();
}
