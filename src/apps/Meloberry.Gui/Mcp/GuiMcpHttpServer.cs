using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.Abstractions;

namespace Meloberry.Gui.Mcp;

public sealed class GuiMcpHttpServer : IMcpServerStatusProvider, IDisposable, IAsyncDisposable
{
    private const string McpProtocolVersion = "2025-03-26";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly GuiMcpToolDispatcher _dispatcher;
    private readonly IHostMetadataProvider _metadataProvider;
    private readonly int _requestedPort;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly object _gate = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _disposed;

    public GuiMcpHttpServer(
        GuiMcpToolDispatcher dispatcher,
        IHostMetadataProvider metadataProvider,
        bool enabled = true,
        int requestedPort = 47821)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _metadataProvider = metadataProvider ?? throw new ArgumentNullException(nameof(metadataProvider));
        Enabled = enabled;
        _requestedPort = requestedPort;
        Port = requestedPort > 0 ? requestedPort : 47821;
        EndpointUrl = $"http://127.0.0.1:{Port}/mcp";
    }

    public bool Enabled { get; }
    public bool IsRunning { get; private set; }
    public int Port { get; private set; }
    public string EndpointUrl { get; private set; }
    public string? LastError { get; private set; }

    public string BuildClientConfigJson() =>
        JsonSerializer.Serialize(new
        {
            mcpServers = new
            {
                meloberry = new
                {
                    url = EndpointUrl
                }
            }
        }, new JsonSerializerOptions { WriteIndented = true });

    public void Start()
    {
        if (!Enabled)
            return;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || IsRunning)
                return;

            int candidatePort = _requestedPort > 0 ? _requestedPort : GetFreeLoopbackPort();
            if (!TryStartListener(candidatePort, out var err) && _requestedPort > 0)
            {
                candidatePort = GetFreeLoopbackPort();
                TryStartListener(candidatePort, out err);
            }

            if (!IsRunning)
            {
                LastError = err;
            }
        }
    }

    private bool TryStartListener(int port, out string? error)
    {
        HttpListener? listener = null;
        try
        {
            listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/mcp/");
            listener.Start();

            Port = port;
            EndpointUrl = $"http://127.0.0.1:{port}/mcp";
            _listener = listener;
            _cts = new CancellationTokenSource();
            IsRunning = true;
            LastError = null;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try { listener?.Close(); } catch { }
            return false;
        }
    }

    private static int GetFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                var listener = _listener;
                if (listener is null || !listener.IsListening)
                    break;
                ctx = await listener.GetContextAsync().WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx, ct), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            if (!IsAllowedLoopbackRequest(req))
            {
                resp.StatusCode = 403;
                await WriteTextAsync(resp, "Forbidden: loopback requests only.", "text/plain", ct);
                return;
            }

            if (string.Equals(req.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 200;
                resp.Close();
                return;
            }

            if (string.Equals(req.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 405;
                resp.AddHeader("Allow", "POST, DELETE");
                await WriteTextAsync(resp, "Method Not Allowed", "text/plain", ct);
                return;
            }

            if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 405;
                resp.Close();
                return;
            }

            string body;
            using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync(ct);
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                resp.StatusCode = 400;
                await WriteJsonRpcErrorAsync(resp, null, -32700, "Empty JSON-RPC request body.", ct);
                return;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            bool hasId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
            var method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString()
                : null;
            JsonElement? parameters = root.TryGetProperty("params", out var pEl) ? pEl.Clone() : null;

            if (!hasId || string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
            {
                resp.StatusCode = 202;
                resp.Close();
                return;
            }

            object? idValue;
            if (idEl.ValueKind == JsonValueKind.Number)
            {
                idValue = idEl.TryGetInt64(out long l) ? l : idEl.GetDouble();
            }
            else if (idEl.ValueKind == JsonValueKind.String)
            {
                idValue = idEl.GetString();
            }
            else
            {
                resp.StatusCode = 400;
                await WriteJsonRpcErrorAsync(resp, null, -32600, "JSON-RPC 'id' must be a string, number, or null.", ct);
                return;
            }

            if (string.IsNullOrWhiteSpace(method))
            {
                resp.StatusCode = 400;
                await WriteJsonRpcErrorAsync(resp, idValue, -32600, "Missing JSON-RPC 'method'.", ct);
                return;
            }

            resp.AddHeader("Mcp-Session-Id", _sessionId);

            switch (method)
            {
                case "initialize":
                {
                    var meta = _metadataProvider.GetMetadata();
                    await WriteJsonRpcResultAsync(resp, idValue, new
                    {
                        protocolVersion = McpProtocolVersion,
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "meloberry", version = meta.Version }
                    }, ct);
                    break;
                }

                case "ping":
                    await WriteJsonRpcResultAsync(resp, idValue, new { }, ct);
                    break;

                case "tools/list":
                    await WriteJsonRpcResultAsync(resp, idValue, new { tools = _dispatcher.GetToolDefinitions() }, ct);
                    break;

                case "tools/call":
                {
                    var toolName = parameters.HasValue && parameters.Value.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                        ? nEl.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(toolName))
                    {
                        await WriteJsonRpcErrorAsync(resp, idValue, -32602, "Missing tool 'name'.", ct);
                        return;
                    }

                    JsonElement? toolArgs = parameters.HasValue && parameters.Value.TryGetProperty("arguments", out var aEl)
                        ? aEl.Clone()
                        : null;

                    var (jsonPayload, isError) = await _dispatcher.CallToolAsync(toolName, toolArgs, ct);
                    await WriteJsonRpcResultAsync(resp, idValue, new
                    {
                        content = new[] { new { type = "text", text = jsonPayload } },
                        isError
                    }, ct);
                    break;
                }

                default:
                    await WriteJsonRpcErrorAsync(resp, idValue, -32601, $"Method '{method}' not found.", ct);
                    break;
            }
        }
        catch (JsonException ex)
        {
            resp.StatusCode = 400;
            await WriteJsonRpcErrorAsync(resp, null, -32700, $"Invalid JSON: {ex.Message}", CancellationToken.None);
        }
        catch
        {
            try
            {
                resp.StatusCode = 500;
                resp.Close();
            }
            catch { }
        }
    }

    internal static bool IsAllowedLoopbackRequest(HttpListenerRequest req)
    {
        var host = req.UserHostName ?? string.Empty;
        if (!IsLoopbackHostHeader(host))
            return false;

        var origin = req.Headers["Origin"];
        if (!string.IsNullOrWhiteSpace(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                return false;
            if (!IsLoopbackHostName(uri.DnsSafeHost))
                return false;
        }

        return true;
    }

    public static bool IsLoopbackHostHeader(string hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
            return false;

        if (!Uri.TryCreate($"http://{hostHeader.Trim()}", UriKind.Absolute, out var uri))
            return false;

        return IsLoopbackHostName(uri.DnsSafeHost);
    }

    private static bool IsLoopbackHostName(string hostName)
    {
        if (string.Equals(hostName, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        return IPAddress.TryParse(hostName, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static Task WriteJsonRpcResultAsync(HttpListenerResponse resp, object? id, object result, CancellationToken ct)
    {
        resp.StatusCode = 200;
        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, JsonOptions);
        return WriteTextAsync(resp, json, "application/json", ct);
    }

    private static Task WriteJsonRpcErrorAsync(HttpListenerResponse resp, object? id, int code, string message, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }, JsonOptions);
        return WriteTextAsync(resp, json, "application/json", ct);
    }

    private static async Task WriteTextAsync(HttpListenerResponse resp, string text, string contentType, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        resp.ContentType = $"{contentType}; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes, ct);
        resp.Close();
    }

    public void Stop()
    {
        lock (_gate)
        {
            IsRunning = false;
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
            _listener = null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Stop();
        try { _cts?.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        try { _cts?.Dispose(); } catch { }
    }
}
