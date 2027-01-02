using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Text.Json;
using Xunit;

namespace Meloberry.UnitTests.Analytics;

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
        var r1 = scheduler.Schedule(new ReviewScheduleRequest(null, "Session_A", "Question_1", "mcq", ReviewOutcome.Good, t0, TimeSpentMs: 18_000));
        Assert.Equal(1.0, r1.UpdatedState.IntervalDays);
        Assert.Equal(2.0, r1.UpdatedState.Multiplier);
        Assert.Equal(1, r1.UpdatedState.Reps);
        Assert.Equal(0, r1.UpdatedState.Lapses);
        Assert.Equal(t0.AddDays(1.0), r1.UpdatedState.NextDueAtUtc);
        Assert.Equal(ReviewOutcome.Good, r1.UpdatedState.LastOutcome);
        Assert.Equal(ReviewOutcome.Good, r1.LogEntry.Outcome);
        Assert.Equal(ReviewCardPhase.New, r1.LogEntry.StateBefore);
        Assert.Equal(ReviewCardPhase.Review, r1.LogEntry.StateAfter);

        // Consecutive Good reviews grow interval & gently raise multiplier
        var t1 = t0.AddDays(1.0);
        var r2 = scheduler.Schedule(new ReviewScheduleRequest(r1.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Good, t1, TimeSpentMs: 20_000));
        Assert.True(r2.UpdatedState.IntervalDays > r1.UpdatedState.IntervalDays);
        Assert.True(r2.UpdatedState.Multiplier > r1.UpdatedState.Multiplier);
        Assert.Equal(2, r2.UpdatedState.Reps);
        Assert.Equal(1.0, r2.LogEntry.ElapsedDays);
        Assert.False(r2.LogEntry.IsSameDayReview);

        // Hard dampens multiplier while still modestly advancing interval
        var t2 = r2.UpdatedState.NextDueAtUtc;
        var r3 = scheduler.Schedule(new ReviewScheduleRequest(r2.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Hard, t2, TimeSpentMs: 70_000));
        Assert.True(r3.UpdatedState.Multiplier < r2.UpdatedState.Multiplier);
        Assert.True(r3.UpdatedState.IntervalDays > r2.UpdatedState.IntervalDays);
        Assert.Equal(3, r3.UpdatedState.Reps);
        Assert.Equal(0, r3.UpdatedState.Lapses);

        // Easy boosts multiplier & interval aggressively
        var t3 = r3.UpdatedState.NextDueAtUtc;
        var r4 = scheduler.Schedule(new ReviewScheduleRequest(r3.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Easy, t3, TimeSpentMs: 8_000));
        Assert.True(r4.UpdatedState.Multiplier > r3.UpdatedState.Multiplier);
        Assert.True(r4.UpdatedState.IntervalDays > r3.UpdatedState.IntervalDays * 1.5);

        // Again triggers lapse reset: reps -> 0, lapses++, interval -> LapseIntervalDays, multiplier drops, phase -> Relearning
        var t4 = r4.UpdatedState.NextDueAtUtc;
        var r5 = scheduler.Schedule(new ReviewScheduleRequest(r4.UpdatedState, "Session_A", "Question_1", "mcq", ReviewOutcome.Again, t4, TimeSpentMs: 30_000));
        Assert.Equal(0, r5.UpdatedState.Reps);
        Assert.Equal(1, r5.UpdatedState.Lapses);
        Assert.Equal(DynamicMultiplierReviewScheduler.LapseIntervalDays, r5.UpdatedState.IntervalDays);
        Assert.Equal(ReviewCardPhase.Relearning, r5.UpdatedState.Phase);
        Assert.True(r5.UpdatedState.Multiplier < r4.UpdatedState.Multiplier);
        Assert.InRange(r5.UpdatedState.Multiplier, ReviewCardState.MinMultiplier, ReviewCardState.MaxMultiplier);

        // First review with Hard / Easy also follows explicit first-review intervals
        var firstHard = scheduler.Schedule(new ReviewScheduleRequest(null, "Session_A", "Question_H", "flashcard", ReviewOutcome.Hard, t0));
        var firstEasy = scheduler.Schedule(new ReviewScheduleRequest(null, "Session_A", "Question_E", "flashcard", ReviewOutcome.Easy, t0));
        Assert.Equal(DynamicMultiplierReviewScheduler.FirstHardIntervalDays, firstHard.UpdatedState.IntervalDays);
        Assert.Equal(ReviewCardPhase.Learning, firstHard.UpdatedState.Phase);
        Assert.Equal(DynamicMultiplierReviewScheduler.FirstEasyIntervalDays, firstEasy.UpdatedState.IntervalDays);
        Assert.Equal(ReviewCardPhase.Review, firstEasy.UpdatedState.Phase);
    }

    [Fact]
    public void SlideOutcomeMapper_MapsAll12QuestionKindsAndSkipsArticlesAndUnvisitedSlides()
    {
        var catalog = DomainContentSpecRegistry.QuestionKindCatalog;

        // Article slides are ignored
        var article = new SlideAnalysisEntry(1, "Comp_1", "article", 12_000, 1, null, null, null, null, null, null, null);
        Assert.Null(SlideOutcomeMapper.MapOutcome(article, catalog));

        // Unvisited / unattempted graded slides are ignored
        var unvisitedMcq = new SlideAnalysisEntry(2, "Q_unvisited", "mcq", 0, 0, 0, [], [1], null, null, null, null);
        Assert.Null(SlideOutcomeMapper.MapOutcome(unvisitedMcq, catalog));

        // Fast first-try MCQ -> Easy; moderate first-try -> Good; slow first-try -> Hard; wrong -> Again
        Assert.Equal(ReviewOutcome.Easy, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(3, "Q_easy", "mcq", 9_000, 1, 1, [1], [1], true, true, null, null), catalog));
        Assert.Equal(ReviewOutcome.Good, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(4, "Q_good", "fill-blank", 30_000, 1, 1, null, null, true, true, null, null), catalog));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(5, "Q_hard_slow", "numeric", 120_000, 1, 1, null, null, true, true, null, null), catalog));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(6, "Q_hard_retry", "mcq", 40_000, 1, 2, null, null, false, true, null, null), catalog));
        Assert.Equal(ReviewOutcome.Again, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(7, "Q_wrong", "relabel", 25_000, 1, 1, null, null, false, false, null, null), catalog));

        // Flashcards: unrated skipped, needsReview -> Again, fast known -> Easy, normal known -> Good, multi-flip known -> Hard
        Assert.Null(SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(8, "Q_fc_none", "flashcard", 5_000, 1, null, null, null, null, null, 1, null), catalog));
        Assert.Equal(ReviewOutcome.Again, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(9, "Q_fc_again", "flashcard", 8_000, 1, null, null, null, null, null, 2, "needsReview"), catalog));
        Assert.Equal(ReviewOutcome.Easy, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(10, "Q_fc_easy", "flashcard", 7_000, 1, null, null, null, null, null, 1, "known"), catalog));
        Assert.Equal(ReviewOutcome.Good, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(11, "Q_fc_good", "flashcard", 20_000, 1, null, null, null, null, null, 2, "known"), catalog));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(12, "Q_fc_hard", "flashcard", 60_000, 1, null, null, null, null, null, 4, "known"), catalog));

        // Explicit 4-tier flashcard ratings map directly
        Assert.Equal(ReviewOutcome.Again, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(10, "Q_fc_4_again", "flashcard", 8_000, 1, FlipCount: 1, FlashcardRating: "again"), catalog));
        Assert.Equal(ReviewOutcome.Hard, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(11, "Q_fc_4_hard", "flashcard", 8_000, 1, FlipCount: 1, FlashcardRating: "hard"), catalog));
        Assert.Equal(ReviewOutcome.Good, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(12, "Q_fc_4_good", "flashcard", 8_000, 1, FlipCount: 1, FlashcardRating: "good"), catalog));
        Assert.Equal(ReviewOutcome.Easy, SlideOutcomeMapper.MapOutcome(
            new SlideAnalysisEntry(13, "Q_fc_4_easy", "flashcard", 8_000, 1, FlipCount: 1, FlashcardRating: "easy"), catalog));

        // Unified IsWeakSlide flags 3+ check attempts and composite partial subItemResults misses
        Assert.True(SlideOutcomeMapper.IsWeakSlide(
            new SlideAnalysisEntry(14, "Q_3attempts", "mcq", 15_000, 1, CheckAttempts: 3, FirstTryCorrect: false, IsCorrect: true), catalog));
        Assert.True(SlideOutcomeMapper.IsWeakSlide(
            new SlideAnalysisEntry(15, "Q_partial", "relabel", 20_000, 1, CheckAttempts: 1, FirstTryCorrect: true, IsCorrect: true,
                SubItemResults: [new SubItemResult("pin-1", "Aorta", true), new SubItemResult("pin-2", "Vena Cava", false)]), catalog));

        // All 11 canonical question kinds are recognized
        string[] all11 =
        [
            "mcq", "flashcard", "fill-blank", "assertion-reason", "spot-error",
            "diff", "mechanism", "relabel", "classify", "match", "numeric"
        ];
        foreach (var kind in all11)
            Assert.True(SlideOutcomeMapper.IsQuestionKind(kind, catalog), $"Expected '{kind}' to be schedulable.");

        // Origin target resolution prefers SourceWorkspaceId/SourceQuestionId/SourceRefKey
        var reviewSlide = new SlideAnalysisEntry(
            13, "Q_review_clone", "mcq", 10_000, 1, 1, [1], [1], true, true, null, null,
            SourceWorkspaceId: "Session_Origin", SourceQuestionId: "Question_Origin", SourceRefKey: "origin_key");
        Assert.Equal(("Session_Origin", "Question_Origin", "origin_key"), SlideOutcomeMapper.ResolveCardTarget("Session_Review", reviewSlide));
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
            SchemaVersion: "1.0",
            WorkspaceId: "Session_20261201_100000_001",
            Title: "Cardiology",
            StartedAtUtc: completedAt.AddMinutes(-5).ToString("O"),
            CompletedAtUtc: completedAt.ToString("O"),
            TotalDurationMs: 300_000,
            Summary: new SessionAnalysisSummary(3, 2, 1, 1, 50.0, 1, new FlashcardRatingCounts(0, 0, 1, 0), 0),
            Slides:
            [
                new SlideAnalysisEntry(1, "Q_wrong", "mcq", 14_000, 1, 1, [2], [1], false, false, null, null, RefKey: "cardio_q1", ComponentId: "comp_1", TopicTitle: "Heart Valves", SelectedDistractors: ["Tricuspid"]),
                new SlideAnalysisEntry(2, "Q_good", "mcq", 25_000, 1, 1, [1], [1], true, true, null, null, RefKey: "cardio_q2", ComponentId: "comp_1", TopicTitle: "Heart Valves"),
                new SlideAnalysisEntry(3, "Q_fc", "flashcard", 18_000, 1, null, null, null, null, null, 2, "good", RefKey: "cardio_fc1", ComponentId: "comp_1", TopicTitle: "Heart Valves")
            ],
            WeakItemIds: ["Q_wrong"]);

        var first = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report));
        Assert.True(first.IsSuccess, first.Error?.Description);
        Assert.False(first.Value.AlreadyIngested);
        Assert.Equal(3, first.Value.CardsUpdated);

        // Verify isolated review_schedule.db with WAL mode and user_version = 2
        var reviewDbPath = Path.Combine(appDataDir, "review_schedule.db");
        Assert.True(File.Exists(reviewDbPath));
        await using (var conn = new SqliteConnection($"Data Source={reviewDbPath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(5L, Convert.ToInt64(await verCmd.ExecuteScalarAsync()));

            await using var modeCmd = conn.CreateCommand();
            modeCmd.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", Convert.ToString(await modeCmd.ExecuteScalarAsync())?.ToLowerInvariant());

            // Verify PreviousMultiplier is persisted in ReviewLog
            await using var logCmd = conn.CreateCommand();
            logCmd.CommandText = "SELECT PreviousMultiplier FROM ReviewLog WHERE QuestionId = 'Q_wrong' LIMIT 1;";
            Assert.Equal(ReviewCardState.DefaultMultiplier, Convert.ToDouble(await logCmd.ExecuteScalarAsync()));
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
            "1.0", wsA.Session.Id, "Cardio", t0.AddMinutes(-2).ToString("O"), t0.ToString("O"), 120_000,
            new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            [new SlideAnalysisEntry(1, qA.Id, "mcq", 15_000, 1, 1, [2], [1], false, false, null, null)],
            [qA.Id]), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var reportBJson = JsonSerializer.Serialize(new SessionAnalysisReport(
            "1.0", wsB.Session.Id, "Renal", t0.AddMinutes(-2).ToString("O"), t0.ToString("O"), 90_000,
            new SessionAnalysisSummary(1, 0, 0, 0, 100, 1, new FlashcardRatingCounts(1, 0, 0, 0), 0),
            [new SlideAnalysisEntry(1, qB.Id, "flashcard", 12_000, 1, null, null, null, null, null, 2, "again")],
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

        // Also verify Review Deck export produces a valid v0 .mbypkg archive with Android provenance metadata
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

            var wsJson = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json");
            Assert.Contains(wsA.Session.Id, wsJson);
            Assert.Contains(qA.Id, wsJson);
            Assert.Contains(wsB.Session.Id, wsJson);
            Assert.Contains(qB.Id, wsJson);
            Assert.Contains("sourceWorkspaceId", wsJson);
            Assert.Contains("sourceQuestionId", wsJson);
        }

        // Now ingest a completed Review Deck analysis report carrying SourceWorkspaceId / SourceQuestionId
        var reviewCompletedAt = tReview.AddMinutes(5);
        var reviewReportJson = JsonSerializer.Serialize(new SessionAnalysisReport(
            "1.0", buildRes.Value.ReviewSessionId, buildRes.Value.Title,
            tReview.ToString("O"), reviewCompletedAt.ToString("O"), 300_000,
            new SessionAnalysisSummary(2, 1, 1, 1, 100, 1, new FlashcardRatingCounts(0, 0, 1, 0), 0),
            [
                new SlideAnalysisEntry(1, "Q_review_clone_1", "mcq", 18_000, 1, 1, [1], [1], true, true, null, null,
                    SourceWorkspaceId: wsA.Session.Id, SourceQuestionId: qA.Id),
                new SlideAnalysisEntry(2, "Q_review_clone_2", "flashcard", 16_000, 1, null, null, null, null, null, 1, "good",
                    SourceWorkspaceId: wsB.Session.Id, SourceQuestionId: qB.Id)
            ],
            [],
            SessionMode: SessionModes.Review), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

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
            "1.0", "Session_Deleted_999", "Deleted", t0.AddMinutes(-1).ToString("O"), t0.ToString("O"), 60_000,
            new SessionAnalysisSummary(2, 2, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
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

    [Fact]
    public async Task SqliteV2_RefKeyReconciliation_LeechFlagging_NonDestructiveCram_AndDashboardAnalyticsWork()
    {
        var appDataDir = _fx.SubDir("appdata_srs_v2_features");
        using var sp = _fx.CreateProvider("appdata_srs_v2_features");
        using var scope = sp.CreateScope();

        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var store = scope.ServiceProvider.GetRequiredService<IReviewScheduleStore>();
        var dashboard = scope.ServiceProvider.GetRequiredService<GetAnalyticsDashboardHandler>();
        var examTargets = scope.ServiceProvider.GetRequiredService<ManageExamTargetsHandler>();

        var t0 = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        const string wsId = "Session_Cardio_V2";

        // 4 lapses across 4 days trigger IsLeech = true and build a 4-day streak
        for (int day = 0; day < 4; day++)
        {
            var stamp = t0.AddDays(day);
            var rep = new SessionAnalysisReport(
                "1.0", wsId, "Cardiology V2",
                stamp.AddMinutes(-2).ToString("O"), stamp.ToString("O"), 120_000,
                new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
                [new SlideAnalysisEntry(
                    1, "Q_orig_1", "mcq", 18_000, 1, 1, [2], [1], false, false, null, null,
                    RefKey: "mitral_valve_ref", ComponentId: "comp_valves", TopicTitle: "Heart Valves",
                    SelectedDistractors: ["Tricuspid valve"],
                    SubItemResults: [new SubItemResult("s1", "Valve leaflet", false)])],
                ["Q_orig_1"]);
            var res = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(rep));
            Assert.True(res.IsSuccess, res.Error?.Description);
        }

        var cardBeforeReconcile = await store.GetCardAsync(wsId, "Q_orig_1");
        Assert.NotNull(cardBeforeReconcile);
        Assert.Equal(4, cardBeforeReconcile!.Lapses);
        Assert.True(cardBeforeReconcile.IsLeech);
        double intervalBeforeCram = cardBeforeReconcile.IntervalDays;
        DateTimeOffset dueBeforeCram = cardBeforeReconcile.NextDueAtUtc;

        // Reconcile when AI re-authoring changes QuestionId while preserving RefKey
        int reconciled = await store.ReconcileWorkspaceRefKeysAsync(wsId, [
            new RefKeyIdentityMapping("Q_renamed_99", "mitral_valve_ref", "comp_valves", "Heart Valves", "mcq")
        ]);
        Assert.Equal(1, reconciled);
        Assert.Null(await store.GetCardAsync(wsId, "Q_orig_1"));
        var cardAfterReconcile = await store.GetCardAsync(wsId, "Q_renamed_99");
        Assert.NotNull(cardAfterReconcile);
        Assert.Equal(4, cardAfterReconcile!.Lapses);

        // Non-destructive Cram session logs history without resetting interval/due date
        var cramStamp = t0.AddDays(4);
        var cramReport = new SessionAnalysisReport(
            "1.0", wsId, "Cardiology Cram",
            cramStamp.AddMinutes(-1).ToString("O"), cramStamp.ToString("O"), 60_000,
            new SessionAnalysisSummary(1, 1, 1, 1, 100.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            [new SlideAnalysisEntry(1, "Q_renamed_99", "mcq", 10_000, 1, 1, [1], [1], true, true, null, null, RefKey: "mitral_valve_ref")],
            [],
            SessionMode: SessionModes.Cram);
        var cramRes = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(cramReport, UpdateScheduleOnCram: false));
        Assert.True(cramRes.IsSuccess);
        Assert.False(cramRes.Value.ScheduleModified);
        var cardAfterCram = await store.GetCardAsync(wsId, "Q_renamed_99");
        Assert.Equal(intervalBeforeCram, cardAfterCram!.IntervalDays);
        Assert.Equal(dueBeforeCram, cardAfterCram.NextDueAtUtc);

        // Exam target + Dashboard snapshot verification
        var targetRes = await examTargets.SetAsync(new SetExamTargetCommand(wsId, "Cardio Midterm", t0.AddDays(20), DailyCap: 35));
        Assert.True(targetRes.IsSuccess);

        var dashRes = await dashboard.HandleAsync(new GetAnalyticsDashboardQuery(wsId, WindowDays: 30, AsOfUtc: cramStamp));
        Assert.True(dashRes.IsSuccess, dashRes.Error?.Description);
        var dash = dashRes.Value;
        Assert.Equal(1, dash.Kpis.TotalTrackedCards);
        Assert.Equal(1, dash.Kpis.ActiveLeechCount);
        Assert.Equal(5, dash.Kpis.CurrentStreakDays);
        Assert.Equal(5, dash.Kpis.BestStreakDays);
        Assert.Equal(14, dash.Forecast14Days.Count);
        Assert.Single(dash.TopicMastery);
        Assert.Single(dash.ExamTargets);
        Assert.Single(dash.WeakCards);
        Assert.Contains("Tricuspid valve (4x)", dash.WeakCards[0].TopDistractors);
        Assert.Contains("Valve leaflet (4x)", dash.WeakCards[0].TopMissedSubItems);

        // Pruning card cascades to ReviewLog
        int pruned = await store.PruneCardsAsync([(wsId, "Q_renamed_99")]);
        Assert.Equal(1, pruned);
        await using var conn = new SqliteConnection($"Data Source={Path.Combine(appDataDir, "review_schedule.db")};Pooling=False");
        await conn.OpenAsync();
        await using var cntCmd = conn.CreateCommand();
        cntCmd.CommandText = "SELECT COUNT(*) FROM ReviewLog WHERE WorkspaceId = $ws;";
        cntCmd.Parameters.AddWithValue("$ws", wsId);
        Assert.Equal(0L, Convert.ToInt64(await cntCmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task ClosedLoopDiagnostics_SidecarFiles_HydratedInsights_AndCramDeckWorkEndToEnd()
    {
        using var sp = _fx.CreateProvider("appdata_srs_closed_loop");
        using var scope = sp.CreateScope();

        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var insightsWorkflow = scope.ServiceProvider.GetRequiredService<HydrateReviewInsightsWorkflow>();
        var cramWorkflow = scope.ServiceProvider.GetRequiredService<BuildCramDeckWorkflow>();
        var reviewWorkflow = scope.ServiceProvider.GetRequiredService<BuildReviewDeckWorkflow>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var wsRoot = _fx.SubDir("ws_closed_loop");
        var appRes = await apply.HandleAsync(new ApplySpecCommand(
            null,
            """
            {
              "schemaVersion": "0.0",
              "title": "Renal Physiology",
              "components": [
                {
                  "id": "nephron_art",
                  "kind": "article",
                  "title": "Nephron Transport",
                  "specs": [{ "id": "art_t1", "topic": "text", "data": { "text": "PCT reabsorbs glucose via SGLT2." } }]
                },
                {
                  "id": "nephron_quiz",
                  "kind": "quiz",
                  "title": "Nephron Quiz",
                  "specs": [
                    {
                      "id": "sglt2_q",
                      "topic": "mcq",
                      "data": {
                        "text": "Which transporter mediates PCT glucose reabsorption?",
                        "explanation": "SGLT2 reabsorbs ~90% of filtered glucose in the early PCT.",
                        "options": [
                          { "text": "SGLT2", "isCorrect": true },
                          { "text": "NKCC2", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """,
            WorkingDirectory: wsRoot));
        Assert.True(appRes.IsSuccess, appRes.Error?.Description);

        var lookup = (await repo.FindSessionAsync(appRes.Value.TargetId))!;
        var q = lookup.Session.Components.Single(c => c.Quiz is not null).Quiz!.Questions[0];

        var stamp = DateTimeOffset.UtcNow.AddHours(-2);
        var report = new SessionAnalysisReport(
            "1.0", lookup.Session.Id, "Renal Physiology",
            stamp.AddMinutes(-2).ToString("O"), stamp.ToString("O"), 90_000,
            new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            [new SlideAnalysisEntry(
                1, q.Id, "mcq", 18_000, 1, 1, [2], [1], false, false, null, null,
                RefKey: q.RefKey, ComponentId: lookup.Session.Components[1].Id, TopicTitle: "Nephron Quiz",
                SelectedDistractors: ["NKCC2"])],
            [q.Id]);

        var recRes = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report));
        Assert.True(recRes.IsSuccess, recRes.Error?.Description);

        // 1. Workspace-local sidecar written automatically
        var sidecarPath = Path.Combine(lookup.StorageDirectory, ".meloberry", "study-summary.json");
        Assert.True(File.Exists(sidecarPath), "Expected .meloberry/study-summary.json sidecar.");
        var sidecarText = await File.ReadAllTextAsync(sidecarPath);
        Assert.Contains(lookup.Session.Id, sidecarText);
        Assert.Contains("sglt2_q", sidecarText);

        // 2. Hydrated insights dossier joins DB telemetry with question stem, paired article, explanation & distractors
        var insRes = await insightsWorkflow.HandleAsync(new HydrateReviewInsightsQuery(lookup.Session.Id, Top: 10));
        Assert.True(insRes.IsSuccess, insRes.Error?.Description);
        var item = Assert.Single(insRes.Value.Items);
        Assert.True(item.SourceAvailable);
        Assert.Contains("PCT glucose reabsorption", item.PromptExcerpt);
        Assert.Equal("Nephron Transport", item.PairedArticleTitle);
        Assert.Contains("SGLT2", item.ExplanationExcerpt);
        Assert.Contains("NKCC2", item.TopDistractors);
        Assert.Contains("Meloberry Post-Study Remediation Brief", insRes.Value.RemediationPrompt);

        // 3. Cram deck builds a playable WebApp marked with sessionMode = "cram"
        var cramOut = _fx.SubDir("cram_web_out");
        var cramRes = await cramWorkflow.BuildWebAppAsync(new BuildCramDeckCommand(
            Limit: 10,
            WorkspaceId: lookup.Session.Id,
            OutputDirectory: cramOut,
            IncludeAllThemes: true));
        Assert.True(cramRes.IsSuccess, cramRes.Error?.Description);
        Assert.Equal(1, cramRes.Value.IncludedCount);
        var cramAppJs = await File.ReadAllTextAsync(Path.Combine(cramOut, "app.js"));
        Assert.Contains("\"sessionMode\":\"cram\"", cramAppJs);

        // 4. Android .mbypkg review export embeds sourceWorkspaceId, sourceQuestionId & sourceRefKey provenance
        var pkgPath = Path.Combine(_fx.TempRoot, "android_provenance.mbypkg");
        var expRes = await reviewWorkflow.ExportPackageAsync(new ExportReviewDeckCommand(
            TargetPlatform: "android",
            OutputPath: pkgPath,
            Limit: 10,
            WorkspaceId: lookup.Session.Id,
            AsOfUtc: stamp.AddDays(1)));
        Assert.True(expRes.IsSuccess, expRes.Error?.Description);
        using var zip = ZipFile.OpenRead(pkgPath);
        var workspaceJson = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json");
        Assert.Contains($"\"sourceWorkspaceId\": \"{lookup.Session.Id}\"", workspaceJson);
        Assert.Contains($"\"sourceQuestionId\": \"{q.Id}\"", workspaceJson);
        Assert.Contains($"\"sourceRefKey\": \"{q.RefKey}\"", workspaceJson);
    }
}
