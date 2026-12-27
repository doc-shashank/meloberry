using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

            var rmC = new TestConsole();
            var rmExit = await CliApplicationRunner.ExecuteAsync(
                ["session", "rm", badId, "--json"],
                rmC,
                nestedAppData);
            Assert.Equal(ExitCodes.ValidationError, rmExit);
            Assert.Contains("Session.InvalidId", rmC.StandardError);
        }

        // R2-3: media assets prune "..\media_victim" must fail with Session.InvalidId and preserve victim file
        var pruneC = new TestConsole();
        var pruneExit = await CliApplicationRunner.ExecuteAsync(
            ["media", "assets", "prune", @"..\media_victim", "--json"],
            pruneC,
            nestedAppData);
        Assert.Equal(ExitCodes.ValidationError, pruneExit);
        Assert.Contains("Session.InvalidId", pruneC.StandardError);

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
        var data = doc.RootElement.GetProperty("error").GetProperty("data");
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

        // 2. R2-4: prime docs refuses to overwrite existing AGENTS.md unless --force
        var primeDir = _fx.SubDir("ow_prime");
        var existingAgents = Path.Combine(primeDir, "AGENTS.md");
        await File.WriteAllTextAsync(existingAgents, "SENTINEL_AGENTS");

        var prFailC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["prime", "docs", "--workspace", primeDir, "--json"], prFailC, _fx.AppDataDir));
        Assert.Contains("File.AlreadyExists", prFailC.StandardError);
        Assert.Equal("SENTINEL_AGENTS", await File.ReadAllTextAsync(existingAgents));

        var prForceC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["prime", "docs", "--workspace", primeDir, "--force", "--json"], prForceC, _fx.AppDataDir));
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

        // First save with new explicit --session -> createdWorkspace == true
        var save1C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", jsonPath, "--session", "Session_ExplicitNew_001", "--json"], save1C, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(save1C.StandardOutput).RootElement.GetProperty("data").GetProperty("createdWorkspace").GetBoolean());

        // Second save with same --session -> createdWorkspace == false
        var save2C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", jsonPath, "--session", "Session_ExplicitNew_001", "--json"], save2C, _fx.AppDataDir));
        Assert.False(JsonDocument.Parse(save2C.StandardOutput).RootElement.GetProperty("data").GetProperty("createdWorkspace").GetBoolean());

        // First build with new explicit --session -> createdWorkspace == true
        var buildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", jsonPath, "--session", "Session_ExplicitBuild_001", "-o", _fx.SubDir("explicit_build_out"), "--json"], buildC, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(buildC.StandardOutput).RootElement.GetProperty("data").GetProperty("createdWorkspace").GetBoolean());
    }

    [Fact]
    public async Task R1_11_R1_12_R1_14_R2_12_Cli_NegativePositionalsPdfHelpAndAppDataValidation()
    {
        // R1-11: negative numeric positional arguments parse as numbers, not unknown options
        var layoutC = new TestConsole();
        var layoutExit = await CliApplicationRunner.ExecuteAsync(
            ["layout", "set", "article", "blockSpacingPx", "-999999", "--json"], layoutC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, layoutExit);
        Assert.DoesNotContain("Unknown option", layoutC.StandardError);

        var maskRmC = new TestConsole();
        var maskRmExit = await CliApplicationRunner.ExecuteAsync(
            ["pdf", "masks", "rm", "Fig_fake", "-1", "--json"], maskRmC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, maskRmExit);
        Assert.DoesNotContain("Unknown option", maskRmC.StandardError);
        Assert.Contains("Invalid 1-based mask index", maskRmC.StandardError);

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
        var revExit = await CliApplicationRunner.ExecuteAsync(["review", "status", "--json"], revC, badReviewDir);
        Assert.NotEqual(ExitCodes.Success, revExit);
        Assert.Contains("Storage.DatabaseCorrupted", revC.StandardError);
        Assert.DoesNotContain("Cli.UnexpectedError", revC.StandardError);

        // 3. Corrupted NextDueAtUtc string in ReviewCards -> review dashboard returns Storage.DatabaseCorrupted (not FormatException)
        var badDateDir = _fx.SubDir("corrupt_review_date");
        var initStatusC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "status", "--json"], initStatusC, badDateDir));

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

    [Fact]
    public async Task R2_1_Cli_AnalyzeLive_BlocksCrossOriginCsrfAndDnsRebindingHostHeaders()
    {
        var webDir = _fx.SubDir("live_csrf_web");
        await File.WriteAllTextAsync(Path.Combine(webDir, "index.html"), "<!doctype html><html><body>ok</body></html>");

        using var provider = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var host = provider.GetRequiredService<ILocalPreviewHost>();
        var console = new ObservableConsole();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var serverTask = host.ServeForLiveAnalysisAsync(webDir, console, noWait: false, json: false, silent: false, cancellationToken: cts.Token);
        try
        {
            var firstLine = await console.WaitForFirstLineAsync(TimeSpan.FromSeconds(5));
            var urlMatch = Regex.Match(firstLine, @"http://[^\s]+/");
            Assert.True(urlMatch.Success, $"Could not parse live analysis URL from: {firstLine}");
            var baseUri = new Uri(urlMatch.Value);

            var validBody = JsonSerializer.Serialize(new
            {
                report = new
                {
                    schemaVersion = "1.0",
                    workspaceId = "Session_LiveCsrf_1",
                    title = "Live CSRF Test",
                    startedAtUtc = "2026-12-01T00:00:00Z",
                    completedAtUtc = "2026-12-01T00:05:00Z",
                    totalDurationMs = 5000,
                    summary = new
                    {
                        totalSlides = 1,
                        gradedTotal = 1,
                        gradedCorrectFirstTry = 1,
                        gradedCorrectFinal = 1,
                        gradedAccuracyPercent = 100.0,
                        flashcardTotal = 0,
                        flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 },
                        articleSlidesViewed = 0
                    },
                    slides = Array.Empty<object>(),
                    weakItemIds = Array.Empty<string>()
                },
                markdown = "# test"
            });

            using var http = new HttpClient { BaseAddress = baseUri };

            // 1. DNS rebinding: GET / with foreign Host header -> 403 Forbidden
            using (var rebindReq = new HttpRequestMessage(HttpMethod.Get, "/"))
            {
                rebindReq.Headers.Host = "evil.attacker.example";
                var rebindResp = await http.SendAsync(rebindReq);
                Assert.Equal(HttpStatusCode.Forbidden, rebindResp.StatusCode);
            }

            // 2. CORS simple-request CSRF: POST /api/analysis with Origin: https://evil.example & Content-Type: text/plain
            using (var csrfPlainReq = new HttpRequestMessage(HttpMethod.Post, "/api/analysis"))
            {
                csrfPlainReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
                csrfPlainReq.Content = new StringContent(validBody, Encoding.UTF8, "text/plain");
                var csrfPlainResp = await http.SendAsync(csrfPlainReq);
                Assert.True(
                    csrfPlainResp.StatusCode is HttpStatusCode.UnsupportedMediaType or HttpStatusCode.Forbidden,
                    $"Expected 415 or 403 for cross-origin text/plain CSRF, got {(int)csrfPlainResp.StatusCode}.");
            }

            await Task.Delay(100);
            Assert.False(serverTask.IsCompleted, "Cross-origin text/plain CSRF must NOT terminate analyze live.");
            var reportsDir = Path.Combine(webDir, "reports");
            Assert.False(Directory.Exists(reportsDir) && Directory.EnumerateFiles(reportsDir).Any(), "CSRF request must NOT write files into reports/.");

            // 3. Cross-origin application/json POST -> 403 Forbidden, server stays alive
            using (var csrfJsonReq = new HttpRequestMessage(HttpMethod.Post, "/api/analysis"))
            {
                csrfJsonReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
                csrfJsonReq.Content = new StringContent(validBody, Encoding.UTF8, "application/json");
                var csrfJsonResp = await http.SendAsync(csrfJsonReq);
                Assert.Equal(HttpStatusCode.Forbidden, csrfJsonResp.StatusCode);
            }

            await Task.Delay(100);
            Assert.False(serverTask.IsCompleted, "Cross-origin JSON POST must NOT terminate analyze live.");

            // 4. Legitimate same-origin application/json POST -> 200 OK and exits cleanly
            using (var validReq = new HttpRequestMessage(HttpMethod.Post, "/api/analysis"))
            {
                validReq.Headers.TryAddWithoutValidation("Origin", baseUri.GetLeftPart(UriPartial.Authority));
                validReq.Content = new StringContent(validBody, Encoding.UTF8, "application/json");
                validReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                var validResp = await http.SendAsync(validReq);
                Assert.Equal(HttpStatusCode.OK, validResp.StatusCode);
            }

            Assert.Equal(ExitCodes.Success, await serverTask.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            cts.Cancel();
            if (!serverTask.IsCompleted)
            {
                try { await serverTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }
        }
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

    private sealed class ObservableConsole : IConsole
    {
        private readonly LineCapturingWriter _out = new();
        private readonly StringWriter _err = new();

        public TextWriter Out => _out;
        public TextWriter Error => _err;
        public TextReader In => TextReader.Null;

        public Task<string> WaitForFirstLineAsync(TimeSpan timeout) => _out.WaitForFirstLineAsync(timeout);

        private sealed class LineCapturingWriter : TextWriter
        {
            private readonly StringBuilder _buffer = new();
            private readonly TaskCompletionSource<string> _firstLine = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                lock (_buffer)
                {
                    _buffer.Append(value);
                    if (value == '\n')
                        _firstLine.TrySetResult(_buffer.ToString().Trim());
                }
            }

            public override void Write(string? value)
            {
                if (value is null) return;
                lock (_buffer)
                {
                    _buffer.Append(value);
                    if (value.Contains('\n'))
                        _firstLine.TrySetResult(_buffer.ToString().Split('\n')[0].Trim());
                }
            }

            public override void WriteLine(string? value)
            {
                lock (_buffer)
                {
                    _buffer.AppendLine(value);
                    _firstLine.TrySetResult(_buffer.ToString().Split('\n')[0].Trim());
                }
            }

            public async Task<string> WaitForFirstLineAsync(TimeSpan timeout)
            {
                using var cts = new CancellationTokenSource(timeout);
                using var reg = cts.Token.Register(() => _firstLine.TrySetCanceled());
                return await _firstLine.Task;
            }
        }
    }
}
