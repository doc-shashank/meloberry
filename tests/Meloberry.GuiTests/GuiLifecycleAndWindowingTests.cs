using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Meloberry.Application.Kernel;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Windowing;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 2 (RED-first) failing tests for GUI-05 through GUI-12:
/// Win32 Windowing, WebView2 deferral &amp; asset-map lifecycle, smoke integrity, and workspace handoff state.
/// </summary>
public sealed class GuiLifecycleAndWindowingTests
{
    [Fact]
    public void WebViewHost_OnAssetWebResourceRequested_CompletesDeferralWhenUiPostFails()
    {
        // GUI-05: Win32SynchronizationContext.TryPost / WebViewHost UI marshalling must report failure so COM deferral.Complete() is never leaked on window close.
        var syncCtxCs = ReadGuiSource("Windowing", "Win32SynchronizationContext.cs");
        var webViewCs = ReadGuiSource("Bridge", "WebViewHost.cs");

        // Win32SynchronizationContext.TryPost must be accessible (internal/public) or WebViewHost must inspect post success and complete deferral on failure.
        bool syncExposesTryPost = Regex.IsMatch(syncCtxCs, @"\b(public|internal)\s+bool\s+TryPost\b");
        bool webViewGuardsPostFailure =
            Regex.IsMatch(webViewCs, @"TryInvokeOnUiThread|bool\s+InvokeOnUiThread") &&
            Regex.IsMatch(webViewCs, @"if\s*\(\s*!.*InvokeOnUiThread");
        Assert.True(syncExposesTryPost || webViewGuardsPostFailure,
            "GUI-05: WebViewHost must detect failed UI-thread marshalling (e.g., closed Win32SynchronizationContext) and complete the WebView2 deferral instead of leaking it.");
    }

