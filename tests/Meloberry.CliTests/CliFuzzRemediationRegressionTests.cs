using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliFuzzRemediationRegressionTests : IDisposable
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
