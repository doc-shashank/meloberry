using System.IO.Compression;
using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliPhase6To8RegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_phase6_8");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase6_PackagingIntegrity_CoursePackEdit_BuildPreview_Verify_And_SessionDiagnostics()
    {
        var srcDir = _fx.SubDir("p6_src");
        var ir1 = Path.Combine(srcDir, "s1.json");
        var ir2 = Path.Combine(srcDir, "s2.json");
        const string validIrTemplate = """
            {
              "schemaVersion": "0.0",
              "title": "__TITLE__",
              "components": [
                {
                  "id": "art_1",
                  "kind": "article",
                  "title": "Notes",
                  "specs": [
                    { "id": "txt_1", "topic": "text", "data": { "text": "Deterministic study content." } }
                  ]
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(ir1, validIrTemplate.Replace("__TITLE__", "Session One"));
        await File.WriteAllTextAsync(ir2, validIrTemplate.Replace("__TITLE__", "Session Two"));

        using var cwd = _fx.PushCwd(_fx.SubDir("p6_cwd"));

        // Build two persisted sessions
        var b1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", _fx.SubDir("web1"), "--save-session", "--json"], b1, _fx.AppDataDir));
        var sid1 = JsonDocument.Parse(b1.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var b2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir2, "-o", _fx.SubDir("web2"), "--save-session", "--json"], b2, _fx.AppDataDir));
        var sid2 = JsonDocument.Parse(b2.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        // VER-85: duplicate session IDs in pkg export rejected
        var dupExportC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid1, sid1, "-o", Path.Combine(_fx.TempRoot, "dup.mbypkg"), "--json"], dupExportC, _fx.AppDataDir));
        Assert.Contains("Package.DuplicateSessionId", dupExportC.StandardError);

        // Export single session package + verify inspect passes
        var singlePkg = Path.Combine(_fx.TempRoot, "single.mbypkg");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid1, "-o", singlePkg, "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "inspect", singlePkg, "--json"], new TestConsole(), _fx.AppDataDir));

        // VER-17: tampered workspace.json causes pkg inspect to exit 2 (Package.IntegrityFailed) with payload in error.data
        var tamperedWsPkg = Path.Combine(_fx.TempRoot, "tampered_ws.mbypkg");
        await WorkspaceTestFixture.MutateZipAsync(singlePkg, tamperedWsPkg, async zip =>
        {
            var raw = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json");
            await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, "workspace.json", raw.Replace("Session One", "Hacked One"));
        });
        var inspTamperedWsC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "inspect", tamperedWsPkg, "--json"], inspTamperedWsC, _fx.AppDataDir));
        Assert.Equal(string.Empty, inspTamperedWsC.StandardOutput.Trim());
        using (var errDoc = JsonDocument.Parse(inspTamperedWsC.StandardError))
        {
            Assert.False(errDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("Package.IntegrityFailed", errDoc.RootElement.GetProperty("error").GetProperty("code").GetString());
            Assert.False(errDoc.RootElement.GetProperty("data").GetProperty("integrityVerified").GetBoolean());
        }

        // VER-85: tampered manifest.json metadata (preview.title) also fails pkg inspect with exit 2
        var tamperedManifestPkg = Path.Combine(_fx.TempRoot, "tampered_manifest.mbypkg");
        await WorkspaceTestFixture.MutateZipAsync(singlePkg, tamperedManifestPkg, async zip =>
        {
            var raw = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "manifest.json");
            await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, "manifest.json", raw.Replace("Session One", "Spoofed Title"));
        });
        var inspTamperedManifestC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "inspect", tamperedManifestPkg, "--json"], inspTamperedManifestC, _fx.AppDataDir));
        Assert.Contains("Package.IntegrityFailed", inspTamperedManifestC.StandardError);

        // VER-16: Course Pack rejected cleanly by pkg open-for-edit without leaking workspace
        var coursePkg = Path.Combine(_fx.TempRoot, "course.mbypkg");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid1, sid2, "--title", "Dual Pack", "-o", coursePkg, "--json"], new TestConsole(), _fx.AppDataDir));
        var openCourseWs = Path.Combine(_fx.TempRoot, "should_not_create_course_edit");
        var openCourseC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "open-for-edit", coursePkg, "--workspace", openCourseWs, "--json"], openCourseC, _fx.AppDataDir));
        Assert.Contains("Package.CoursePackUnsupportedForSingleEdit", openCourseC.StandardError);
        Assert.False(Directory.Exists(openCourseWs));

        // VER-51 & VER-85: build --single-file --preview --no-wait --json succeeds and merges build + preview metadata
        var singleHtml = Path.Combine(_fx.TempRoot, "portable_preview.html");
        var prevC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", singleHtml, "--single-file", "--preview", "--no-wait", "--json"], prevC, _fx.AppDataDir));
        using (var prevDoc = JsonDocument.Parse(prevC.StandardOutput))
        {
            var data = prevDoc.RootElement.GetProperty("data");
            Assert.True(data.TryGetProperty("targetId", out _));
            Assert.True(data.TryGetProperty("webOutputPath", out _));
            Assert.StartsWith("http://127.0.0.1:", data.GetProperty("url").GetString());
            Assert.Equal("preview", data.GetProperty("mode").GetString());
        }

        // VER-53: build <sid> --sync-draft writes draft.json into the session's StorageDirectory, not CWD
        var syncBuildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", sid1, "-o", _fx.SubDir("web1_sync"), "--sync-draft", "--json"], syncBuildC, _fx.AppDataDir));
        Assert.False(File.Exists(Path.Combine(Directory.GetCurrentDirectory(), ".meloberry", "draft.json")));
        var s1Dir = Path.Combine(_fx.AppDataDir, "sessions", sid1);
        Assert.True(File.Exists(Path.Combine(s1Dir, ".meloberry", "draft.json")));

        // VER-52: verify --static-only fails on sabotaged index.html stripped of <script>/<link> tags
        var sabWebDir = _fx.SubDir("sabotaged_web");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", sabWebDir, "--json"], new TestConsole(), _fx.AppDataDir));
        await File.WriteAllTextAsync(Path.Combine(sabWebDir, "index.html"), "<!doctype html><html><body><h1>Empty</h1></body></html>");
        var sabVerifyC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["verify", sabWebDir, "--static-only", "--json"], sabVerifyC, _fx.AppDataDir));
        Assert.Contains("styles.css", sabVerifyC.StandardError);
        Assert.Contains("app.js", sabVerifyC.StandardError);

        // VER-56: invalid MBY_BROWSER_PATH fails instead of silently falling back
        var prevBrowserEnv = Environment.GetEnvironmentVariable("MBY_BROWSER_PATH");
        try
        {
            Environment.SetEnvironmentVariable("MBY_BROWSER_PATH", Path.Combine(_fx.TempRoot, "nonexistent_browser.exe"));
            var badBrowserC = new TestConsole();
            Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
                ["verify", _fx.SubDir("web1"), "--json"], badBrowserC, _fx.AppDataDir));
            Assert.Contains("Verify.BrowserNotFound", badBrowserC.StandardError);
            Assert.Contains("MBY_BROWSER_PATH", badBrowserC.StandardError);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_BROWSER_PATH", prevBrowserEnv);
        }

        // VER-66 & VER-88: session create validates preset & title before creating directories
        var sessionsRoot = Path.Combine(_fx.AppDataDir, "sessions");
        var beforeCount = Directory.Exists(sessionsRoot) ? Directory.GetDirectories(sessionsRoot).Length : 0;
        var badPresetC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Test", "--topic", "Preset", "--preset", "no_such_preset", "--json"], badPresetC, _fx.AppDataDir));
        var badTitleC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Test", "--topic", "Title", "--title", "../../evil", "--json"], badTitleC, _fx.AppDataDir));
        Assert.Contains("Session.InvalidTitle", badTitleC.StandardError);
        var afterCount = Directory.Exists(sessionsRoot) ? Directory.GetDirectories(sessionsRoot).Length : 0;
        Assert.Equal(beforeCount, afterCount);

        // VER-70 & VER-71: draft-only session returns Session.NotPublished on census/check session, and missing storage is detected
        var draftOnlyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Test", "--topic", "DraftOnly", "--title", "Draft Only", "--json"], draftOnlyC, _fx.AppDataDir));
        var draftSid = JsonDocument.Parse(draftOnlyC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var censusDraftC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "census", draftSid, "--json"], censusDraftC, _fx.AppDataDir));
        Assert.Contains("Session.NotPublished", censusDraftC.StandardError);

        var checkDraftSessC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["check", "session", draftSid, "--json"], checkDraftSessC, _fx.AppDataDir));
        Assert.Contains("Session.NotPublished", checkDraftSessC.StandardError);

        Directory.Delete(Path.Combine(sessionsRoot, draftSid), recursive: true);
        var infoMissingDirC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "info", draftSid, "--json"], infoMissingDirC, _fx.AppDataDir));
        using (var infoDoc = JsonDocument.Parse(infoMissingDirC.StandardOutput))
        {
            var data = infoDoc.RootElement.GetProperty("data");
            Assert.Equal(draftSid, data.GetProperty("sessionId").GetString());
            Assert.Contains("missing on disk", data.GetProperty("diagnosticError").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        var renameMissingDirC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "rename", draftSid, "--title", "Renamed", "--json"], renameMissingDirC, _fx.AppDataDir));
        Assert.Contains("Session.StorageMissing", renameMissingDirC.StandardError);

        // VER-84: check draft rejects conflicting target flags and reports Draft.NotFound when draft.json missing
        var emptyDir = _fx.SubDir("no_draft_dir");
        var checkConflictC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["check", "draft", "--session", sid1, "--workspace", emptyDir, "--json"], checkConflictC, _fx.AppDataDir));

        var checkMissingDraftC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["check", "draft", "--workspace", emptyDir, "--json"], checkMissingDraftC, _fx.AppDataDir));
        Assert.Contains("Draft.NotFound", checkMissingDraftC.StandardError);
    }

    [Fact]
    public async Task Phase7And8_SpecAnalyzeRoundTrip_TopicParity_Prime_Review_And_HelpCopy()
    {
        // VER-12: round-trip example from 'spec analyze --json' into 'analyze ingest -' yields cardsUpdated > 0
        var specAnalyzeC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "analyze", "--json"], specAnalyzeC, _fx.AppDataDir));
        string analyzeExampleJson;
        using (var doc = JsonDocument.Parse(specAnalyzeC.StandardOutput))
        {
            var schema = doc.RootElement.GetProperty("data").GetProperty("schemas")[0];
            analyzeExampleJson = schema.GetProperty("example").GetRawText();
        }

        var ingestExC = new TestConsole(analyzeExampleJson);
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["analyze", "ingest", "-", "--json"], ingestExC, _fx.AppDataDir));
        using (var ingDoc = JsonDocument.Parse(ingestExC.StandardOutput))
        {
            Assert.True(ingDoc.RootElement.GetProperty("data").GetProperty("cardsUpdated").GetInt32() > 0);
        }

        // VER-13: spec pkg reflects actual CLI subcommands (no export-course)
        var specPkgC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "pkg", "--json"], specPkgC, _fx.AppDataDir));
        Assert.Contains("open-for-edit", specPkgC.StandardOutput);
        Assert.DoesNotContain("export-course", specPkgC.StandardOutput);

        // VER-29: bare spec & prime docs expose all 27 topics including 'layouts'
        var bareSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "--quiet", "--json"], bareSpecC, _fx.AppDataDir));
        var specTopics = JsonDocument.Parse(bareSpecC.StandardOutput).RootElement
            .GetProperty("data").GetProperty("topics").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Contains("layouts", specTopics);
        Assert.Equal(27, specTopics.Count);

        var docsWs = _fx.SubDir("prime_docs_ws");
        var customAgents = Path.Combine(docsWs, "CUSTOM_GUIDE.md");
        var primeDocsC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["prime", "docs", "--workspace", docsWs, "-o", customAgents, "--json"], primeDocsC, _fx.AppDataDir));
        using (var primeDoc = JsonDocument.Parse(primeDocsC.StandardOutput))
        {
            var data = primeDoc.RootElement.GetProperty("data");
            Assert.Equal(27, data.GetProperty("specTopics").GetArrayLength());
            // VER-26: exportedFiles[0] reports actual custom output filename, not hardcoded AGENTS.md
            Assert.Equal("CUSTOM_GUIDE.md", data.GetProperty("exportedFiles")[0].GetString());
            Assert.Contains("CUSTOM_GUIDE.md", data.GetProperty("guide").GetString());
        }

        // VER-27, VER-28, VER-61: spec human --schema + topic, empty topic, invalid subtype
        var specSchemaTopicC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "mcq", "--schema"], specSchemaTopicC, _fx.AppDataDir));
        Assert.Contains("[mcq]", specSchemaTopicC.StandardOutput);
        Assert.Contains("sessionIrJsonSchema", specSchemaTopicC.StandardOutput);

        var emptyTopicC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["spec", "", "--json"], emptyTopicC, _fx.AppDataDir));
        Assert.Contains("Schema.InvalidTopic", emptyTopicC.StandardError);

        var badSubtypeC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["spec", "mcq", "--subtype", "totally_bogus", "--json"], badSubtypeC, _fx.AppDataDir));
        Assert.Contains("Schema.UnknownSubtype", badSubtypeC.StandardError);

        // VER-31, VER-32, VER-57, VER-88: prime prompt mode/role/plain-text/direct-invalid checks
        var promptWs = _fx.SubDir("prompt_ws");
        var addCompC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "comp", "add", "quiz", "--title", "Q", "--workspace", promptWs, "--json"], addCompC, _fx.AppDataDir));
        var qCompId = JsonDocument.Parse(addCompC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetComponentId").GetString()!;
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", qCompId, "mcq", "--workspace", promptWs, "--data", """{"text":"Bad MCQ","options":[{"text":"Only 1","isCorrect":true}]}""", "--json"], new TestConsole(), _fx.AppDataDir));

        var emptyModeC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["prime", "prompt", "--workspace", promptWs, "--mode", "", "--json"], emptyModeC, _fx.AppDataDir));

        var untrimmedModeC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["prime", "prompt", "--workspace", promptWs, "--mode", " direct ", "--json"], untrimmedModeC, _fx.AppDataDir));

        var roleDirectC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["prime", "prompt", "--workspace", promptWs, "--mode", "direct", "--role", "Cardiologist", "--json"], roleDirectC, _fx.AppDataDir));

        var directInvalidC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["prime", "prompt", "--workspace", promptWs, "--mode", "direct", "--plain-text", "--json"], directInvalidC, _fx.AppDataDir));
        using (var pDoc = JsonDocument.Parse(directInvalidC.StandardOutput))
        {
            var data = pDoc.RootElement.GetProperty("data");
            var pt = data.GetProperty("plainText").GetString()!;
            Assert.Equal(pt.Length, data.GetProperty("characterCount").GetInt32());
            Assert.Contains("1 invalid", pt);
            Assert.Contains("[INVALID CONTENT]", pt);
            Assert.Contains("- [!]", pt);
        }

        // VER-81: analyze ingest <dir> exits 2 when any file fails
        var batchAnalysisDir = _fx.SubDir("batch_analysis_dir");
        await File.WriteAllTextAsync(Path.Combine(batchAnalysisDir, "broken.analysis.json"), "{ not valid json");
        var batchIngestC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["analyze", "ingest", batchAnalysisDir, "--json"], batchIngestC, _fx.AppDataDir));
        Assert.Contains("Analytics.PartialIngestFailure", batchIngestC.StandardError);

        // VER-50, VER-54, VER-83: review option conflicts, empty -o, past date & missing session on exam/reconcile
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "build", "--cram", "--kind", "mcq", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "build", "--leeches-only", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "export", "-o", "", "--json"], new TestConsole(), _fx.AppDataDir));

        var pastExamC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "exam", "set", "Session_20261201_120000_001", "--name", "Old Exam", "--date", "2020-01-01", "--json"], pastExamC, _fx.AppDataDir));
        Assert.Contains("Analytics.PastExamDate", pastExamC.StandardError);

        var futureDate = DateTimeOffset.UtcNow.AddDays(30).ToString("yyyy-MM-dd");
        var missingExamSetC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["review", "exam", "set", "Session_NOPE", "--name", "Future Exam", "--date", futureDate, "--json"], missingExamSetC, _fx.AppDataDir));

        var missingExamRmC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["review", "exam", "rm", "Session_NOPE", "--json"], missingExamRmC, _fx.AppDataDir));
        Assert.Contains("Analytics.ExamTargetNotFound", missingExamRmC.StandardError);

        var missingRecC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["review", "reconcile", "Session_NOPE", "--json"], missingRecC, _fx.AppDataDir));

        // VER-88: review insights --quiet --prompt preserves remediationPrompt
        var qPromptC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["review", "insights", "--quiet", "--prompt", "--json"], qPromptC, _fx.AppDataDir));
        using (var qDoc = JsonDocument.Parse(qPromptC.StandardOutput))
        {
            Assert.True(qDoc.RootElement.GetProperty("data").TryGetProperty("remediationPrompt", out _));
        }

        // Phase 8 help & error copy checks (VER-14, VER-63, VER-64, VER-65, VER-73, VER-77)
        var draftHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["help", "draft", "--json", "--verbose"], draftHelpC, _fx.AppDataDir));
        Assert.DoesNotContain("--use-pdf <true|false>", draftHelpC.StandardOutput);
        Assert.Contains("--no-use-pdf", draftHelpC.StandardOutput);
        Assert.DoesNotContain("targetIndex", draftHelpC.StandardOutput);

        var sessionHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["help", "session", "--json", "--verbose"], sessionHelpC, _fx.AppDataDir));
        Assert.DoesNotContain("--dir <folder>", sessionHelpC.StandardOutput);
        Assert.Contains("#c1", sessionHelpC.StandardOutput);

        var checkHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["help", "check", "session", "--json"], checkHelpC, _fx.AppDataDir));
        Assert.Contains("#c1", checkHelpC.StandardOutput);

        var mediaHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["help", "media", "--json", "--verbose"], mediaHelpC, _fx.AppDataDir));
        Assert.DoesNotContain("--prune", mediaHelpC.StandardOutput);
        Assert.Contains("media assets prune", mediaHelpC.StandardOutput);

        var presetBadSubC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["preset", "bogus", "--json"], presetBadSubC, _fx.AppDataDir));
        Assert.DoesNotContain("'save'", presetBadSubC.StandardError);
    }
}
