using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliNeonFuzzRemediationRegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_neon_fuzz_cli");

    public void Dispose() => _fx.Dispose();

    private static string BuildMinimalValidSessionJson(string title = "Neon Session", string? imagePath = null)
    {
        object[] specs = imagePath is null
            ? [new { id = "s1", topic = "text", data = new { text = "Hello Meloberry." } }]
            : [
                new { id = "s1", topic = "text", data = new { text = "Hello Meloberry." } },
                new { id = "s2", topic = "image", data = new { imagePath } }
              ];

        return JsonSerializer.Serialize(new
        {
            schemaVersion = "0.0",
            title,
            subject = "Medicine",
            topic = "Cardiology",
            components = new object[]
            {
                new
                {
                    id = "a1",
                    kind = "article",
                    title = "Intro",
                    specs
                },
                new
                {
                    id = "quiz_1",
                    kind = "quiz",
                    title = "Quiz",
                    specs = new object[]
                    {
                        new
                        {
                            id = "q_mcq_1",
                            topic = "mcq",
                            data = new
                            {
                                text = "Normal resting HR?",
                                options = new object[]
                                {
                                    new { text = "60-100 bpm", isCorrect = true },
                                    new { text = "200 bpm", isCorrect = false }
                                }
                            }
                        }
                    }
                }
            }
        });
    }

    private static void AssertValidJsonErrorEnvelope(TestConsole console, int exitCode, int expectedExitCode = ExitCodes.ValidationError)
    {
        Assert.Equal(expectedExitCode, exitCode);
        var raw = string.IsNullOrWhiteSpace(console.StandardError) ? console.StandardOutput : console.StandardError;
        Assert.False(string.IsNullOrWhiteSpace(raw), "Expected JSON error output on stdout/stderr.");
        using var doc = JsonDocument.Parse(raw);
        Assert.True(doc.RootElement.TryGetProperty("success", out var okEl) && !okEl.GetBoolean(),
            $"Expected success=false JSON envelope, got: {raw}");
        Assert.True(doc.RootElement.TryGetProperty("error", out _),
            $"Expected error object in JSON envelope, got: {raw}");
    }

    [Fact]
    public async Task N1_16_17_42_N2_30_MissingOptionValueBeforeJsonFlag_ReturnsJsonValidationErrorAndNeverPersistsLiteralJson()
    {
        var appData = _fx.SubDir("appdata_flag_swallow");
        var ws = _fx.SubDir("ws_flag_swallow");
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, BuildMinimalValidSessionJson());

        // Seed a session so update/exam/export commands have a valid target
        var seedC = new TestConsole();
        var seedExit = await CliApplicationRunner.ExecuteAsync(["session", "save", sessionPath, "--json"], seedC, appData);
        Assert.Equal(ExitCodes.Success, seedExit);
        var sid = JsonDocument.Parse(seedC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        string[][] flagSwallowInvocations =
        [
            ["session", "create", "--subject", "Med", "--topic", "Cardio", "--title", "--json"],
            ["session", "create", "--subject", "--json"],
            ["session", "update", sid, "--desc", "--json"],
            ["pkg", "export", sid, "--title", "--json"],
            ["spec", "mcq", "--subtype", "--json"],
            ["build", sessionPath, "--theme", "--json"],
            ["pkg", "export", sid, "--platform", "--json"],
            ["prime", "--workspace", "--json"],
            ["pdf", "text", "doc_1", "--format", "--json"],
            ["preset", "save", "--name", "--json"],
            ["preset", "apply", "--comp", "--json"],
            ["review", "dashboard", "--workspace", "--json"],
            ["pdf", "render", "doc_1", "--pages", "--json"]
        ];

        foreach (var args in flagSwallowInvocations)
        {
            var c = new TestConsole();
            var rc = await CliApplicationRunner.ExecuteAsync(args, c, appData);
            AssertValidJsonErrorEnvelope(c, rc, ExitCodes.ValidationError);
        }
    }

    [Fact]
    public async Task N1_20_28_N2_29_31_EmptyVerbAndConflictingOrDuplicateCliOptions_FailValidation()
    {
        var appData = _fx.SubDir("appdata_conflicts");
        var ws = _fx.SubDir("ws_conflicts");
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, BuildMinimalValidSessionJson());

        var seedC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "save", sessionPath, "--json"], seedC, appData));
        var sid = JsonDocument.Parse(seedC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        // mby "" must not exit 0
        var emptyC = new TestConsole();
        var emptyRc = await CliApplicationRunner.ExecuteAsync(["", "--json"], emptyC, appData);
        AssertValidJsonErrorEnvelope(emptyC, emptyRc, ExitCodes.ValidationError);

        // spec --subtype + --schema conflict
        var specC = new TestConsole();
        var specRc = await CliApplicationRunner.ExecuteAsync(["spec", "mcq", "--subtype", "multi", "--schema", "--json"], specC, appData);
        AssertValidJsonErrorEnvelope(specC, specRc, ExitCodes.ValidationError);

        // build --save-session + --session conflict
        var buildConflictC = new TestConsole();
        var buildConflictRc = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionPath, "--save-session", "--session", sid, "-o", _fx.SubDir("b_conf"), "--json"],
            buildConflictC,
            appData);
        AssertValidJsonErrorEnvelope(buildConflictC, buildConflictRc, ExitCodes.ValidationError);

        // session list --limit 1 --all conflict
        var listConflictC = new TestConsole();
        var listConflictRc = await CliApplicationRunner.ExecuteAsync(["session", "list", "--limit", "1", "--all", "--json"], listConflictC, appData);
        AssertValidJsonErrorEnvelope(listConflictC, listConflictRc, ExitCodes.ValidationError);

        // build duplicate conflicting --theme
        var dupThemeC = new TestConsole();
        var dupThemeRc = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionPath, "--theme", "dark", "--theme", "light", "-o", _fx.SubDir("b_dup"), "--json"],
            dupThemeC,
            appData);
        AssertValidJsonErrorEnvelope(dupThemeC, dupThemeRc, ExitCodes.ValidationError);
    }

    [Fact]
    public async Task N1_21_22_IllegalPathCharactersInOutputOption_ReturnValidationErrorNotUnexpectedError()
    {
        var appData = _fx.SubDir("appdata_illegal_chars");
        var ws = _fx.SubDir("ws_illegal_chars");
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, BuildMinimalValidSessionJson());

        var badOut = Path.Combine(ws, "bad<out>|name?");
        var c = new TestConsole();
        var rc = await CliApplicationRunner.ExecuteAsync(["build", sessionPath, "-o", badOut, "--json"], c, appData);
        AssertValidJsonErrorEnvelope(c, rc, ExitCodes.ValidationError);
        Assert.DoesNotContain("Cli.UnexpectedError", c.StandardError, StringComparison.Ordinal);

        // N2-9: prime -o <existing_dir> must return exit 2 (not Cli.UnexpectedError exit 1)
        var existingDir = _fx.SubDir("existing_out_dir");
        var pdC = new TestConsole();
        var pdRc = await CliApplicationRunner.ExecuteAsync(["prime", "--workspace", ws, "-o", existingDir, "--force", "--json"], pdC, appData);
        AssertValidJsonErrorEnvelope(pdC, pdRc, ExitCodes.ValidationError);
        Assert.DoesNotContain("Cli.UnexpectedError", pdC.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task N1_18_19_N2_4_NonexistentSessionIdOrDeletedWorkbench_DoesNotMintOrResurrectSession()
    {
        var appData = _fx.SubDir("appdata_no_mint");
        var ws = _fx.SubDir("ws_no_mint");
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, BuildMinimalValidSessionJson());

        // N1-19: session save --session <nonexistent> -> NotFound (3)
        var saveGhostC = new TestConsole();
        var saveGhostRc = await CliApplicationRunner.ExecuteAsync(
            ["session", "save", sessionPath, "--session", "Session_99991231_000000_001", "--json"],
            saveGhostC,
            appData);
        AssertValidJsonErrorEnvelope(saveGhostC, saveGhostRc, ExitCodes.NotFound);

        // N1-18: build --session <nonexistent> -> NotFound (3)
        var buildGhostC = new TestConsole();
        var buildGhostRc = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionPath, "--session", "Session_99991231_000000_002", "-o", _fx.SubDir("b_ghost"), "--json"],
            buildGhostC,
            appData);
        AssertValidJsonErrorEnvelope(buildGhostC, buildGhostRc, ExitCodes.NotFound);

        // N2-4: checkout -> delete session -> session save inside deleted workbench must fail NotFound (3), not resurrect
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Med", "--topic", "Cardio", "--title", "Doomed", "--json"],
            createC,
            appData));
        var sid = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var coDir = _fx.SubDir("co_deleted");
        var coC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sid, "-o", coDir, "--json"],
            coC,
            appData));

        using (var sp = CliApplicationRunner.BuildServiceProvider(appData))
        using (var scope = sp.CreateScope())
        {
            var deleteHandler = scope.ServiceProvider.GetRequiredService<DeleteManagedSessionHandler>();
            var rmRes = await deleteHandler.HandleAsync(sid);
            Assert.True(rmRes.IsSuccess, rmRes.Error?.Description);
        }

        await File.WriteAllTextAsync(Path.Combine(coDir, "session.json"), BuildMinimalValidSessionJson("Resurrected"));
        using (_fx.PushCwd(coDir))
        {
            var resC = new TestConsole();
            var resRc = await CliApplicationRunner.ExecuteAsync(["session", "save", "session.json", "--json"], resC, appData);
            AssertValidJsonErrorEnvelope(resC, resRc, ExitCodes.NotFound);
        }
    }

    [Fact]
    public async Task N1_31_N2_6_N2_7_N2_8_SessionExportIrRoundTripsAssetsAndPresets_CheckoutHonorsNoSessionJson_UpdateSubjectRequiresTopic()
    {
        var appData = _fx.SubDir("appdata_session_lifecycle");
        var ws = _fx.SubDir("ws_with_img");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "heart.png"));
        var srcSession = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(srcSession, BuildMinimalValidSessionJson("Heart Study", "assets/heart.png"));

        var saveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "save", srcSession, "--json"], saveC, appData));
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        // N1-31: export-ir to clean folder must export referenced assets so round-trip build passes
        var exportDir = _fx.SubDir("exported_ir_roundtrip");
        var exportedJson = Path.Combine(exportDir, "session.json");
        var expC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "export-ir", sid, "-o", exportedJson, "--json"], expC, appData));

        var rebuildC = new TestConsole();
        var rebuildRc = await CliApplicationRunner.ExecuteAsync(
            ["build", exportedJson, "-o", _fx.SubDir("rebuilt_web"), "--json"],
            rebuildC,
            appData);
        Assert.Equal(ExitCodes.Success, rebuildRc);

        // N2-6: full checkout --no-session-json and PullSessionMetadataHandler(CopySessionJson: false) must NOT write session.json
        var coNoJsonDir = _fx.SubDir("co_no_json");
        var coNoJsonC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sid, "-o", coNoJsonDir, "--no-session-json", "--json"],
            coNoJsonC,
            appData));
        Assert.False(File.Exists(Path.Combine(coNoJsonDir, "session.json")), "--no-session-json must suppress session.json during checkout.");

        var metaDir = _fx.SubDir("meta_no_json");
        using (var sp = CliApplicationRunner.BuildServiceProvider(appData))
        using (var scope = sp.CreateScope())
        {
            var pullMeta = scope.ServiceProvider.GetRequiredService<PullSessionMetadataHandler>();
            var pullRes = await pullMeta.HandleAsync(new PullSessionMetadataCommand(sid, metaDir, CopySessionJson: false));
            Assert.True(pullRes.IsSuccess, pullRes.Error?.Description);
        }
        Assert.True(File.Exists(Path.Combine(metaDir, "session-metadata.json")));
        Assert.False(File.Exists(Path.Combine(metaDir, "session.json")), "CopySessionJson: false must suppress session.json in PullSessionMetadataHandler.");

        // N2-8: session update --subject without --topic must fail validation rather than silently cloning old topic
        var updC = new TestConsole();
        var updRc = await CliApplicationRunner.ExecuteAsync(["session", "update", sid, "--subject", "Neurology", "--json"], updC, appData);
        AssertValidJsonErrorEnvelope(updC, updRc, ExitCodes.ValidationError);

        // N2-7: preset export-ir -> check must NOT print contradictory "0 missing spec(s), 0 invalid spec(s)"
        var presetC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Med", "--topic", "Renal", "--preset", "session-standard-study", "--json"],
            presetC,
            appData));
        var presetSid = JsonDocument.Parse(presetC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;
        var presetIrPath = Path.Combine(_fx.SubDir("preset_exp"), "preset.json");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "export-ir", presetSid, "-o", presetIrPath, "--json"],
            new TestConsole(),
            appData));
        var checkPresetC = new TestConsole();
        var checkPresetRc = await CliApplicationRunner.ExecuteAsync(["check", presetIrPath, "--json"], checkPresetC, appData);
        Assert.Equal(ExitCodes.ValidationError, checkPresetRc);
        Assert.DoesNotContain("0 missing spec(s), 0 invalid spec(s)", checkPresetC.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task N1_23_24_33_40_41_N2_23_26_27_AnalyticsSrsExistenceValidation_CascadeDelete_AndMediaAssetsNotFound()
    {
        var appData = _fx.SubDir("appdata_srs_cascade");
        var ws = _fx.SubDir("ws_srs_cascade");
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, BuildMinimalValidSessionJson());

        var saveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "save", sessionPath, "--json"], saveC, appData));
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        // N1-40: review ingest with nonexistent workspaceId must fail
        var ghostReport = Path.Combine(ws, "ghost_ws.analysis.json");
        await File.WriteAllTextAsync(ghostReport, JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            workspaceId = "Session_does_not_exist_999",
            title = "Ghost",
            sessionMode = "standard",
            startedAtUtc = "2026-12-27T10:00:00Z",
            completedAtUtc = "2026-12-27T10:05:00Z",
            totalDurationMs = 5000,
            idlePausedMs = 0,
            summary = new { totalSlides = 1, gradedTotal = 1, gradedCorrectFirstTry = 0, gradedCorrectFinal = 0, gradedAccuracyPercent = 0.0, flashcardTotal = 0, articleSlidesViewed = 0, flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 } },
            slides = new object[] { new { slideIndex = 0, id = "q1", kind = "mcq", visitedCount = 1, activeTimeSpentMs = 1000, checkAttempts = 1, isCorrect = false, firstTryCorrect = false } }
        }));
        var ghostIngestC = new TestConsole();
        var ghostIngestRc = await CliApplicationRunner.ExecuteAsync(["review", "ingest", ghostReport, "--json"], ghostIngestC, appData);
        Assert.NotEqual(ExitCodes.Success, ghostIngestRc);

        // N2-23: review ingest with nonexistent slide ID inside a VALID workspace must fail
        var badSlideReport = Path.Combine(ws, "bad_slide.analysis.json");
        await File.WriteAllTextAsync(badSlideReport, JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            workspaceId = sid,
            title = "Bad Slide",
            sessionMode = "standard",
            startedAtUtc = "2026-12-27T10:00:00Z",
            completedAtUtc = "2026-12-27T10:05:00Z",
            totalDurationMs = 5000,
            idlePausedMs = 0,
            summary = new { totalSlides = 1, gradedTotal = 1, gradedCorrectFirstTry = 0, gradedCorrectFinal = 0, gradedAccuracyPercent = 0.0, flashcardTotal = 0, articleSlidesViewed = 0, flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 } },
            slides = new object[] { new { slideIndex = 0, id = "Q_DOES_NOT_EXIST_999", kind = "mcq", visitedCount = 1, activeTimeSpentMs = 1000, checkAttempts = 1, isCorrect = false, firstTryCorrect = false } }
        }));
        var badSlideC = new TestConsole();
        var badSlideRc = await CliApplicationRunner.ExecuteAsync(["review", "ingest", badSlideReport, "--json"], badSlideC, appData);
        Assert.NotEqual(ExitCodes.Success, badSlideRc);

        // Ingest a valid report for sid + set exam target (via Application handler), then session rm -> must cascade-delete SRS cards & exam targets
        var validReport = Path.Combine(ws, "valid.analysis.json");
        await File.WriteAllTextAsync(validReport, JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            workspaceId = sid,
            title = "Valid Run",
            sessionMode = "standard",
            startedAtUtc = "2026-12-27T10:00:00Z",
            completedAtUtc = "2026-12-27T10:05:00Z",
            totalDurationMs = 5000,
            idlePausedMs = 0,
            summary = new { totalSlides = 1, gradedTotal = 1, gradedCorrectFirstTry = 0, gradedCorrectFinal = 0, gradedAccuracyPercent = 0.0, flashcardTotal = 0, articleSlidesViewed = 0, flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 } },
            slides = new object[] { new { slideIndex = 0, id = "q_mcq_1", refKey = "q_mcq_1", kind = "mcq", visitedCount = 1, activeTimeSpentMs = 1000, checkAttempts = 1, isCorrect = false, firstTryCorrect = false } }
        }));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "ingest", validReport, "--json"], new TestConsole(), appData));
        using (var sp = CliApplicationRunner.BuildServiceProvider(appData))
        using (var scope = sp.CreateScope())
        {
            var examTargets = scope.ServiceProvider.GetRequiredService<ManageExamTargetsHandler>();
            var setExamRes = await examTargets.SetAsync(new SetExamTargetCommand(
                sid,
                "Midterm",
                new DateTimeOffset(2027, 5, 1, 0, 0, 0, TimeSpan.Zero)));
            Assert.True(setExamRes.IsSuccess, setExamRes.Error?.Description);
        }

        using (var sp = CliApplicationRunner.BuildServiceProvider(appData))
        using (var scope = sp.CreateScope())
        {
            var deleteHandler = scope.ServiceProvider.GetRequiredService<DeleteManagedSessionHandler>();
            var rmRes = await deleteHandler.HandleAsync(sid);
            Assert.True(rmRes.IsSuccess, rmRes.Error?.Description);
        }

        // N1-41 & N1-33: review dashboard must show 0 tracked cards and 0 exam targets after session delete
        var dashAfterRmC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--json"], dashAfterRmC, appData));
        using (var dashDoc = JsonDocument.Parse(dashAfterRmC.StandardOutput))
        {
            var dashData = dashDoc.RootElement.GetProperty("data");
            Assert.Equal(0, dashData.GetProperty("kpis").GetProperty("totalTrackedCards").GetInt32());
            Assert.Equal(0, dashData.GetProperty("examTargets").GetArrayLength());
        }

        // N1-23, N1-24, N2-26, N2-27: nonexistent targets must return NotFound (3)
        using (var sp = CliApplicationRunner.BuildServiceProvider(appData))
        using (var scope = sp.CreateScope())
        {
            var scanAssets = scope.ServiceProvider.GetRequiredService<ScanUnusedSessionAssetsHandler>();
            var scanRes = await scanAssets.HandleAsync(new ScanUnusedSessionAssetsCommand(SessionId: "Session_nonexistent_999"));
            Assert.False(scanRes.IsSuccess);
            Assert.Equal("Session.NotFound", scanRes.Error?.Code);
        }

        var revDashC = new TestConsole();
        AssertValidJsonErrorEnvelope(revDashC, await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--workspace", "Session_nonexistent_999", "--json"], revDashC, appData), ExitCodes.NotFound);

        var revInsC = new TestConsole();
        AssertValidJsonErrorEnvelope(revInsC, await CliApplicationRunner.ExecuteAsync(["review", "insights", "--workspace", "Session_nonexistent_999", "--json"], revInsC, appData), ExitCodes.NotFound);
    }
}
