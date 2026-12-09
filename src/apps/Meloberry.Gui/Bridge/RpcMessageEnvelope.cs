using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge;

public static class RpcJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

public sealed record RpcRequestEnvelope(
    string? Id,
    string? Method,
    JsonElement? Params = null);

public sealed record RpcErrorPayload(
    string Code,
    string Message,
    string Type,
    string? Path = null,
    string? Hint = null,
    object? Data = null)
{
    public static RpcErrorPayload FromDomainError(Error error) =>
        new(error.Code, error.Description, error.Type.ToString().ToLowerInvariant(), error.Path, error.Hint, error.Data);
}

public sealed record RpcResponseEnvelope(
    string? Id,
    bool Ok,
    object? Data = null,
    RpcErrorPayload? Error = null)
{
    public static RpcResponseEnvelope Success(string? id, object? data) => new(id, true, data, null);
    public static RpcResponseEnvelope Failure(string? id, RpcErrorPayload error) => new(id, false, null, error);
    public static RpcResponseEnvelope Failure(string? id, Error error) => new(id, false, null, RpcErrorPayload.FromDomainError(error));
}

public sealed record RpcEventEnvelope(
    string Type,
    string Event,
    object? Payload);
