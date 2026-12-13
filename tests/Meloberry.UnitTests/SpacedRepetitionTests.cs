using System.IO.Compression;
using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class SpacedRepetitionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_srs_tests");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void DynamicMultiplierScheduler_HandlesFirstReviewConsecutiveGoodHardDampeningAndLapseReset()
    {
        var scheduler = new DynamicMultiplierReviewScheduler();
        var t0 = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

        // First Good review -> 1 day interval, reps = 1, multiplier = 2.0
        var r1 = scheduler.Schedule(null, "Session_A", "Question_1", "mcq", ReviewOutcome.Good, t0, timeSpentMs: 18_000);
        Assert.Equal(1.0, r1.UpdatedState.IntervalDays);
        Assert.Equal(2.0, r1.UpdatedState.Multiplier);
        Assert.Equal(1, r1.UpdatedState.Reps);
        Assert.Equal(0, r1.UpdatedState.Lapses);
        Assert.Equal(t0.AddDays(1.0), r1.UpdatedState.NextDueAtUtc);
        Assert.Equal(ReviewOutcome.Good, r1.UpdatedState.LastOutcome);
        Assert.Equal(ReviewOutcome.Good, r1.LogEntry.Outcome);

        // Consecutive Good reviews grow interval & gently raise multiplier
        var t1 = t0.AddDays(1.0);
        var r2 = scheduler.Schedule(r1.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Good, t1, timeSpentMs: 20_000);
        Assert.True(r2.UpdatedState.IntervalDays > r1.UpdatedState.IntervalDays);
        Assert.True(r2.UpdatedState.Multiplier > r1.UpdatedState.Multiplier);
        Assert.Equal(2, r2.UpdatedState.Reps);

        // Hard dampens multiplier while still modestly advancing interval
        var t2 = r2.UpdatedState.NextDueAtUtc;
        var r3 = scheduler.Schedule(r2.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Hard, t2, timeSpentMs: 70_000);
        Assert.True(r3.UpdatedState.Multiplier < r2.UpdatedState.Multiplier);
        Assert.True(r3.UpdatedState.IntervalDays > r2.UpdatedState.IntervalDays);
        Assert.Equal(3, r3.UpdatedState.Reps);
        Assert.Equal(0, r3.UpdatedState.Lapses);

        // Easy boosts multiplier & interval aggressively
        var t3 = r3.UpdatedState.NextDueAtUtc;
        var r4 = scheduler.Schedule(r3.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Easy, t3, timeSpentMs: 8_000);
        Assert.True(r4.UpdatedState.Multiplier > r3.UpdatedState.Multiplier);
        Assert.True(r4.UpdatedState.IntervalDays > r3.UpdatedState.IntervalDays * 1.5);

        // Again triggers lapse reset: reps -> 0, lapses++, interval -> LapseIntervalDays, multiplier drops
        var t4 = r4.UpdatedState.NextDueAtUtc;
        var r5 = scheduler.Schedule(r4.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Again, t4, timeSpentMs: 30_000);
        Assert.Equal(0, r5.UpdatedState.Reps);
        Assert.Equal(1, r5.UpdatedState.Lapses);
        Assert.Equal(DynamicMultiplierReviewScheduler.LapseIntervalDays, r5.UpdatedState.IntervalDays);
        Assert.True(r5.UpdatedState.Multiplier < r4.UpdatedState.Multiplier);
        Assert.InRange(r5.UpdatedState.Multiplier, ReviewCardState.MinMultiplier, ReviewCardState.MaxMultiplier);

        // First review with Hard / Easy also follows explicit first-review intervals
        var firstHard = scheduler.Schedule(null, "Session_A", "Question_H", "flashcard", ReviewOutcome.Hard, t0);
        var firstEasy = scheduler.Schedule(null, "Session_A", "Question_E", "flashcard", ReviewOutcome.Easy, t0);
        Assert.Equal(DynamicMultiplierReviewScheduler.FirstHardIntervalDays, firstHard.UpdatedState.IntervalDays);
        Assert.Equal(DynamicMultiplierReviewScheduler.FirstEasyIntervalDays, firstEasy.UpdatedState.IntervalDays);
    }

    [Fact]
    public void SlideOutcomeMapper_MapsAll12QuestionKindsAndSkipsArticlesAndUnvisitedSlides()
    {
        // Article slides are ignored
        var article = new SlideAnalysisEntry(1, "Comp_1", "article", 12_000, 1, null, null, null, null, null, null, null);
        Assert.Null(SlideOutcomeMapper.MapOutcome(article));

        // Unvisited / unattempted graded slides are ignored
        var unvisitedMcq = new SlideAnalysisEntry(2, "Q_unvisited", "mcq", 0, 0, 0, [], [1], null, null, null, null);
        Assert.Null(SlideOutcomeMapper.MapOutcome(unvisitedMcq));

        // Fast first-try MCQ -> Easy; moderate first-try -> Good; slow first-try -> Hard; wrong -> Again
        Assert.Equal(ReviewOutcome.Easy, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(3, "Q_easy", "mcq", 9_000, 1, 1, [1], [1], true, true, null, null)));
        Assert.Equal(ReviewOutcome.Good, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(4, "Q_good", "fill-blank", 30_000, 1, 1, null, null, true, true, null, null)));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(5, "Q_hard_slow", "numeric", 120_000, 1, 1, null, null, true, true, null, null)));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(6, "Q_hard_retry", "case", 40_000, 1, 2, null, null, false, true, null, null)));
        Assert.Equal(ReviewOutcome.Again, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(7, "Q_wrong", "relabel", 25_000, 1, 1, null, null, false, false, null, null)));

        // Flashcards: unrated skipped, needsReview -> Again, fast known -> Easy, normal known -> Good, multi-flip known -> Hard
        Assert.Null(SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(8, "Q_fc_none", "flashcard", 5_000, 1, null, null, null, null, null, 1, null)));
        Assert.Equal(ReviewOutcome.Again, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(9, "Q_fc_again", "flashcard", 8_000, 1, null, null, null, null, null, 2, "needsReview")));
        Assert.Equal(ReviewOutcome.Easy, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(10, "Q_fc_easy", "flashcard", 7_000, 1, null, null, null, null, null, 1, "known")));
        Assert.Equal(ReviewOutcome.Good, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(11, "Q_fc_good", "flashcard", 20_000, 1, null, null, null, null, null, 2, "known")));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(12, "Q_fc_hard", "flashcard", 60_000, 1, null, null, null, null, null, 4, "known")));

        // All 12 canonical question kinds are recognized
        string[] all12 =
        [
            "mcq", "flashcard", "fill-blank", "assertion-reason", "spot-error",
            "diff", "mechanism", "relabel", "case", "classify", "match", "numeric"
        ];
        foreach (var kind in all12)
            Assert.True(SlideOutcomeMapper.IsQuestionKind(kind), $"Expected '{kind}' to be schedulable.");

        // Origin target resolution prefers SourceWorkspaceId/SourceQuestionId
        var reviewSlide = new SlideAnalysisEntry(
            13, "Q_review_clone", "mcq", 10_000, 1, 1, [1], [1], true, true, null, null,
            SourceWorkspaceId: "Session_Origin", SourceQuestionId: "Question_Origin");
        Assert.Equal(("Session_Origin", "Question_Origin"), SlideOutcomeMapper.ResolveCardTarget("Session_Review", reviewSlide));
    }

    [Fact]
    public async Task SqliteReviewScheduleStore_PersistsInIsolatedWalDbAndDeduplicatesRepeatedIngestion()
    {
        var appDataDir = _fx.SubDir("appdata_srs_sql");
        using var sp = _fx.CreateProvider("appdata_srs_sql");
        using var scope = sp.CreateScope();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var queue = scope.ServiceProvider.GetRequiredService<GetDueReviewQueueHandler>();

        var completedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var report = new SessionAnalysisReport(
            SchemaVersion: "0.0",
            WorkspaceId: "Session_20261201_100000_001",
            Title: "Cardiology",
            StartedAtUtc: completedAt.AddMinutes(-5).ToString("O"),
            CompletedAtUtc: completedAt.ToString("O"),
            TotalDurationMs: 300_000,
            Summary: new SessionAnalysisSummary(3, 2, 1, 1, 50.0, 1, 1, 0, 0),
            Slides:
            [
                new SlideAnalysisEntry(1, "Q_wrong", "mcq", 14_000, 1, 1, [2], [1], false, false, null, null),
                new SlideAnalysisEntry(2, "Q_good", "mcq", 25_000, 1, 1, [1], [1], true, true, null, null),
                new SlideAnalysisEntry(3, "Q_fc", "flashcard", 18_000, 1, null, null, null, null, null, 2, "known")
            ],
            WeakItemIds: ["Q_wrong"]);

        var first = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report));
        Assert.True(first.IsSuccess, first.Error?.Description);
        Assert.False(first.Value.AlreadyIngested);
        Assert.Equal(3, first.Value.CardsUpdated);

        // Verify isolated review_schedule.db with WAL mode and user_version = 0
        var reviewDbPath = Path.Combine(appDataDir, "review_schedule.db");
        Assert.True(File.Exists(reviewDbPath));
        await using (var conn = new SqliteConnection($"Data Source={reviewDbPath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(0L, Convert.ToInt64(await verCmd.ExecuteScalarAsync()));

            await using var modeCmd = conn.CreateCommand();
            modeCmd.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", Convert.ToString(await modeCmd.ExecuteScalarAsync())?.ToLowerInvariant());
        }

        // Idempotent re-ingestion of the exact same (WorkspaceId, CompletedAtUtc) does not double-advance intervals
        var second = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report));
        Assert.True(second.IsSuccess);
        Assert.True(second.Value.AlreadyIngested);
        Assert.Equal(0, second.Value.CardsUpdated);

        // After 8 hours, only Q_wrong (0.25d = 6h lapse interval) is due; after 2 days, all 3 are due ordered earliest first
        var after8h = await queue.HandleAsync(new GetDueReviewQueueQuery(AsOfUtc: completedAt.AddHours(8)));
        Assert.True(after8h.IsSuccess);
        Assert.Equal(3, after8h.Value.TotalTrackedCards);
        Assert.Equal(1, after8h.Value.DueCount);
        Assert.Equal("Q_wrong", after8h.Value.DueCards[0].QuestionId);

        var after2d = await queue.HandleAsync(new GetDueReviewQueueQuery(AsOfUtc: completedAt.AddDays(2)));
        Assert.True(after2d.IsSuccess);
        Assert.Equal(3, after2d.Value.DueCount);
        Assert.Equal("Q_wrong", after2d.Value.DueCards[0].QuestionId);
    }

    [Fact]
    public async Task BuildReviewDeckWorkflow_CompilesCrossWorkspaceDeckWithAssetCollisionSafety_AndAdvancesOriginCardsOnIngestion()
    {
        using var sp = _fx.CreateProvider("appdata_srs_e2e");
        using var scope = sp.CreateScope();

        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var analyze = scope.ServiceProvider.GetRequiredService<AnalyzeWebAppHandler>();
        var verify = scope.ServiceProvider.GetRequiredService<VerifyWebAppHandler>();
        var reviewWorkflow = scope.ServiceProvider.GetRequiredService<BuildReviewDeckWorkflow>();
        var dueQueue = scope.ServiceProvider.GetRequiredService<GetDueReviewQueueHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        // Create TWO distinct source workspaces that both reference the SAME relative path "assets/diagram.png" with DIFFERENT bytes!
        var srcDirA = _fx.SubDir("src_ws_a");
        Directory.CreateDirectory(Path.Combine(srcDirA, "assets"));
        var imgBytesA = (byte[])[.. TestAssets.ValidPngBytes, 0x11, 0x22];
        await File.WriteAllBytesAsync(Path.Combine(srcDirA, "assets", "diagram.png"), imgBytesA);
        var specJsonAPath = Path.Combine(srcDirA, "session.json");
        await File.WriteAllTextAsync(specJsonAPath, """
            {
              "schemaVersion": "0.0",
              "title": "Cardio Session",
              "components": [
                {
                  "id": "cardio_quiz",
                  "kind": "quiz",
                  "title": "Cardio Quiz",
                  "specs": [
                    {
                      "id": "mitral_q",
                      "topic": "mcq",
                      "data": {
                        "imagePath": "assets/diagram.png",
                        "text": "Which valve separates LA and LV?",
                        "options": [
                          { "text": "Mitral valve", "isCorrect": true },
                          { "text": "Tricuspid valve", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var srcDirB = _fx.SubDir("src_ws_b");
        Directory.CreateDirectory(Path.Combine(srcDirB, "assets"));
        var imgBytesB = (byte[])[.. TestAssets.ValidPngBytes, 0x33, 0x44];
        await File.WriteAllBytesAsync(Path.Combine(srcDirB, "assets", "diagram.png"), imgBytesB);
        var specJsonBPath = Path.Combine(srcDirB, "session.json");
        await File.WriteAllTextAsync(specJsonBPath, """
            {
              "schemaVersion": "0.0",
              "title": "Renal Session",
              "components": [
                {
                  "id": "renal_quiz",
                  "kind": "quiz",
                  "title": "Renal Quiz",
                  "specs": [
                    {
                      "id": "pct_fc",
                      "topic": "flashcard",
                      "data": {
                        "front": { "text": "Primary site of glucose reabsorption?", "imagePath": "assets/diagram.png" },
                        "back": { "text": "Proximal convoluted tubule (PCT)" }
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var wsADir = _fx.SubDir("workspaces_a");
        var wsBDir = _fx.SubDir("workspaces_b");
        var webA = _fx.SubDir("web_a");
        var webB = _fx.SubDir("web_b");

        var appA = await apply.HandleAsync(new ApplySpecCommand(specJsonAPath, WorkingDirectory: wsADir, BuildOutDir: webA));
        Assert.True(appA.IsSuccess, appA.Error?.Description);
        var wsA = (await repo.FindSessionAsync(appA.Value.TargetId))!;
        var qA = wsA.Session.Components.Single(c => c.Quiz is not null).Quiz!.Questions[0];

        var appB = await apply.HandleAsync(new ApplySpecCommand(specJsonBPath, WorkingDirectory: wsBDir, BuildOutDir: webB));
        Assert.True(appB.IsSuccess, appB.Error?.Description);
        var wsB = (await repo.FindSessionAsync(appB.Value.TargetId))!;
        var qB = wsB.Session.Components.Single(c => c.Quiz is not null).Quiz!.Questions[0];

        // Ingest telemetry for both workspaces (both marked wrong / needsReview so they become due quickly)
        var t0 = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var reportAJson = JsonSerializer.Serialize(new SessionAnalysisReport(
            "0.0", wsA.Session.Id, "Cardio", t0.AddMinutes(-2).ToString("O"), t0.ToString("O"), 120_000,
            new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, 0, 0, 0),
            [new SlideAnalysisEntry(1, qA.Id, "mcq", 15_000, 1, 1, [2], [1], false, false, null, null)],
            [qA.Id]), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var reportBJson = JsonSerializer.Serialize(new SessionAnalysisReport(
            "0.0", wsB.Session.Id, "Renal", t0.AddMinutes(-2).ToString("O"), t0.ToString("O"), 90_000,
            new SessionAnalysisSummary(1, 0, 0, 0, 100, 1, 0, 1, 0),
            [new SlideAnalysisEntry(1, qB.Id, "flashcard", 12_000, 1, null, null, null, null, null, 2, "needsReview")],
            [qB.Id]), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        Assert.True((await analyze.IngestAsync(new IngestAnalysisCommand(webA, InlineJson: reportAJson))).IsSuccess);
        Assert.True((await analyze.IngestAsync(new IngestAnalysisCommand(webB, InlineJson: reportBJson))).IsSuccess);

        // Build cross-workspace Review Deck WebApp at t0 + 1 day (both cards due)
        var tReview = t0.AddDays(1);
        var reviewWebOut = _fx.SubDir("review_deck_out");
        var buildRes = await reviewWorkflow.BuildWebAppAsync(new BuildReviewDeckCommand(
            Limit: 30,
            OutputDirectory: reviewWebOut,
            IncludeAllThemes: true,
            AsOfUtc: tReview));
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Description);
        Assert.Equal(2, buildRes.Value.IncludedCount);
        Assert.Equal(2, buildRes.Value.SourceWorkspaceCount);
        Assert.True(File.Exists(buildRes.Value.IndexHtmlPath));

        // Verify both distinct hashed images exist in review deck output and static verification passes
        var reviewAssetsDir = Path.Combine(reviewWebOut, "assets");
        Assert.True(Directory.Exists(reviewAssetsDir));
        Assert.Equal(2, Directory.GetFiles(reviewAssetsDir, "*.png").Length);

        var verifyRes = await verify.HandleAsync(new VerifyWebAppCommand(reviewWebOut, StaticOnly: true));
        Assert.True(verifyRes.IsSuccess && verifyRes.Value.Passed, verifyRes.Error?.Description ?? "Static check failed.");

        // Confirm embedded app.js payload carries sourceWorkspaceId & sourceQuestionId origin metadata
        var appJs = await File.ReadAllTextAsync(Path.Combine(reviewWebOut, "app.js"));
        Assert.Contains(wsA.Session.Id, appJs);
        Assert.Contains(qA.Id, appJs);
        Assert.Contains(wsB.Session.Id, appJs);
        Assert.Contains(qB.Id, appJs);

        // Also verify Review Deck export produces a valid v0 .mbypkg archive
        var reviewPkgPath = Path.Combine(_fx.TempRoot, "daily_review.mbypkg");
        var exportRes = await reviewWorkflow.ExportPackageAsync(new ExportReviewDeckCommand(
            TargetPlatform: "android",
            OutputPath: reviewPkgPath,
            Limit: 30,
            AsOfUtc: tReview));
        Assert.True(exportRes.IsSuccess, exportRes.Error?.Description);
        Assert.True(File.Exists(reviewPkgPath));
        using (var zip = ZipFile.OpenRead(reviewPkgPath))
        {
            using var manifestDoc = JsonDocument.Parse(await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "manifest.json"));
            Assert.Equal("0.0", manifestDoc.RootElement.GetProperty("packageVersion").GetString());
        }

        // Now ingest a completed Review Deck analysis report carrying SourceWorkspaceId / SourceQuestionId
        var reviewCompletedAt = tReview.AddMinutes(5);
        var reviewReportJson = JsonSerializer.Serialize(new SessionAnalysisReport(
            "0.0", buildRes.Value.ReviewSessionId, buildRes.Value.Title,
            tReview.ToString("O"), reviewCompletedAt.ToString("O"), 300_000,
            new SessionAnalysisSummary(2, 1, 1, 1, 100, 1, 1, 0, 0),
            [
                new SlideAnalysisEntry(1, "Q_review_clone_1", "mcq", 18_000, 1, 1, [1], [1], true, true, null, null,
                    SourceWorkspaceId: wsA.Session.Id, SourceQuestionId: qA.Id),
                new SlideAnalysisEntry(2, "Q_review_clone_2", "flashcard", 16_000, 1, null, null, null, null, null, 1, "known",
                    SourceWorkspaceId: wsB.Session.Id, SourceQuestionId: qB.Id)
            ],
            []), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var ingestReview = await analyze.IngestAsync(new IngestAnalysisCommand(reviewWebOut, InlineJson: reviewReportJson));
        Assert.True(ingestReview.IsSuccess, ingestReview.Error?.Description);

        // Verify the ORIGINATING cards' NextDueAtUtc advanced past reviewCompletedAt (0 cards due immediately after review)
        var afterReview = await dueQueue.HandleAsync(new GetDueReviewQueueQuery(AsOfUtc: reviewCompletedAt.AddMinutes(1)));
        Assert.True(afterReview.IsSuccess);
        Assert.Equal(2, afterReview.Value.TotalTrackedCards);
        Assert.Equal(0, afterReview.Value.DueCount);
        Assert.NotNull(afterReview.Value.NextDueAtUtc);
        Assert.True(afterReview.Value.NextDueAtUtc > reviewCompletedAt);
    }

    [Fact]
    public async Task BuildReviewDeckWorkflow_SkipsDeletedWorkspacesAndPrunesOrphansWhenRequested()
    {
        using var sp = _fx.CreateProvider("appdata_srs_orphans");
        using var scope = sp.CreateScope();

        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var reviewWorkflow = scope.ServiceProvider.GetRequiredService<BuildReviewDeckWorkflow>();
        var dueQueue = scope.ServiceProvider.GetRequiredService<GetDueReviewQueueHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var app = await apply.HandleAsync(new ApplySpecCommand(
            null,
            """{"schemaVersion":"0.0","title":"Live Quiz","components":[{"id":"live_quiz","kind":"quiz","title":"Live Quiz","specs":[{"id":"q_math","topic":"mcq","data":{"text":"1+1?","options":[{"text":"2","isCorrect":true},{"text":"3","isCorrect":false}]}}]}]}""",
            WorkingDirectory: _fx.SubDir("ws_live")));
        Assert.True(app.IsSuccess);
        var liveSession = (await repo.FindSessionAsync(app.Value.TargetId))!.Session;
        var liveQ = liveSession.Components[0].Quiz!.Questions[0];

        var t0 = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var report = new SessionAnalysisReport(
            "0.0", "Session_Deleted_999", "Deleted", t0.AddMinutes(-1).ToString("O"), t0.ToString("O"), 60_000,
            new SessionAnalysisSummary(2, 2, 0, 0, 0, 0, 0, 0, 0),
            [
                new SlideAnalysisEntry(1, "Q_orphan_1", "mcq", 10_000, 1, 1, [2], [1], false, false, null, null),
                new SlideAnalysisEntry(2, "Q_live_ref", "mcq", 10_000, 1, 1, [2], [1], false, false, null, null,
                    SourceWorkspaceId: liveSession.Id, SourceQuestionId: liveQ.Id)
            ],
            ["Q_orphan_1", "Q_live_ref"]);
        Assert.True((await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report))).IsSuccess);

        var buildRes = await reviewWorkflow.BuildWebAppAsync(new BuildReviewDeckCommand(
            OutputDirectory: _fx.SubDir("review_pruned"),
            PruneOrphans: true,
            AsOfUtc: t0.AddDays(1)));
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Description);
        Assert.Equal(1, buildRes.Value.IncludedCount);
        Assert.Equal(1, buildRes.Value.OrphanedCount);
        Assert.Equal(1, buildRes.Value.PrunedOrphanCount);

        var statusAfter = await dueQueue.HandleAsync(new GetDueReviewQueueQuery(AsOfUtc: t0.AddDays(1)));
        Assert.Equal(1, statusAfter.Value.TotalTrackedCards);
    }
}
