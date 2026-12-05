using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class DraftPresetAndPromptCliTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_v223");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task DraftCli_SupportsCamelCaseEnums_LeadingDashTitle_BothFormatFlags_SimultaneousImageAndRawStdin_AndClearingSubtype()
    {
        var ws = _fx.SubDir("cli_draft_ws");
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "heart.png"));

        // 1. draft get emits camelCase enums (never PascalCase or integer enums)
        var getC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["draft", "get", "--workspace", ws, "--json"], getC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(getC.StandardOutput))
        {
            var draft = doc.RootElement.GetProperty("data").GetProperty("draft");
            Assert.Equal("session", draft.GetProperty("container").GetString());
            Assert.Equal("direct", draft.GetProperty("workflowMode").GetString());
            Assert.Equal("article", draft.GetProperty("components")[0].GetProperty("kind").GetString());
        }

        // 2. Leading-dash value (--title "- Intro") & both --format and --authoring-format on draft patch
        var patchC1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "patch", "--workspace", ws, "--title", "- Intro", "--format", "singleMarkdown", "--allow-placeholders", "true", "--json"],
            patchC1, _fx.AppDataDir));
        Assert.Contains("\"- Intro\"", patchC1.StandardOutput);
        Assert.Contains("\"singleMarkdown\"", patchC1.StandardOutput);

        var patchC2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "patch", "--workspace", ws, "--authoring-format", "markdownDirectory", "--json"],
            patchC2, _fx.AppDataDir));
        Assert.Contains("\"markdownDirectory\"", patchC2.StandardOutput);

        // 3. Simultaneous --image + --raw - (stdin) on draft spec add & set-content
        var addC = new TestConsole("Stem text with image?\n- [x] A\n- [ ] B");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "q1", "mcq", "--workspace", ws, "--subtype", "single", "--image", "assets/heart.png", "--raw", "-", "--caption", "Heart", "--alt", "Heart alt", "--json"],
            addC, _fx.AppDataDir));
        string addedSpecId;
        using (var doc = JsonDocument.Parse(addC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            addedSpecId = data.GetProperty("targetSpecId").GetString()!;
            var q1 = data.GetProperty("draft").GetProperty("components")[1];
            var added = q1.GetProperty("orderedItems").EnumerateArray().Single(x => x.GetProperty("id").GetString() == addedSpecId);
            var content = added.GetProperty("content");
            Assert.Equal("imageFile", content.GetProperty("mode").GetString());
            Assert.Equal("assets/heart.png", content.GetProperty("imagePath").GetString());
            Assert.Contains("Stem text with image?", content.GetProperty("rawText").GetString());
            Assert.Equal("Heart", content.GetProperty("caption").GetString());
        }

        // 4. Clearing --subtype "" vs omitting --subtype
        var omitC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "update", "q1", addedSpecId, "--workspace", ws, "--notes", "Cardio", "--json"],
            omitC, _fx.AppDataDir));
        Assert.Contains("\"subtype\":\"single\"", omitC.StandardOutput);

        var clearC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "update", "q1", addedSpecId, "--workspace", ws, "--subtype", "", "--json"],
            clearC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(clearC.StandardOutput))
        {
            var q1 = doc.RootElement.GetProperty("data").GetProperty("draft").GetProperty("components")[1];
            var updated = q1.GetProperty("orderedItems").EnumerateArray().Single(x => x.GetProperty("id").GetString() == addedSpecId);
            Assert.False(updated.TryGetProperty("subtype", out _));
        }

        // 5. check --readiness returns exit 0 even when isReady == false
        var readyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", "--readiness", "--workspace", ws, "--json"],
            readyC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(readyC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("data").GetProperty("isReady").GetBoolean());
        }

        // 6. prime --format prompt --blueprint <missing> -> exit 3, malformed -> exit 2
        var missingC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["prime", "--format", "prompt", "--blueprint", Path.Combine(ws, "nope.json"), "--json"],
            missingC, _fx.AppDataDir));

        var badC = new TestConsole("{not valid json");
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["prime", "--format", "prompt", "--blueprint", "-", "--json"],
            badC, _fx.AppDataDir));

        // 7. prime --format prompt --plain-text succeeds
        var promptC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["prime", "--format", "prompt", "--workspace", ws, "--mode", "liveAgent", "--wrapper-shim", "--plain-text"],
            promptC, _fx.AppDataDir));
        Assert.Contains("Live Agent Task", promptC.StandardOutput);
        Assert.DoesNotContain("**", promptC.StandardOutput);
    }

    [Fact]
    public async Task PresetAndAssetMarkdownCli_EndToEnd_Work()
    {
        var ws = _fx.SubDir("cli_preset_ws");

        // preset list -> camelCase enums
        var listC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "list", "--json"], listC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(listC.StandardOutput))
        {
            var presets = doc.RootElement.GetProperty("data").GetProperty("presets");
            Assert.Equal(9, presets.GetArrayLength());
            Assert.Equal("session", presets[0].GetProperty("container").GetString());
        }

        // preset export --input - --save
        var inlinePreset = """
        {
          "formatVersion": 1,
          "scope": "workflow",
          "name": "CLI Stdin Preset",
          "workflowPreset": {
            "id": "custom-cli-stdin",
            "name": "CLI Stdin Preset",
            "description": "From stdin",
            "container": "standaloneArticle",
            "components": [
              { "id": "a1", "kind": "article", "title": "Intro", "selections": [{ "topic": "text", "enabled": true, "desiredCount": 1 }] }
            ]
          }
        }
        """;
        var outPresetFile = Path.Combine(_fx.WorkDir, "stdin_out.mbypreset");
        var expC = new TestConsole(inlinePreset);
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "export", "--input", "-", "-o", outPresetFile, "--save", "--json"],
            expC, _fx.AppDataDir));
        Assert.True(File.Exists(outPresetFile));
        Assert.Contains("\"workflow\"", expC.StandardOutput);

        // preset apply custom-cli-stdin
        var applyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "apply", "custom-cli-stdin", "--workspace", ws, "--signal", "--json"],
            applyC, _fx.AppDataDir));
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "events.jsonl")));

        // mby pdf status works without WinRT/ONNX and emits clear warning when melomg.exe is not found
        var pdfStatusC = new TestConsole();
        var pdfExit = await CliApplicationRunner.ExecuteAsync(["pdf", "status", "--json"], pdfStatusC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, pdfExit);
        Assert.Contains("\"warnings\"", pdfStatusC.StandardOutput);

        // asset add --dir <ws> <note.md> --kind markdown
        var noteSrc = Path.Combine(_fx.WorkDir, "my_notes.md");
        await File.WriteAllTextAsync(noteSrc, "# Notes\nContent.");
        var assetC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["asset", "add", "--dir", ws, noteSrc, "--kind", "markdown", "--json"],
            assetC, _fx.AppDataDir));
        Assert.Contains("\"relativeAssetPath\":\"notes/my_notes_", assetC.StandardOutput);
    }
}
