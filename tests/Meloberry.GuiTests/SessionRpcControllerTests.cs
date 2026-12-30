using Meloberry.GuiTests.Support;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class SessionRpcControllerTests
{
    [Fact]
    public async Task SessionLifecycle_CreateOpenUploadsListPullWorkbenchCheckoutAndVaultCleanup_RoundTrip()
    {
        using var host = GuiTestHost.Create();

        var created = await host.CallRpcSuccessAsync("session.create", new
        {
            title = "Cardiology RPC Session",
            subject = "Medicine",
            topic = "Cardiology"
        });
        var sessionId = created.GetProperty("sessionId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(sessionId));

        // session.open
        var opened = await host.CallRpcSuccessAsync("session.open", new { sessionId });
        Assert.Equal(sessionId, opened.GetProperty("sessionId").GetString());

        // Upload an asset and verify session.uploads.list
        var imgPath = Path.Combine(host.Fixture.TempRoot, "upload_cardio.png");
        await TestAssets.WritePngAsync(imgPath);
        await host.CallRpcSuccessAsync("session.upload", new { sessionId, sourceFilePath = imgPath, role = "source" });

        var uploads = await host.CallRpcSuccessAsync("session.uploads.list", new { sessionId });
        Assert.Equal(sessionId, uploads.GetProperty("sessionId").GetString());
        Assert.Equal(1, uploads.GetProperty("count").GetInt32());

        // session.workbench.checkout
        var wbDir = host.Fixture.SubDir("rpc_workbench_checkout");
        var checkout = await host.CallRpcSuccessAsync("session.workbench.checkout", new
        {
            sessionId,
            targetDirectory = wbDir,
            copyUploads = true,
            copySessionJson = true
        });
        Assert.Equal(sessionId, checkout.GetProperty("sessionId").GetString());
        Assert.True(File.Exists(checkout.GetProperty("agentsMdPath").GetString()));
        Assert.True(File.Exists(checkout.GetProperty("sessionJsonPath").GetString()));

        // session.pull
        var pullDir = host.Fixture.SubDir("rpc_session_pull");
        var pulled = await host.CallRpcSuccessAsync("session.pull", new
        {
            sessionId,
            outputDirectory = pullDir,
            includeUploads = false
        });
        Assert.Equal(sessionId, pulled.GetProperty("sessionId").GetString());

        // session.vault.cleanup
        var cleanup = await host.CallRpcSuccessAsync("session.vault.cleanup");
        Assert.True(cleanup.TryGetProperty("removedFileCount", out _) || cleanup.ValueKind == System.Text.Json.JsonValueKind.Object);
    }

    [Fact]
    public async Task SessionRpc_MissingRequiredParams_ReturnValidationErrors()
    {
        using var host = GuiTestHost.Create();

        var errUploads = await host.CallRpcErrorAsync("session.uploads.list", new { });
        Assert.Equal("Rpc.MissingParameter", errUploads.GetProperty("code").GetString());

        var errCheckout = await host.CallRpcErrorAsync("session.workbench.checkout", new { });
        Assert.Equal("Rpc.MissingParameter", errCheckout.GetProperty("code").GetString());

        var errPull = await host.CallRpcErrorAsync("session.pull", new { });
        Assert.Equal("Rpc.MissingParameter", errPull.GetProperty("code").GetString());
    }
}
