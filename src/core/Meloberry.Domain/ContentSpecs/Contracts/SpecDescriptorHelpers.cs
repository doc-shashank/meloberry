using System.Text.Json;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Contracts;

internal static class SpecDescriptorHelpers
{
    public static bool HasNonEmptyString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var el) &&
        el.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(el.GetString());

    public static bool HasNonEmptyArray(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var el) &&
        el.ValueKind == JsonValueKind.Array &&
        el.GetArrayLength() > 0;

    public static bool HasFiniteNumber(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var el) &&
        el.ValueKind == JsonValueKind.Number &&
        el.TryGetDouble(out var v) &&
        double.IsFinite(v);

    public static bool HasToken(IReadOnlyList<string> tokens, string value) =>
        tokens.Any(t => string.Equals(t, value, StringComparison.OrdinalIgnoreCase));

    public static string? FirstMatchingToken(IReadOnlyList<string> tokens, params string[] allowed)
    {
        foreach (var token in tokens)
        {
            foreach (var candidate in allowed)
            {
                if (string.Equals(token, candidate, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
        }
        return null;
    }

    public static string? NormalizeAsset(string? raw) =>
        PathConfinement.NormalizeRelativeAssetPath(raw);
}
