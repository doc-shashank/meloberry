using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Gui.Mcp;
using Meloberry.Gui.Windowing;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Gui.Hosting;

public static class GuiApplicationHost
{
    public static int Run(string[] args)
    {
        var parsed = ParseArgs(args);

        using var window = new Win32Window("Meloberry", 1280, 820, parsed.BorderlessChrome);
        SynchronizationContext.SetSynchronizationContext(window.SyncContext);

        var services = new ServiceCollection();
        services.AddMeloberryGui(opts =>
        {
            opts.AppDataDirectory = parsed.AppDataDirectory;
            opts.InitialWorkspaceDirectory = parsed.WorkspaceDirectory;
            opts.BorderlessChrome = parsed.BorderlessChrome;
            opts.AutoInstallMelomgRuntime = false;
            opts.EnableMcpServer = parsed.EnableMcp;
            opts.McpPort = parsed.McpPort;
        });

        services.AddSingleton<IShellWindowBridge>(window);
        services.AddSingleton<WebViewHost>(sp => new WebViewHost(
            sp.GetRequiredService<IStoragePathProvider>(),
            webAssetsDirectory: sp.GetRequiredService<GuiHostOptions>().WebAssetsDirectory,
            uiSyncContext: window.SyncContext));
        services.AddSingleton<IWebMessageTransport>(sp => sp.GetRequiredService<WebViewHost>());
        services.AddSingleton<IAssetPreviewHost>(sp => sp.GetRequiredService<WebViewHost>());

        var provider = services.BuildServiceProvider();
        try
        {
            var webViewHost = provider.GetRequiredService<WebViewHost>();
            using var router = provider.GetRequiredService<RpcRouter>();
            var serverStore = provider.GetRequiredService<LocalServerSessionStore>();
            var viewerSessions = provider.GetRequiredService<IViewerSessionManager>();
            var signalWatcher = provider.GetRequiredService<IWorkspaceSignalWatcher>();
            var mcpServer = provider.GetRequiredService<GuiMcpHttpServer>();
            try { mcpServer.Start(); } catch { }

            window.Resized += (width, height) => webViewHost.Resize(width, height, window.GetWebViewInset());
            window.MaximizedStateChanged += maximized => webViewHost.PostEvent("shell.window.stateChanged", new { maximized });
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

            window.Show();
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
            mcpServer.Dispose();
            viewerSessions.CloseAsync().GetAwaiter().GetResult();
            serverStore.DisposeAsync().AsTask().GetAwaiter().GetResult();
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

    private sealed record ParsedGuiArgs(
        string? AppDataDirectory,
        string? WorkspaceDirectory,
        bool BorderlessChrome,
        string? SmokeReportPath,
        bool EnableMcp,
        int McpPort);

    private static ParsedGuiArgs ParseArgs(string[] args)
    {
        string? appData = null;
        string? workspace = null;
        bool borderless = true;
        string? smokeReport = null;
        bool enableMcp = true;
        int? mcpPort = null;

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
            else if (token.Equals("--no-mcp", StringComparison.OrdinalIgnoreCase))
            {
                enableMcp = false;
            }
            else if (token.Equals("--mcp-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (int.TryParse(args[++i], out int p) && p >= 0 && p <= 65535) mcpPort = p;
            }
            else if (token.StartsWith("--mcp-port=", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(token["--mcp-port=".Length..], out int p) && p >= 0 && p <= 65535) mcpPort = p;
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
        }

        int resolvedMcpPort = mcpPort ?? (!string.IsNullOrWhiteSpace(smokeReport) ? 0 : 47821);
        return new ParsedGuiArgs(appData, workspace, borderless, smokeReport, enableMcp, resolvedMcpPort);
    }
}
