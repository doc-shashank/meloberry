using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Analytics;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class QaRemediationRegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_unit_qa_remediation");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task SessionAuthoring_DefaultQuizId_AvoidsReservedPositionalSlug()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var created = (await create.HandleAsync(new CreateManagedSessionCommand(Title: "Slug Test", Subject: "General", Topic: "Slugs"))).Value;
        var addRes = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quick Check"), created.SessionId));
        Assert.True(addRes.IsSuccess, addRes.Error?.Description);
        Assert.Equal("quiz_1", addRes.Value.TargetComponentId);
        Assert.True(RefKeyValidator.ValidateAndNormalize(addRes.Value.TargetComponentId).IsSuccess);
    }

    [Fact]
    public async Task WebAppGenerator_EmitsRefKeyForAll12QuizQuestionTypes()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();
        var webGen = scope.ServiceProvider.GetRequiredService<IWebAppGenerator>();
        var wsDir = _fx.SubDir("all12_refkeys_ws");
        await TestAssets.WritePngAsync(Path.Combine(wsDir, "assets", "fig.png"));

        var json = """
            {
              "schemaVersion": "0.0",
              "title": "All 12 RefKeys",
              "components": [
                {
                  "id": "quiz_all12",
                  "kind": "quiz",
                  "title": "All 12",
                  "specs": [
                    { "id": "rk_mcq", "topic": "mcq", "data": { "text": "MCQ?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } },
                    { "id": "rk_fc", "topic": "flashcard", "data": { "front": { "text": "F" }, "back": { "text": "B" } } },
                    { "id": "rk_fb", "topic": "fill-blank", "data": { "text": "Answer is {{alpha}}." } },
                    { "id": "rk_ar", "topic": "assertion-reason", "data": { "assertion": "A", "reason": "R", "answer": "both-explain" } },
                    { "id": "rk_se", "topic": "spot-error", "data": { "text": "The [~~wrong~~ -> right] [term]." } },
                    { "id": "rk_diff", "topic": "diff", "data": { "mode": "fill", "headers": ["F", "A", "B"], "rows": [["R", "{{X}}", "{{Y}}"]] } },
                    { "id": "rk_mech", "topic": "mechanism", "data": { "steps": [{ "text": "S1" }, { "text": "S2" }] } },
                    { "id": "rk_rel", "topic": "relabel", "data": { "imagePath": "assets/fig.png", "boxes": [{ "label": "L1", "rect": [0.1, 0.1, 0.2, 0.2] }] } },
                    { "id": "rk_cls", "topic": "classify", "data": { "buckets": ["B1", "B2"], "items": [{ "text": "I1", "bucket": "B1" }, { "text": "I2", "bucket": "B2" }] } },
                    { "id": "rk_mat", "topic": "match", "data": { "pairs": [{ "left": "L1", "right": "R1" }, { "left": "L2", "right": "R2" }] } },
                    { "id": "rk_num", "topic": "numeric", "data": { "prompt": "Val?", "answer": 10, "tolerance": 1, "toleranceMode": "absolute" } }
                  ]
                },
                {
                  "id": "rk_case",
                  "kind": "caseStudy",
                  "title": "Case",
                  "specs": [
                    { "id": "rk_cs_stem", "topic": "text", "data": { "text": "Stem" } },
                    { "id": "rk_cs_q1", "topic": "mcq", "data": { "text": "Sub1?", "options": [{ "text": "Y", "isCorrect": true }, { "text": "N", "isCorrect": false }] } },
                    { "id": "rk_cs_q2", "topic": "numeric", "data": { "prompt": "Sub2?", "answer": 5, "tolerance": 1, "toleranceMode": "absolute" } }
                  ]
                }
              ]
            }
            """;

        var loadRes = await loader.LoadJsonAsync(json, wsDir);
        Assert.True(loadRes.IsSuccess, string.Join("; ", loadRes.Issues.Select(i => i.Message)));

        // Build session via apply handler + webgen
        var apply = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Workspaces.WorkspaceApplyHandler>();
        var applied = await apply.HandleAsync(new Meloberry.Application.Workspaces.ApplyWorkspaceSpecCommand(
            JsonFilePath: null, InlineJson: json, WorkingDirectory: wsDir, AssetBaseDirectoryOverride: wsDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var outDir = _fx.SubDir("all12_web");
        var genRes = await webGen.GenerateForSessionAsync(
            applied.Value.InMemorySession!,
            applied.Value.StorageDirectory,
            new Dictionary<string, Meloberry.Domain.Layouts.LayoutProfile>(),
            outDir);
        Assert.True(genRes.IsSuccess, genRes.Error?.Description);

        var appJs = await File.ReadAllTextAsync(Path.Combine(outDir, "app.js"));
        foreach (var expectedRef in new[]
        {
            "rk_mcq", "rk_fc", "rk_fb", "rk_ar", "rk_se", "rk_diff",
            "rk_mech", "rk_rel", "rk_cls", "rk_mat", "rk_num", "rk_case"
        })
        {
            Assert.Contains($"\"refKey\":\"{expectedRef}\"", appJs, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PdfDocument_SeparatesTableAndFigureNamespaces_And_AcceptsQualifiedSelectors()
    {
        var page = PdfPageInfo.Create(1, 612, 792).Value;
        var doc = PdfDocument.Create("Doc_ns1", "Ch 3", "a.pdf", "a.pdf", "sha", _fx.WorkDir, "m", 0.5, DateTimeOffset.UtcNow, [page]).Value;

        Assert.True(doc.AddFigure("Fig_1", 1, FigureCategory.Figure, new BoundingBox(50, 50, 200, 150), 0.9, "Figure 3.1: Cells", "Figure 3.1", DetectionSource.OnnxModel).IsSuccess);
        Assert.True(doc.AddFigure("Fig_2", 1, FigureCategory.Table, new BoundingBox(50, 250, 200, 150), 0.9, "Table 3.1: Mediators", "Table 3.1", DetectionSource.OnnxModel).IsSuccess);

        var (figMatches, _) = doc.FindFiguresByNumber("Figure 3.1");
        Assert.Single(figMatches);
        Assert.Equal("Fig_1", figMatches[0].Id);

        var (tblMatches, _) = doc.FindFiguresByNumber("Table 3.1");
        Assert.Single(tblMatches);
        Assert.Equal("Fig_2", tblMatches[0].Id);

        // FigureSequenceAnalyzer must not report a duplicate-number false positive across Figure vs Table
        var anomalies = FigureSequenceAnalyzer.Analyze(doc);
        Assert.DoesNotContain(anomalies.Anomalies, a => a.Code == "Anomaly.DuplicateNumber");

        // FigureQueryParser accepts both #f1 and Doc_ns1#f1
        var bare = FigureQueryParser.ParseSelector("#f1");
        Assert.True(bare.IsSuccess);
        Assert.Equal(FigureSelectorKind.FigureIndex, bare.Value.Kind);
        Assert.Equal(1, bare.Value.IndexOrPage);

        var qual = FigureQueryParser.ParseSelector("Doc_ns1#f2");
        Assert.True(qual.IsSuccess);
        Assert.Equal(FigureSelectorKind.FigureIndex, qual.Value.Kind);
        Assert.Equal(2, qual.Value.IndexOrPage);
    }

    [Fact]
    public void PdfTextAndTableExtractors_HandleSubscriptsLigaturesDropCapsAndSingleColumnTables()
    {
        // 1. Pre-merge subscript & ligature folding: H2O2 and PGI2
        var spans = new List<ParsedTextSpan>
        {
            new(72, 100, 24, 10.0, "H O", Height: 10.0),
            new(80, 104, 4, 7.0, "2", Height: 7.0),
            new(96, 104, 4, 7.0, "2", Height: 7.0),
            new(130, 100, 22, 10.0, "PGI", Height: 10.0),
            new(152, 104, 4, 7.0, "2", Height: 7.0),
            new(160, 100, 70, 10.0, "(prostacyclin)", Height: 10.0),
        };
        var folded = PdfTextStructureExtractor.FoldScriptAndLigatureSpansBeforeMerge(spans, pageW: 612);
        var joined = string.Join(" ", folded.Select(s => s.Text));
        Assert.Contains("H2O2", joined);
        Assert.Contains("PGI2", joined);
        Assert.Contains("(prostacyclin)", joined);

        // 2. Single-column table on a 2-column page must not swallow right-column prose
        var pageInfo = PdfPageInfo.Create(1, 612, 792).Value;
        var tableSpans = new List<ParsedTextSpan>
        {
            new(50, 110, 60, 10, "Mediator", IsBold: true, Height: 10),
            new(140, 110, 80, 10, "Action", IsBold: true, Height: 10),
            new(50, 130, 60, 9.5, "Histamine", Height: 9.5),
            new(140, 130, 90, 9.5, "Vasodilation", Height: 9.5),
            // Adjacent right-column prose inside an over-wide bounding box
            new(340, 115, 210, 10, "Serous Inflammation is marked by", Height: 10),
            new(340, 130, 210, 10, "transudation of cell-poor fluid.", Height: 10)
        };
        var rules = new List<ParsedVectorShape>
        {
            new(IsRectangle: false, new BoundingBox(48, 105, 240, 1.5), SegmentCount: 1),
            new(IsRectangle: false, new BoundingBox(48, 123, 240, 1.5), SegmentCount: 1),
            new(IsRectangle: false, new BoundingBox(48, 145, 240, 1.5), SegmentCount: 1)
        };
        var scene = new ParsedPageScene(pageInfo, [], rules, tableSpans);
        var overWideRegion = new BoundingBox(45, 100, 520, 60);

        var table = PdfTableStructureExtractor.ReconstructFromScene(scene, overWideRegion, "Fig_t1", "Table 3.8", "3.8");
        var md = table.ToMarkdown();
        Assert.Contains("Histamine", md);
        Assert.Contains("Vasodilation", md);
        Assert.DoesNotContain("Serous Inflammation", md);
        Assert.DoesNotContain("cell-poor fluid", md);
    }

    [Fact]
    public void MeloberryStorageOptions_TempEnvVar_PreservesPermanentOnnxBaseDirectory()
    {
        var prevFull = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        var prevTemp = Environment.GetEnvironmentVariable("MBY_APP_DATA_TEMP");
        try
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", null);
            var tempDir = _fx.SubDir("temp_appdata_iso");
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", tempDir);

            var storage = new MeloberryStorageOptions();
            Assert.Equal(Path.GetFullPath(tempDir), storage.AppDataDirectory);
            var expectedOnnx = Path.Combine(MeloberryStorageOptions.CanonicalDefaultAppDataDirectory, "onnx");
            Assert.Equal(expectedOnnx, storage.OnnxBaseDirectory);

            var pdfOpts = new PdfInfrastructureOptions
            {
                AppDataDirectory = storage.AppDataDirectory,
                OnnxBaseDirectory = storage.OnnxBaseDirectory
            };
            Assert.StartsWith(expectedOnnx, pdfOpts.OnnxRuntimeBaseDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(expectedOnnx, pdfOpts.OnnxModelsDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(Path.GetFullPath(tempDir), pdfOpts.PdfCacheDirectory, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", prevFull);
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", prevTemp);
        }
    }

    [Fact]
    public void AnalysisReportStore_RejectsMalformedSubItemResultsMissingSubItemId()
    {
        var store = new AnalysisReportStore(new WorkingDirectoryProvider());
        var badJson = """
            {
              "schemaVersion": "1.0",
              "workspaceId": "Session_1",
              "sessionMode": "standard",
              "summary": { "totalQuestions": 1, "correctCount": 0, "incorrectCount": 1, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 } },
              "slides": [
                {
                  "slideIndex": 1,
                  "slideId": "q_1",
                  "kind": "relabel",
                  "timeSpentMs": 1000,
                  "attempts": 1,
                  "subItemResults": [
                    { "index": 0, "kind": "relabel", "passed": false }
                  ]
                }
              ]
            }
            """;

        var res = store.ParseAndValidateReport(badJson);
        Assert.False(res.IsSuccess);
        Assert.Equal("Analytics.InvalidReport", res.Error!.Code);
        Assert.Contains("subItemId", res.Error.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FoldScriptAndLigatureSpansBeforeMerge_AppendsTrailingOverlappingLigatureGlyph()
    {
        var spans = new List<ParsedTextSpan>
        {
            new(330.33, 577.11, 104.55, 9.0, "express integrins in a low-af", Height: 8.72),
            new(428.08, 577.11, 6.80, 9.0, "f", Height: 6.42)
        };

        var folded = PdfTextStructureExtractor.FoldScriptAndLigatureSpansBeforeMerge(spans, 612.0);
        Assert.Single(folded);
        Assert.Equal("express integrins in a low-aff", folded[0].Text);
    }
}
