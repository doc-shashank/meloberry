using Meloberry.GuiTests.Support;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class AuthoringAndPresetRpcControllerTests
{
    [Fact]
    public async Task PresetSaveListAndDelete_RoundTripCleanly()
    {
        using var host = GuiTestHost.Create();

        var saveRes = await host.CallRpcSuccessAsync("preset.save", new
        {
            preset = new
            {
                id = "rpc-delete-test-preset",
                name = "RPC Delete Test Preset",
                description = "Preset created for delete RPC verification",
                components = new object[]
                {
                    new
                    {
                        id = "comp_intro",
                        kind = "article",
                        title = "Intro",
                        orderedItems = new object[] { new { topic = "text" } }
                    }
                }
            }
        });
        var presetId = saveRes.TryGetProperty("preset", out var pEl)
            ? pEl.GetProperty("id").GetString()!
            : saveRes.GetProperty("id").GetString()!;
        Assert.Equal("rpc-delete-test-preset", presetId);

        var listBefore = await host.CallRpcSuccessAsync("preset.list");
        Assert.Contains(listBefore.GetProperty("presets").EnumerateArray(), p => p.GetProperty("id").GetString() == presetId);

        await host.CallRpcSuccessAsync("preset.delete", new { presetId });

        var listAfter = await host.CallRpcSuccessAsync("preset.list");
        Assert.DoesNotContain(listAfter.GetProperty("presets").EnumerateArray(), p => p.GetProperty("id").GetString() == presetId);
    }

    [Fact]
    public async Task PresetDelete_MissingId_ReturnsInvalidParams()
    {
        using var host = GuiTestHost.Create();
        var err = await host.CallRpcErrorAsync("preset.delete", new { });
        Assert.Equal("Rpc.MissingParameter", err.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SessionSpecValidate_AcceptsCanonicalPayloadsWithSourceCitation()
    {
        using var host = GuiTestHost.Create();

        var created = await host.CallRpcSuccessAsync("session.create", new
        {
            title = "Spec Validate Session",
            subject = "Medicine",
            topic = "Anatomy"
        });
        var sessionId = created.GetProperty("sessionId").GetString()!;

        var textRes = await host.CallRpcSuccessAsync("session.spec.validate", new
        {
            sessionId,
            topic = "text",
            data = new
            {
                text = "# Cardiac Cycle\n\nThe left ventricle pumps oxygenated blood into the aorta."
            }
        });
        Assert.True(textRes.GetProperty("valid").GetBoolean(), textRes.ToString());
    }
}
