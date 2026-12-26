using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class CaseStudyComponentTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_case_study_tests");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task CaseStudy_DraftToSqliteToMbypkgToWebApp_AndSrsReviewDeckVignetteAttachment_WorkEndToEnd()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var exportPkg = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var importPkg = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var reviewDeck = scope.ServiceProvider.GetRequiredService<BuildReviewDeckWorkflow>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Acute Coronary Syndrome",
            Subject: "Cardiology",
            Topic: "Ischemic Heart Disease"))).Value;

        var ws = created.StorageDirectory;
        var ecgPath = Path.Combine(ws, "assets", "ecg_stemi.png");
        await TestAssets.WritePngAsync(ecgPath);

        // 1. Add first-class CaseStudy component
        var addComp = await mutate.HandleAsync(new MutateDraftCommand(
            new DraftMutation.AddComponent(BlueprintComponentKind.CaseStudy, "Anterior STEMI Case"), ws));
        Assert.True(addComp.IsSuccess, addComp.Error?.Description);
        var caseCompId = addComp.Value.TargetComponentId!;

        // Legacy 'case' question subtype is cleanly rejected
        var legacyCase = await mutate.HandleAsync(new MutateDraftCommand(
            new DraftMutation.AddSpec(caseCompId, "case", 1), ws));
        Assert.False(legacyCase.IsSuccess);

        // Add vignette text + image blocks (still incomplete without questions)
        using var textDoc = JsonDocument.Parse("""{"text":"A 58-year-old male presents with crushing substernal chest pain and diaphoresis."}""");
        using var imgDoc = JsonDocument.Parse("""{"imagePath":"assets/ecg_stemi.png","caption":"12-lead ECG showing ST elevation in V1-V4."}""");
        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            new DraftMutation.AddSpec(caseCompId, "text", 1, ContentMode: BlueprintContentMode.Data, Data: textDoc.RootElement.Clone()), ws))).IsSuccess);
        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            new DraftMutation.AddSpec(caseCompId, "image", 1, ContentMode: BlueprintContentMode.Data, Data: imgDoc.RootElement.Clone()), ws))).IsSuccess);

        // Readiness must be false until at least 1 question is present
        var draftRepo = scope.ServiceProvider.GetRequiredService<IDraftRepository>();
        var halfDraft = (await draftRepo.LoadOrCreateDefaultAsync(ws)).Value;
        Assert.False(halfDraft.EvaluateReadiness().IsReady);

        // Add native Case Study MCQ question
        using var mcqDoc = JsonDocument.Parse("""
            {
              "text": "Which coronary artery is most likely occluded?",
              "options": [
                { "text": "Left anterior descending (LAD)", "isCorrect": true },
                { "text": "Right coronary artery (RCA)", "isCorrect": false }
              ],
              "explanation": "ST elevations in V1-V4 localize to the anterior wall supplied by the LAD."
            }
            """);
        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            new DraftMutation.AddSpec(caseCompId, "mcq", 1, ContentMode: BlueprintContentMode.Data, Data: mcqDoc.RootElement.Clone()), ws))).IsSuccess);

        var readyDraft = (await draftRepo.LoadOrCreateDefaultAsync(ws)).Value;
        Assert.True(readyDraft.EvaluateReadiness().IsReady);

        // 2. Finalize WebApp -> verify case-study slide + split-pane player assets
        var webOut = _fx.SubDir("case_web_out");
        var finRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            SessionId: created.SessionId,
            OutputDirectory: webOut,
            ExportTarget: DraftExportTarget.WebApp,
            IncludeAllThemes: true));
        Assert.True(finRes.IsSuccess, finRes.Error?.Description);
        Assert.True(File.Exists(Path.Combine(webOut, "components", "questions", "case.js")));
        Assert.True(File.Exists(Path.Combine(webOut, "components", "questions", "case.css")));
        var appJs = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        Assert.Contains("\"kind\":\"case-study\"", appJs);
        Assert.Contains("Anterior STEMI Case", appJs);

        // 3. Reload from SQLite and round-trip through .mbypkg
        var loaded = await repo.FindSessionAsync(created.SessionId);
        Assert.NotNull(loaded);
        var loadedComp = Assert.Single(loaded!.Session.Components);
        Assert.Equal(ComponentKind.CaseStudy, loadedComp.Kind);
        Assert.Equal(2, loadedComp.ArticleBlocks.Count);
        Assert.Single(loadedComp.Quiz!.Questions);

        var pkgPath = Path.Combine(_fx.TempRoot, "case_study.mbypkg");
        var expRes = await exportPkg.HandleAsync(new ExportPackageCommand(created.SessionId, pkgPath, "desktop"));
        Assert.True(expRes.IsSuccess, expRes.Error?.Description);

        var impDest = _fx.SubDir("case_pkg_imported");
        var impRes = await importPkg.HandleAsync(new ImportPackageCommand(pkgPath, impDest, PackageConflictPolicy.Copy));
        Assert.True(impRes.IsSuccess, impRes.Error?.Description);
        var importedSession = await repo.FindSessionAsync(impRes.Value.ImportedId);
        Assert.NotNull(importedSession);
        Assert.Equal(ComponentKind.CaseStudy, importedSession!.Session.Components[0].Kind);
        Assert.Equal(2, importedSession.Session.Components[0].ArticleBlocks.Count);
        Assert.Single(importedSession.Session.Components[0].Quiz!.Questions);

        // 4. SRS Review Deck automatically attaches parent Case Vignette when a Case question comes due
        var caseQuestionId = loadedComp.Quiz.Questions[0].Id;
        var pastTime = DateTimeOffset.UtcNow.AddDays(-2);
        var report = new SessionAnalysisReport(
            SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
            WorkspaceId: created.SessionId,
            Title: "Acute Coronary Syndrome",
            StartedAtUtc: pastTime.AddMinutes(-2).ToString("O"),
            CompletedAtUtc: pastTime.ToString("O"),
            TotalDurationMs: 18_000,
            Summary: new SessionAnalysisSummary(1, 1, 0, 0, 0.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            Slides:
            [
                new SlideAnalysisEntry(1, caseQuestionId, "mcq", 18_000, 1, CheckAttempts: 1, FirstTryCorrect: false, IsCorrect: false, ComponentId: loadedComp.Id, TopicTitle: "Anterior STEMI Case")
            ],
            WeakItemIds: [caseQuestionId],
            Subject: "Cardiology",
            Topic: "Ischemic Heart Disease");

        var recRes = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report, ReviewedAtUtcOverride: pastTime));
        Assert.True(recRes.IsSuccess, recRes.Error?.Description);

        var reviewOut = _fx.SubDir("case_review_deck_web");
        var reviewRes = await reviewDeck.BuildWebAppAsync(new BuildReviewDeckCommand(
            Limit: 10,
            WorkspaceId: created.SessionId,
            OutputDirectory: reviewOut,
            IncludeAllThemes: true));
        Assert.True(reviewRes.IsSuccess, reviewRes.Error?.Description);
        Assert.Equal(1, reviewRes.Value.IncludedCount);

        var reviewAppJs = await File.ReadAllTextAsync(Path.Combine(reviewOut, "app.js"));
        Assert.Contains("\"kind\":\"case-study\"", reviewAppJs);
        Assert.Contains("crushing substernal chest pain", reviewAppJs);
        Assert.Contains("Left anterior descending (LAD)", reviewAppJs);
        Assert.True(File.Exists(Path.Combine(reviewOut, "components", "questions", "case.js")));
    }
}
