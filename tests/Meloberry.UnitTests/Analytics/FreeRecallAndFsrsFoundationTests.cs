using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests.Analytics;

public sealed class FreeRecallAndFsrsFoundationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_fr_fsrs_tests");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void FreeRecallSpec_IsRegisteredInDomainAndApplicationCatalogs()
    {
        Assert.True(DomainContentSpecRegistry.TryGetByTopic("free-recall", out var domainDesc));
        Assert.Equal(QuestionType.FreeRecall, domainDesc.QuestionType);
        Assert.Equal(QuestionGradingKind.FreeRecall, domainDesc.GradingKind);

        Assert.True(DomainContentSpecRegistry.QuestionKindCatalog.IsQuestionKind("free-recall"));
        Assert.True(DomainContentSpecRegistry.QuestionKindCatalog.IsFreeRecallKind("free-recall"));
        Assert.True(DomainContentSpecRegistry.QuestionKindCatalog.IsSelfRatedKind("free-recall"));
        Assert.False(DomainContentSpecRegistry.QuestionKindCatalog.IsGradedKind("free-recall"));
        Assert.Contains("free-recall", ContentTopicCatalog.QuizTopics);

        Assert.True(ContentSpecRegistry.Default.TryGetByTopic("free-recall", out var appMod));
        var schema = appMod.BuildSchemaDefinition();
        Assert.Equal("free-recall", schema.Topic);
        Assert.Contains(schema.Fields, f => f.Name == "prompt" && f.Required);
        Assert.Contains(schema.Fields, f => f.Name == "modelAnswer" && f.Required);
        Assert.Contains(schema.Fields, f => f.Name == "keyPoints");
    }

    [Fact]
    public void SlideOutcomeMapper_MapsFreeRecallSelfRatingWithoutTimingHeuristic()
    {
        var catalog = DomainContentSpecRegistry.QuestionKindCatalog;

        // Even with huge activeTimeSpentMs, explicit "easy" self-rating stays Easy and RatingSource is "self"
        var easySlide = new SlideAnalysisEntry(
            SlideIndex: 1,
            Id: "Q_fr_1",
            Kind: "free-recall",
            ActiveTimeSpentMs: 600_000,
            VisitedCount: 1,
            FlashcardRating: "easy",
            UserResponse: "Detailed written explanation...",
            ModelAnswerRevealed: true,
            RevealCount: 1,
            RatingSource: "self");

        var mapped = SlideOutcomeMapper.MapOutcomeWithSource(easySlide, catalog);
        Assert.NotNull(mapped);
        Assert.Equal(ReviewOutcome.Easy, mapped!.Outcome);
        Assert.Equal(ReviewRatingSource.Self, mapped.RatingSource);

        // Unrated free-recall draft does not schedule a review
        var unrated = easySlide with { FlashcardRating = null };
        Assert.Null(SlideOutcomeMapper.MapOutcomeWithSource(unrated, catalog));
    }

    [Fact]
    public async Task FreeRecall_WebAppGeneration_And_FsrsReadyReviewAndAiFeedbackPipeline_EndToEnd()
    {
        await using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var recordHandler = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var store = scope.ServiceProvider.GetRequiredService<IReviewScheduleStore>();
        var feedbackAdd = scope.ServiceProvider.GetRequiredService<RecordReviewFeedbackHandler>();
        var feedbackList = scope.ServiceProvider.GetRequiredService<ListReviewFeedbackHandler>();
        var hydrateInsights = scope.ServiceProvider.GetRequiredService<HydrateReviewInsightsWorkflow>();

        var srcDir = _fx.SubDir("src_fr_ws");
        var specPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(specPath, """
            {
              "schemaVersion": "0.0",
              "title": "Cardiology Free Recall",
              "components": [
                {
                  "id": "fr_quiz",
                  "kind": "quiz",
                  "title": "Free Recall Drills",
                  "specs": [
                    {
                      "id": "cardio-frank-starling",
                      "topic": "free-recall",
                      "data": {
                        "prompt": "Explain the Frank-Starling mechanism.\n\n(a) Trigger?\n(b) Effect on stroke volume?",
                        "modelAnswer": "(a) Increased venous return raises preload.\n\n(b) Optimal sarcomere overlap increases stroke volume.",
                        "keyPoints": [
                          "Mentions preload/venous return",
                          "Mentions sarcomere overlap & stroke volume"
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var wsDir = _fx.SubDir("ws_fr");
        var webOut = _fx.SubDir("web_fr");
        var applied = await apply.HandleAsync(new ApplySpecCommand(specPath, WorkingDirectory: wsDir, BuildOutDir: webOut));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var sessionCtx = (await repo.FindSessionAsync(applied.Value.TargetId))!;
        var session = sessionCtx.Session;
        var quizComp = session.Components.Single(c => c.Quiz is not null);
        var q = quizComp.Quiz!.Questions[0];

        // 1. WebApp generation emits tree-shaken FREE RECALL JS & CSS modules
        var frJsPath = Path.Combine(webOut, "components", "questions", "free-recall.js");
        var frCssPath = Path.Combine(webOut, "components", "questions", "free-recall.css");
        Assert.True(File.Exists(frJsPath));
        Assert.True(File.Exists(frCssPath));
        var frJs = await File.ReadAllTextAsync(frJsPath);
        var frCss = await File.ReadAllTextAsync(frCssPath);
        Assert.Contains("FREE RECALL", frJs);
        Assert.Contains("mby-fr-model-toggle", frJs);
        Assert.Contains("mby-fr-collapse-btn", frJs);
        Assert.Contains("Saved!", frJs);
        Assert.Contains(".mby-fr-stack", frCss);

        // 2. Record telemetry with written response & reveal count
        var t0 = new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var report = new SessionAnalysisReport(
            SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
            WorkspaceId: session.Id,
            Title: session.Name,
            StartedAtUtc: t0.AddMinutes(-5).ToString("O"),
            CompletedAtUtc: t0.ToString("O"),
            TotalDurationMs: 120_000,
            Summary: new SessionAnalysisSummary(1, 0, 0, 0, 100.0, 1, new FlashcardRatingCounts(0, 1, 0, 0), 0),
            Slides:
            [
                new SlideAnalysisEntry(
                    SlideIndex: 1,
                    Id: q.Id,
                    Kind: "free-recall",
                    ActiveTimeSpentMs: 95_000,
                    VisitedCount: 1,
                    FlashcardRating: "hard",
                    RefKey: q.RefKey,
                    ComponentId: quizComp.Id,
                    TopicTitle: quizComp.Title,
                    UserResponse: "(a) Higher venous return stretches the ventricle. (b) Stroke volume rises.",
                    ModelAnswerRevealed: true,
                    RevealCount: 2,
                    RatingSource: "self")
            ],
            WeakItemIds: []);

        var recRes = await recordHandler.HandleAsync(new RecordAnalysisToScheduleCommand(report), default);
        Assert.True(recRes.IsSuccess, recRes.Error?.Description);
        Assert.Equal(1, recRes.Value.CardsUpdated);

        // Verify FSRS-ready card state persisted cleanly in SQLite v4
        var card = await store.GetCardAsync(session.Id, q.Id, default);
        Assert.NotNull(card);
        Assert.Equal(ReviewCardPhase.Learning, card!.Phase);
        Assert.Equal(ReviewCardState.DefaultSchedulerId, card.SchedulerId);
        Assert.Equal(DynamicMultiplierReviewScheduler.FirstHardIntervalDays, card.ScheduledDays);

        // 3. Record non-destructive AI feedback
        var fbRes = await feedbackAdd.HandleAsync(new RecordReviewFeedbackCommand(
            WorkspaceId: session.Id,
            QuestionId: q.Id,
            CritiqueMarkdown: "Good connection to venous return and stroke volume; also mention optimal actin-myosin overlap.",
            RefKey: q.RefKey,
            Source: "ai-agent",
            SuggestedOutcome: ReviewOutcome.Good,
            ScorePercent: 85.0,
            MatchedKeyPoints: ["Mentions preload/venous return"],
            MissedKeyPoints: ["Mentions sarcomere overlap & stroke volume"],
            RecommendedAction: "Review sarcomere length-tension curve."), default);
        Assert.True(fbRes.IsSuccess, fbRes.Error?.Description);

        var listed = await feedbackList.HandleAsync(new ListReviewFeedbackQuery(session.Id, q.Id), default);
        Assert.True(listed.IsSuccess);
        Assert.Single(listed.Value);
        Assert.Equal(85.0, listed.Value[0].ScorePercent);

        // 4. Hydrate review insights with --kind free-recall
        var insightsRes = await hydrateInsights.HandleAsync(
            new HydrateReviewInsightsQuery(session.Id, Top: 10, LeechesOnly: false, QuestionKindFilter: "free-recall"),
            default);
        Assert.True(insightsRes.IsSuccess, insightsRes.Error?.Description);
        var item = Assert.Single(insightsRes.Value.Items);
        Assert.Equal("free-recall", item.QuestionKind);
        Assert.Contains("Higher venous return", item.LatestUserResponse);
        Assert.Equal(2, item.LatestRevealCount);
        Assert.True(item.LatestModelAnswerRevealed);
        Assert.Contains("preload", item.ModelAnswerExcerpt);
        Assert.Equal(2, item.KeyPoints?.Count);
        Assert.NotNull(item.LatestAiFeedback);
        Assert.Contains("actin-myosin overlap", item.LatestAiFeedback!.CritiqueMarkdown);
        Assert.Contains("Latest Learner Response", insightsRes.Value.RemediationPrompt);
    }

    [Fact]
    public async Task FreeRecall_PhotoAttachments_PersistsValidJpegStripsDataUriAndHydratesPaths()
    {
        await using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var recordHandler = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var scheduleStore = scope.ServiceProvider.GetRequiredService<IReviewScheduleStore>();
        var hydrateInsights = scope.ServiceProvider.GetRequiredService<HydrateReviewInsightsWorkflow>();

        var srcDir = _fx.SubDir("src_fr_photo");
        var specPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(specPath, """
            {
              "schemaVersion": "0.0",
              "title": "Photo Recall Session",
              "components": [
                {
                  "id": "qcomp",
                  "kind": "quiz",
                  "title": "Quiz",
                  "specs": [
                    {
                      "id": "cardio-starling-curve",
                      "topic": "free-recall",
                      "data": {
                        "prompt": "Sketch and explain the Frank-Starling curve.",
                        "modelAnswer": "Stroke volume rises with end-diastolic volume until optimal sarcomere length.",
                        "keyPoints": ["Ascending limb", "Plateau"]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var wsDir = _fx.SubDir("ws_fr_photo");
        var applied = await apply.HandleAsync(new ApplySpecCommand(specPath, WorkingDirectory: wsDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var sessionCtx = (await repo.FindSessionAsync(applied.Value.TargetId))!;
        var session = sessionCtx.Session;
        var quizComp = session.Components.Single(c => c.Quiz is not null);
        var q = quizComp.Quiz!.Questions[0];

        // Minimal valid JPEG header + payload bytes (passes magic-byte check)
        byte[] fakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x02, 0x03, 0xFF, 0xD9];
        var validDataUri = "data:image/jpeg;base64," + Convert.ToBase64String(fakeJpeg);
        // Invalid non-image bytes (must be rejected by magic-byte validation)
        var invalidDataUri = "data:image/jpeg;base64," + Convert.ToBase64String("not-an-image-at-all!"u8.ToArray());

        var report = new SessionAnalysisReport(
            SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
            WorkspaceId: session.Id,
            Title: session.Name,
            StartedAtUtc: "2027-01-02T11:00:00Z",
            CompletedAtUtc: "2027-01-02T11:05:00Z",
            TotalDurationMs: 60_000,
            Summary: new SessionAnalysisSummary(1, 0, 0, 0, 0, 1, new FlashcardRatingCounts(1, 0, 0, 0), 0),
            Slides:
            [
                new SlideAnalysisEntry(
                    SlideIndex: 0,
                    Id: q.Id,
                    Kind: "free-recall",
                    ActiveTimeSpentMs: 60_000,
                    VisitedCount: 1,
                    FlashcardRating: "again",
                    RefKey: q.RefKey,
                    ComponentId: quizComp.Id,
                    TopicTitle: quizComp.Title,
                    UserResponse: "See attached handwritten notebook sketch.",
                    ModelAnswerRevealed: true,
                    RevealCount: 1,
                    RatingSource: "self",
                    UserResponseAttachments:
                    [
                        new ResponseAttachmentDto("att_valid", "image/jpeg", "placeholder", 800, 600, DataUri: validDataUri),
                        new ResponseAttachmentDto("att_invalid", "image/jpeg", "bad", 100, 100, DataUri: invalidDataUri)
                    ])
            ],
            WeakItemIds: [q.Id]);

        var ingestRes = await recordHandler.HandleAsync(new RecordAnalysisToScheduleCommand(report), default);
        Assert.True(ingestRes.IsSuccess, ingestRes.Error?.Description);

        var latest = await scheduleStore.GetLatestResponsesByCardAsync([(session.Id, q.Id)], default);
        Assert.True(latest.TryGetValue((session.Id, q.Id), out var snap));
        Assert.NotNull(snap!.Attachments);
        var savedAtt = Assert.Single(snap.Attachments!);
        Assert.Null(savedAtt.DataUri); // raw base64 stripped before SQLite write
        Assert.NotNull(savedAtt.RelativePath);
        Assert.StartsWith("review_media/", savedAtt.RelativePath);
        var fullDiskPath = Path.Combine(_fx.AppDataDir, savedAtt.RelativePath!.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullDiskPath));
        Assert.Equal(fakeJpeg, await File.ReadAllBytesAsync(fullDiskPath));

        var insightsRes = await hydrateInsights.HandleAsync(
            new HydrateReviewInsightsQuery(session.Id, Top: 10, QuestionKindFilter: "free-recall"),
            default);
        Assert.True(insightsRes.IsSuccess, insightsRes.Error?.Description);
        var item = Assert.Single(insightsRes.Value.Items);
        Assert.NotNull(item.LatestResponseAttachmentPaths);
        Assert.Single(item.LatestResponseAttachmentPaths!);
        Assert.Equal(savedAtt.RelativePath, item.LatestResponseAttachmentPaths![0]);
        Assert.Contains("Attached Answer Photos", insightsRes.Value.RemediationPrompt);
        Assert.Contains(savedAtt.RelativePath!, insightsRes.Value.RemediationPrompt);
    }
}
