using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using System.Text.Json;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class DraftBatchAndSyncCliTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_batch_sync");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task DraftBatch_DraftSync_BuildSyncDraft_AndQuietMutate_WorkEndToEnd()
    {
        var ws = _fx.SubDir("cli_batch_ws");
        var planPath = Path.Combine(ws, "plan.json");
        await File.WriteAllTextAsync(planPath, """
        {
          "steps": [
            { "op": "patch-meta", "title": "CLI Batch Module" },
            { "op": "add-comp", "kind": "quiz", "title": "Check" },
            { "op": "add-spec", "componentId": "$prev.compId", "topic": "mcq", "rawMarkdown": ":::mcq\nQ?\n- [x] A\n- [ ] B\n:::explanation\nWhy.\n:::" }
          ]
        }
        """);

        // 1. draft batch (atomic, single-save, appends .meloberry/events.jsonl by default)
        var batchC = new TestConsole();
        var batchExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "batch", planPath, "--workspace", ws, "--json"],
            batchC, _fx.AppDataDir);
        Assert.True(batchExit == ExitCodes.Success, $"draft batch failed ({batchExit}): {batchC.StandardOutput}\n{batchC.StandardError}");
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "events.jsonl")));
        using (var doc = JsonDocument.Parse(batchC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(3, doc.RootElement.GetProperty("data").GetProperty("stepsApplied").GetInt32());
        }

        // 2. --quiet on draft patch omits full draft snapshot
        var quietC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "patch", "--workspace", ws, "--title", "Quiet Title", "--quiet", "--json"],
            quietC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(quietC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("patch-meta", data.GetProperty("op").GetString());
            Assert.False(data.TryGetProperty("draft", out _));
        }

        // 3. check --readiness catches syntax-invalid markdown
        var badAddC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "q1", "mcq", "--workspace", ws, "--raw", ":::mcq\nStem?\n- [x] A\n- [ ] B\n> **Explanation:** Bad\n:::", "--json"],
            badAddC, _fx.AppDataDir));

        var readyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", "--readiness", "--workspace", ws, "--json"],
            readyC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(readyC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.False(data.GetProperty("isReady").GetBoolean());
            Assert.Equal(1, data.GetProperty("invalidSpecs").GetInt32());
        }

        // 4. draft sync from ./study_src/
        var srcDir = Path.Combine(ws, "study_src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "_session.md"), "---\ntitle: Synced From Src\ndescription: Desc\n---\n");
        await File.WriteAllTextAsync(Path.Combine(srcDir, "01_note.md"), "# Note\n\nBody.\n");

        var syncC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "sync", srcDir, "--workspace", ws, "--json"],
            syncC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(syncC.StandardOutput))
        {
            Assert.Equal("Synced From Src", doc.RootElement.GetProperty("data").GetProperty("draft").GetProperty("title").GetString());
        }
    }
}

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

        // 1. draft get emits camelCase enums (never PascalCase or integer enums) and starts empty
        var getC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["draft", "get", "--workspace", ws, "--json"], getC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(getC.StandardOutput))
        {
            var draft = doc.RootElement.GetProperty("data").GetProperty("draft");
            Assert.Equal("session", draft.GetProperty("container").GetString());
            Assert.Equal("direct", draft.GetProperty("workflowMode").GetString());
            Assert.Equal(0, draft.GetProperty("components").GetArrayLength());
        }

        // Seed standard study components (a1 + q1) for subsequent spec tests
        var seedPresetC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "apply", "session-standard-study", "--workspace", ws, "--json"],
            seedPresetC, _fx.AppDataDir));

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
            "container": "session",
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
