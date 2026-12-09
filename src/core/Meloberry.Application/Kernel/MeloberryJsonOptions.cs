using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meloberry.Application.Kernel;

/// <summary>
/// Shared JSON serializer option presets across Application, Infrastructure, and CLI.
/// </summary>
public static class MeloberryJsonOptions
{
    public static readonly JsonSerializerOptions LenientCamelCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new FallbackJsonStringEnumConverterFactory(JsonNamingPolicy.CamelCase) }
    };

    public static readonly JsonSerializerOptions CompactCamelCaseIgnoreNull = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new FallbackJsonStringEnumConverterFactory(JsonNamingPolicy.CamelCase) }
    };

    public static readonly JsonSerializerOptions IndentedCamelCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    /// <summary>
    /// Converts enums as camelCase strings unless the enum type declares its own
    /// <see cref="JsonConverterAttribute"/> (e.g., legacy alias converters).
    /// </summary>
    private sealed class FallbackJsonStringEnumConverterFactory(JsonNamingPolicy namingPolicy) : JsonConverterFactory
    {
        private readonly JsonStringEnumConverter _inner = new(namingPolicy);

        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsEnum && !typeToConvert.IsDefined(typeof(JsonConverterAttribute), inherit: false);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            _inner.CreateConverter(typeToConvert, options);
    }
}
