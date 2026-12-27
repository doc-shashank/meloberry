using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliQaRemediationRegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_qa_remediation");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PerSubcommandValidation_RejectsCrossSubcommandOptions_AndAppDataConflict()
    {
        var c1 = new TestConsole();
        var exit1 = await CliApplicationRunner.ExecuteAsync(["pdf", "runtime", "status", "--obfuscate-labels", "--json"], c1, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, exit1);
        Assert.Contains("Cli.UnsupportedOption", c1.StandardError);

        var c2 = new TestConsole();
        var exit2 = await CliApplicationRunner.ExecuteAsync(["session", "list", "--single-file", "--json"], c2, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, exit2);
        Assert.Contains("Cli.UnsupportedOption", c2.StandardError);

        var c3 = new TestConsole();
        var exit3 = await CliApplicationRunner.ExecuteAsync(
            ["version", "--app-data", _fx.SubDir("a1"), "--app-data-temp", _fx.SubDir("a2"), "--json"], c3);
        Assert.Equal(ExitCodes.ValidationError, exit3);
        Assert.Contains("Cli.InvalidArgs", c3.StandardError);
    }

    [Fact]
    public async Task CheckAndSessionSave_SupportCanonicalSessionJson_And_CanonicalErrorExitCodes()
    {
        var ws = _fx.SubDir("bp_ws");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Blueprint Session",
              "components": [
                {
                  "id": "quiz_1",
                  "kind": "quiz",
                  "title": "Check",
                  "specs": [
                    { "id": "m1", "topic": "mcq", "data": { "text": "Q?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                  ]
                }
              ]
            }
            """);

        var cBp = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", irPath, "--json"], cBp, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cBp.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("isReady").GetBoolean());
        }

        // Missing file -> Exit 3 (File.NotFound)
        var cMissing = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", Path.Combine(ws, "missing.json"), "--json"], cMissing, _fx.AppDataDir));
        Assert.Contains("File.NotFound", cMissing.StandardError);

        // Missing image -> Exit 3 (Asset.NotFound)
        var badImgPath = Path.Combine(ws, "missing_img.json");
        await File.WriteAllTextAsync(badImgPath, """
            {
              "schemaVersion": "0.0",
              "title": "Missing Img",
              "components": [{ "id": "art_1", "kind": "article", "title": "A", "specs": [{ "id": "img_1", "topic": "image", "data": { "imagePath": "assets/nope.png" } }] }]
            }
            """);
        var cImg = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", badImgPath, "--json"], cImg, _fx.AppDataDir));
        Assert.Contains("Asset.NotFound", cImg.StandardError);

        // Path traversal -> Exit 2 (Asset.InvalidPath)
        var travPath = Path.Combine(ws, "trav_img.json");
        await File.WriteAllTextAsync(travPath, """
            {
              "schemaVersion": "0.0",
              "title": "Traversal Img",
              "components": [{ "id": "art_1", "kind": "article", "title": "A", "specs": [{ "id": "img_1", "topic": "image", "data": { "imagePath": "../../secret.png" } }] }]
            }
            """);
        var cTrav = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", travPath, "--json"], cTrav, _fx.AppDataDir));
        Assert.Contains("Asset.InvalidPath", cTrav.StandardError);
    }

    [Fact]
    public async Task SpecIconsCompact_And_ReviewConfigWork()
    {
        // 1. spec --icons --json emits compact mode=icons without bloating all 27 schemas
        var sIcons = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "--icons", "--json"], sIcons, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(sIcons.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("icons", data.GetProperty("mode").GetString());
            Assert.False(data.TryGetProperty("schemas", out _));
            Assert.True(data.TryGetProperty("icons", out _));
        }

        // 2. review config --leech-threshold
        var rCfg = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "config", "--leech-threshold", "5", "--json"], rCfg, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(rCfg.StandardOutput))
        {
            Assert.Equal(5, doc.RootElement.GetProperty("data").GetProperty("leechThreshold").GetInt32());
        }
    }

    [Fact]
    public async Task PkgImport_DefaultsToManagedSessionsDir_NotCwd()
    {
        var ws = _fx.SubDir("pkg_imp_ws");
        var cwdDir = _fx.SubDir("pkg_imp_cwd");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Import Default Test",
              "components": [{ "id": "a1", "kind": "article", "title": "A", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Hello." } }] }]
            }
            """);

        var buildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", irPath, "-o", Path.Combine(ws, "web"), "--save-session", "--json"], buildC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(buildC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var pkgPath = Path.Combine(ws, "out.mbypkg");
        var expC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sessionId, "--platform", "desktop", "-o", pkgPath, "--json"], expC, _fx.AppDataDir));

        using var cwd = _fx.PushCwd(cwdDir);
        var impC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "import", pkgPath, "--copy", "--json"], impC, _fx.AppDataDir));

        var importedDir = JsonDocument.Parse(impC.StandardOutput).RootElement.GetProperty("data").GetProperty("storageDirectory").GetString()!;
        var expectedSessionsRoot = Path.Combine(_fx.AppDataDir, "sessions");
        Assert.StartsWith(Path.GetFullPath(expectedSessionsRoot), Path.GetFullPath(importedDir), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetDirectories(cwdDir));
    }

    [Fact]
    public async Task ReviewInsights_ResolvesSessionWorkbench_ExcludesMasteredCards_And_PairsGroupedArticles()
    {
        var ws = _fx.SubDir("insights_ws");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Grouped Deck Insights",
              "components": [
                { "id": "art_acute", "kind": "article", "title": "Acute Inflammation", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Acute text." } }] },
                { "id": "art_repair", "kind": "article", "title": "Tissue Repair", "specs": [{ "id": "t2", "topic": "text", "data": { "text": "Repair text." } }] },
                { "id": "quiz_acute", "kind": "quiz", "title": "Acute Quiz", "specs": [
                  { "id": "q_weak", "topic": "mcq", "data": { "text": "Weak acute question?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } },
                  { "id": "q_mastered", "topic": "mcq", "data": { "text": "Mastered acute question?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                ] },
                { "id": "quiz_repair", "kind": "quiz", "title": "Repair Quiz", "specs": [
                  { "id": "q_rep", "topic": "mcq", "data": { "text": "Repair question?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                ] }
              ]
            }
            """);

        var saveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "save", irPath, "--json"], saveC, _fx.AppDataDir));
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var checkedOutDir = _fx.SubDir("insights_workbench");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "checkout", sid, "-o", checkedOutDir, "--json"], new TestConsole(), _fx.AppDataDir));

        var now = DateTimeOffset.UtcNow;
        var report = new SessionAnalysisReport(
            "1.0", sid, "Grouped Deck Insights",
            now.AddMinutes(-5).ToString("O"), now.ToString("O"), 300_000,
            new SessionAnalysisSummary(3, 1, 2, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            [
                new SlideAnalysisEntry(1, "s_1", "mcq", 5000, 1, 1, [2], [1], false, false, RefKey: "q_weak"),
                new SlideAnalysisEntry(2, "s_2", "mcq", 3000, 1, 0, [1], [1], true, true, RefKey: "q_mastered"),
                new SlideAnalysisEntry(3, "s_3", "mcq", 6000, 1, 1, [2], [1], false, false, RefKey: "q_rep")
            ],
            ["s_1", "s_3"]);

        var repPath = Path.Combine(ws, "run.analysis.json");
        await File.WriteAllTextAsync(repPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["analyze", "ingest", repPath, "--json"], new TestConsole(), _fx.AppDataDir));

        // Resolve via checked-out workbench pointer (.meloberry-session)
        var insC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "insights", "--workspace", checkedOutDir, "--json"], insC, _fx.AppDataDir));
        using var doc = JsonDocument.Parse(insC.StandardOutput);
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(sid, data.GetProperty("workspaceFilter").GetString());
        var items = data.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        var refs = new Dictionary<string, string?>();
        foreach (var item in items.EnumerateArray())
            refs[item.GetProperty("refKey").GetString()!] = item.TryGetProperty("pairedArticleTitle", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

        Assert.DoesNotContain("q_mastered", refs.Keys);
        Assert.Equal("Acute Inflammation", refs["q_weak"]);
        Assert.Equal("Tissue Repair", refs["q_rep"]);
    }
}
