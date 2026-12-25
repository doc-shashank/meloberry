using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliDraftAndPresetTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_draft_preset");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task DraftBatch_And_DraftCompSpecCheckReadiness_Work()
    {
        var ws = _fx.SubDir("draft_ops_ws");
        Directory.CreateDirectory(Path.Combine(ws, "assets"));

        // Atomic draft batch applies multiple steps and resolves $prev.compId
        var planPath = Path.Combine(ws, "plan.json");
        await File.WriteAllTextAsync(planPath, """
            {
              "steps": [
                { "op": "patch-meta", "title": "Batch Module" },
                { "op": "add-comp", "kind": "quiz", "title": "Batch Quiz" },
                {
                  "op": "add-spec",
                  "componentId": "$prev.compId",
                  "topic": "mcq",
                  "data": { "text": "Batch Q?", "options": [{ "text": "Yes", "isCorrect": true }, { "text": "No", "isCorrect": false }] }
                }
              ]
            }
            """);
        var batchC = new TestConsole();
        var batchExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "batch", planPath, "--workspace", ws, "--json"],
            batchC, _fx.AppDataDir);
        Assert.True(batchExit == ExitCodes.Success, $"draft batch failed: {batchC.StandardOutput}\n{batchC.StandardError}");
        using (var doc = JsonDocument.Parse(batchC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(3, data.GetProperty("stepsApplied").GetInt32());
            Assert.True(data.GetProperty("readiness").GetProperty("isReady").GetBoolean());
        }

        // Surgical comp + spec + readiness
        var compC = new TestConsole();
        var compExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "comp", "add", "quiz", "--title", "Drill", "--workspace", ws, "--json"],
            compC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, compExit);

        string comp2Id;
        using (var doc = JsonDocument.Parse(compC.StandardOutput))
            comp2Id = doc.RootElement.GetProperty("data").GetProperty("targetComponentId").GetString()!;

        var specC = new TestConsole();
        var specExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", comp2Id, "mcq", "--data", """{"text":"Q?","options":[{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}]}""", "--workspace", ws, "--json"],
            specC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, specExit);

        var checkC = new TestConsole();
        var checkExit = await CliApplicationRunner.ExecuteAsync(
            ["check", "draft", "--readiness", "--workspace", ws, "--json"],
            checkC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, checkExit);
        using (var doc = JsonDocument.Parse(checkC.StandardOutput))
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("isReady").GetBoolean());

        // Standalone check draft passes when draft is clean
        var lintOkC = new TestConsole();
        var lintOkExit = await CliApplicationRunner.ExecuteAsync(
            ["check", "draft", "--workspace", ws, "--json"],
            lintOkC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, lintOkExit);

        // Adding a content-lint-invalid match question (duplicate right side) causes check draft to exit 2 and readiness to report isReady=false
        var dupMatchC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", comp2Id, "match", "--data", """{"pairs":[{"left":"A","right":"Dup"},{"left":"B","right":"Dup"}]}""", "--workspace", ws, "--json"],
            dupMatchC, _fx.AppDataDir));

        var lintFailC = new TestConsole();
        var lintFailExit = await CliApplicationRunner.ExecuteAsync(
            ["check", "draft", "--workspace", ws, "--json"],
            lintFailC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, lintFailExit);
        var lintFailRaw = string.IsNullOrWhiteSpace(lintFailC.StandardError) ? lintFailC.StandardOutput : lintFailC.StandardError;
        Assert.Contains("Lint.DuplicateMatchItem", lintFailRaw);
    }

    [Fact]
    public async Task PresetList_And_PresetApply_Work()
    {
        var ws = _fx.SubDir("preset_cli_ws");

        var listC = new TestConsole();
        var listExit = await CliApplicationRunner.ExecuteAsync(["preset", "list", "--json"], listC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, listExit);
        Assert.Contains("session-standard-study", listC.StandardOutput);

        var applyC = new TestConsole();
        var applyExit = await CliApplicationRunner.ExecuteAsync(
            ["preset", "apply", "session-standard-study", "--workspace", ws, "--json"],
            applyC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, applyExit);

        var getC = new TestConsole();
        var getExit = await CliApplicationRunner.ExecuteAsync(["draft", "get", "--workspace", ws, "--json"], getC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, getExit);
        Assert.Contains("Core Concepts", getC.StandardOutput);
    }
}
