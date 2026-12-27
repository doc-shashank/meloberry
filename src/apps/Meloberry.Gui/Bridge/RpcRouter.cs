using System.Text.Json;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Bridge.Controllers;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Gui.Bridge;

public sealed class RpcRouter : IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IWebMessageTransport _transport;
    private readonly Dictionary<string, Type> _methodToController = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public RpcRouter(
        IServiceScopeFactory scopeFactory,
        IWebMessageTransport transport,
        IEnumerable<RpcControllerRegistration> registrations)
    {
        _scopeFactory = scopeFactory;
        _transport = transport;

        foreach (var reg in registrations)
        {
            foreach (var method in reg.Methods)
                _methodToController[method] = reg.ControllerType;
        }

        _transport.MessageReceived += OnTransportMessageReceived;
    }

    public IReadOnlyCollection<string> RegisteredMethods => _methodToController.Keys;
    public event Action<string, RpcResponseEnvelope>? RpcDispatched;

    public async Task<RpcResponseEnvelope> DispatchAsync(string rawJson, CancellationToken cancellationToken = default)
    {
        RpcRequestEnvelope? request;
        try
        {
            request = JsonSerializer.Deserialize<RpcRequestEnvelope>(rawJson, RpcJson.Options);
        }
        catch (JsonException ex)
        {
            return RpcResponseEnvelope.Failure(
                null,
                new RpcErrorPayload("Rpc.InvalidJson", $"Malformed RPC JSON: {ex.Message}", "validation"));
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Method))
        {
            return RpcResponseEnvelope.Failure(
                request?.Id,
                new RpcErrorPayload("Rpc.InvalidRequest", "RPC request must include a non-empty 'method'.", "validation"));
        }

        var methodName = request.Method.Trim();
        if (!_methodToController.TryGetValue(methodName, out var controllerType))
        {
            var notFound = RpcResponseEnvelope.Failure(
                request.Id,
                new RpcErrorPayload("Rpc.MethodNotFound", $"Unknown RPC method '{request.Method}'.", "notfound"));
            RpcDispatched?.Invoke(methodName, notFound);
            return notFound;
        }

        RpcResponseEnvelope envelope;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var controller = (IRpcController)scope.ServiceProvider.GetRequiredService(controllerType);
            var parameters = request.Params is { ValueKind: JsonValueKind.Object } obj ? obj : (JsonElement?)null;
            var result = await controller.InvokeAsync(methodName, parameters, cancellationToken);

            envelope = result.IsSuccess
                ? RpcResponseEnvelope.Success(request.Id, result.Value)
                : RpcResponseEnvelope.Failure(request.Id, result.Error!);
        }
        catch (OperationCanceledException)
        {
            envelope = RpcResponseEnvelope.Failure(
                request.Id,
                new RpcErrorPayload("Rpc.Cancelled", "The RPC operation was cancelled.", "failure"));
        }
        catch (Exception ex)
        {
            envelope = RpcResponseEnvelope.Failure(
                request.Id,
                new RpcErrorPayload("Rpc.UnhandledException", ex.Message, "failure"));
        }

        RpcDispatched?.Invoke(methodName, envelope);
        return envelope;
    }

    private void OnTransportMessageReceived(string rawJson)
    {
        _ = HandleInboundAsync(rawJson);
    }

    private async Task HandleInboundAsync(string rawJson)
    {
        RpcResponseEnvelope? response = null;
        try
        {
            response = await DispatchAsync(rawJson);
            string serialized;
            try
            {
                serialized = JsonSerializer.Serialize(response, RpcJson.Options);
            }
            catch (Exception ex)
            {
                var fallback = RpcResponseEnvelope.Failure(
                    response.Id,
                    new RpcErrorPayload("Rpc.SerializationError", $"Failed to serialize RPC response: {ex.Message}", "failure"));
                serialized = JsonSerializer.Serialize(fallback, RpcJson.Options);
            }

            _transport.PostMessage(serialized);
        }
        catch (Exception ex)
        {
            try
            {
                var id = response?.Id ?? TryExtractRequestId(rawJson);
                var fallback = RpcResponseEnvelope.Failure(
                    id,
                    new RpcErrorPayload("Rpc.TransportError", ex.Message, "failure"));
                _transport.PostMessage(JsonSerializer.Serialize(fallback, RpcJson.Options));
            }
            catch
            {
                // Avoid unobserved task exceptions if the transport is unavailable or disposed.
            }
        }
    }

    private static string? TryExtractRequestId(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("id", out var idEl) &&
                idEl.ValueKind == JsonValueKind.String)
            {
                return idEl.GetString();
            }
        }
        catch
        {
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.MessageReceived -= OnTransportMessageReceived;
    }
}
