using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public interface IRpcController
{
    Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken);
}

public sealed record RpcControllerRegistration(Type ControllerType, IReadOnlyList<string> Methods);

public sealed class LocalServerSessionStore : IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ILocalWebServerHandle? _previewHandle;
    private ILocalWebServerHandle? _layoutEditorHandle;
    private int _disposed;

    public async Task<ILocalWebServerHandle> SetPreviewHandleAsync(ILocalWebServerHandle next)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                await next.DisposeAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(LocalServerSessionStore));
            }

            var prev = _previewHandle;
            _previewHandle = next;
            if (prev is not null)
                await prev.DisposeAsync().ConfigureAwait(false);
            return next;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> StopPreviewAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || _previewHandle is null)
                return false;

            var prev = _previewHandle;
            _previewHandle = null;
            await prev.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ILocalWebServerHandle> SetLayoutEditorHandleAsync(ILocalWebServerHandle next)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                await next.DisposeAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(LocalServerSessionStore));
            }

            var prev = _layoutEditorHandle;
            _layoutEditorHandle = next;
            if (prev is not null)
                await prev.DisposeAsync().ConfigureAwait(false);
            return next;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> StopLayoutEditorAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || _layoutEditorHandle is null)
                return false;

            var prev = _layoutEditorHandle;
            _layoutEditorHandle = null;
            await prev.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            if (_previewHandle is not null)
            {
                var prev = _previewHandle;
                _previewHandle = null;
                await prev.DisposeAsync().ConfigureAwait(false);
            }

            if (_layoutEditorHandle is not null)
            {
                var prev = _layoutEditorHandle;
                _layoutEditorHandle = null;
                await prev.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}

internal static class RpcParams
{
    public static bool TryGetProperty(JsonElement? parameters, string name, out JsonElement value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    public static string? GetString(JsonElement? parameters, string name) =>
        TryGetProperty(parameters, name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    public static bool GetBool(JsonElement? parameters, string name, bool defaultValue = false) =>
        TryGetProperty(parameters, name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? el.GetBoolean()
            : defaultValue;

    public static bool? GetNullableBool(JsonElement? parameters, string name) =>
        TryGetProperty(parameters, name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? el.GetBoolean()
            : null;

    public static int? GetNullableInt(JsonElement? parameters, string name) =>
        TryGetProperty(parameters, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val)
            ? val
            : null;

    public static double? GetNullableDouble(JsonElement? parameters, string name) =>
        TryGetProperty(parameters, name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val)
            ? val
            : null;

    public static IReadOnlyList<string>? GetStringList(JsonElement? parameters, string name)
    {
        if (!TryGetProperty(parameters, name, out var el) || el.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                list.Add(s);
        }
        return list;
    }

    public static string? GetRawJsonOrString(JsonElement? parameters, string name)
    {
        if (!TryGetProperty(parameters, name, out var el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        return el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText();
    }

    public static Result<object?> Box<T>(Result<T> result) =>
        result.IsSuccess
            ? Result<object?>.Success(result.Value)
            : Result<object?>.Failure(result.Error!);

    public static Error MissingParam(string paramName) =>
        new("Rpc.MissingParameter", $"Required parameter '{paramName}' is missing or empty.", ErrorType.Validation);
}
