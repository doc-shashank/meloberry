using System.Drawing;
using System.Text.Json;
using Meloberry.Application.Abstractions;
using Microsoft.Web.WebView2.Core;

namespace Meloberry.Gui.Bridge;

public sealed class WebViewHost : IWebMessageTransport, IAssetPreviewHost, IDisposable
{
    public const string VirtualHostName = "app.meloberry.local";
    public const string AssetsVirtualHostName = "assets.meloberry.local";

    private readonly SynchronizationContext? _uiSyncContext;
    private readonly string _userDataFolder;
    private readonly string _webAssetsDirectory;
    private readonly object _assetGate = new();
    private string? _mappedAssetRoot;
    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _webView;
    private bool _disposed;

    public event Action<string>? MessageReceived;
    public event Action? NavigationCompleted;

    public WebViewHost(
        IStoragePathProvider storagePathProvider,
        string? webAssetsDirectory = null,
        SynchronizationContext? uiSyncContext = null)
    {
        _uiSyncContext = uiSyncContext ?? SynchronizationContext.Current;
        _userDataFolder = Path.Combine(storagePathProvider.AppDataDirectory, "webview2");
        _webAssetsDirectory = string.IsNullOrWhiteSpace(webAssetsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "WebAssets")
            : Path.GetFullPath(webAssetsDirectory);
    }

    public bool IsInitialized => _webView is not null;

    public async Task InitializeAsync(nint parentHwnd, int initialWidth, int initialHeight)
    {
        Directory.CreateDirectory(_userDataFolder);
        Directory.CreateDirectory(_webAssetsDirectory);

        _environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: _userDataFolder);

        _controller = await _environment.CreateCoreWebView2ControllerAsync(parentHwnd);
        _controller.DefaultBackgroundColor = Color.Transparent;
        _controller.Bounds = new Rectangle(0, 0, Math.Max(1, initialWidth), Math.Max(1, initialHeight));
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

        _webView.WebMessageReceived += OnWebMessageReceived;
        _webView.NavigationCompleted += OnNavigationCompleted;
        _webView.Navigate($"https://{VirtualHostName}/index.html");
    }

    public void Resize(int width, int height)
    {
        if (_controller is null || _disposed) return;
        _controller.Bounds = new Rectangle(0, 0, Math.Max(1, width), Math.Max(1, height));
    }

    public void PostMessage(string json)
    {
        if (_disposed) return;
        InvokeOnUiThread(() =>
        {
            if (_disposed || _webView is null) return;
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
        if (_disposed || string.IsNullOrWhiteSpace(directoryPath))
            return null;

        string fullDir;
        try
        {
            fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath.Trim()));
        }
        catch
        {
            return null;
        }

        if (!Directory.Exists(fullDir))
            return null;

        bool changed;
        lock (_assetGate)
        {
            changed = !string.Equals(_mappedAssetRoot, fullDir, StringComparison.OrdinalIgnoreCase);
            _mappedAssetRoot = fullDir;
        }

        if (changed)
        {
            InvokeOnUiThread(() =>
            {
                if (_disposed || _webView is null) return;
                _webView.SetVirtualHostNameToFolderMapping(
                    AssetsVirtualHostName,
                    fullDir,
                    CoreWebView2HostResourceAccessKind.Allow);
            });
        }

        return $"https://{AssetsVirtualHostName}/";
    }

    public string? BuildAssetUrl(string filePath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(filePath))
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

        string? root;
        lock (_assetGate)
            root = _mappedAssetRoot;

        if (string.IsNullOrWhiteSpace(root) || !IsPathInsideDirectory(fullFile, root))
        {
            var parent = Path.GetDirectoryName(fullFile);
            if (string.IsNullOrWhiteSpace(parent) || MapAssetDirectory(parent) is null)
                return null;
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        }

        var relative = Path.GetRelativePath(root, fullFile).Replace('\\', '/');
        var encodedSegments = relative
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);
        return $"https://{AssetsVirtualHostName}/{string.Join('/', encodedSegments)}";
    }

    private static bool IsPathInsideDirectory(string fullFilePath, string rootDirectory)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory)) + Path.DirectorySeparatorChar;
        return fullFilePath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var raw = e.WebMessageAsJson;
        if (!string.IsNullOrWhiteSpace(raw))
            MessageReceived?.Invoke(raw);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
            NavigationCompleted?.Invoke();
    }

    private void InvokeOnUiThread(Action action)
    {
        if (_uiSyncContext is null || SynchronizationContext.Current == _uiSyncContext)
        {
            action();
        }
        else
        {
            _uiSyncContext.Post(_ => action(), null);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_webView is not null)
        {
            _webView.WebMessageReceived -= OnWebMessageReceived;
            _webView.NavigationCompleted -= OnNavigationCompleted;
            _webView = null;
        }
        _controller?.Close();
        _controller = null;
        _environment = null;
    }
}
