using System.Text.RegularExpressions;
using Meloberry.TestSupport;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 1 (RED-first) failing tests for GUI-01 through GUI-04:
/// Security, PathConfinement, postMessage origin validation, and WM_COPYDATA bounds.
/// </summary>
public sealed class GuiSecurityContractTests
{
    [Fact]
    public async Task ShellAssetsMap_RejectsPathsOutsideAllowedRoots_AndAllowsVaultAndWorkspace()
    {
        // GUI-01: shell.assets.map must confine directoryPath/filePath/filePaths to AppData or active/registered workspaces.
        using var fixture = new WorkspaceTestFixture("mby_gui01_assets_confinement");
        var (provider, router, _, _, assets) = CreateHost(fixture);

        var outsideDir = Path.Combine(Path.GetTempPath(), $"mby_gui01_outside_{Guid.NewGuid():N}");
        Directory.CreateDirectory(outsideDir);
        var outsideFile = Path.Combine(outsideDir, "secret.png");
        await TestAssets.WritePngAsync(outsideFile);

        var insideFile = Path.Combine(fixture.WorkDir, "allowed.png");
        await TestAssets.WritePngAsync(insideFile);

        try
        {
            await using (provider)
            {
                var outsideFileRes = await CallRpcAsync(router, "shell.assets.map", new { filePath = outsideFile });
                Assert.False(outsideFileRes.GetProperty("ok").GetBoolean(),
                    $"GUI-01: shell.assets.map must reject filePath outside allowed roots, got: {outsideFileRes.GetRawText()}");
                Assert.Equal("validation", outsideFileRes.GetProperty("error").GetProperty("type").GetString());
                Assert.DoesNotContain(outsideFile, assets.BuiltAssetFiles, StringComparer.OrdinalIgnoreCase);

                var outsideDirRes = await CallRpcAsync(router, "shell.assets.map", new { directoryPath = outsideDir });
                Assert.False(outsideDirRes.GetProperty("ok").GetBoolean(),
                    $"GUI-01: shell.assets.map must reject directoryPath outside allowed roots, got: {outsideDirRes.GetRawText()}");
                Assert.DoesNotContain(outsideDir, assets.MappedDirectories, StringComparer.OrdinalIgnoreCase);

                var outsideListRes = await CallRpcAsync(router, "shell.assets.map", new { filePaths = new[] { outsideFile } });
                Assert.False(outsideListRes.GetProperty("ok").GetBoolean(),
                    $"GUI-01: shell.assets.map must reject filePaths entries outside allowed roots, got: {outsideListRes.GetRawText()}");

                var insideRes = await CallRpcAsync(router, "shell.assets.map", new { filePath = insideFile });
                Assert.True(insideRes.GetProperty("ok").GetBoolean(), insideRes.GetRawText());
                Assert.False(string.IsNullOrWhiteSpace(insideRes.GetProperty("data").GetProperty("url").GetString()));
            }
        }
        finally
        {
            try { Directory.Delete(outsideDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task MediaReadText_RejectsOutsideRoots_AndReturnsValidationErrorOnMalformedPath()
    {
        // GUI-02: media.file.readText must enforce PathConfinement and return validation error (not Rpc.UnhandledException) on malformed paths.
        using var fixture = new WorkspaceTestFixture("mby_gui02_readtext_confinement");
        var (provider, router, _, _, _) = CreateHost(fixture);

        var outsideFile = Path.Combine(Path.GetTempPath(), $"mby_gui02_secret_{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(outsideFile, "{\"secret\":true}");

        var insideFile = Path.Combine(fixture.WorkDir, "notes.md");
        await File.WriteAllTextAsync(insideFile, "# Allowed Note");

        try
        {
            await using (provider)
            {
                var outsideRes = await CallRpcAsync(router, "media.file.readText", new { filePath = outsideFile });
                Assert.False(outsideRes.GetProperty("ok").GetBoolean(),
                    $"GUI-02: media.file.readText must reject arbitrary files outside AppData/workspace roots, got: {outsideRes.GetRawText()}");
                Assert.Equal("validation", outsideRes.GetProperty("error").GetProperty("type").GetString());

                var malformedRes = await CallRpcAsync(router, "media.file.readText", new { filePath = "bad\0path.json" });
                Assert.False(malformedRes.GetProperty("ok").GetBoolean(), malformedRes.GetRawText());
                var errCode = malformedRes.GetProperty("error").GetProperty("code").GetString();
                Assert.NotEqual("Rpc.UnhandledException", errCode);
                Assert.Equal("validation", malformedRes.GetProperty("error").GetProperty("type").GetString());

                var insideRes = await CallRpcAsync(router, "media.file.readText", new { filePath = insideFile });
                Assert.True(insideRes.GetProperty("ok").GetBoolean(), insideRes.GetRawText());
                Assert.Equal("# Allowed Note", insideRes.GetProperty("data").GetProperty("content").GetString());
            }
        }
        finally
        {
            try { File.Delete(outsideFile); } catch { }
        }
    }

    [Fact]
    public void LiveEvents_OpenCitation_ValidatesOriginAndTrustedFrameSource()
    {
        // GUI-03: window.addEventListener("message") for meloberry.openCitation must validate ev.origin and/or trusted iframe source.
        var js = ReadGuiWebAsset("js", "domains", "shell", "live-events.js");

        var messageListenerIdx = js.IndexOf("addEventListener(\"message\"", StringComparison.Ordinal);
        Assert.True(messageListenerIdx >= 0, "Expected window.addEventListener(\"message\", ...) in live-events.js.");
        var listenerSlice = js[messageListenerIdx..];

        Assert.Matches(new Regex(@"\b(ev|event)\.origin\b"), listenerSlice);
        Assert.Matches(new Regex(@"(ev|event)\.source|127\.0\.0\.1|localhost|window\.location\.origin|app\.meloberry\.local"), listenerSlice);
    }

    [Fact]
    public void Win32Window_CopyDataHandler_EnforcesByteLimitAndDoesNotBlindlyTruncateLastChar()
    {
        // GUI-04: WM_COPYDATA must enforce an upper byte cap on cds.CbData and must not blindly subtract 1 char (which truncates non-NUL-terminated payloads).
        var cs = ReadGuiSource("Windowing", "Win32Window.cs");

        Assert.DoesNotContain("(cds.CbData / sizeof(char)) - 1", cs, StringComparison.Ordinal);

        var copyDataIdx = cs.IndexOf("case NativeMethods.WM_COPYDATA:", StringComparison.Ordinal);
        Assert.True(copyDataIdx >= 0, "WM_COPYDATA case not found in Win32Window.cs.");
        var copyDataEnd = cs.IndexOf("case NativeMethods.WM_ERASEBKGND:", copyDataIdx, StringComparison.Ordinal);
        var copyDataBlock = copyDataEnd > copyDataIdx ? cs[copyDataIdx..copyDataEnd] : cs[copyDataIdx..];

        // Either inline max-length guard in WM_COPYDATA or delegation to a payload decoder helper that bounds payload length.
        bool hasInlineBound = Regex.IsMatch(copyDataBlock, @"CbData\s*(<=|<|>|>=)\s*(\d+|Max)", RegexOptions.IgnoreCase);
        bool hasDecoderHelper = Regex.IsMatch(cs, @"TryDecodeWorkspaceHandoffPayload|MaxCopyDataBytes|MaxHandoffBytes");
        Assert.True(hasInlineBound || hasDecoderHelper,
            "GUI-04: WM_COPYDATA handler must enforce a maximum payload size bound before decoding UTF-16 string.");
    }
}
