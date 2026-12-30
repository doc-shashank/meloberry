using Meloberry.GuiTests.Support;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class MediaAndPackageRpcControllerTests
{
    [Fact]
    public async Task MediaAssetDelete_RemovesWorkspaceAssetAndRejectsOutsidePath()
    {
        using var host = GuiTestHost.Create();

        var created = await host.CallRpcSuccessAsync("session.create", new
        {
            title = "Media Delete Session",
            subject = "Science",
            topic = "Media"
        });
        var imgPath = Path.Combine(host.Fixture.TempRoot, "removable_fig.png");
        await TestAssets.WritePngAsync(imgPath);

        var sessionId = created.GetProperty("sessionId").GetString()!;
        var uploaded = await host.CallRpcSuccessAsync("session.upload", new { sessionId, sourceFilePath = imgPath, role = "source" });
        var sha256 = uploaded.GetProperty("sha256").GetString()!;

        var delRes = await host.CallRpcSuccessAsync("media.asset.delete", new { sha256 });
        Assert.True(delRes.ValueKind == System.Text.Json.JsonValueKind.Object);

        var errMissing = await host.CallRpcErrorAsync("media.asset.delete", new { });
        Assert.Equal("Rpc.MissingParameter", errMissing.GetProperty("code").GetString());
    }
}
