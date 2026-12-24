using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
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
            cdpPort: sp.GetRequiredService<GuiHostOptions>().CdpPort));
        services.AddSingleton<IWebMessageTransport>(sp => sp.GetRequiredService<WebViewHost>());
        services.AddSingleton<IAssetPreviewHost>(sp => sp.GetRequiredService<WebViewHost>());
        services.AddSingleton<IAssetUrlResolver>(sp => sp.GetRequiredService<WebViewHost>());

        var provider = services.BuildServiceProvider();
        try
        {
            var webViewHost = provider.GetRequiredService<WebViewHost>();
            webViewHost.PrewarmEnvironment();
            using var router = provider.GetRequiredService<RpcRouter>();
            var viewerSessions = provider.GetRequiredService<IViewerSessionManager>();
            var melomgControlPanel = provider.GetService<IMelomgControlPanelManager>();
            var signalWatcher = provider.GetRequiredService<IWorkspaceSignalWatcher>();
            var workingDirectoryProvider = provider.GetRequiredService<IMutableWorkingDirectoryProvider>();

            var bootDir = parsed.WorkspaceDirectory ?? workingDirectoryProvider.GetCurrentDirectory();
            if (!string.IsNullOrWhiteSpace(bootDir) && Directory.Exists(bootDir))
                GuiControllerHelpers.ActivateWorkspaceWatch(workingDirectoryProvider, signalWatcher, bootDir);

            window.Resized += (width, height) => webViewHost.Resize(width, height, window.GetWebViewInset());
            window.MaximizedStateChanged += maximized => webViewHost.PostEvent("shell.window.stateChanged", new { maximized });
            window.WorkspaceHandoffRequested += wsPath =>
            {
                var activeRes = GuiControllerHelpers.ActivateWorkspaceWatch(workingDirectoryProvider, signalWatcher, wsPath);
                if (activeRes.IsSuccess)
                    webViewHost.PostEvent("shell.workspace.switched", new { workspacePath = activeRes.Value });
            };
            window.Closed += () => webViewHost.Dispose();

            int exitCode = 0;
            int smokeReportWritten = 0;
            if (!string.IsNullOrWhiteSpace(parsed.SmokeReportPath))
            {
                int seenWorkspaceList = 0;
                int seenRuntimeStatus = 0;
                string? smokeError = null;

                webViewHost.MessageReceived += raw =>
                {
                    if (raw.Contains("\"workspace.list\"", StringComparison.OrdinalIgnoreCase))
                        Interlocked.Exchange(ref seenWorkspaceList, 1);
                    if (raw.Contains("\"melomg.runtime.status\"", StringComparison.OrdinalIgnoreCase))
                        Interlocked.Exchange(ref seenRuntimeStatus, 1);
                };

                // Give WebView2 boot + initial RPC round-trips up to 20s in smoke mode
                _ = Task.Run(async () =>
                {
                    var deadline = DateTime.UtcNow.AddSeconds(20);
                    while (DateTime.UtcNow < deadline && Volatile.Read(ref smokeReportWritten) == 0)
                    {
                        if (Volatile.Read(ref seenWorkspaceList) == 1 && Volatile.Read(ref seenRuntimeStatus) == 1)
                        {
                            await Task.Delay(500);
                            break;
                        }
                        await Task.Delay(150);
                    }

                    if (Interlocked.CompareExchange(ref smokeReportWritten, 1, 0) == 0)
                    {
                        bool ok = webViewHost.IsInitialized &&
                                  Volatile.Read(ref seenWorkspaceList) == 1 &&
                                  Volatile.Read(ref seenRuntimeStatus) == 1;
                        if (!ok)
                        {
                            smokeError = $"Smoke check incomplete (initialized={webViewHost.IsInitialized}, workspaceList={seenWorkspaceList}, runtimeStatus={seenRuntimeStatus}).";
                            Interlocked.Exchange(ref exitCode, 1);
                        }

                        TryWriteSmokeReport(parsed.SmokeReportPath!, ok, webViewHost.IsInitialized, seenWorkspaceList == 1, seenRuntimeStatus == 1, smokeError);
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

            window.SyncContext.MarkClosed();
            SynchronizationContext.SetSynchronizationContext(null);

            signalWatcher.Stop();
            viewerSessions.CloseAsync().GetAwaiter().GetResult();
            melomgControlPanel?.CloseAsync().GetAwaiter().GetResult();
            webViewHost.Dispose();
            return Volatile.Read(ref exitCode);
        }
        finally
        {
            window.SyncContext.MarkClosed();
            SynchronizationContext.SetSynchronizationContext(null);
            provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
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
