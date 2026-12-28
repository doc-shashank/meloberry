using System.Text.Json;
using Meloberry.Application.Analytics;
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
            ["build", irPath, "-o", webOut, "--save-session", "--json"], buildC, _fx.AppDataDir);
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
            "1.0", workspaceId, "Neuro Quiz",
            completedAt.AddMinutes(-3).ToString("O"), completedAt.ToString("O"), 180_000,
            new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            [new SlideAnalysisEntry(1, questionId, "mcq", 12_000, 1, 1, [2], [1], false, false, null, null)],
            [questionId]);
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

        var ingestC = new TestConsole();
        var ingestExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "ingest", reportPath, webOut, "--json"], ingestC, _fx.AppDataDir);
        Assert.True(ingestExit == ExitCodes.Success, $"ingest failed: {ingestC.StandardOutput}\n{ingestC.StandardError}");

        var reportC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["review", "report", webOut, "--all", "--json"], reportC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(reportC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("totalRunsFound").GetInt32());
        }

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

        // 6. mby review export --platform android -o <out.mbypkg> --limit 10 --json
        var reviewPkgPath = Path.Combine(_fx.TempRoot, "cli_review.mbypkg");
        var revExportC = new TestConsole();
        var revExportExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "export", "--platform", "android", "-o", reviewPkgPath, "--limit", "10", "--json"], revExportC, _fx.AppDataDir);
        Assert.True(revExportExit == ExitCodes.Success, $"review export failed: {revExportC.StandardOutput}\n{revExportC.StandardError}");
        Assert.True(File.Exists(reviewPkgPath));

        // 7. mby verify <webDir> --static-only --json
        var verifyC = new TestConsole();
        var verifyExit = await CliApplicationRunner.ExecuteAsync(
            ["verify", reviewWebDir, "--static-only", "--json"], verifyC, _fx.AppDataDir);
        Assert.True(verifyExit == ExitCodes.Success, $"verify failed: {verifyC.StandardOutput}\n{verifyC.StandardError}");
        using (var doc = JsonDocument.Parse(verifyC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("passed").GetBoolean());
        }

        // 8. mby review insights --workspace <id> --limit 10 --json (compact omits remediationPrompt unless --prompt)
        var insightsC = new TestConsole();
        var insightsExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "insights", "--workspace", workspaceId, "--limit", "10", "--json"], insightsC, _fx.AppDataDir);
        Assert.True(insightsExit == ExitCodes.Success, $"review insights failed: {insightsC.StandardOutput}\n{insightsC.StandardError}");
        using (var doc = JsonDocument.Parse(insightsC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("totalReturned").GetInt32());
            Assert.Contains("corneal reflex", data.GetProperty("items")[0].GetProperty("promptExcerpt").GetString(), StringComparison.OrdinalIgnoreCase);
            Assert.False(data.TryGetProperty("remediationPrompt", out _), "Compact JSON should omit duplicate remediationPrompt unless --prompt or --verbose.");
        }

        var insightsPromptC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["review", "insights", "--workspace", workspaceId, "--limit", "10", "--prompt", "--json"], insightsPromptC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(insightsPromptC.StandardOutput))
        {
            Assert.Contains("Meloberry Post-Study Remediation Brief", doc.RootElement.GetProperty("data").GetProperty("remediationPrompt").GetString());
        }

        // 8b. mby review dashboard, read-only exams, reconcile, session census, and folder ingest
        var dashC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--workspace", workspaceId, "--days", "30", "--json"], dashC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(dashC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("kpis").GetProperty("totalTrackedCards").GetInt32());
        }

        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var examMgr = scope.ServiceProvider.GetRequiredService<ManageExamTargetsHandler>();
            var setRes = await examMgr.SetAsync(new SetExamTargetCommand(workspaceId, "Neuro Final", DateTimeOffset.UtcNow.AddDays(30), 25));
            Assert.True(setRes.IsSuccess, setRes.Error?.Description);
        }

        var examListC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "exams", "--workspace", workspaceId, "--json"], examListC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(examListC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("count").GetInt32());
        }

        var recC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "reconcile", workspaceId, "--json"], recC, _fx.AppDataDir));

        var censusC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "census", workspaceId, "--json"], censusC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(censusC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("census").GetProperty("questionCount").GetInt32());
        }

        var folderIngestC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "ingest", webOut, "--json"], folderIngestC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(folderIngestC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("scannedFiles").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("duplicateCount").GetInt32());
        }

        // 8c. pkg open-for-edit unpacks exported review package into editable folder with canonical session.json
        var editWs = _fx.SubDir("edit_review_pkg_ws");
        var openEditC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "open-for-edit", reviewPkgPath, "-o", editWs, "--json"], openEditC, _fx.AppDataDir));
        Assert.True(File.Exists(Path.Combine(editWs, "session.json")));

        // 9. mby review build --cram --workspace <id> -o <cramDir> --json
        var cramWebDir = _fx.SubDir("cli_cram_web");
        var cramC = new TestConsole();
        var cramExit = await CliApplicationRunner.ExecuteAsync(
            ["review", "build", "--cram", "--workspace", workspaceId, "-o", cramWebDir, "--json"], cramC, _fx.AppDataDir);
        Assert.True(cramExit == ExitCodes.Success, $"review cram failed: {cramC.StandardOutput}\n{cramC.StandardError}");
        Assert.True(File.Exists(Path.Combine(cramWebDir, "index.html")));
        var cramAppJs = await File.ReadAllTextAsync(Path.Combine(cramWebDir, "app.js"));
        Assert.Contains("\"sessionMode\":\"cram\"", cramAppJs);

        // 10. Invalid subcommand & out-of-range --limit return ValidationError
        var badSubC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["review", "unknown", "--json"], badSubC, _fx.AppDataDir));
        var badLimitC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["review", "status", "--limit", "0", "--json"], badLimitC, _fx.AppDataDir));
    }
}
