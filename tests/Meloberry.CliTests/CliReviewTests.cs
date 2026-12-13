using System.Text.Json;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliReviewTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_review");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ReviewStatusBuildAndExport_WorkEndToEndViaCli()
    {
        var srcDir = _fx.SubDir("study_src");
        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Neuro Quiz",
              "components": [
                {
                  "id": "neuro_quiz",
                  "kind": "quiz",
                  "title": "Neuro Quiz",
                  "specs": [
                    {
                      "id": "corneal_reflex",
                      "topic": "mcq",
                      "data": {
                        "text": "Which cranial nerve mediates the corneal reflex afferent limb?",
                        "options": [
                          { "text": "CN V1 (Ophthalmic division of trigeminal)", "isCorrect": true },
                          { "text": "CN VII (Facial)", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var webOut = _fx.SubDir("study_web");
        using var cwd = _fx.PushCwd(_fx.SubDir("proj_root"));

        // 1. Build a persisted workspace + WebApp
        var buildC = new TestConsole();
        var buildExit = await CliApplicationRunner.ExecuteAsync(
            ["build", irPath, "-o", webOut, "--json"], buildC, _fx.AppDataDir);
        Assert.True(buildExit == ExitCodes.Success, $"build failed: {buildC.StandardOutput}\n{buildC.StandardError}");

        string workspaceId;
        using (var doc = JsonDocument.Parse(buildC.StandardOutput))
        {
            workspaceId = doc.RootElement.GetProperty("data").GetProperty("targetId").GetString()!;
        }

        string questionId;
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
            var sessionCtx = await repo.FindSessionAsync(workspaceId);
            Assert.NotNull(sessionCtx);
            questionId = sessionCtx!.Session.Components.Single(c => c.Quiz is not null).Quiz!.Questions[0].Id;
        }

        // 2. Empty status before any telemetry
        var emptyC = new TestConsole();
        var emptyExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "status", "--json"], emptyC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, emptyExit);
        using (var doc = JsonDocument.Parse(emptyC.StandardOutput))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("data").GetProperty("dueCount").GetInt32());
        }

        // 3. Ingest a past telemetry run with wrong answer so the card is immediately due now
        var completedAt = DateTimeOffset.UtcNow.AddDays(-2);
        var reportPath = Path.Combine(_fx.TempRoot, "run1.analysis.json");
        var report = new SessionAnalysisReport(
            "0.0", workspaceId, "Neuro Quiz",
            completedAt.AddMinutes(-3).ToString("O"), completedAt.ToString("O"), 180_000,
            new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, 0, 0, 0),
            [new SlideAnalysisEntry(1, questionId, "mcq", 12_000, 1, 1, [2], [1], false, false, null, null)],
            [questionId]);
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

        var ingestC = new TestConsole();
        var ingestExit = await CliApplicationRunner.ExecuteAsync(
            ["analyze", webOut, "--ingest", reportPath, "--json"], ingestC, _fx.AppDataDir);
        Assert.True(ingestExit == ExitCodes.Success, $"ingest failed: {ingestC.StandardOutput}\n{ingestC.StandardError}");

        // 4. mby review status --workspace <id> --json
        var statusC = new TestConsole();
        var statusExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "status", "--workspace", workspaceId, "--json"], statusC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, statusExit);
        using (var doc = JsonDocument.Parse(statusC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("totalTrackedCards").GetInt32());
            Assert.Equal(1, data.GetProperty("dueCount").GetInt32());
            Assert.Equal(questionId, data.GetProperty("dueCards")[0].GetProperty("questionId").GetString());
        }

        // 5. mby review build --limit 10 -o <dir> --all-themes --json
        var reviewWebDir = _fx.SubDir("cli_review_web");
        var revBuildC = new TestConsole();
        var revBuildExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "build", "--limit", "10", "-o", reviewWebDir, "--all-themes", "--json"], revBuildC, _fx.AppDataDir);
        Assert.True(revBuildExit == ExitCodes.Success, $"review build failed: {revBuildC.StandardOutput}\n{revBuildC.StandardError}");
        Assert.True(File.Exists(Path.Combine(reviewWebDir, "index.html")));
        using (var doc = JsonDocument.Parse(revBuildC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("includedCount").GetInt32());
        }

        // 6. mby review export android <out.mbypkg> --limit 10 --json
        var reviewPkgPath = Path.Combine(_fx.TempRoot, "cli_review.mbypkg");
        var revExportC = new TestConsole();
        var revExportExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "export", "android", reviewPkgPath, "--limit", "10", "--json"], revExportC, _fx.AppDataDir);
        Assert.True(revExportExit == ExitCodes.Success, $"review export failed: {revExportC.StandardOutput}\n{revExportC.StandardError}");
        Assert.True(File.Exists(reviewPkgPath));

        // 7. Invalid subcommand & out-of-range --limit return ValidationError
        var badSubC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["review", "unknown", "--json"], badSubC, _fx.AppDataDir));
        var badLimitC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["review", "status", "--limit", "0", "--json"], badLimitC, _fx.AppDataDir));
    }
}
