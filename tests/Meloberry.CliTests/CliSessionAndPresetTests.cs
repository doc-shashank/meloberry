using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Workspaces;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Headers;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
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

        // 7. flat session taxonomy (active -> orphaned after Studio/Core session deletion)
        var taxListC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "taxonomy", "--json"], taxListC, _fx.AppDataDir));
        Assert.Contains("Pharmacology", taxListC.StandardOutput);

        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var deleteHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Orchestration.DeleteManagedSessionHandler>();
            Assert.True((await deleteHandler.HandleAsync(sid)).IsSuccess);
        }

        var orphanTaxC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "taxonomy", "--status", "orphaned", "--json"], orphanTaxC, _fx.AppDataDir));
        Assert.Contains("Pharmacology", orphanTaxC.StandardOutput);
    }

    [Fact]
    public async Task PresetVerb_SupportsValidatedCrud_FromSession_AndForceGuardOnAuthoredSessions()
    {
        // 1. list & show
        var listC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "list", "--json"], listC, _fx.AppDataDir));
        Assert.Contains("session-standard-study", listC.StandardOutput);

        var showC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "show", "session-standard-study", "--json"], showC, _fx.AppDataDir));
        Assert.Contains("Core Concepts", showC.StandardOutput);

        // 2. import rejects invalid preset (scope mismatch: mcq inside article)
        var invalidPath = Path.Combine(_fx.TempRoot, "invalid.mbypreset");
        await File.WriteAllTextAsync(invalidPath, """
            {
              "formatVersion": 0,
              "scope": "workflow",
              "name": "Invalid Scope Preset",
              "workflowPreset": {
                "id": "custom-invalid-scope",
                "name": "Invalid Scope Preset",
                "description": "Bad scope",
                "components": [
                  { "id": "art_1", "kind": "article", "title": "A", "orderedItems": [{ "id": "bad_1", "topic": "mcq", "instanceNumber": 1 }] }
                ]
              }
            }
            """);
        var badSaveC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["preset", "import", invalidPath, "--json"], badSaveC, _fx.AppDataDir));

        // 3. import valid preset JSON
        var validPath = Path.Combine(_fx.TempRoot, "valid.mbypreset");
        await File.WriteAllTextAsync(validPath, """
            {
              "formatVersion": 0,
              "scope": "workflow",
              "name": "Agent Custom Study",
              "workflowPreset": {
                "id": "custom-agent-study",
                "name": "Agent Custom Study",
                "description": "Custom agent blueprint",
                "components": [
                  {
                    "id": "art_1",
                    "kind": "article",
                    "title": "Overview",
                    "orderedItems": [
                      { "id": "intro_1", "topic": "text", "instanceNumber": 1 },
                      { "id": "pearl_1", "topic": "callout", "instanceNumber": 1, "subtype": "pearl" }
                    ]
                  },
                  {
                    "id": "quiz_1",
                    "kind": "quiz",
                    "title": "Check",
                    "orderedItems": [
                      { "id": "mcq_1", "topic": "mcq", "instanceNumber": 1, "subtype": "single" }
                    ]
                  }
                ]
              }
            }
            """);
        var saveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "import", validPath, "--json"], saveC, _fx.AppDataDir));
        Assert.Contains("custom-agent-study", saveC.StandardOutput);

        // 4. Create session, apply custom preset cleanly (empty session -> no --force required)
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Anatomy", "--topic", "Thorax", "--title", "Thorax", "--json"], createC, _fx.AppDataDir));
        var sid = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var applyEmptyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "apply", "custom-agent-study", sid, "--json"], applyEmptyC, _fx.AppDataDir));

        // 5. Author real content, then verify preset apply without --force exits 4 (Conflict), and with --force exits 0
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
            var addTxt = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
                new SessionMutation.AddSpec("art_1", "text", 1, ContentMode: SpecContentMode.Data,
                    Data: JsonSerializer.SerializeToElement(new { text = "Authored thoracic anatomy." })), sid));
            Assert.True(addTxt.IsSuccess, addTxt.Error?.Description);
        }

        // Import directly from existing session via --from-session
        var fromSessC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "import", "--from-session", sid, "--name", "From Thorax Session", "--json"], fromSessC, _fx.AppDataDir));
        Assert.Contains("From Thorax Session", fromSessC.StandardOutput);

        // Export & re-import .mbypreset
        var exportedFile = Path.Combine(_fx.TempRoot, "exported_thorax.mbypreset");
        var expC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "export", sid, "-o", exportedFile, "--name", "Exported Thorax", "--json"], expC, _fx.AppDataDir));
        Assert.True(File.Exists(exportedFile));

        var impC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "import", exportedFile, "--json"], impC, _fx.AppDataDir));
        Assert.Contains("Exported Thorax", impC.StandardOutput);

        // Apply without --force on authored session MUST fail with Conflict (exit 4)
        var blockedApplyC = new TestConsole();
        Assert.Equal(ExitCodes.Conflict, await CliApplicationRunner.ExecuteAsync(
            ["preset", "apply", "session-standard-study", sid, "--json"], blockedApplyC, _fx.AppDataDir));
        Assert.Contains("Preset.OverwriteRequiresForce", blockedApplyC.StandardError);

        // Apply with --force succeeds
        var forcedApplyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["preset", "apply", "session-standard-study", sid, "--force", "--json"], forcedApplyC, _fx.AppDataDir));

        // 6. rm deletes custom preset and rejects built-in preset with Conflict (exit 4)
        var rmCustomC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "rm", "custom-agent-study", "--json"], rmCustomC, _fx.AppDataDir));

        var rmBuiltInC = new TestConsole();
        Assert.Equal(ExitCodes.Conflict, await CliApplicationRunner.ExecuteAsync(["preset", "rm", "session-standard-study", "--json"], rmBuiltInC, _fx.AppDataDir));
    }
}

