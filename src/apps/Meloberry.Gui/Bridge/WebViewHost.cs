using System.Collections.Concurrent;
using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Windowing;
using Microsoft.Web.WebView2.Core;

namespace Meloberry.Gui.Bridge;

public sealed class WebViewHost : IWebMessageTransport, IAssetPreviewHost, IAssetUrlResolver, IDisposable
{
    public const string VirtualHostName = "app.meloberry.local";
    public const string AssetsVirtualHostName = "assets.meloberry.local";
    private const string AssetFileRoutePrefix = "/__mby_file__/";
    private const int MaxRegisteredAssetFiles = 2048;

    private readonly SynchronizationContext? _uiSyncContext;
    private readonly string _userDataFolder;
    private readonly string _webAssetsDirectory;
    private readonly int? _cdpPort;
    private readonly ApprovedAssetPathRegistry? _approvedAssetPaths;
    private readonly object _assetGate = new();
    private readonly ConcurrentDictionary<string, string> _registeredAssetFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _registeredAssetOrder = new();
    private string? _mappedAssetRoot;
    private CoreWebView2Environment? _environment;
    private Task<CoreWebView2Environment>? _prewarmEnvTask;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _webView;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public event Action<string>? MessageReceived;

    public WebViewHost(
        IStoragePathProvider storagePathProvider,
        string? webAssetsDirectory = null,
        SynchronizationContext? uiSyncContext = null,
        int? cdpPort = null,
        ApprovedAssetPathRegistry? approvedAssetPaths = null)
    {
        _uiSyncContext = uiSyncContext ?? SynchronizationContext.Current;
        _userDataFolder = Path.Combine(storagePathProvider.AppDataDirectory, "webview2");
        _webAssetsDirectory = string.IsNullOrWhiteSpace(webAssetsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "WebAssets")
            : Path.GetFullPath(webAssetsDirectory);
        _cdpPort = cdpPort is >= 1 and <= 65535 ? cdpPort : null;
        _approvedAssetPaths = approvedAssetPaths;
    }

    public bool IsInitialized => _webView is not null;

