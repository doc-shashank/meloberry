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
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

public sealed record RpcRequestEnvelope(
    string? Id,
    string? Method,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Params = null);

public sealed record RpcErrorPayload(
    string Code,
    string Message,
    string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Data = null)
{
    public static RpcErrorPayload FromDomainError(Error error) =>
        new(error.Code, error.Description, error.Type.ToString().ToLowerInvariant(), error.Path, error.Hint, error.Data);
}

public sealed record RpcResponseEnvelope(
    string? Id,
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Data = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RpcErrorPayload? Error = null)
{
    public static RpcResponseEnvelope Success(string? id, object? data) => new(id, true, data, null);
    public static RpcResponseEnvelope Failure(string? id, RpcErrorPayload error) => new(id, false, null, error);
    public static RpcResponseEnvelope Failure(string? id, Error error) => new(id, false, null, RpcErrorPayload.FromDomainError(error));
}

public sealed record RpcEventEnvelope(
    string Type,
    string Event,
    object? Payload);