[Collection("CwdTests")]
public sealed class CliSessionSecurityTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_fuzz_cli");

    public void Dispose()
    {
        TryCleanupExtendedDirectory(_fx.TempRoot);
        _fx.Dispose();
    }

    private static string BuildMinimalValidSessionJson(string title = "Fuzz Session") =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = "0.0",
            title,
            subject = "Security",
            topic = "Fuzzing",
            components = new object[]
            {
                new
                {
                    id = "a1",
                    kind = "article",
                    title = "Intro",
                    specs = new object[]
                    {
                        new
                        {
                            id = "s1",
                            topic = "text",
                            data = new { text = "Hello Meloberry." }
                        }
                    }
                }
            }
        });

    [Fact]
    public async Task R1_1_To_4_R2_3_Cli_SessionTraversalDestructionAndReservedNames_FailValidationWithoutSideEffects()
    {
        var nestedAppData = _fx.SubDir("lvl1", "lvl2", "lvl3", "appdata");
        var sessionsDir = Path.Combine(nestedAppData, "sessions");
        var keepSessionDir = Path.Combine(sessionsDir, "Session_KeepMe");
        Directory.CreateDirectory(keepSessionDir);
        var keepSessionFile = Path.Combine(keepSessionDir, "precious.txt");
        await File.WriteAllTextAsync(keepSessionFile, "KEEP_SESSION");

        var otherDataDir = Path.Combine(nestedAppData, "other_data");
        Directory.CreateDirectory(otherDataDir);
        var keepOtherFile = Path.Combine(otherDataDir, "precious.txt");
        await File.WriteAllTextAsync(keepOtherFile, "KEEP_OTHER");

        var mediaVictimDir = Path.Combine(nestedAppData, "media_victim", "assets");
        Directory.CreateDirectory(mediaVictimDir);
        var victimAsset = Path.Combine(mediaVictimDir, "precious.txt");
        await File.WriteAllTextAsync(victimAsset, "KEEP_VICTIM");

        var wsDir = _fx.SubDir("session_input");
        var sessionJsonPath = Path.Combine(wsDir, "session.json");
        await File.WriteAllTextAsync(sessionJsonPath, BuildMinimalValidSessionJson());

        var absEscaped = Path.Combine(_fx.TempRoot, "abs_escaped");
        string[] invalidSessionIds =
        [
            "../../../escaped_build",
            @"..\..\..\escaped_bs",
            "Session_FAKE/../escaped_fake",
            absEscaped,
            ".",
            "..",
            "CON",
            "NUL",
            "dot...",
            "a:b",
            "bad*name?",
            "sub/nested_sid",
            new string('A', 300)
        ];

        using var sp = CliApplicationRunner.BuildServiceProvider(nestedAppData);
        using var scope = sp.CreateScope();
        var deleteHandler = scope.ServiceProvider.GetRequiredService<DeleteManagedSessionHandler>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        foreach (var badId in invalidSessionIds)
        {
            var saveC = new TestConsole();
            var saveExit = await CliApplicationRunner.ExecuteAsync(
                ["session", "save", sessionJsonPath, "--session", badId, "--json"],
                saveC,
                nestedAppData);
            Assert.Equal(ExitCodes.ValidationError, saveExit);
            Assert.Contains("Session.InvalidId", saveC.StandardError);
            Assert.DoesNotContain("Cli.UnexpectedError", saveC.StandardError);

            var buildC = new TestConsole();
            var buildExit = await CliApplicationRunner.ExecuteAsync(
                ["build", sessionJsonPath, "--session", badId, "-o", _fx.SubDir("build_out_" + Guid.NewGuid().ToString("N")), "--json"],
                buildC,
                nestedAppData);
            Assert.Equal(ExitCodes.ValidationError, buildExit);
            Assert.Contains("Session.InvalidId", buildC.StandardError);
            Assert.DoesNotContain("Cli.UnexpectedError", buildC.StandardError);

            var rmRes = await deleteHandler.HandleAsync(badId);
            Assert.False(rmRes.IsSuccess);
            Assert.Equal("Session.InvalidId", rmRes.Error?.Code);
        }

        // R2-3: PruneUnusedSessionAssetsHandler for "..\media_victim" must fail with Session.InvalidId and preserve victim file
        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(SessionId: @"..\media_victim"));
        Assert.False(pruneRes.IsSuccess);
        Assert.Equal("Session.InvalidId", pruneRes.Error?.Code);

        Assert.True(File.Exists(keepSessionFile), "sessions/Session_KeepMe/precious.txt must survive.");
        Assert.True(File.Exists(keepOtherFile), "appdata/other_data/precious.txt must survive.");
        Assert.True(File.Exists(victimAsset), "media_victim/assets/precious.txt must survive.");
        Assert.False(Directory.Exists(absEscaped), "Absolute escaped directory must never be created.");
        Assert.False(File.Exists(Path.Combine(_fx.TempRoot, "escaped_build.db")), "Escaped DB must never be created.");
    }

    [Fact]
    public async Task R1_5_R1_6_Cli_Check_RejectsInvalidImagePathsAndSurfacesRootAndComponentIssuesInJson()
    {
        var ws = _fx.SubDir("check_ws");

        // R1-5: invalid imagePath fails check --json
        var badImgPath = Path.Combine(ws, "bad_img.json");
        await File.WriteAllTextAsync(badImgPath, JsonSerializer.Serialize(new
        {
            schemaVersion = "0.0",
            title = "Bad Image",
            components = new object[]
            {
                new
                {
                    id = "a1",
                    kind = "article",
                    title = "Art",
                    specs = new object[]
                    {
                        new { id = "s1", topic = "image", data = new { imagePath = "../../../../outside_secret.png" } }
                    }
                }
            }
        }));

        var imgC = new TestConsole();
        var imgExit = await CliApplicationRunner.ExecuteAsync(["check", badImgPath, "--json"], imgC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, imgExit);
        Assert.Contains("Asset.InvalidPath", imgC.StandardError);

        // R1-6: Root-level & component-level errors must NOT drop issue details in JSON payload
        var rootErrPath = Path.Combine(ws, "root_err.json");
        await File.WriteAllTextAsync(rootErrPath, """
            {
              "schemaVersion": "999.999",
              "__proto__": {},
              "title": "Root Bad",
              "components": [
                {
                  "id": "c1",
                  "kind": "article",
                  "title": "Reserved Id Comp",
                  "type": "unknownProp",
                  "specs": [
                    { "id": "s1", "topic": "text", "data": { "text": "Hello" } }
                  ]
                }
              ]
            }
            """);

        var rootC = new TestConsole();
        var rootExit = await CliApplicationRunner.ExecuteAsync(["check", rootErrPath, "--json"], rootC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, rootExit);

        using var doc = JsonDocument.Parse(rootC.StandardError);
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("invalidSpecs").GetInt32() > 0);
        Assert.True(data.TryGetProperty("issues", out var issuesEl), "mby check --json must include 'issues' array when root/component errors exist.");
        Assert.Equal(JsonValueKind.Array, issuesEl.ValueKind);
        Assert.True(issuesEl.GetArrayLength() >= 2, "Expected root and component issues to be reported in data.issues[].");
    }

    [Fact]
    public async Task R1_9_R2_4_R2_16_Cli_OverwriteProtection_RequiresForceForCheckoutPrimeExportIrAndOpenForEdit()
    {
        // Create a valid managed session + export a .mbypkg
        var initJson = Path.Combine(_fx.SubDir("ow_src"), "session.json");
        await File.WriteAllTextAsync(initJson, BuildMinimalValidSessionJson("Overwrite Guard Session"));

        var saveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "save", initJson, "--json"], saveC, _fx.AppDataDir));
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var pkgPath = Path.Combine(_fx.SubDir("ow_pkg"), "guard.mbypkg");
        var expPkgC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pkg", "export", sid, "-o", pkgPath, "--json"], expPkgC, _fx.AppDataDir));

        // 1. R1-9: session checkout refuses to overwrite existing session.json unless --force
        var checkoutDir = _fx.SubDir("ow_checkout");
        var existingCheckoutJson = Path.Combine(checkoutDir, "session.json");
        await File.WriteAllTextAsync(existingCheckoutJson, "SENTINEL_CHECKOUT");

        var coFailC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["session", "checkout", sid, "-o", checkoutDir, "--json"], coFailC, _fx.AppDataDir));
        Assert.Contains("File.AlreadyExists", coFailC.StandardError);
        Assert.Equal("SENTINEL_CHECKOUT", await File.ReadAllTextAsync(existingCheckoutJson));

        var coForceC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "checkout", sid, "-o", checkoutDir, "--force", "--json"], coForceC, _fx.AppDataDir));
        Assert.NotEqual("SENTINEL_CHECKOUT", await File.ReadAllTextAsync(existingCheckoutJson));

        // 2. R2-4: prime refuses to overwrite existing AGENTS.md unless --force
        var primeDir = _fx.SubDir("ow_prime");
        var existingAgents = Path.Combine(primeDir, "AGENTS.md");
        await File.WriteAllTextAsync(existingAgents, "SENTINEL_AGENTS");

        var prFailC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["prime", "--workspace", primeDir, "--json"], prFailC, _fx.AppDataDir));
        Assert.Contains("File.AlreadyExists", prFailC.StandardError);
        Assert.Equal("SENTINEL_AGENTS", await File.ReadAllTextAsync(existingAgents));

        var prForceC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["prime", "--workspace", primeDir, "--force", "--json"], prForceC, _fx.AppDataDir));
        Assert.NotEqual("SENTINEL_AGENTS", await File.ReadAllTextAsync(existingAgents));

        // 3. R2-16a: session export-ir refuses to overwrite existing output file unless --force
        var irFile = Path.Combine(_fx.SubDir("ow_ir"), "exported.json");
        await File.WriteAllTextAsync(irFile, "SENTINEL_IR");

        var irFailC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["session", "export-ir", sid, "-o", irFile, "--json"], irFailC, _fx.AppDataDir));
        Assert.Contains("File.AlreadyExists", irFailC.StandardError);
        Assert.Equal("SENTINEL_IR", await File.ReadAllTextAsync(irFile));

        var irForceC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "export-ir", sid, "-o", irFile, "--force", "--json"], irForceC, _fx.AppDataDir));
        Assert.NotEqual("SENTINEL_IR", await File.ReadAllTextAsync(irFile));

        // 4. R2-16b: pkg open-for-edit refuses to overwrite existing session.json unless --force
        var editDir = _fx.SubDir("ow_open_edit");
        var existingEditJson = Path.Combine(editDir, "session.json");
        await File.WriteAllTextAsync(existingEditJson, "SENTINEL_OPEN_EDIT");

        var oeFailC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["pkg", "open-for-edit", pkgPath, "-o", editDir, "--json"], oeFailC, _fx.AppDataDir));
        Assert.Contains("File.AlreadyExists", oeFailC.StandardError);
        Assert.Equal("SENTINEL_OPEN_EDIT", await File.ReadAllTextAsync(existingEditJson));

        var oeForceC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pkg", "open-for-edit", pkgPath, "-o", editDir, "--force", "--json"], oeForceC, _fx.AppDataDir));
        Assert.NotEqual("SENTINEL_OPEN_EDIT", await File.ReadAllTextAsync(existingEditJson));
    }

    [Fact]
    public async Task R1_10_Cli_BuildAndSaveWithNewExplicitSessionId_ReportsCreatedWorkspaceTrueOnCreation()
    {
        var jsonPath = Path.Combine(_fx.SubDir("created_ws_src"), "session.json");
        await File.WriteAllTextAsync(jsonPath, BuildMinimalValidSessionJson("Explicit Session Create"));

        // First save creating a new managed session -> createdWorkspace == true
        var save1C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", jsonPath, "--json"], save1C, _fx.AppDataDir));
        var save1Data = JsonDocument.Parse(save1C.StandardOutput).RootElement.GetProperty("data");
        Assert.True(save1Data.GetProperty("createdWorkspace").GetBoolean());
        var createdId = save1Data.GetProperty("targetId").GetString()!;

        // Second save updating that existing --session -> createdWorkspace == false
        var save2C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", jsonPath, "--session", createdId, "--json"], save2C, _fx.AppDataDir));
        Assert.False(JsonDocument.Parse(save2C.StandardOutput).RootElement.GetProperty("data").GetProperty("createdWorkspace").GetBoolean());

        // Build with --save-session -> createdWorkspace == true
        var buildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", jsonPath, "--save-session", "-o", _fx.SubDir("explicit_build_out"), "--json"], buildC, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(buildC.StandardOutput).RootElement.GetProperty("data").GetProperty("createdWorkspace").GetBoolean());
    }

    [Fact]
    public async Task R1_11_R1_12_R1_14_R2_12_Cli_NegativePositionalsPdfHelpAndAppDataValidation()
    {
        // R1-11: negative numeric positional arguments parse as numbers, not unknown options
        var presetRmC = new TestConsole();
        var presetRmExit = await CliApplicationRunner.ExecuteAsync(
            ["preset", "rm", "-1", "--json"], presetRmC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.NotFound, presetRmExit);
        Assert.DoesNotContain("Unknown option", presetRmC.StandardError);
        Assert.Contains("Preset.NotFound", presetRmC.StandardError);

        // R1-12: mby pdf --help does not advertise [--workspace dir] globally
        var helpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "--help", "--json"], helpC, _fx.AppDataDir));
        var pdfUsage = JsonDocument.Parse(helpC.StandardOutput).RootElement.GetProperty("data").GetProperty("usage").GetString()!;
        Assert.DoesNotContain("--workspace", pdfUsage, StringComparison.OrdinalIgnoreCase);

        // R1-14 & R2-12: --app-data / --app-data-temp pointing to existing regular file returns Cli.InvalidPath (exit 2), not Cli.UnexpectedError
        var blockerFile = Path.Combine(_fx.SubDir("appdata_blocker"), "not_a_dir.txt");
        await File.WriteAllTextAsync(blockerFile, "regular file");

        foreach (var flag in new[] { "--app-data", "--app-data-temp" })
        {
            var fileAppDataC = new TestConsole();
            var exit = await CliApplicationRunner.ExecuteAsync([flag, blockerFile, "session", "list", "--json"], fileAppDataC);
            Assert.Equal(ExitCodes.ValidationError, exit);
            Assert.Contains("Cli.InvalidPath", fileAppDataC.StandardError);
            Assert.DoesNotContain("Cli.UnexpectedError", fileAppDataC.StandardError);

            // Missing value followed by another flag must not consume the flag as a directory
            var missingValC = new TestConsole();
            var missingExit = await CliApplicationRunner.ExecuteAsync([flag, "--json", "session", "list"], missingValC);
            Assert.Equal(ExitCodes.ValidationError, missingExit);
            Assert.Contains("Cli.InvalidArgs", missingValC.StandardError);
        }
    }

    [Fact]
    public async Task R2_10_Cli_CorruptedAppSettingsAndReviewScheduleDbs_ReturnStructuredStorageError()
    {
        // 1. Non-SQLite app_settings.db -> Storage.DatabaseCorrupted (not Cli.UnexpectedError)
        var badAppSettingsDir = _fx.SubDir("corrupt_app_settings");
        await File.WriteAllTextAsync(Path.Combine(badAppSettingsDir, "app_settings.db"), "NOT A SQLITE DATABASE AT ALL");

        var listC = new TestConsole();
        var listExit = await CliApplicationRunner.ExecuteAsync(["session", "list", "--json"], listC, badAppSettingsDir);
        Assert.NotEqual(ExitCodes.Success, listExit);
        Assert.Contains("Storage.DatabaseCorrupted", listC.StandardError);
        Assert.DoesNotContain("Cli.UnexpectedError", listC.StandardError);

        // 2. Non-SQLite review_schedule.db -> Storage.DatabaseCorrupted (not Cli.UnexpectedError)
        var badReviewDir = _fx.SubDir("corrupt_review_db");
        await File.WriteAllTextAsync(Path.Combine(badReviewDir, "review_schedule.db"), "GARBAGE BYTES");

        var revC = new TestConsole();
        var revExit = await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--json"], revC, badReviewDir);
        Assert.NotEqual(ExitCodes.Success, revExit);
        Assert.Contains("Storage.DatabaseCorrupted", revC.StandardError);
        Assert.DoesNotContain("Cli.UnexpectedError", revC.StandardError);

        // 3. Corrupted NextDueAtUtc string in ReviewCards -> review dashboard returns Storage.DatabaseCorrupted (not FormatException)
        var badDateDir = _fx.SubDir("corrupt_review_date");
        var initDashC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--json"], initDashC, badDateDir));

        await using (var conn = new SqliteConnection($"Data Source={Path.Combine(badDateDir, "review_schedule.db")};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ReviewCards (WorkspaceId, QuestionId, QuestionKind, IntervalDays, Multiplier, Reps, Lapses, LastReviewedAtUtc, NextDueAtUtc, LastOutcome, IsLeech)
                VALUES ('Session_BadDate', 'q1', 'mcq', 1.0, 2.0, 1, 0, '2026-12-01T00:00:00Z', 'not-a-date', 'Good', 0);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var dashC = new TestConsole();
        var dashExit = await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--json"], dashC, badDateDir);
        Assert.NotEqual(ExitCodes.Success, dashExit);
        Assert.Contains("Storage.DatabaseCorrupted", dashC.StandardError);
        Assert.DoesNotContain("Cli.UnexpectedError", dashC.StandardError);
    }

    private static void TryCleanupExtendedDirectory(string dirPath)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var full = Path.GetFullPath(dirPath);
            var ext = full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full : @"\\?\" + full;
            if (Directory.Exists(ext))
                Directory.Delete(ext, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of Windows reserved/trailing-dot artifacts during Phase 0 red runs.
        }
    }
}

[Collection("CwdTests")]
public sealed class CliSessionBoundaryTests : IDisposable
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
