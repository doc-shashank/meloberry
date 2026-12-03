using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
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

        // 1. draft batch
        var batchC = new TestConsole();
        var batchExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "batch", planPath, "--workspace", ws, "--no-pace", "--json"],
            batchC, _fx.AppDataDir);
        Assert.True(batchExit == ExitCodes.Success, $"draft batch failed ({batchExit}): {batchC.StandardOutput}\n{batchC.StandardError}");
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