    public void PrewarmEnvironment()
    {
        if (IsDisposed || _prewarmEnvTask is not null) return;
        Directory.CreateDirectory(_userDataFolder);
        Directory.CreateDirectory(_webAssetsDirectory);
        var envOptions = _cdpPort is > 0
            ? new CoreWebView2EnvironmentOptions($"--remote-debugging-port={_cdpPort.Value}")
            : null;
        _prewarmEnvTask = CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: _userDataFolder,
            options: envOptions);
    }

    public async Task InitializeAsync(nint parentHwnd, int initialWidth, int initialHeight, int initialInset = 0)
    {
        if (IsDisposed) return;

        PrewarmEnvironment();
        var environment = await _prewarmEnvTask!;

        if (IsDisposed) return;
        _environment = environment;

        var controller = await _environment.CreateCoreWebView2ControllerAsync(parentHwnd);
        if (IsDisposed)
        {
            controller.Close();
            return;
        }

        _controller = controller;
        _controller.DefaultBackgroundColor = Color.Transparent;
        _controller.Bounds = ComputeBounds(initialWidth, initialHeight, initialInset);
        _controller.IsVisible = true;

        _webView = _controller.CoreWebView2;
        _webView.Settings.IsStatusBarEnabled = false;
        _webView.Settings.AreDefaultContextMenusEnabled = true;
        _webView.Settings.AreDevToolsEnabled = true;
        _webView.Settings.IsWebMessageEnabled = true;

        _webView.SetVirtualHostNameToFolderMapping(
            VirtualHostName,
            _webAssetsDirectory,
            CoreWebView2HostResourceAccessKind.Allow);

        _webView.AddWebResourceRequestedFilter(
            $"https://{AssetsVirtualHostName}{AssetFileRoutePrefix}*",
            CoreWebView2WebResourceContext.All);
        _webView.WebResourceRequested += OnAssetWebResourceRequested;

        _webView.WebMessageReceived += OnWebMessageReceived;
        _webView.Navigate($"https://{VirtualHostName}/index.html");
    }

    public void Resize(int width, int height, int inset = 0)
    {
        if (_controller is null || IsDisposed) return;
        _controller.Bounds = ComputeBounds(width, height, inset);
    }

    private static Rectangle ComputeBounds(int width, int height, int inset)
    {
        int safeInset = Math.Max(0, inset);
        int boundedW = Math.Max(1, width - safeInset * 2);
        int boundedH = Math.Max(1, height - safeInset * 2);
        if (width <= safeInset * 2 || height <= safeInset * 2)
            return new Rectangle(0, 0, Math.Max(1, width), Math.Max(1, height));

        return new Rectangle(safeInset, safeInset, boundedW, boundedH);
    }

    public void PostMessage(string json)
    {
        if (IsDisposed) return;
        InvokeOnUiThread(() =>
        {
            if (IsDisposed || _webView is null) return;
            _webView.PostWebMessageAsJson(json);
        });
    }

    public void PostEvent(string eventName, object? payload)
    {
        var envelope = new RpcEventEnvelope("event", eventName, payload);
        var json = JsonSerializer.Serialize(envelope, RpcJson.Options);
        PostMessage(json);
    }

    public string? MapAssetDirectory(string directoryPath)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(directoryPath))
            return null;

        string fullDir;
        try
        {
            fullDir = NormalizeDirectoryPath(directoryPath.Trim());
        }
        catch
        {
            return null;
        }

        if (!Directory.Exists(fullDir))
            return null;

        bool mapped = false;
        InvokeOnUiThreadSync(() =>
        {
            if (IsDisposed || _webView is null) return;

            bool needsMapping;
            lock (_assetGate)
            {
                needsMapping = !string.Equals(_mappedAssetRoot, fullDir, StringComparison.OrdinalIgnoreCase);
            }

            if (needsMapping)
            {
                _webView.SetVirtualHostNameToFolderMapping(
                    AssetsVirtualHostName,
                    fullDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                lock (_assetGate)
                {
                    _mappedAssetRoot = fullDir;
                }
            }

            mapped = true;
        });

        return mapped ? $"https://{AssetsVirtualHostName}/" : null;
    }

    public string? ResolveAssetUrl(string fullFilePath) => BuildAssetUrl(fullFilePath);

    public string? ResolveAppAssetUrl(string relativePath)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(relativePath))
            return null;
        var norm = relativePath.Trim().Replace('\\', '/').TrimStart('/');
        return $"https://{VirtualHostName}/{norm}";
    }

    public string? BuildAssetUrl(string filePath)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(filePath))
            return null;

        string fullFile;
        try
        {
            fullFile = Path.GetFullPath(filePath.Trim());
        }
        catch
        {
            return null;
        }

        if (!File.Exists(fullFile))
            return null;

        // Serve individual asset previews through a hash-keyed WebResourceRequested route so
        // previewing files across multiple directories never clobbers an existing virtual-host root
        // and never races with SetVirtualHostNameToFolderMapping. Append a file version query
        // parameter so in-place overwrites bypass Blink's in-memory image cache.
        var token = ComputeAssetToken(fullFile);
        RegisterAssetFileBounded(token, fullFile);
        var fileName = Path.GetFileName(fullFile);
        var info = new FileInfo(fullFile);
        var version = $"{info.LastWriteTimeUtc.Ticks}-{info.Length}";
        return $"https://{AssetsVirtualHostName}{AssetFileRoutePrefix}{token}/{Uri.EscapeDataString(fileName)}?v={version}";
    }

    public void ClearRegisteredAssets(string? directoryPrefix = null)
    {
        lock (_assetGate)
        {
            if (string.IsNullOrWhiteSpace(directoryPrefix))
            {
                _registeredAssetFiles.Clear();
                _registeredAssetOrder.Clear();
                return;
            }

            string normalizedPrefix;
            try
            {
                normalizedPrefix = NormalizeDirectoryPath(directoryPrefix.Trim());
            }
            catch
            {
                return;
            }

            foreach (var kv in _registeredAssetFiles.ToArray())
            {
                if (PathConfinement.IsSameOrInsideDirectory(normalizedPrefix, kv.Value))
                    _registeredAssetFiles.TryRemove(kv.Key, out _);
            }
        }
    }

    private void RegisterAssetFileBounded(string token, string fullFile)
    {
        lock (_assetGate)
        {
            bool isNew = !_registeredAssetFiles.ContainsKey(token);
            _registeredAssetFiles[token] = fullFile;
            if (isNew)
                _registeredAssetOrder.Enqueue(token);

            while (_registeredAssetFiles.Count > MaxRegisteredAssetFiles && _registeredAssetOrder.TryDequeue(out var oldestToken))
            {
                if (string.Equals(oldestToken, token, StringComparison.OrdinalIgnoreCase))
                    continue;
                _registeredAssetFiles.TryRemove(oldestToken, out _);
            }
        }
    }

    private static string NormalizeDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;

        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string ComputeAssetToken(string fullFilePath)
    {
        var normalized = fullFilePath.ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
    }

    private void OnAssetWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (IsDisposed || _environment is null)
            return;

        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
            return;

        var path = uri.AbsolutePath;
        if (!path.StartsWith(AssetFileRoutePrefix, StringComparison.OrdinalIgnoreCase))
            return;

        var rest = path[AssetFileRoutePrefix.Length..];
        int slashIdx = rest.IndexOf('/');
        var token = slashIdx >= 0 ? rest[..slashIdx] : rest;

        if (string.IsNullOrWhiteSpace(token) ||
            !_registeredAssetFiles.TryGetValue(token, out var fullFile) ||
            !File.Exists(fullFile))
        {
            e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
            return;
        }

        var deferral = e.GetDeferral();
        var env = _environment;
        var targetFile = fullFile;
        _ = Task.Run(async () =>
        {
            byte[]? bytes = null;
            bool notFound = false;
            try
            {
                await using var fs = new FileStream(
                    targetFile,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 81920,
                    useAsync: true);
                bytes = new byte[fs.Length];
                await fs.ReadExactlyAsync(bytes);
            }
            catch (FileNotFoundException)
            {
                notFound = true;
            }
            catch (DirectoryNotFoundException)
            {
                notFound = true;
            }
            catch
            {
                bytes = null;
            }

            bool posted = TryInvokeOnUiThread(() =>
            {
                MemoryStream? stream = null;
                try
                {
                    if (IsDisposed)
                        return;

                    if (notFound)
                    {
                        e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
                    }
                    else if (bytes is not null)
                    {
                        stream = new MemoryStream(bytes, writable: false);
                        var contentType = GuessContentType(targetFile);
                        e.Response = env.CreateWebResourceResponse(
                            stream,
                            200,
                            "OK",
                            $"Content-Type: {contentType}\r\nCache-Control: no-cache");
                        stream = null; // ownership transferred to WebView2 response
                    }
                    else
                    {
                        e.Response = env.CreateWebResourceResponse(null, 500, "Internal Server Error", "Content-Type: text/plain");
                    }
                }
                catch
                {
                    stream?.Dispose();
                    // Ignore COM exceptions if WebView2 closed mid-request.
                }
                finally
                {
                    try { deferral.Complete(); } catch { }
                }
            });

            if (!posted)
            {
                try { deferral.Complete(); } catch { }
            }
        });
    }

    private static string GuessContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            ".ico" => "image/x-icon",
            ".pdf" => "application/pdf",
            ".md" or ".txt" => "text/plain; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            _ => "application/octet-stream"
        };

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (IsDisposed)
            return;

        var raw = e.WebMessageAsJson;
        if (string.IsNullOrWhiteSpace(raw))
            return;

        if (TryHandleInternalWebMessage(raw, e))
            return;

        // Defer inbound RPC dispatch off the WebMessageReceived callback stack so
        // Win32 modal loops (file/folder dialogs, window drag) never violate WebView2 re-entrancy rules.
        if (_uiSyncContext is not null)
        {
            _uiSyncContext.Post(_ =>
            {
                if (!IsDisposed)
                    MessageReceived?.Invoke(raw);
            }, null);
        }
        else
        {
            MessageReceived?.Invoke(raw);
        }
    }

    private bool TryHandleInternalWebMessage(string rawJson, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? id = null;
        bool matchedInternalMethod = false;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("method", out var methodEl) ||
                methodEl.ValueKind != JsonValueKind.String ||
                !string.Equals(methodEl.GetString(), "__webview.resolveDroppedFile", StringComparison.Ordinal))
            {
                return false;
            }

            matchedInternalMethod = true;
            id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString()
                : null;

            string? resolvedPath = null;
            if (e.AdditionalObjects is not null)
            {
                foreach (var obj in e.AdditionalObjects)
                {
                    if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                    {
                        resolvedPath = file.Path;
                        _approvedAssetPaths?.ApproveFile(resolvedPath);
                        break;
                    }
                }
            }

            var response = RpcResponseEnvelope.Success(id, new { path = resolvedPath });
            PostMessage(JsonSerializer.Serialize(response, RpcJson.Options));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception ex) when (matchedInternalMethod)
        {
            try
            {
                var err = RpcResponseEnvelope.Failure(
                    id,
                    new RpcErrorPayload("WebView.DroppedFileError", ex.Message, "failure"));
                PostMessage(JsonSerializer.Serialize(err, RpcJson.Options));
            }
            catch
            {
            }
            return true;
        }
    }

    private void InvokeOnUiThread(Action action) => _ = TryInvokeOnUiThread(action);

    private bool TryInvokeOnUiThread(Action action)
    {
        if (IsDisposed)
            return false;

        if (_uiSyncContext is null || SynchronizationContext.Current == _uiSyncContext)
        {
            action();
            return true;
        }

        if (_uiSyncContext is Win32SynchronizationContext win32Ctx)
            return win32Ctx.TryPost(_ => action(), null);

        _uiSyncContext.Post(_ => action(), null);
        return true;
    }

    private void InvokeOnUiThreadSync(Action action)
    {
        if (_uiSyncContext is null || SynchronizationContext.Current == _uiSyncContext)
        {
            action();
        }
        else
        {
            try
            {
                _uiSyncContext.Send(_ => action(), null);
            }
            catch (InvalidOperationException)
            {
                // Window closed while marshalling synchronously.
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        ClearRegisteredAssets();
        if (_webView is not null)
        {
            _webView.WebResourceRequested -= OnAssetWebResourceRequested;
            _webView.WebMessageReceived -= OnWebMessageReceived;
            _webView = null;
        }
        _controller?.Close();
        _controller = null;
        _environment = null;
    }
}
