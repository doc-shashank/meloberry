using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;
using Meloberry.Application.Media;
using Meloberry.Application.WebApp;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Gui.Windowing;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Gui.Hosting;

public static class GuiApplicationHost
{
    public static int Run(string[] args)
    {
        var parsed = ParseArgs(args);

        var mutexName = BuildSingleInstanceMutexName(parsed.AppDataDirectory);
        var windowClassName = BuildWindowClassName(parsed.AppDataDirectory);
        using var singleInstanceMutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
        if (!createdNew)
        {
            Win32Window.TryFocusExistingAndHandoffWorkspace(parsed.WorkspaceDirectory, windowClassName);
            return 0;
        }

        using var window = new Win32Window("Meloberry", 1280, 820, parsed.BorderlessChrome, windowClassName);
        SynchronizationContext.SetSynchronizationContext(window.SyncContext);

        var services = new ServiceCollection();
        services.AddMeloberryGui(opts =>
        {
            opts.AppDataDirectory = parsed.AppDataDirectory;
            opts.InitialWorkspaceDirectory = parsed.WorkspaceDirectory;
            opts.BorderlessChrome = parsed.BorderlessChrome;
            opts.CdpPort = parsed.CdpPort;
        });

        services.AddSingleton<IShellWindowBridge>(window);
        services.AddSingleton<WebViewHost>(sp => new WebViewHost(
            sp.GetRequiredService<IStoragePathProvider>(),
            webAssetsDirectory: sp.GetRequiredService<GuiHostOptions>().WebAssetsDirectory,
            uiSyncContext: window.SyncContext,
            cdpPort: sp.GetRequiredService<GuiHostOptions>().CdpPort,
            approvedAssetPaths: sp.GetRequiredService<ApprovedAssetPathRegistry>()));
        services.AddSingleton<IWebMessageTransport>(sp => sp.GetRequiredService<WebViewHost>());
        services.AddSingleton<IAssetPreviewHost>(sp => sp.GetRequiredService<WebViewHost>());
        services.AddSingleton<IAssetUrlResolver>(sp => sp.GetRequiredService<WebViewHost>());

        var provider = services.BuildServiceProvider();
        WebViewHost? webViewHost = null;
        IViewerSessionManager? viewerSessions = null;
        ILanSyncHostService? lanSyncHost = null;
        try
        {
            webViewHost = provider.GetRequiredService<WebViewHost>();
            webViewHost.PrewarmEnvironment();
            using var router = provider.GetRequiredService<RpcRouter>();
            viewerSessions = provider.GetRequiredService<IViewerSessionManager>();
            lanSyncHost = provider.GetService<ILanSyncHostService>();
            var workingDirectoryProvider = provider.GetRequiredService<IMutableWorkingDirectoryProvider>();

            var bootDir = parsed.WorkspaceDirectory ?? workingDirectoryProvider.GetCurrentDirectory();
            if (!string.IsNullOrWhiteSpace(bootDir) && Directory.Exists(bootDir))
                workingDirectoryProvider.SetActiveDirectory(bootDir);

            if (lanSyncHost is not null)
            {
                var hostToStart = lanSyncHost;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var scope = provider.CreateScope();
                        var deviceStore = scope.ServiceProvider.GetRequiredService<ILanSyncDeviceStore>();
                        var config = await deviceStore.GetConfigurationAsync();
                        if (config.Enabled)
                        {
                            await hostToStart.StartAsync(new LanSyncStartOptions(
                                Port: config.Port,
                                EnableMdns: true,
                                ServerName: config.ServerName));
                        }
                    }
                    catch
                    {
                        // Non-fatal: LAN Sync failure must never block Desktop Studio launch.
                    }
                });
            }

            window.Resized += (width, height) => webViewHost.Resize(width, height, window.GetWebViewInset());
            window.MaximizedStateChanged += maximized => webViewHost.PostEvent("shell.window.stateChanged", new { maximized });
            window.WorkspaceHandoffRequested += wsPath =>
            {
                var activeRes = workingDirectoryProvider.SetActiveDirectory(wsPath);
                if (activeRes.IsSuccess)
                {
                    webViewHost.ClearRegisteredAssets();
                    webViewHost.PostEvent("shell.workspace.switched", new { workspacePath = activeRes.Value });
                }
            };

            int exitCode = 0;
            int smokeReportWritten = 0;
            if (!string.IsNullOrWhiteSpace(parsed.SmokeReportPath))
            {
                var smokeTracker = new SmokeCheckTracker();
                router.RpcDispatched += smokeTracker.OnRpcDispatched;

                // Give WebView2 boot + initial RPC round-trips up to 20s in smoke mode
                _ = Task.Run(async () =>
                {
                    var deadline = DateTime.UtcNow.AddSeconds(20);
                    while (DateTime.UtcNow < deadline && Volatile.Read(ref smokeReportWritten) == 0)
                    {
                        if (smokeTracker.AllSucceeded || smokeTracker.HasFailure)
                        {
                            await Task.Delay(500);
                            break;
                        }
                        await Task.Delay(150);
                    }

                    if (Interlocked.CompareExchange(ref smokeReportWritten, 1, 0) == 0)
                    {
                        bool ok = webViewHost.IsInitialized && smokeTracker.AllSucceeded && !smokeTracker.HasFailure;
                        string? smokeError = null;
                        if (!ok)
                        {
                            smokeError = smokeTracker.FirstFailureMessage
                                ?? $"Smoke check incomplete (initialized={webViewHost.IsInitialized}, workspaceListOk={smokeTracker.WorkspaceListSucceeded}, runtimeStatusOk={smokeTracker.RuntimeStatusSucceeded}).";
                            Interlocked.Exchange(ref exitCode, 1);
                        }

                        TryWriteSmokeReport(parsed.SmokeReportPath!, ok, webViewHost.IsInitialized, smokeTracker.WorkspaceListSucceeded, smokeTracker.RuntimeStatusSucceeded, smokeError);
                        window.Close();
                    }
                });
            }

            window.Show(maximized: true);
            var (clientWidth, clientHeight) = window.GetClientSize();

            _ = InitializeWebViewAsync(webViewHost, window, clientWidth, clientHeight, err =>
            {
                Interlocked.Exchange(ref exitCode, 1);
                if (!string.IsNullOrWhiteSpace(parsed.SmokeReportPath))
                {
                    if (Interlocked.CompareExchange(ref smokeReportWritten, 1, 0) == 0)
                    {
                        TryWriteSmokeReport(parsed.SmokeReportPath!, false, false, false, false, err);
                    }
                }
                else
                {
                    window.ShowErrorDialog(
                        "Meloberry — WebView2 Initialization Failed",
                        $"Failed to initialize the WebView2 UI host. Please verify that the Microsoft Edge WebView2 Runtime is installed.\n\nDetails:\n{err}");
                }
                window.Close();
            });

            window.RunMessageLoop();
            return Volatile.Read(ref exitCode);
        }
        finally
        {
            window.SyncContext.MarkClosed();
            SynchronizationContext.SetSynchronizationContext(null);
            if (lanSyncHost is not null)
                WaitWithShutdownTimeout(lanSyncHost.StopAsync(), TimeSpan.FromSeconds(5));
            if (viewerSessions is not null)
                WaitWithShutdownTimeout(viewerSessions.CloseAsync(), TimeSpan.FromSeconds(5));
            webViewHost?.Dispose();
            WaitWithShutdownTimeout(provider.DisposeAsync().AsTask(), TimeSpan.FromSeconds(5));
        }
    }

    private static void WaitWithShutdownTimeout(Task task, TimeSpan timeout)
    {
        try
        {
            _ = task.Wait(timeout);
        }
        catch
        {
            // Best-effort bounded teardown during window exit.
        }
    }

    internal sealed class SmokeCheckTracker
    {
        private int _workspaceListOk;
        private int _runtimeStatusOk;
        private string? _firstFailureMessage;

        public bool WorkspaceListSucceeded => Volatile.Read(ref _workspaceListOk) == 1;
        public bool RuntimeStatusSucceeded => Volatile.Read(ref _runtimeStatusOk) == 1;
        public bool AllSucceeded => WorkspaceListSucceeded && RuntimeStatusSucceeded;
        public bool HasFailure => Volatile.Read(ref _firstFailureMessage) is not null;
        public string? FirstFailureMessage => Volatile.Read(ref _firstFailureMessage);

        public void OnRpcDispatched(string method, RpcResponseEnvelope response)
        {
            if (method.Equals("workspace.list", StringComparison.OrdinalIgnoreCase))
            {
                if (response.Ok)
                    Interlocked.Exchange(ref _workspaceListOk, 1);
                else
                    RecordFailure($"workspace.list failed: {response.Error?.Code} - {response.Error?.Message}");
            }
            else if (method.Equals("pdf.runtime.status", StringComparison.OrdinalIgnoreCase))
            {
                if (response.Ok)
                    Interlocked.Exchange(ref _runtimeStatusOk, 1);
                else
                    RecordFailure($"pdf.runtime.status failed: {response.Error?.Code} - {response.Error?.Message}");
            }
        }

        private void RecordFailure(string message) =>
            Interlocked.CompareExchange(ref _firstFailureMessage, message, null);
    }

    public static string BuildWindowClassName(string? appDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(appDataDirectory))
            return Win32Window.WindowClassName;

        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDataDirectory.Trim())).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..8];
        return $"{Win32Window.WindowClassName}_{hash}";
    }

    private static string BuildSingleInstanceMutexName(string? appDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(appDataDirectory))
            return @"Local\Meloberry.Gui.SingleInstance.Default";

        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDataDirectory.Trim())).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..8];
        return $@"Local\Meloberry.Gui.SingleInstance.{hash}";
    }

    private static async Task InitializeWebViewAsync(
        WebViewHost webViewHost,
        Win32Window window,
        int width,
        int height,
        Action<string> onFatalError)
    {
        try
        {
            await webViewHost.InitializeAsync(window.Hwnd, width, height, window.GetWebViewInset());
            var (curW, curH) = window.GetClientSize();
            webViewHost.Resize(curW, curH, window.GetWebViewInset());
        }
        catch (Exception ex)
        {
            onFatalError(ex.ToString());
        }
    }

    private static void TryWriteSmokeReport(
        string path,
        bool ok,
        bool webViewInitialized,
        bool workspaceListObserved,
        bool runtimeStatusObserved,
        string? error)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new
            {
                ok,
                webViewInitialized,
                workspaceListObserved,
                runtimeStatusObserved,
                error
            }, RpcJson.Options);
            File.WriteAllText(path, json);
        }
        catch { }
    }

    internal sealed record ParsedGuiArgs(
        string? AppDataDirectory,
        string? WorkspaceDirectory,
        bool BorderlessChrome,
        string? SmokeReportPath,
        int? CdpPort = null);

    public static int? TryParseCdpPort(string[] args) => ParseArgs(args).CdpPort;

    internal static ParsedGuiArgs ParseArgs(string[] args)
    {
        string? appData = null;
        string? workspace = null;
        bool borderless = true;
        string? smokeReport = null;
        int? cdpPort = null;

        for (int i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.Equals("--borderless", StringComparison.OrdinalIgnoreCase))
            {
                borderless = true;
            }
            else if (token.Equals("--native-frame", StringComparison.OrdinalIgnoreCase))
            {
                borderless = false;
            }
            else if (token.Equals("--app-data", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                appData = args[++i];
            }
            else if (token.StartsWith("--app-data=", StringComparison.OrdinalIgnoreCase))
            {
                appData = token["--app-data=".Length..];
            }
            else if (token.Equals("--workspace", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                workspace = args[++i];
            }
            else if (token.StartsWith("--workspace=", StringComparison.OrdinalIgnoreCase))
            {
                workspace = token["--workspace=".Length..];
            }
            else if (token.Equals("--smoke-report", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                smokeReport = args[++i];
            }
            else if (token.StartsWith("--smoke-report=", StringComparison.OrdinalIgnoreCase))
            {
                smokeReport = token["--smoke-report=".Length..];
            }
            else if (token.Equals("--cdp-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (int.TryParse(args[++i], out var port) && port is >= 1 and <= 65535)
                    cdpPort = port;
            }
            else if (token.StartsWith("--cdp-port=", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(token["--cdp-port=".Length..], out var port) && port is >= 1 and <= 65535)
                    cdpPort = port;
            }
        }

        return new ParsedGuiArgs(appData, workspace, borderless, smokeReport, cdpPort);
    }
}
