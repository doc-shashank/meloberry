using Meloberry.GuiTests.Support;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class ShellRpcControllerTests
{
    [Fact]
    public async Task ShellWindowActions_MinimizeCloseDragAndMaximize_InvokeWindowBridge()
    {
        using var host = GuiTestHost.Create();

        await host.CallRpcSuccessAsync("shell.window.minimize");
        await host.CallRpcSuccessAsync("shell.window.close");
        await host.CallRpcSuccessAsync("shell.window.drag");
        var maxRes = await host.CallRpcSuccessAsync("shell.window.maximize");

        Assert.Equal(1, host.Shell.MinimizeCount);
        Assert.Equal(1, host.Shell.CloseCount);
        Assert.Equal(1, host.Shell.DragCount);
        Assert.True(maxRes.GetProperty("maximized").GetBoolean());
    }

    [Fact]
    public async Task ShellNoticesGet_ReturnsBundledLibrariesAndNoticeText()
    {
        using var host = GuiTestHost.Create();

        var res = await host.CallRpcSuccessAsync("shell.notices.get");

        Assert.False(string.IsNullOrWhiteSpace(res.GetProperty("noticeText").GetString()));
        Assert.True(res.GetProperty("libraries").GetArrayLength() > 0);
    }

    [Fact]
    public async Task ShellAssetsMap_RejectsPathsOutsideAllowedRoots_AndAllowsWorkspace()
    {
        using var host = GuiTestHost.Create();

        var outside = Path.Combine(Path.GetTempPath(), $"mby_outside_{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            var err = await host.CallRpcErrorAsync("shell.assets.map", new { directoryPath = outside });
            Assert.False(string.IsNullOrWhiteSpace(err.GetProperty("code").GetString()));

            var ok = await host.CallRpcSuccessAsync("shell.assets.map", new { directoryPath = host.Fixture.WorkDir });
            Assert.StartsWith("https://assets.meloberry.local/", ok.GetProperty("baseUrl").GetString());
        }
        finally
        {
            try { Directory.Delete(outside, recursive: true); } catch { }
        }
    }
}
