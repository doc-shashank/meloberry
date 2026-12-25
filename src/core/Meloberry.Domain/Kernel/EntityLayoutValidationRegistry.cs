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
/// Decoupled domain hook registered explicitly at startup by <c>LayoutBoundsCatalog.RegisterEntityOverrideValidator()</c>
/// (invoked by <c>AddLayoutsDomain()</c>) so <c>ContentSpecs</c> IR entities and schema builders can validate and describe
/// layout overrides without a vertical dependency on <c>Layouts</c>.
/// </summary>
public static class EntityLayoutValidationRegistry
{
    private static IEntityLayoutOverrideValidator? _validator;

    public static void Register(IEntityLayoutOverrideValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        _validator = validator;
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
        _validator ?? throw new InvalidOperationException(
            "No IEntityLayoutOverrideValidator has been registered in EntityLayoutValidationRegistry.");
}
