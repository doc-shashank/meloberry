using System.Text.Json;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Workspaces;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliUnifiedSessionAndPresetTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_unified_session");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task SessionUpdate_Save_ExportIr_Taxonomy_And_SkipInvalid_WorkEndToEnd()
    {
        // 1. Create session with preset -> starts with PendingSpecs
        var createC = new TestConsole();
        var createExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Pharmacology", "--topic", "Beta Blockers", "--title", "Initial Title", "--preset", "session-standard-study", "--json"],
            createC, _fx.AppDataDir);
        Assert.True(createExit == ExitCodes.Success, $"create failed: {createC.StandardOutput}\n{createC.StandardError}");
        var sid = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        // 2. session update updates description/title independently
        var updDescC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "update", sid, "--desc", "Updated description only", "--json"], updDescC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(updDescC.StandardOutput))
        {
            var sess = doc.RootElement.GetProperty("data").GetProperty("session");
            Assert.Equal("Initial Title", sess.GetProperty("title").GetString());
            Assert.Equal("Updated description only", sess.GetProperty("description").GetString());
        }

        // 3. Add one valid MCQ into the session while leaving preset specs pending
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
            var addQuiz = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
                new SessionMutation.AddComponent(ComponentKind.Quiz, "Quick Check"), sid));
            Assert.True(addQuiz.IsSuccess, addQuiz.Error?.Description);
            var qCompId = addQuiz.Value.TargetComponentId!;
            using var mcqJson = JsonDocument.Parse("""{"text":"Beta-1 selective blocker?","options":[{"text":"Metoprolol","isCorrect":true},{"text":"Propranolol","isCorrect":false}]}""");
            var addMcq = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
                new SessionMutation.AddSpec(qCompId, "mcq", 1, ContentMode: SpecContentMode.Data, Data: mcqJson.RootElement.Clone()), sid));
            Assert.True(addMcq.IsSuccess, addMcq.Error?.Description);
        }

        // 4. check <sid> fails strictly (exit 2), while check <sid> --readiness exits 0 with isReady=false
        var strictCheckC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["check", sid, "--json"], strictCheckC, _fx.AppDataDir));

        var readyCheckC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", sid, "--readiness", "--json"], readyCheckC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(readyCheckC.StandardOutput))
        {
            Assert.False(doc.RootElement.GetProperty("data").GetProperty("isReady").GetBoolean());
        }

        // 5. build and pkg export fail strictly by default, and succeed with --skip-invalid reporting skippedItems[]
        var strictBuildC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["build", sid, "-o", _fx.SubDir("strict_build_out"), "--json"], strictBuildC, _fx.AppDataDir));

        var skipBuildOut = _fx.SubDir("skip_build_out");
        var skipBuildC = new TestConsole();
        var skipBuildExit = await CliApplicationRunner.ExecuteAsync(
            ["build", sid, "-o", skipBuildOut, "--skip-invalid", "--json"], skipBuildC, _fx.AppDataDir);
        Assert.True(skipBuildExit == ExitCodes.Success, $"build --skip-invalid failed: {skipBuildC.StandardOutput}\n{skipBuildC.StandardError}");
        Assert.True(File.Exists(Path.Combine(skipBuildOut, "index.html")));
        using (var doc = JsonDocument.Parse(skipBuildC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("skippedItems").GetArrayLength() > 0);
        }

        var strictPkgPath = Path.Combine(_fx.TempRoot, "strict.mbypkg");
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid, "-o", strictPkgPath, "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.False(File.Exists(strictPkgPath));

        var skipPkgPath = Path.Combine(_fx.TempRoot, "skip.mbypkg");
        var skipPkgC = new TestConsole();
        var skipPkgExit = await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid, "-o", skipPkgPath, "--skip-invalid", "--json"], skipPkgC, _fx.AppDataDir);
        Assert.True(skipPkgExit == ExitCodes.Success, $"pkg export --skip-invalid failed: {skipPkgC.StandardOutput}\n{skipPkgC.StandardError}");
        Assert.True(File.Exists(skipPkgPath));
        using (var doc = JsonDocument.Parse(skipPkgC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("skippedItems").GetArrayLength() > 0);
        }

        // 6. session export-ir writes canonical session.json
        var irOut = Path.Combine(_fx.TempRoot, "exported_session.json");
        var expIrC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "export-ir", sid, "-o", irOut, "--json"], expIrC, _fx.AppDataDir));
        Assert.True(File.Exists(irOut));
        Assert.Contains("Beta-1 selective blocker?", await File.ReadAllTextAsync(irOut));

        // 7. session taxonomy list & prune-orphans
        var taxListC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "taxonomy", "list", "--json"], taxListC, _fx.AppDataDir));
        Assert.Contains("Pharmacology", taxListC.StandardOutput);

        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "rm", sid, "--json"], new TestConsole(), _fx.AppDataDir));

        var pruneTaxC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "taxonomy", "prune-orphans", "--json"], pruneTaxC, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(pruneTaxC.StandardOutput).RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task PresetVerb_IsReadOnlyListAndShow_RejectingGuiMutations()
    {
        var listC = new TestConsole();
        var listExit = await CliApplicationRunner.ExecuteAsync(["preset", "list", "--json"], listC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, listExit);
        Assert.Contains("session-standard-study", listC.StandardOutput);

        var showC = new TestConsole();
        var showExit = await CliApplicationRunner.ExecuteAsync(["preset", "show", "session-standard-study", "--json"], showC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, showExit);
        Assert.Contains("Core Concepts", showC.StandardOutput);

        foreach (var removedSub in new[] { "apply", "export", "import", "rm" })
        {
            var badC = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["preset", removedSub, "--json"], badC, _fx.AppDataDir));
        }
    }
}
