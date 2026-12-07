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
    public async Task DraftBatch_IsRemoved_And_DraftCompSpecCheckReadiness_Work()
    {
        var ws = _fx.SubDir("draft_ops_ws");

        // Removed 'draft batch' returns Cli.InvalidArgs
        var batchC = new TestConsole();
        var batchExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "batch", "plan.json", "--workspace", ws, "--json"],
            batchC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, batchExit);
        var rawBatchErr = string.IsNullOrWhiteSpace(batchC.StandardError) ? batchC.StandardOutput : batchC.StandardError;
        Assert.Contains("Unknown draft subcommand", rawBatchErr);

        // Surgical comp + spec + readiness
        var compC = new TestConsole();
        var compExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "comp", "add", "quiz", "--title", "Drill", "--workspace", ws, "--json"],
            compC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, compExit);

        var specC = new TestConsole();
        var specExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "q1", "mcq", "--raw", ":::mcq\nQ?\n- [x] A\n- [ ] B\n:::", "--workspace", ws, "--json"],
            specC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, specExit);

        var checkC = new TestConsole();
        var checkExit = await CliApplicationRunner.ExecuteAsync(
            ["check", "--readiness", "--workspace", ws, "--json"],
            checkC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, checkExit);
        using var doc = JsonDocument.Parse(checkC.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("data").GetProperty("isReady").GetBoolean());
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
