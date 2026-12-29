using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.LanSync;

public sealed class LanSyncTlsServer(
    IServiceScopeFactory scopeFactory,
    ILanSyncCertificateProvider certificateProvider,
    IMdnsAdvertiser mdnsAdvertiser,
    IKernelDiagnostics? diagnostics = null) : ILanSyncHostService, IDisposable
{
    public const int MaxRequestBodyBytes = 10 * 1024 * 1024; // 10 MB
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxHeaders = 100;
    private const int MaxConcurrentConnections = 32;

    private static readonly JsonSerializerOptions ReadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record PairRequestPayload(string? Pin, string? DeviceName, string? Platform);
    private sealed record DeckRequestPayload(string? Mode, int? Limit, string? WorkspaceId, bool? LeechesOnly);

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _connectionGate = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<Task, byte> _inFlight = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private bool _disposed;

    private LanSyncHostStatus _status = new(
        IsRunning: false,
        Enabled: false,
        Port: LanSyncConfiguration.DefaultPort,
        BindAddress: IPAddress.Any.ToString(),
        LanAddresses: NetworkAddressHelper.GetLocalLanIpv4Strings(),
        ServerName: GetDefaultServerName(),
        CertFingerprintSha256: string.Empty);

    public LanSyncHostStatus CurrentStatus
    {
        get
        {
            var snapshot = Volatile.Read(ref _status);
            if (!IPAddress.TryParse(snapshot.BindAddress, out var bindIp) || !IPAddress.IsLoopback(bindIp))
            {
                var freshAddresses = NetworkAddressHelper.GetLocalLanIpv4Strings();
                if (freshAddresses.Count > 0)
                    snapshot = snapshot with { LanAddresses = freshAddresses };
            }
            return snapshot;
        }
    }

    public async Task<Result<LanSyncHostStatus>> StartAsync(
        LanSyncStartOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _status).IsRunning)
                return Volatile.Read(ref _status);

            var opts = options ?? new LanSyncStartOptions();
            var cert = await certificateProvider.GetOrCreateCertificateAsync(cancellationToken);
            var fingerprint = await certificateProvider.GetFingerprintSha256Async(cancellationToken);

            var bindIp = IPAddress.Any;
            if (!string.IsNullOrWhiteSpace(opts.BindAddress) && IPAddress.TryParse(opts.BindAddress.Trim(), out var parsedIp))
                bindIp = parsedIp;

            string serverName;
            bool enabled;
            int requestedPort = opts.Port;
            using (var scope = scopeFactory.CreateScope())
            {
                var deviceStore = scope.ServiceProvider.GetRequiredService<ILanSyncDeviceStore>();
                var config = await deviceStore.GetConfigurationAsync(cancellationToken);
                enabled = config.Enabled;
                serverName = string.IsNullOrWhiteSpace(opts.ServerName) ? config.ServerName : opts.ServerName.Trim();
            }

            TcpListener listener;
            try
            {
                listener = StartTcpListener(bindIp, requestedPort);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && requestedPort != 0)
            {
                listener = StartTcpListener(bindIp, 0);
            }
            catch (Exception ex) when (ex is SocketException or InvalidOperationException)
            {
                var failStatus = new LanSyncHostStatus(
                    IsRunning: false,
                    Enabled: enabled,
                    Port: requestedPort,
                    BindAddress: bindIp.ToString(),
                    LanAddresses: NetworkAddressHelper.GetLocalLanIpv4Strings(),
                    ServerName: serverName,
                    CertFingerprintSha256: fingerprint,
                    LastError: ex.Message);
                Volatile.Write(ref _status, failStatus);
                return LanSyncErrors.StartFailed(ex.Message);
            }

            var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            var lanAddresses = IPAddress.IsLoopback(bindIp)
                ? [bindIp.ToString()]
                : NetworkAddressHelper.GetLocalLanIpv4Strings();

            if (opts.EnableMdns && !IPAddress.IsLoopback(bindIp))
            {
                mdnsAdvertiser.Start(actualPort, serverName, fingerprint, lanAddresses);
            }

            var cts = new CancellationTokenSource();
            _listener = listener;
            _cts = cts;

            var runningStatus = new LanSyncHostStatus(
                IsRunning: true,
                Enabled: enabled,
                Port: actualPort,
                BindAddress: bindIp.ToString(),
                LanAddresses: lanAddresses,
                ServerName: serverName,
                CertFingerprintSha256: fingerprint);
            Volatile.Write(ref _status, runningStatus);

            _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, cert, cts.Token), CancellationToken.None);
            return runningStatus;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return;

        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        mdnsAdvertiser.Stop();

        var cts = _cts;
        var listener = _listener;
        var acceptLoop = _acceptLoop;
        _cts = null;
        _listener = null;
        _acceptLoop = null;

        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        if (listener is not null)
        {
            try { listener.Stop(); } catch (ObjectDisposedException) { }
        }

        if (acceptLoop is not null)
        {
            try { await acceptLoop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }

        if (!_inFlight.IsEmpty)
        {
            try { await Task.WhenAll(_inFlight.Keys).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }

        cts?.Dispose();

        var prev = Volatile.Read(ref _status);
        Volatile.Write(ref _status, prev with { IsRunning = false });
    }

    private static TcpListener StartTcpListener(IPAddress bindIp, int port)
    {
        var listener = new TcpListener(bindIp, port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start(64);
        return listener;
    }

    private async Task AcceptLoopAsync(TcpListener listener, X509Certificate2 cert, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                break;
            }

            if (!_connectionGate.Wait(0))
            {
                client.Dispose();
                continue;
            }

            Task? worker = null;
            worker = Task.Run(async () =>
            {
                try
                {
                    await HandleClientAsync(client, cert, cancellationToken);
                }
                finally
                {
                    client.Dispose();
                    _connectionGate.Release();
                    if (worker is not null)
                        _inFlight.TryRemove(worker, out _);
                }
            }, CancellationToken.None);

            _inFlight.TryAdd(worker, 0);
            if (worker.IsCompleted)
                _inFlight.TryRemove(worker, out _);
        }
    }

    private async Task HandleClientAsync(TcpClient client, X509Certificate2 cert, CancellationToken serverCancellationToken)
    {
        try
        {
            client.NoDelay = true;

            await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            var authOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = cert,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };
            using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken))
            {
                handshakeCts.CancelAfter(TimeSpan.FromSeconds(10));
                await ssl.AuthenticateAsServerAsync(authOptions, handshakeCts.Token);
            }

            var parsed = await ReadHttpRequestAsync(ssl, serverCancellationToken);
            using var routeCts = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken);
            routeCts.CancelAfter(TimeSpan.FromSeconds(120));

            if (parsed.ErrorStatusCode is { } errStatus)
            {
                await WriteJsonResponseAsync(ssl, errStatus, new { error = parsed.ErrorMessage }, routeCts.Token);
                return;
            }

            await RouteRequestAsync(ssl, parsed.Request!, routeCts.Token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or ObjectDisposedException)
        {
            // Expected on aborted TLS handshakes, client disconnects, or shutdown cancellation.
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Error,
                nameof(LanSyncTlsServer),
                "Unhandled exception while processing LAN Sync TLS request.",
                ex);
        }
    }

    private async Task RouteRequestAsync(SslStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        var path = req.Path;
        var method = req.Method;

        using var scope = scopeFactory.CreateScope();

        if (string.Equals(path, "/api/lan/pair", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use POST." }, ct, allow: "POST");
                return;
            }

            PairRequestPayload? body;
            try
            {
                body = JsonSerializer.Deserialize<PairRequestPayload>(req.Body, ReadJsonOptions);
            }
            catch (JsonException ex)
            {
                await WriteJsonResponseAsync(stream, 400, new { error = $"Malformed JSON: {ex.Message}" }, ct);
                return;
            }

            if (body is null || string.IsNullOrWhiteSpace(body.Pin))
            {
                await WriteJsonResponseAsync(stream, 400, new { error = "Pairing PIN is required." }, ct);
                return;
            }

            var exchangeHandler = scope.ServiceProvider.GetRequiredService<ExchangePairingPinHandler>();
            var pairRes = await exchangeHandler.HandleAsync(
                new ExchangePairingPinCommand(
                    body.Pin,
                    body.DeviceName ?? "Android Companion",
                    body.Platform ?? "android"),
                ct);

            if (!pairRes.IsSuccess)
            {
                await WriteDomainErrorAsync(stream, pairRes.Error!, ct);
                return;
            }

            var exVal = pairRes.Value;
            await WriteJsonResponseAsync(stream, 200, new
            {
                deviceId = exVal.Device.DeviceId,
                deviceName = exVal.Device.DeviceName,
                bearerToken = exVal.BearerToken,
                serverName = exVal.ServerName,
                certFingerprintSha256 = exVal.CertFingerprintSha256
            }, ct);
            return;
        }

        // All remaining /api/lan/* endpoints require Bearer authentication.
        if (!path.StartsWith("/api/lan/", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonResponseAsync(stream, 404, new { error = "Not found." }, ct);
            return;
        }

        var deviceStore = scope.ServiceProvider.GetRequiredService<ILanSyncDeviceStore>();
        var token = ExtractBearerToken(req.Headers);
        if (string.IsNullOrWhiteSpace(token) || await deviceStore.ValidateTokenAsync(token, ct) is null)
        {
            await WriteDomainErrorAsync(stream, LanSyncErrors.Unauthorized(), ct);
            return;
        }

        var orchestrator = scope.ServiceProvider.GetRequiredService<ILanSyncOrchestrator>();

        if (string.Equals(path, "/api/lan/ping", StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureMethod(method, "GET"))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use GET." }, ct, allow: "GET");
                return;
            }
            var res = await orchestrator.GetPingAsync(ct);
            if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
            await WriteJsonResponseAsync(stream, 200, res.Value, ct);
            return;
        }

        if (string.Equals(path, "/api/lan/catalog", StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureMethod(method, "GET"))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use GET." }, ct, allow: "GET");
                return;
            }
            var res = await orchestrator.GetCatalogAsync(ct);
            if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
            await WriteJsonResponseAsync(stream, 200, res.Value, ct);
            return;
        }

        if (path.StartsWith("/api/lan/sessions/", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith("/package", StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureMethod(method, "GET"))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use GET." }, ct, allow: "GET");
                return;
            }

            const string prefix = "/api/lan/sessions/";
            const string suffix = "/package";
            if (path.Length <= prefix.Length + suffix.Length)
            {
                await WriteJsonResponseAsync(stream, 400, new { error = "Session ID is required." }, ct);
                return;
            }

            var rawId = path.Substring(prefix.Length, path.Length - prefix.Length - suffix.Length);
            var sessionId = Uri.UnescapeDataString(rawId);
            var res = await orchestrator.ExportSessionPackageAsync(sessionId, ct);
            if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
            await WritePackageFileResponseAsync(stream, res.Value, ct);
            return;
        }

        if (string.Equals(path, "/api/lan/review/dashboard", StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureMethod(method, "GET"))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use GET." }, ct, allow: "GET");
                return;
            }

            req.Query.TryGetValue("workspaceId", out var workspaceId);
            int? windowDays = req.Query.TryGetValue("windowDays", out var winRaw) &&
                              int.TryParse(winRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedWin)
                ? parsedWin
                : null;

            var res = await orchestrator.GetReviewDashboardJsonAsync(workspaceId, windowDays, ct);
            if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
            await WriteRawJsonResponseAsync(stream, 200, res.Value, ct);
            return;
        }

        if (string.Equals(path, "/api/lan/review/deck", StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureMethod(method, "POST"))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use POST." }, ct, allow: "POST");
                return;
            }

            DeckRequestPayload? body;
            try
            {
                body = string.IsNullOrWhiteSpace(req.Body)
                    ? new DeckRequestPayload("review", 30, null, false)
                    : JsonSerializer.Deserialize<DeckRequestPayload>(req.Body, ReadJsonOptions);
            }
            catch (JsonException ex)
            {
                await WriteJsonResponseAsync(stream, 400, new { error = $"Malformed JSON: {ex.Message}" }, ct);
                return;
            }

            var res = await orchestrator.BuildAndExportReviewDeckAsync(
                body?.Mode ?? "review",
                body?.Limit ?? 30,
                body?.WorkspaceId,
                body?.LeechesOnly ?? false,
                ct);
            if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
            await WritePackageFileResponseAsync(stream, res.Value, ct);
            return;
        }

        if (string.Equals(path, "/api/lan/telemetry", StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureMethod(method, "POST"))
            {
                await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use POST." }, ct, allow: "POST");
                return;
            }

            var res = await orchestrator.IngestTelemetryBatchJsonAsync(req.Body, ct);
            if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
            await WriteJsonResponseAsync(stream, 200, res.Value, ct);
            return;
        }

        if (path.StartsWith("/api/lan/review/exams/", StringComparison.OrdinalIgnoreCase))
        {
            const string prefix = "/api/lan/review/exams/";
            var workspaceId = Uri.UnescapeDataString(path[prefix.Length..]);
            if (string.IsNullOrWhiteSpace(workspaceId))
            {
                await WriteJsonResponseAsync(stream, 400, new { error = "Workspace ID is required." }, ct);
                return;
            }

            if (EnsureMethod(method, "PUT"))
            {
                var res = await orchestrator.UpsertExamTargetJsonAsync(workspaceId, req.Body, ct);
                if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
                await WriteRawJsonResponseAsync(stream, 200, res.Value, ct);
                return;
            }

            if (EnsureMethod(method, "DELETE"))
            {
                var res = await orchestrator.DeleteExamTargetAsync(workspaceId, ct);
                if (!res.IsSuccess) { await WriteDomainErrorAsync(stream, res.Error!, ct); return; }
                await WriteJsonResponseAsync(stream, 200, res.Value, ct);
                return;
            }

            await WriteJsonResponseAsync(stream, 405, new { error = "Method not allowed. Use PUT or DELETE." }, ct, allow: "PUT, DELETE");
            return;
        }

        await WriteJsonResponseAsync(stream, 404, new { error = $"Unknown LAN endpoint '{path}'." }, ct);
    }

    private static bool EnsureMethod(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static string? ExtractBearerToken(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Authorization", out var value) || string.IsNullOrWhiteSpace(value))
            return null;

        const string prefix = "Bearer ";
        var trimmed = value.Trim();
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[prefix.Length..].Trim()
            : null;
    }

    private static Task WriteDomainErrorAsync(SslStream stream, Error error, CancellationToken ct)
    {
        int statusCode = error.Code switch
        {
            "LanSync.RateLimited" => 429,
            "LanSync.PayloadTooLarge" => 413,
            _ => error.Type switch
            {
                ErrorType.Unauthorized => 401,
                ErrorType.Forbidden => 403,
                ErrorType.NotFound => 404,
                ErrorType.Conflict => 409,
                ErrorType.Validation => 400,
                _ => 500
            }
        };

        return WriteJsonResponseAsync(stream, statusCode, new
        {
            error = new
            {
                code = error.Code,
                message = error.Description
            }
        }, ct);
    }

    private static Task WriteJsonResponseAsync(SslStream stream, int statusCode, object? payload, CancellationToken ct, string? allow = null)
    {
        var json = JsonSerializer.Serialize(payload, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
        return WriteRawJsonResponseAsync(stream, statusCode, json, ct, allow);
    }

    private static async Task WriteRawJsonResponseAsync(SslStream stream, int statusCode, string json, CancellationToken ct, string? allow = null)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(json);
        var sb = new StringBuilder(256);
        sb.Append($"HTTP/1.1 {statusCode} {GetReasonPhrase(statusCode)}\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append($"Content-Length: {bodyBytes.Length}\r\n");
        if (!string.IsNullOrWhiteSpace(allow))
            sb.Append($"Allow: {allow}\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task WritePackageFileResponseAsync(SslStream stream, LanPackageStreamResult package, CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(package.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            long length = fs.Length;
            var sb = new StringBuilder(256);
            sb.Append("HTTP/1.1 200 OK\r\n");
            sb.Append("Content-Type: application/zip\r\n");
            sb.Append($"Content-Length: {length}\r\n");
            sb.Append($"ETag: {package.ETag}\r\n");
            sb.Append($"Content-Disposition: attachment; filename=\"{package.FileName}\"\r\n");
            sb.Append("Connection: close\r\n\r\n");

            await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
            await fs.CopyToAsync(stream, 81920, ct);
            await stream.FlushAsync(ct);
        }
        finally
        {
            if (package.DeleteAfterSend)
            {
                try
                {
                    if (File.Exists(package.FilePath))
                        File.Delete(package.FilePath);
                }
                catch
                {
                    // Best-effort cleanup of transient review/cram deck package.
                }
            }
        }
    }

    private static string GetReasonPhrase(int statusCode) => statusCode switch
    {
        100 => "Continue",
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        413 => "Payload Too Large",
        429 => "Too Many Requests",
        _ => "Internal Server Error"
    };

    private sealed record ParsedHttpRequest(
        string Method,
        string Path,
        Dictionary<string, string> Query,
        Dictionary<string, string> Headers,
        string Body);

    private sealed record HttpReadResult(
        ParsedHttpRequest? Request,
        int? ErrorStatusCode = null,
        string? ErrorMessage = null);

    private static async Task<HttpReadResult> ReadHttpRequestAsync(Stream stream, CancellationToken serverCancellationToken)
    {
        var reader = new BufferedHttpStream(stream);
        byte[]? headerBytes;
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken))
        {
            headerCts.CancelAfter(TimeSpan.FromSeconds(15));
            headerBytes = await reader.ReadHeadersAsync(MaxHeaderBytes, headerCts.Token);
        }
        if (headerBytes is null)
            return new HttpReadResult(null, 400, "Malformed or oversized HTTP headers.");

        var headerText = Encoding.ASCII.GetString(headerBytes);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
            return new HttpReadResult(null, 400, "Missing HTTP request line.");

        var requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2)
            return new HttpReadResult(null, 400, "Invalid HTTP request line.");

        var method = requestParts[0].ToUpperInvariant();
        var rawTarget = requestParts[1];
        string path;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int qIdx = rawTarget.IndexOf('?');
        if (qIdx >= 0)
        {
            path = rawTarget[..qIdx];
            ParseQueryString(rawTarget[(qIdx + 1)..], query);
        }
        else
        {
            path = rawTarget;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int headerCount = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
                continue;
            if (++headerCount > MaxHeaders)
                return new HttpReadResult(null, 400, "Too many HTTP headers.");

            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            var name = line[..colon].Trim();
            var val = line[(colon + 1)..].Trim();
            if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase) &&
                headers.TryGetValue(name, out var existingCl) &&
                !string.Equals(existingCl, val, StringComparison.Ordinal))
            {
                return new HttpReadResult(null, 400, "Conflicting Content-Length headers.");
            }
            headers[name] = val;
        }

        if (headers.ContainsKey("Transfer-Encoding") && headers.ContainsKey("Content-Length"))
            return new HttpReadResult(null, 400, "Conflicting Transfer-Encoding and Content-Length headers.");

        using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken);
        bodyCts.CancelAfter(TimeSpan.FromSeconds(120));
        var ct = bodyCts.Token;

        if (headers.TryGetValue("Expect", out var expect) &&
            expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct);
            await stream.FlushAsync(ct);
        }

        string body = string.Empty;
        if (headers.TryGetValue("Transfer-Encoding", out var te) &&
            te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            var chunkRes = await reader.ReadChunkedBodyAsync(MaxRequestBodyBytes, ct);
            if (chunkRes.TooLarge)
                return new HttpReadResult(null, 413, "Request body exceeds 10 MB limit.");
            if (chunkRes.Malformed)
                return new HttpReadResult(null, 400, "Malformed chunked request body.");
            body = Encoding.UTF8.GetString(chunkRes.Bytes);
        }
        else if (headers.TryGetValue("Content-Length", out var clRaw))
        {
            if (!long.TryParse(clRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var contentLength) || contentLength < 0)
                return new HttpReadResult(null, 400, "Invalid Content-Length header.");
            if (contentLength > MaxRequestBodyBytes)
                return new HttpReadResult(null, 413, "Request body exceeds 10 MB limit.");

            if (contentLength > 0)
            {
                var bodyBytes = await reader.ReadExactAsync((int)contentLength, ct);
                if (bodyBytes is null)
                    return new HttpReadResult(null, 400, "Unexpected end of HTTP request body.");
                body = Encoding.UTF8.GetString(bodyBytes);
            }
        }

        return new HttpReadResult(new ParsedHttpRequest(method, path, query, headers, body));
    }

    private static void ParseQueryString(string rawQuery, Dictionary<string, string> target)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
            return;

        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0)
            {
                target[Uri.UnescapeDataString(pair.Replace('+', ' '))] = string.Empty;
            }
            else
            {
                var key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
                var val = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                target[key] = val;
            }
        }
    }

    private sealed class BufferedHttpStream(Stream inner)
    {
        private readonly byte[] _buf = new byte[8192];
        private int _pos;
        private int _len;

        public async Task<byte[]?> ReadHeadersAsync(int maxHeaderBytes, CancellationToken ct)
        {
            using var ms = new MemoryStream(512);
            int matched = 0; // Matches "\r\n\r\n"

            while (ms.Length < maxHeaderBytes)
            {
                int b = await ReadByteAsync(ct);
                if (b < 0)
                    return null;

                ms.WriteByte((byte)b);
                if ((matched == 0 || matched == 2) && b == '\r')
                    matched++;
                else if ((matched == 1 || matched == 3) && b == '\n')
                    matched++;
                else
                    matched = b == '\r' ? 1 : 0;

                if (matched == 4)
                    return ms.ToArray();
            }

            return null;
        }

        public async Task<byte[]?> ReadExactAsync(int count, CancellationToken ct)
        {
            var result = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int available = _len - _pos;
                if (available > 0)
                {
                    int toCopy = Math.Min(available, count - offset);
                    Buffer.BlockCopy(_buf, _pos, result, offset, toCopy);
                    _pos += toCopy;
                    offset += toCopy;
                }
                else
                {
                    int read = await inner.ReadAsync(result.AsMemory(offset, count - offset), ct);
                    if (read <= 0)
                        return null;
                    offset += read;
                }
            }
            return result;
        }

        public async Task<(bool TooLarge, bool Malformed, byte[] Bytes)> ReadChunkedBodyAsync(int maxBytes, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            while (true)
            {
                var sizeLine = await ReadLineAsciiAsync(1024, ct);
                if (sizeLine is null)
                    return (false, true, []);

                int semi = sizeLine.IndexOf(';');
                var hexPart = (semi >= 0 ? sizeLine[..semi] : sizeLine).Trim();
                if (!int.TryParse(hexPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize) || chunkSize < 0)
                    return (false, true, []);

                if (chunkSize == 0)
                {
                    // Drain trailing headers until blank line.
                    while (true)
                    {
                        var trailer = await ReadLineAsciiAsync(1024, ct);
                        if (trailer is null || trailer.Length == 0)
                            break;
                    }
                    return (false, false, ms.ToArray());
                }

                if (ms.Length + chunkSize > maxBytes)
                    return (true, false, []);

                var chunkBytes = await ReadExactAsync(chunkSize, ct);
                if (chunkBytes is null)
                    return (false, true, []);
                ms.Write(chunkBytes, 0, chunkBytes.Length);

                var crlf = await ReadExactAsync(2, ct);
                if (crlf is null || crlf[0] != '\r' || crlf[1] != '\n')
                    return (false, true, []);
            }
        }

        private async Task<string?> ReadLineAsciiAsync(int maxLen, CancellationToken ct)
        {
            using var ms = new MemoryStream(64);
            while (ms.Length < maxLen)
            {
                int b = await ReadByteAsync(ct);
                if (b < 0)
                    return null;
                if (b == '\n')
                {
                    var arr = ms.ToArray();
                    int len = arr.Length > 0 && arr[^1] == '\r' ? arr.Length - 1 : arr.Length;
                    return Encoding.ASCII.GetString(arr, 0, len);
                }
                ms.WriteByte((byte)b);
            }
            return null;
        }

        private async Task<int> ReadByteAsync(CancellationToken ct)
        {
            if (_pos < _len)
                return _buf[_pos++];

            _pos = 0;
            _len = await inner.ReadAsync(_buf, ct);
            if (_len <= 0)
                return -1;
            return _buf[_pos++];
        }
    }

    private static string GetDefaultServerName()
    {
        var machine = Environment.MachineName;
        return string.IsNullOrWhiteSpace(machine) ? "Meloberry Studio" : machine.Trim();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            StopCoreAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort teardown.
        }
        _lifecycleGate.Dispose();
        _connectionGate.Dispose();
    }
}
