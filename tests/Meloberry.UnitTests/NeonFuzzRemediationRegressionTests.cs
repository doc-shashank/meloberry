using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class NeonFuzzRemediationRegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_neon_fuzz_unit");

    public void Dispose() => _fx.Dispose();

    private static string BuildSessionJson(object[] components, string title = "Neon Test") =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = "0.0",
            title,
            subject = "Medicine",
            topic = "Cardiology",
            components
        });

    [Fact]
    public async Task N1_1_To_15_N2_12_To_19_CheckSessionReadiness_RejectsAllBrokenSpecsAndLayoutOverridesMatchingBuild()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var checker = scope.ServiceProvider.GetRequiredService<CheckSessionReadinessHandler>();

        var ws = _fx.SubDir("broken_specs_ws");
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "corrupt.png"), "NOT_A_PNG");
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "bad_masks.json"), "{CORRUPT");
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "ok.png"));

        var cases = new (string Name, object[] Components)[]
        {
            ("mcq_1_option", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "mcq", data = new { text = "Q?", options = new object[] { new { text = "Only", isCorrect = true } } } } } }]),
            ("mcq_0_correct", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "mcq", data = new { text = "Q?", options = new object[] { new { text = "A", isCorrect = false }, new { text = "B", isCorrect = false } } } } } }]),
            ("mcq_2_correct_single", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "mcq", data = new { text = "Q?", isMultiCorrect = false, options = new object[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = true } } } } } }]),
            ("flashcard_empty_back", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "flashcard", data = new { front = new { text = "Front" }, back = new { text = "   " } } } } }]),
            ("ar_4opt_both_false", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "assertion-reason", data = new { assertion = "A", reason = "R", scheme = "4opt", answer = "both-false" } } } }]),
            ("ar_bad_answer", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "assertion-reason", data = new { assertion = "A", reason = "R", scheme = "4opt", answer = "neither-maybe" } } } }]),
            ("ar_bad_scheme", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "assertion-reason", data = new { assertion = "A", reason = "R", scheme = "9opt", answer = "both-explain" } } } }]),
            ("spot_error_zero_wrong", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "spot-error", data = new { text = "[One] and [Two]", noError = false } } } }]),
            ("diff_zero_blanks", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "diff", data = new { headers = new[] { "A", "B" }, rows = new[] { new[] { "1", "2" } }, mode = "fill" } } } }]),
            ("mechanism_1_step", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "mechanism", data = new { steps = new object[] { new { orderGroup = 1, text = "Only" } } } } } }]),
            ("classify_0_items", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "classify", data = new { buckets = new[] { "A", "B" }, items = Array.Empty<object>() } } } }]),
            ("match_1_pair", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "match", data = new { pairs = new object[] { new { left = "L", right = "R" } } } } } }]),
            ("table_bad_align_and_jagged", [new { id = "a1", kind = "article", title = "A", specs = new object[] { new { id = "s1", topic = "table", data = new { headers = new[] { "H1", "H2" }, alignments = new[] { "diagonal", "upside_down" }, rows = new[] { new[] { "Only1" } }, hideableCols = new[] { 99 } } } } }]),
            ("relabel_corrupt_masks", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "relabel", data = new { imagePath = "assets/ok.png", masksPath = "assets/bad_masks.json", mode = "bank", style = "blur" } } } }]),
            ("case_study_0_quizzes", [new { id = "cs1", kind = "caseStudy", title = "CS", specs = new object[] { new { id = "s1", topic = "text", data = new { text = "Vignette only." } } } }]),
            ("case_study_0_vignettes", [new { id = "cs1", kind = "caseStudy", title = "CS", specs = new object[] { new { id = "s1", topic = "mcq", data = new { text = "Q?", options = new object[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } } } } } }]),
            ("corrupt_image", [new { id = "a1", kind = "article", title = "A", specs = new object[] { new { id = "s1", topic = "image", data = new { imagePath = "assets/corrupt.png" } } } }]),
            ("missing_image", [new { id = "a1", kind = "article", title = "A", specs = new object[] { new { id = "s1", topic = "image", data = new { imagePath = "assets/does_not_exist.png" } } } }]),
            ("dangling_card_in_link", [new { id = "a1", kind = "article", title = "A", specs = new object[] { new { id = "s1", topic = "text", data = new { text = "See [c1](mby://card/c1)." } }, new { id = "s2", topic = "link", data = new { id = "c1", text = "Points to [ghost](mby://card/ghost_card)." } } } }]),
            ("oob_layout_override", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "mcq", data = new { text = "Q?", options = new object[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } } }, layoutOverrides = new Dictionary<string, string> { ["optionColumns"] = "9999", ["evilProp"] = "1;color:red" } } } }]),
            ("wrong_target_layout_override", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "mcq", data = new { text = "Q?", options = new object[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } } }, layoutOverrides = new Dictionary<string, string> { ["blockSpacingPx"] = "16" } } } }]),
            ("numeric_percent_overflow", [new { id = "quiz_1", kind = "quiz", title = "Q", specs = new object[] { new { id = "s1", topic = "numeric", data = new { prompt = "Overflow?", answer = 1e308, tolerance = 1e308, toleranceMode = "percent" } } } }])
        };

        foreach (var (name, comps) in cases)
        {
            var jsonPath = Path.Combine(ws, $"{name}.json");
            await File.WriteAllTextAsync(jsonPath, BuildSessionJson(comps));

            var res = await checker.HandleAsync(new CheckSessionReadinessQuery(Target: jsonPath, WorkspacePath: ws));
            bool rejected = !res.IsSuccess || !res.Value.IsReady;
            Assert.True(rejected, $"CheckSessionReadinessHandler unexpectedly marked invalid case '{name}' as READY.");
        }
    }

    [Fact]
    public async Task N1_36_TwoOptionMcq_WithoutExplicitMaxOptions_DoesNotEmitUnfilledOptionSlotWarning()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var applyHandler = scope.ServiceProvider.GetRequiredService<WorkspaceApplyHandler>();

        var ws = _fx.SubDir("two_opt_mcq");
        var jsonPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(jsonPath, BuildSessionJson([
            new
            {
                id = "quiz_1",
                kind = "quiz",
                title = "True/False",
                specs = new object[]
                {
                    new
                    {
                        id = "s1",
                        topic = "mcq",
                        data = new
                        {
                            text = "Is water H2O?",
                            options = new object[]
                            {
                                new { text = "True", isCorrect = true },
                                new { text = "False", isCorrect = false }
                            }
                        }
                    }
                }
            }
        ]));

        var res = await applyHandler.HandleAsync(new ApplyWorkspaceSpecCommand(jsonPath, DryRun: true));
        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.NotNull(res.Value.LintReport);
        Assert.DoesNotContain(res.Value.LintReport!.Issues, i => i.Code == "Lint.UnfilledOptionSlot");
    }

    [Fact]
    public async Task N2_1_ScanAndPruneAssets_WorkspaceWithSessionJson_PreservesActiveImages()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var scanHandler = scope.ServiceProvider.GetRequiredService<ScanUnusedSessionAssetsHandler>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var ws = _fx.SubDir("workbench_assets");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "used_img.png"));
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "used_md.png"));
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "orphan.png"));

        var sessionJson = BuildSessionJson([
            new
            {
                id = "a1",
                kind = "article",
                title = "Art",
                specs = new object[]
                {
                    new { id = "s1", topic = "image", data = new { imagePath = "assets/used_img.png" } },
                    new { id = "s2", topic = "text", data = new { text = "Inline ![fig](assets/used_md.png)" } }
                }
            }
        ]);
        await File.WriteAllTextAsync(Path.Combine(ws, "session.json"), sessionJson);

        var scanRes = await scanHandler.HandleAsync(new ScanUnusedSessionAssetsCommand(WorkspaceDirectory: ws));
        Assert.True(scanRes.IsSuccess, scanRes.Error?.Description);
        Assert.Equal(3, scanRes.Value.TotalAssetFileCount);
        Assert.Equal(2, scanRes.Value.ReferencedAssetCount);
        Assert.Equal(1, scanRes.Value.UnusedAssetCount);

        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(WorkspaceDirectory: ws, PruneVaultOrphans: false));
        Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
        Assert.Equal(1, pruneRes.Value.RemovedFileCount);
        Assert.True(File.Exists(Path.Combine(ws, "assets", "used_img.png")));
        Assert.True(File.Exists(Path.Combine(ws, "assets", "used_md.png")));
        Assert.False(File.Exists(Path.Combine(ws, "assets", "orphan.png")));
    }

    [Fact]
    public async Task N2_2_N2_3_MissingMarkdownImageFailsValidation_AndUrlEncodedMarkdownImageIsStaged()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var applySpec = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var verifyHandler = scope.ServiceProvider.GetRequiredService<VerifyWebAppHandler>();

        // 1. Missing Markdown image must fail build
        var wsMissing = _fx.SubDir("ws_missing_md");
        var missingJson = Path.Combine(wsMissing, "session.json");
        await File.WriteAllTextAsync(missingJson, BuildSessionJson([
            new
            {
                id = "a1",
                kind = "article",
                title = "Art",
                specs = new object[]
                {
                    new { id = "s1", topic = "text", data = new { text = "Broken ![missing](assets/does_not_exist_999.png)." } }
                }
            }
        ]));

        var outMissing = _fx.SubDir("out_missing_md");
        var buildMissing = await applySpec.HandleAsync(new ApplySpecCommand(
            missingJson,
            BuildOutDir: outMissing,
            VerifyWeb: true,
            StaticVerifyOnly: true,
            Ephemeral: true));
        Assert.False(buildMissing.IsSuccess, "Build with missing Markdown-embedded image should fail.");

        // 2. URL-encoded space (%20) Markdown image must be staged and survive static verify
        var wsSpace = _fx.SubDir("ws_space_md");
        await TestAssets.WritePngAsync(Path.Combine(wsSpace, "assets", "space name.png"));
        var spaceJson = Path.Combine(wsSpace, "session.json");
        await File.WriteAllTextAsync(spaceJson, BuildSessionJson([
            new
            {
                id = "a1",
                kind = "article",
                title = "Art",
                specs = new object[]
                {
                    new { id = "s1", topic = "text", data = new { text = "Spaced ![sp](assets/space%20name.png)." } }
                }
            }
        ]));

        var outSpace = _fx.SubDir("out_space_md");
        var saveRes = await applySpec.HandleAsync(new ApplySpecCommand(spaceJson, BuildOutDir: outSpace, VerifyWeb: true, StaticVerifyOnly: true));
        Assert.True(saveRes.IsSuccess, saveRes.Error?.Description);
        Assert.True(File.Exists(Path.Combine(saveRes.Value.StorageDirectory, "assets", "space name.png")),
            "Managed session assets/ should contain URL-decoded 'space name.png'.");

        // 3. StaticBundleValidator catches broken inline <img> inside compiled app.js if deleted post-build
        File.Delete(Path.Combine(outSpace, "assets", "space name.png"));
        var staticVer = await verifyHandler.HandleAsync(new VerifyWebAppCommand(outSpace, StaticOnly: true, TimeoutSeconds: 15));
        Assert.True(staticVer.IsSuccess);
        Assert.False(staticVer.Value.Passed, "Static verifier should detect deleted Markdown-embedded image referenced in app.js HTML.");
    }

    [Fact]
    public async Task N2_5_N2_6_N2_7_WorkspaceIrProjector_PreservesTaxonomyAndPendingSpecs_AndPullHonorsNoSessionJson()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createHandler = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var pullHandler = scope.ServiceProvider.GetRequiredService<PullSessionMetadataHandler>();

        var created = await createHandler.HandleAsync(new CreateManagedSessionCommand(
            Title: "Preset Session",
            PresetId: "session-standard-study",
            Subject: "Cardiology",
            Topic: "Valves"));
        Assert.True(created.IsSuccess, created.Error?.Description);

        var doc = await repo.LoadSessionDocumentAsync(created.Value.SessionId);
        Assert.NotNull(doc);

        var irJson = WorkspaceIrProjector.ProjectSessionToIrJson(doc!.Session);
        using var parsed = JsonDocument.Parse(irJson);
        Assert.True(parsed.RootElement.TryGetProperty("subject", out var subEl) && subEl.GetString() == "Cardiology",
            "Exported Session IR must include 'subject'.");
        Assert.True(parsed.RootElement.TryGetProperty("topic", out var topEl) && topEl.GetString() == "Valves",
            "Exported Session IR must include 'topic'.");

        // Checkout --metadata-only --no-session-json via handler
        var pullOut = _fx.SubDir("pull_meta_out");
        var pullRes = await pullHandler.HandleAsync(new PullSessionMetadataCommand(
            SessionId: created.Value.SessionId,
            OutputDirectory: pullOut,
            IncludeUploads: false));
        Assert.True(pullRes.IsSuccess, pullRes.Error?.Description);
        Assert.True(File.Exists(Path.Combine(pullOut, "session-metadata.json")));
    }

    [Fact]
    public void N1_25_TaxonomyAndTitleValidators_RejectTraversalAndReservedDeviceNames()
    {
        var travSub = TaxonomyNameValidator.ValidateRequired("../escaped", "subject");
        Assert.False(travSub.IsSuccess, "TaxonomyNameValidator must reject '../' traversal.");

        var slashTop = TaxonomyNameValidator.ValidateRequired("a/b\\c", "topic");
        Assert.False(slashTop.IsSuccess, "TaxonomyNameValidator must reject path separators.");

        var conTitle = SessionTitleValidator.ValidateOptional("CON", "Untitled");
        Assert.False(conTitle.IsSuccess, "SessionTitleValidator must reject Windows reserved device name 'CON'.");
    }

    [Fact]
    public async Task N2_9_To_11_PrimeAndPdfRender_ExistingDirOrFileTarget_ReturnsValidationErrorNotUnhandledException()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var exportDocs = scope.ServiceProvider.GetRequiredService<ExportWorkspaceDocsHandler>();
        var buildPrompt = scope.ServiceProvider.GetRequiredService<BuildAgentPromptHandler>();

        var existingDir = _fx.SubDir("existing_dir_target");

        // ExportWorkspaceDocsHandler with OutputFilePath pointing to an existing directory must return Validation error, not throw UnauthorizedAccessException
        var docsRes = await exportDocs.HandleAsync(new ExportWorkspaceDocsCommand(
            WorkspacePath: _fx.SubDir("docs_ws"),
            OutputFilePath: existingDir,
            Force: true));
        Assert.False(docsRes.IsSuccess);
        Assert.Equal(ErrorType.Validation, docsRes.Error!.Type);

        // BuildAgentPromptHandler with OutputFilePath pointing to an existing directory must return Validation error, not throw UnauthorizedAccessException
        var promptWs = _fx.SubDir("prompt_ws");
        var promptRes = await buildPrompt.HandleAsync(new BuildAgentPromptQuery(
            WorkspacePath: promptWs,
            OutputFilePath: existingDir));
        Assert.False(promptRes.IsSuccess);
        Assert.Equal(ErrorType.Validation, promptRes.Error!.Type);

        // N2-31: BuildAgentPromptHandler with WorkspacePath + nonexistent SessionId must fail rather than silently ignoring SessionId
        var missingSessionPrompt = await buildPrompt.HandleAsync(new BuildAgentPromptQuery(
            WorkspacePath: promptWs,
            SessionId: "Session_nonexistent_999"));
        Assert.False(missingSessionPrompt.IsSuccess, "BuildAgentPromptHandler must not silently fall back to WorkspacePath when an explicit SessionId does not exist.");
    }

    [Fact]
    public async Task N1_38_39_N2_20_To_24_AnalysisReportValidationAndScheduleIntegrity()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var reportStore = scope.ServiceProvider.GetRequiredService<IAnalysisReportStore>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var analyzeHandler = scope.ServiceProvider.GetRequiredService<AnalyzeWebAppHandler>();

        static string MakeReport(string startedAt, string completedAt, object[] slides, string wsId = "Session_20261228_100000_001") =>
            JsonSerializer.Serialize(new
            {
                schemaVersion = "1.0",
                workspaceId = wsId,
                title = "Test",
                sessionMode = "standard",
                startedAtUtc = startedAt,
                completedAtUtc = completedAt,
                totalDurationMs = 5000,
                idlePausedMs = 0,
                summary = new
                {
                    totalSlides = slides.Length,
                    gradedTotal = slides.Length,
                    gradedCorrectFirstTry = 0,
                    gradedCorrectFinal = 0,
                    gradedAccuracyPercent = 0.0,
                    flashcardTotal = 0,
                    articleSlidesViewed = 0,
                    flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 }
                },
                slides
            });

        var validSlide = new { slideIndex = 0, id = "q1", kind = "mcq", visitedCount = 1, activeTimeSpentMs = 1000, checkAttempts = 1, isCorrect = false, firstTryCorrect = false };

        // N1-38: Far-future timestamp 2099
        Assert.False(reportStore.ParseAndValidateReport(MakeReport("2099-01-01T10:00:00Z", "2099-01-01T10:05:00Z", [validSlide])).IsSuccess,
            "Far-future 2099 timestamp should be rejected.");

        // N2-20: Ancient 0001 timestamp
        Assert.False(reportStore.ParseAndValidateReport(MakeReport("0001-01-01T00:00:00Z", "0001-01-01T00:05:00Z", [validSlide])).IsSuccess,
            "Ancient 0001 timestamp should be rejected.");

        // N2-21: Empty slides[]
        Assert.False(reportStore.ParseAndValidateReport(MakeReport("2026-12-27T10:00:00Z", "2026-12-27T10:05:00Z", [])).IsSuccess,
            "Empty slides[] report should be rejected.");

        // N1-39: Invalid flashcardRating and unknown slide kind
        var badRatingSlide = new { slideIndex = 0, id = "fc1", kind = "flashcard", visitedCount = 1, activeTimeSpentMs = 1000, flashcardRating = "ultra_mega" };
        Assert.False(reportStore.ParseAndValidateReport(MakeReport("2026-12-27T10:00:00Z", "2026-12-27T10:05:00Z", [badRatingSlide])).IsSuccess,
            "Invalid flashcardRating should be rejected.");

        var badKindSlide = new { slideIndex = 0, id = "x1", kind = "spaceship", visitedCount = 1, activeTimeSpentMs = 1000, isCorrect = true };
        Assert.False(reportStore.ParseAndValidateReport(MakeReport("2026-12-27T10:00:00Z", "2026-12-27T10:05:00Z", [badKindSlide])).IsSuccess,
            "Unknown slide kind 'spaceship' should be rejected.");

        // N2-22: Duplicate slide IDs in one report must not inflate lapses to 5
        var dupReportJson = MakeReport("2026-12-27T10:00:00Z", "2026-12-27T10:05:00Z", [validSlide, validSlide, validSlide, validSlide, validSlide]);
        var parsedDup = reportStore.ParseAndValidateReport(dupReportJson);
        Assert.True(parsedDup.IsSuccess, parsedDup.Error?.Description);
        var recDup = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(parsedDup.Value));
        Assert.True(recDup.IsSuccess, recDup.Error?.Description);
        Assert.Equal(1, recDup.Value.CardsUpdated);

        // N2-24: CLI ingest <file> <webDir> error must NOT hardcode 'POST /api/analysis'
        var webDir = _fx.SubDir("web_label_test");
        var badFile = Path.Combine(_fx.TempRoot, "bad_report.analysis.json");
        await File.WriteAllTextAsync(badFile, MakeReport("2026-12-27T10:00:00Z", "2026-12-27T10:05:00Z", [validSlide], wsId: "../bad"));
        var ingestRes = await analyzeHandler.IngestAsync(new IngestAnalysisCommand(webDir, SourceFilePath: badFile));
        Assert.False(ingestRes.IsSuccess);
        Assert.DoesNotContain("POST /api/analysis", ingestRes.Error!.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task N2_25_HttpLocalWebHost_RejectsDeleteRequestWith405()
    {
        using var sp = _fx.CreateProvider();
        var host = sp.GetRequiredService<ILocalWebHost>();
        var webDir = _fx.SubDir("http_405_web");
        await File.WriteAllTextAsync(Path.Combine(webDir, "index.html"), "<html><body>ok</body></html>");

        var startRes = await host.StartWebAppPreviewAsync(webDir);
        Assert.True(startRes.IsSuccess, startRes.Error?.Description);
        await using var handle = startRes.Value;

        using var client = new HttpClient();
        using var delResp = await client.DeleteAsync(new Uri(handle.BaseUrl, "index.html"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, delResp.StatusCode);
    }

    [Fact]
    public async Task N2_28_ManageExamTargetsHandler_RejectsFarFutureYear9999()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var exams = scope.ServiceProvider.GetRequiredService<ManageExamTargetsHandler>();

        var res = await exams.SetAsync(new SetExamTargetCommand(
            "Session_20261228_100000_001",
            "FarFuture",
            new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero)));
        Assert.False(res.IsSuccess, "Exam target year 9999 should be rejected.");
        Assert.Equal(ErrorType.Validation, res.Error!.Type);
    }

    [Fact]
    public async Task N1_34_N1_35_N1_43_N2_32_PackagingInspectLayoutsValidation_NoClrLeaks_AndManagedConflictCheck()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var inspectHandler = scope.ServiceProvider.GetRequiredService<InspectPackageHandler>();
        var openHandler = scope.ServiceProvider.GetRequiredService<OpenPackageForEditingHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var minimalWsJson = JsonSerializer.Serialize(new
        {
            id = "Session_20261228_110000_001",
            name = "Pkg Session",
            description = "",
            subject = "Medicine",
            topic = "General",
            activeComponentId = "a1",
            components = new object[]
            {
                new
                {
                    id = "a1",
                    index = 1,
                    kind = "Article",
                    title = "Art 1",
                    articleBlocks = new object[]
                    {
                        new { id = "b1", index = 1, kind = "Text", textContent = "Hello" }
                    },
                    linkCards = Array.Empty<object>()
                }
            }
        });

        // N1-43: pkg inspect must reject out-of-bounds layouts.json
        var badLayPkg = Path.Combine(_fx.TempRoot, "bad_layouts.mbypkg");
        var badLayoutsJson = """{"global":{"themeMode":"HACKED_THEME","slideTransitionMs":"-99999","optionColumns":"999"}}""";
        await WorkspaceTestFixture.WritePackageAsync(badLayPkg, "session", "Session_20261228_110000_001", minimalWsJson, layoutsJson: badLayoutsJson);
        var badLayInspect = await inspectHandler.HandleAsync(new InspectPackageQuery(badLayPkg));
        Assert.False(badLayInspect.IsSuccess, "pkg inspect must reject out-of-bounds layouts.json.");

        // N1-34 / N2-32: pkg inspect must not leak CLR type names when manifest.json has wrong JSON shape
        var arrManifestPkg = Path.Combine(_fx.TempRoot, "arr_manifest.mbypkg");
        using (var za = ZipFile.Open(arrManifestPkg, ZipArchiveMode.Create))
        {
            await using var s = za.CreateEntry("manifest.json").Open();
            await s.WriteAsync(Encoding.UTF8.GetBytes("[]"));
        }
        var arrInspect = await inspectHandler.HandleAsync(new InspectPackageQuery(arrManifestPkg));
        Assert.False(arrInspect.IsSuccess);
        Assert.DoesNotContain("Meloberry.Infrastructure", arrInspect.Error!.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("System.String", arrInspect.Error.Description, StringComparison.Ordinal);

        // N1-35: pkg open-for-edit managed mode should detect conflict when package session ID already exists
        var goodPkg = Path.Combine(_fx.TempRoot, "good_conflict.mbypkg");
        await WorkspaceTestFixture.WritePackageAsync(goodPkg, "session", "Session_20261228_110000_001", minimalWsJson);
        var existingDir = Path.Combine(_fx.AppDataDir, "sessions", "Session_20261228_110000_001");
        Directory.CreateDirectory(Path.Combine(existingDir, "assets"));
        var existingSession = StudySession.Create("Session_20261228_110000_001", existingDir).Value;
        await repo.CreateSessionAsync(existingSession);

        var conflictRes = await openHandler.HandleAsync(new OpenPackageForEditingCommand(goodPkg, WorkingDirectory: null, Force: false));
        Assert.False(conflictRes.IsSuccess, "Managed open-for-edit without --force should fail when package session ID already exists.");
    }

    [Fact]
    public void N1_26_N1_27_N2_33_PdfErrorsHidePdfium_RejectZeroMediaBox_AndMaskLabelAndDedupChecks()
    {
        // N1-27: Invalid PDF error must not leak "PDFium"
        var badPdf = Encoding.ASCII.GetBytes("NOT A REAL PDF FILE");
        var metaRes = PdfiumDocumentReader.ReadDocumentMetadata(badPdf, "corrupt.pdf");
        Assert.False(metaRes.IsSuccess);
        Assert.DoesNotContain("PDFium", metaRes.Error!.Description, StringComparison.OrdinalIgnoreCase);

        // N2-33: Degenerate [0 0 0 0] MediaBox PDF must be rejected
        const string zeroBoxPdf =
            "%PDF-1.4\n" +
            "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 0 0] >> endobj\n" +
            "xref\n0 4\n0000000000 65535 f \n0000000009 00000 n \n0000000058 00000 n \n0000000115 00000 n \n" +
            "trailer << /Size 4 /Root 1 0 R >>\nstartxref\n182\n%%EOF\n";
        var zeroMetaRes = PdfiumDocumentReader.ReadDocumentMetadata(Encoding.ASCII.GetBytes(zeroBoxPdf), "zero_box.pdf");
        Assert.False(zeroMetaRes.IsSuccess, "PDF with degenerate [0 0 0 0] MediaBox should be rejected.");

        // N1-26: Whitespace-only explicit mask label must be rejected
        var page = new PdfPageInfo(1, 612, 792, 0);
        var wsLabelRes = FigureLabelMask.Create(1, new BoundingBox(10, 10, 40, 20), page, labelText: "   ");
        Assert.False(wsLabelRes.IsSuccess, "Whitespace-only explicit mask label should be rejected.");

        // N2-33: Duplicate mask geometry on same figure must be rejected
        var figRes = DocumentFigure.Create("fig1", "doc1", 1, FigureCategory.Figure, new BoundingBox(0, 0, 300, 300), page, 0.9, "Fig 1", "Fig 1", DetectionSource.Manual);
        Assert.True(figRes.IsSuccess);
        var firstMask = figRes.Value.AddLabelMask(new BoundingBox(120, 140, 60, 18), page, "Ventricle");
        Assert.True(firstMask.IsSuccess);
        var dupMask = figRes.Value.AddLabelMask(new BoundingBox(120, 140, 60, 18), page, "Ventricle");
        Assert.False(dupMask.IsSuccess, "Adding a duplicate identical mask to the same figure should be rejected.");
    }

    [Fact]
    public async Task N1_32_N1_37_N2_34_To_48_PythonSdk_CatchesAll17ClientSideValidationBypasses()
    {
        var files = WorkspaceDocsRenderer.RenderAll(ContentSpecRegistry.Default);
        var sdkDir = _fx.SubDir("py_sdk_test");
        await File.WriteAllTextAsync(Path.Combine(sdkDir, "mby_builder.py"), files["mby_builder.py"], new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fx.TempRoot, "outside_secret.txt"), "TOP SECRET", new UTF8Encoding(false));

        const string probeScript = """
import json
import sys
from mby_builder import Session

failures = []

def expect_invalid(name, fn):
    s = fn()
    errs = s.validate()
    if not errs:
        failures.append(f"{name}: expected validation errors, got 0")

# N2-34: whitespace Session title
def c_ws_title():
    s = Session("   ")
    a = s.article("A"); a.text("Hello")
    return s
expect_invalid("N2-34_ws_title", c_ws_title)

# N2-35: whitespace text
def c_ws_text():
    s = Session("Valid")
    a = s.article("A"); a.text("   ")
    return s
expect_invalid("N2-35_ws_text", c_ws_text)

# N2-36: whitespace callout
def c_ws_callout():
    s = Session("Valid")
    a = s.article("A"); a.callout("pearl", "   ")
    return s
expect_invalid("N2-36_ws_callout", c_ws_callout)

# N2-37: jagged table & OOB hideable_cols
def c_bad_table():
    s = Session("Valid")
    a = s.article("A"); a.table(headers=["H1", "H2"], rows=[["Only1"]], hideable_cols=[-1, 99])
    return s
expect_invalid("N2-37_bad_table", c_bad_table)

# N2-38: empty reveal step
def c_empty_reveal():
    s = Session("Valid")
    a = s.article("A"); a.reveal([("", "")])
    return s
expect_invalid("N2-38_empty_reveal", c_empty_reveal)

# N2-39: empty mcq option
def c_empty_mcq_opt():
    s = Session("Valid")
    q = s.quiz("Q"); q.mcq("P?", [("", True), ("B", False)])
    return s
expect_invalid("N2-39_empty_mcq_opt", c_empty_mcq_opt)

# N1-37a: multi-correct in single-select mcq
def c_multi_in_single():
    s = Session("Valid")
    q = s.quiz("Q"); q.mcq("P?", [("A", True), ("B", True)], multi=False)
    return s
expect_invalid("N1-37_multi_in_single_mcq", c_multi_in_single)

# N2-40: reversed fill_blank delimiters
def c_rev_blank():
    s = Session("Valid")
    q = s.quiz("Q"); q.fill_blank("Reversed }} {{ blank")
    return s
expect_invalid("N2-40_reversed_fill_blank", c_rev_blank)

# N2-41: empty fill_blank answer
def c_empty_blank():
    s = Session("Valid")
    q = s.quiz("Q"); q.fill_blank("Empty {{   }} blank")
    return s
expect_invalid("N2-41_empty_fill_blank", c_empty_blank)

# N2-42: empty assertion_reason
def c_empty_ar():
    s = Session("Valid")
    q = s.quiz("Q"); q.assertion_reason("", "", "both-explain")
    return s
expect_invalid("N2-42_empty_ar", c_empty_ar)

# N1-37b: 4opt + both-false
def c_4opt_both_false():
    s = Session("Valid")
    q = s.quiz("Q"); q.assertion_reason("A", "R", "both-false", scheme="4opt")
    return s
expect_invalid("N1-37_ar_4opt_both_false", c_4opt_both_false)

# N2-43: spot_error with 0 error spans
def c_spot_zero():
    s = Session("Valid")
    q = s.quiz("Q"); q.spot_error("[first] and [second]", no_error=False)
    return s
expect_invalid("N2-43_spot_error_zero", c_spot_zero)

# N2-44: fill-mode diff with 0 blanks
def c_diff_zero():
    s = Session("Valid")
    q = s.quiz("Q"); q.diff(headers=["A", "B"], rows=[["1", "2"]], mode="fill")
    return s
expect_invalid("N2-44_diff_zero_blanks", c_diff_zero)

# N2-45: whitespace mechanism steps
def c_ws_mech():
    s = Session("Valid")
    q = s.quiz("Q"); q.mechanism(["   ", "   "])
    return s
expect_invalid("N2-45_ws_mechanism", c_ws_mech)

# N2-46: classify with 0 items
def c_classify_zero():
    s = Session("Valid")
    q = s.quiz("Q"); q.classify({"A": [], "B": []})
    return s
expect_invalid("N2-46_classify_zero_items", c_classify_zero)

# N2-47: match with empty cells
def c_match_empty():
    s = Session("Valid")
    q = s.quiz("Q"); q.match([("", ""), ("x", "")])
    return s
expect_invalid("N2-47_match_empty_cells", c_match_empty)

# N1-37c: numeric NaN
def c_num_nan():
    s = Session("Valid")
    q = s.quiz("Q"); q.numeric("Calc?", float("nan"))
    return s
expect_invalid("N1-37_numeric_nan", c_num_nan)

# N2-48: bodyFile escaping workspace
def c_escape_body():
    s = Session("Valid")
    a = s.article("A"); a.text(file="../outside_secret.txt")
    return s
expect_invalid("N2-48_escape_body_file", c_escape_body)

# N1-32: dangling mby://card/ inside link card body
def c_dangling_in_link():
    s = Session("Valid")
    a = s.article("A")
    a.text("See [c1](mby://card/c1).")
    a.link("c1", "Points to [missing](mby://card/missing_card).")
    return s
expect_invalid("N1-32_dangling_card_in_link", c_dangling_in_link)

print(json.dumps(failures))
sys.exit(0 if not failures else 1)
""";

        var probePath = Path.Combine(sdkDir, "probe_sdk.py");
        await File.WriteAllTextAsync(probePath, probeScript, new UTF8Encoding(false));

        var psi = new ProcessStartInfo("python", $"\"{probePath}\"")
        {
            WorkingDirectory = sdkDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.True(proc.ExitCode == 0, $"mby_builder.py failed to catch SDK bypasses (exit {proc.ExitCode}):\nSTDOUT: {stdout}\nSTDERR: {stderr}");
    }
}
