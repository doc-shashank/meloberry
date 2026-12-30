using System.Collections.Concurrent;
using System.Text.Json;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.GuiTests.Support;

internal sealed class GuiTestHost : IDisposable
{
    internal sealed class CapturingTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived;
        public ConcurrentQueue<string> PostedMessages { get; } = new();
        public ConcurrentQueue<(string EventName, object? Payload)> PostedEvents { get; } = new();

        public void PostMessage(string json) => PostedMessages.Enqueue(json);
        public void PostEvent(string eventName, object? payload) => PostedEvents.Enqueue((eventName, payload));
        public void SimulateInbound(string json) => MessageReceived?.Invoke(json);
    }

    internal sealed class StubShellBridge : IShellWindowBridge
    {
        public int MinimizeCount { get; private set; }
        public int CloseCount { get; private set; }
        public int DragCount { get; private set; }
        public string? LastTheme { get; private set; }
        public bool IsMaximized { get; set; }
        public string? NextOpenFile { get; set; }
        public string? NextSaveFile { get; set; }
        public string? NextFolder { get; set; }
        public List<string> OpenedPaths { get; } = [];
        public List<string> OpenedFiles { get; } = [];

        public void Minimize() => MinimizeCount++;
        public bool ToggleMaximize() => IsMaximized = !IsMaximized;
        public void Close() => CloseCount++;
        public void BeginDragMove() => DragCount++;
        public void SetTheme(string theme) => LastTheme = theme;
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => NextOpenFile;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => NextSaveFile;
        public string? ShowFolderDialog(string? title) => NextFolder;

        public bool OpenInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) return false;
            OpenedPaths.Add(path);
            return true;
        }

        public bool OpenFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) return false;
            OpenedFiles.Add(path);
            return true;
        }
    }

    internal sealed class MockAssetPreviewHost : IAssetPreviewHost
    {
        public List<string> MappedDirectories { get; } = [];
        public List<string> BuiltAssetFiles { get; } = [];
        public string? LastMappedDirectory => MappedDirectories.LastOrDefault();

        public string? MapAssetDirectory(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return null;
            var full = Path.GetFullPath(directoryPath);
            MappedDirectories.Add(full);
            return "https://assets.meloberry.local/";
        }

        public string? BuildAssetUrl(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            var full = Path.GetFullPath(filePath);
            BuiltAssetFiles.Add(full);
            return $"https://assets.meloberry.local/__mby_file__/mock/{Uri.EscapeDataString(Path.GetFileName(full))}";
        }
    }

    public WorkspaceTestFixture Fixture { get; }
    public ServiceProvider Provider { get; }
    public RpcRouter Router { get; }
    public CapturingTransport Transport { get; }
    public StubShellBridge Shell { get; }
    public MockAssetPreviewHost Assets { get; }
    private readonly bool _ownsFixture;

    private GuiTestHost(
        WorkspaceTestFixture fixture,
        bool ownsFixture,
        ServiceProvider provider,
        CapturingTransport transport,
        StubShellBridge shell,
        MockAssetPreviewHost assets)
    {
        Fixture = fixture;
        _ownsFixture = ownsFixture;
        Provider = provider;
        Router = provider.GetRequiredService<RpcRouter>();
        Transport = transport;
        Shell = shell;
        Assets = assets;
    }

    public static GuiTestHost Create(
        WorkspaceTestFixture? fixture = null,
        Action<IServiceCollection>? overrides = null,
        Action<GuiHostOptions>? configureHost = null)
    {
        var ownsFixture = fixture is null;
        var fx = fixture ?? new WorkspaceTestFixture();
        var transport = new CapturingTransport();
        var shell = new StubShellBridge();
        var assets = new MockAssetPreviewHost();
        var services = new ServiceCollection();
        services.AddMeloberryGui(opts =>
        {
            opts.AppDataDirectory = fx.AppDataDir;
            opts.InitialWorkspaceDirectory = fx.WorkDir;
            configureHost?.Invoke(opts);
        });
        services.AddSingleton<IWebMessageTransport>(transport);
        services.AddSingleton<IShellWindowBridge>(shell);
        services.AddSingleton<IAssetPreviewHost>(assets);
        overrides?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        return new GuiTestHost(fx, ownsFixture, provider, transport, shell, assets);
    }

    public async Task<JsonElement> CallRpcAsync(string method, object? parameters = null)
    {
        var reqJson = JsonSerializer.Serialize(
            new { id = Guid.NewGuid().ToString("N"), method, @params = parameters },
            RpcJson.Options);
        var resp = await Router.DispatchAsync(reqJson);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(resp, RpcJson.Options));
        return doc.RootElement.Clone();
    }

    public async Task<JsonElement> CallRpcSuccessAsync(string method, object? parameters = null)
    {
        var root = await CallRpcAsync(method, parameters);
        Assert.True(
            root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean(),
            $"Expected RPC '{method}' to succeed, but got: {root}");
        return root.TryGetProperty("data", out var data) ? data.Clone() : default;
    }

    public async Task<JsonElement> CallRpcErrorAsync(string method, object? parameters = null)
    {
        var root = await CallRpcAsync(method, parameters);
        var hasError = root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object;
        Assert.True(
            root.TryGetProperty("ok", out var okEl) && !okEl.GetBoolean() && hasError,
            $"Expected RPC '{method}' to return error, but got: {root}");
        return error.Clone();
    }

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Meloberry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Meloberry.sln from test base directory.");
    }

    public static string GuiRoot => Path.Combine(FindRepoRoot(), "src", "apps", "Meloberry.Gui");

    public static string ReadGuiWebAsset(params string[] relativeSegments)
    {
        var full = Path.Combine([GuiRoot, "WebAssets", .. relativeSegments]);
        Assert.True(File.Exists(full), $"Missing GUI WebAsset file: {full}");
        return File.ReadAllText(full);
    }

    public void Dispose()
    {
        Provider.Dispose();
        if (_ownsFixture)
            Fixture.Dispose();
    }
}
