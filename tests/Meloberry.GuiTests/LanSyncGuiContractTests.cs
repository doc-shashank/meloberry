using System.Text.Json;
using Meloberry.Application.LanSync;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Gui.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

public sealed class LanSyncGuiContractTests : IDisposable
{
    private readonly string _tempAppData = Path.Combine(Path.GetTempPath(), $"mby_gui_lansync_{Guid.NewGuid():N}");

    public LanSyncGuiContractTests()
    {
        Directory.CreateDirectory(_tempAppData);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempAppData))
                Directory.Delete(_tempAppData, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void GuiServiceRegistration_RegistersLanSyncRpcControllerMethods()
    {
        var services = new ServiceCollection();
        services.AddMeloberryGui(opts => opts.AppDataDirectory = _tempAppData);
        services.AddSingleton<IWebMessageTransport, StubTransport>();
        services.AddSingleton<IShellWindowBridge, StubShellWindowBridge>();

        using var provider = services.BuildServiceProvider();
        using var router = provider.GetRequiredService<RpcRouter>();

        var expectedMethods = new[]
        {
            "lansync.status",
            "lansync.toggle",
            "lansync.pair.start",
            "lansync.devices.list",
            "lansync.devices.revoke"
        };

        foreach (var method in expectedMethods)
        {
            Assert.Contains(router.RegisteredMethods, m => string.Equals(m, method, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task LanSyncRpcController_StatusAndDevicesRoundTrip()
    {
        var services = new ServiceCollection();
        services.AddMeloberryGui(opts => opts.AppDataDirectory = _tempAppData);
        services.AddSingleton<IWebMessageTransport, StubTransport>();
        services.AddSingleton<IShellWindowBridge, StubShellWindowBridge>();

        using var provider = services.BuildServiceProvider();
        using var router = provider.GetRequiredService<RpcRouter>();

        var statusResp = await router.DispatchAsync(JsonSerializer.Serialize(new { id = "1", method = "lansync.status", @params = new { } }));
        Assert.True(statusResp.Ok, statusResp.Error?.Message);

        var devicesResp = await router.DispatchAsync(JsonSerializer.Serialize(new { id = "2", method = "lansync.devices.list", @params = new { } }));
        Assert.True(devicesResp.Ok, devicesResp.Error?.Message);
    }

    [Fact]
    public async Task LanSyncRpcController_RejectsPairStartWhenStopped_AndPropagatesToggleStartErrors()
    {
        var services = new ServiceCollection();
        services.AddMeloberryGui(opts => opts.AppDataDirectory = _tempAppData);
        services.AddSingleton<IWebMessageTransport, StubTransport>();
        services.AddSingleton<IShellWindowBridge, StubShellWindowBridge>();
        services.Replace(ServiceDescriptor.Singleton<ILanSyncHostService>(new FailingLanSyncHostService()));

        using var provider = services.BuildServiceProvider();
        using var router = provider.GetRequiredService<RpcRouter>();

        var pairResp = await router.DispatchAsync(JsonSerializer.Serialize(new { id = "1", method = "lansync.pair.start", @params = new { } }));
        Assert.False(pairResp.Ok);
        Assert.Equal("LanSync.NotRunning", pairResp.Error?.Code);

        var toggleResp = await router.DispatchAsync(JsonSerializer.Serialize(new { id = "2", method = "lansync.toggle", @params = new { enabled = true } }));
        Assert.False(toggleResp.Ok);
        Assert.Equal("LanSync.StartFailed", toggleResp.Error?.Code);
    }

    [Fact]
    public void SettingsModal_ContainsAndroidCompanionLanSyncControls()
    {
        var js = ReadGuiWebAsset("js", "domains", "shell", "settings-modal.js");
        Assert.Contains("lansync.status", js, StringComparison.Ordinal);
        Assert.Contains("lansync.pair.start", js, StringComparison.Ordinal);
        Assert.Contains("lansync.devices.revoke", js, StringComparison.Ordinal);
        Assert.Contains("lanSyncHostSelect", js, StringComparison.Ordinal);
        Assert.Contains("btnLanSyncCopyFp", js, StringComparison.Ordinal);
        Assert.Contains("btnLanSyncCopyLink", js, StringComparison.Ordinal);
        Assert.Contains("quietZone: 4", js, StringComparison.Ordinal);
        Assert.Contains("Windows Defender Firewall", js, StringComparison.Ordinal);
    }

    [Fact]
    public void GuiApplicationHost_AutoStartsAndStopsLanSyncHostService()
    {
        var repoRoot = FindRepoRoot();
        var hostCode = File.ReadAllText(Path.Combine(repoRoot, "src", "apps", "Meloberry.Gui", "Hosting", "GuiApplicationHost.cs"));
        Assert.Contains("ILanSyncHostService", hostCode, StringComparison.Ordinal);
        Assert.Contains("StartAsync", hostCode, StringComparison.Ordinal);
        Assert.Contains("StopAsync", hostCode, StringComparison.Ordinal);
    }

    private sealed class StubTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived;
        public void PostMessage(string json) { }
        public void PostEvent(string eventName, object? payload) { _ = MessageReceived; }
    }

    private sealed class StubShellWindowBridge : IShellWindowBridge
    {
        public bool IsMaximized => false;
        public void Minimize() { }
        public bool ToggleMaximize() => false;
        public void Close() { }
        public void BeginDragMove() { }
        public void SetTheme(string theme) { }
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => null;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => null;
        public string? ShowFolderDialog(string? title) => null;
        public bool OpenInExplorer(string path) => false;
        public bool OpenFile(string path) => false;
    }

    private sealed class FailingLanSyncHostService : ILanSyncHostService
    {
        public LanSyncHostStatus CurrentStatus { get; } = new(
            IsRunning: false,
            Enabled: false,
            Port: LanSyncConfiguration.DefaultPort,
            BindAddress: "0.0.0.0",
            LanAddresses: ["192.168.1.42"],
            ServerName: "Test Studio",
            CertFingerprintSha256: string.Empty,
            LastError: "Port blocked");

        public Task<Result<LanSyncHostStatus>> StartAsync(LanSyncStartOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<LanSyncHostStatus>.Failure(LanSyncErrors.StartFailed("Port blocked")));

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
