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

/// <summary>
/// Decoupled domain hook discovering the <see cref="IEntityLayoutOverrideValidator"/> implementation
/// within the domain assembly so <c>ContentSpecs</c> IR entities and schema builders can validate/describe
/// layout overrides without a vertical dependency on the <c>Layouts</c> domain.
/// </summary>
public static class EntityLayoutValidationRegistry
{
    private static readonly Lazy<IEntityLayoutOverrideValidator> DiscoveredValidator = new(DiscoverValidator);
    private static IEntityLayoutOverrideValidator? _overrideValidator;

    public static void Register(IEntityLayoutOverrideValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        _overrideValidator = validator;
    }

    public static Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(
        string targetType,
        string propertyName,
        string rawValue) =>
        GetValidator().ValidateAndResolveForEntityOverride(targetType, propertyName, rawValue);

    public static Result<(string CanonicalName, string Value)> ValidateAndResolveForEntityOverride(
        IReadOnlyList<string> targetTypes,
        string propertyName,
        string rawValue) =>
        GetValidator().ValidateAndResolveForEntityOverride(targetTypes, propertyName, rawValue);

    public static IReadOnlyList<LayoutPropertyDescriptor> GetAllLayoutPropertyDescriptors() =>
        GetValidator().GetAllLayoutPropertyDescriptors();

    private static IEntityLayoutOverrideValidator GetValidator() =>
        _overrideValidator ?? DiscoveredValidator.Value;

    private static IEntityLayoutOverrideValidator DiscoverValidator()
    {
        var iface = typeof(IEntityLayoutOverrideValidator);
        var implType = iface.Assembly.GetTypes()
            .FirstOrDefault(t => t.IsClass && !t.IsAbstract && iface.IsAssignableFrom(t));
        if (implType is not null && Activator.CreateInstance(implType, nonPublic: true) is IEntityLayoutOverrideValidator instance)
            return instance;

        throw new InvalidOperationException(
            "No IEntityLayoutOverrideValidator implementation was found in Meloberry.Domain.");
    }
}
