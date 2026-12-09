using System.Text.Json;

namespace Meloberry.Domain.ContentSpecs.Payloads;

public static class Phase1PayloadCodec
{
    private static readonly JsonSerializerOptions SerializeOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions DeserializeOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize<T>(T payload) =>
        JsonSerializer.Serialize(payload, SerializeOptions);

    public static bool TryDeserialize<T>(string? payloadJson, out T? payload)
    {
        payload = default;
        if (string.IsNullOrWhiteSpace(payloadJson))
            return false;
        try
        {
            payload = JsonSerializer.Deserialize<T>(payloadJson, DeserializeOptions);
            return payload is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