    [Fact]
    public void BootAndWorkspaceSwitched_SynchronizeActiveSessionIdAndActiveSession()
    {
        // GUI-06: CLI --workspace boot (main.js) and shell.workspace.switched (live-events.js) must update/clear activeSessionId and activeSession.
        var mainJs = ReadGuiWebAsset("js", "main.js");
        var liveEventsJs = ReadGuiWebAsset("js", "domains", "shell", "live-events.js");

        var bootWsIdx = mainJs.IndexOf("workspaceSpecifiedByCli", StringComparison.Ordinal);
        Assert.True(bootWsIdx >= 0, "workspaceSpecifiedByCli boot block not found in main.js.");
        var bootWsSlice = mainJs.Substring(bootWsIdx, Math.Min(900, mainJs.Length - bootWsIdx));
        Assert.Contains("activeSessionId", bootWsSlice, StringComparison.Ordinal);

        var switchedIdx = liveEventsJs.IndexOf("shell.workspace.switched", StringComparison.Ordinal);
        Assert.True(switchedIdx >= 0, "shell.workspace.switched handler not found in live-events.js.");
        var switchedSlice = liveEventsJs.Substring(switchedIdx, Math.Min(950, liveEventsJs.Length - switchedIdx));
        Assert.Contains("activeSessionId", switchedSlice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebViewHost_RegisteredAssetFiles_IsBoundedAndClearedOnPdfCacheClear()
    {
        // GUI-07: WebViewHost._registeredAssetFiles must enforce a bounded capacity (<= 2048) and support clearing on pdf.cache.clear.
        using var fixture = new WorkspaceTestFixture("mby_gui07_asset_map_cap");
        var (provider, _, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var storage = provider.GetRequiredService<IStoragePathProvider>();
            using var host = new WebViewHost(storage);

            var tempDir = fixture.SubDir("many_assets");
            const int totalFiles = 2200;
            for (int i = 0; i < totalFiles; i++)
            {
                var p = Path.Combine(tempDir, $"a_{i}.txt");
                File.WriteAllText(p, "x");
                var url = host.BuildAssetUrl(p);
                Assert.False(string.IsNullOrWhiteSpace(url));
            }

            var field = typeof(WebViewHost).GetField("_registeredAssetFiles", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var dict = field!.GetValue(host) as ICollection;
            Assert.NotNull(dict);
            Assert.True(dict!.Count <= 2048,
                $"GUI-07: _registeredAssetFiles grew unboundedly to {dict.Count} entries (expected bounded <= 2048).");

            var clearMethod = typeof(IAssetPreviewHost).GetMethod("ClearRegisteredAssets")
                ?? typeof(WebViewHost).GetMethod("ClearRegisteredAssets");
            Assert.NotNull(clearMethod);
        }
    }

    [Fact]
    public void GuiApplicationHost_SmokeCheck_VerifiesSuccessfulRpcResponsesNotJustInboundStrings()
    {
        // GUI-08: --smoke-report must verify RpcResponseEnvelope.Ok == true for workspace.list and pdf.runtime.status, not merely inbound MessageReceived substring matches.
        var hostCs = ReadGuiSource("Hosting", "GuiApplicationHost.cs");

        var smokeIdx = hostCs.IndexOf("SmokeReportPath", StringComparison.Ordinal);
        Assert.True(smokeIdx >= 0, "SmokeReportPath handling not found in GuiApplicationHost.cs.");
        var smokeSlice = hostCs.Substring(smokeIdx, Math.Min(2600, hostCs.Length - smokeIdx));

        Assert.DoesNotContain("raw.Contains(\"\\\"workspace.list\\\"\"", smokeSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("raw.Contains(\"\\\"pdf.runtime.status\\\"\"", smokeSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void Win32Window_WmSize_IgnoresMinimizedZeroSizeForResizeEvent()
    {
        // GUI-09: WM_SIZE must not emit Resized(0, 0) when wParam == SIZE_MINIMIZED (1).
        var cs = ReadGuiSource("Windowing", "Win32Window.cs");
        var sizeIdx = cs.IndexOf("case NativeMethods.WM_SIZE:", StringComparison.Ordinal);
        Assert.True(sizeIdx >= 0, "WM_SIZE case not found in Win32Window.cs.");
        var sizeEnd = cs.IndexOf("case NativeMethods.WM_DPICHANGED:", sizeIdx, StringComparison.Ordinal);
        var sizeBlock = sizeEnd > sizeIdx ? cs[sizeIdx..sizeEnd] : cs[sizeIdx..];

        Assert.True(
            Regex.IsMatch(sizeBlock, @"SIZE_MINIMIZED|ShouldEmitResize|width\s*>\s*0\s*&&\s*height\s*>\s*0"),
            "GUI-09: WM_SIZE must guard against SIZE_MINIMIZED / 0x0 client size before invoking Resized.");
    }

    [Fact]
    public void Win32Window_ToggleMaximize_QueriesActualIsZoomed_AndStartupChromeMatchesBerryBrush()
    {
        // GUI-10 & GUI-11: ToggleMaximize returns actual NativeMethods.IsZoomed(Hwnd); constructor does not force dark chrome over Berry light brush.
        var cs = ReadGuiSource("Windowing", "Win32Window.cs");

        var toggleIdx = cs.IndexOf("public bool ToggleMaximize()", StringComparison.Ordinal);
        Assert.True(toggleIdx >= 0, "ToggleMaximize method not found.");
        var toggleBlock = cs.Substring(toggleIdx, Math.Min(350, cs.Length - toggleIdx));
        Assert.DoesNotContain("return !currentlyMaximized;", toggleBlock, StringComparison.Ordinal);
        Assert.Contains("IsZoomed(Hwnd)", toggleBlock, StringComparison.Ordinal);

        var ctorIdx = cs.IndexOf("public Win32Window(", StringComparison.Ordinal);
        Assert.True(ctorIdx >= 0, "Win32Window constructor not found.");
        var ctorEnd = cs.IndexOf("public void Show(", ctorIdx, StringComparison.Ordinal);
        var ctorBlock = ctorEnd > ctorIdx ? cs[ctorIdx..ctorEnd] : cs[ctorIdx..];
        Assert.DoesNotContain("NativeMethods.TryApplyDarkMicaChrome(Hwnd);", ctorBlock, StringComparison.Ordinal);
    }

    [Fact]
    public void GuiApplicationHost_Shutdown_UsesBoundedDisposalTimeoutAndSingleDisposePath()
    {
        // GUI-12: Shutdown must bound async disposal with a timeout and avoid redundant double webViewHost.Dispose() outside finally.
        var hostCs = ReadGuiSource("Hosting", "GuiApplicationHost.cs");

        Assert.DoesNotContain("viewerSessions.CloseAsync().GetAwaiter().GetResult();", hostCs, StringComparison.Ordinal);
    }
}
