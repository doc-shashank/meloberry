using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class AssetMarkdownTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_asset_md");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task AddAsset_MarkdownAndAuto_Deduplicates_RejectsEmptyOrBinary_AndRollsBackStagedFile()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var addAsset = scope.ServiceProvider.GetRequiredService<AddAssetHandler>();

        var srcDir = _fx.SubDir("md_src");
        var stageDir = _fx.SubDir("md_stage");

        var noteFile = Path.Combine(srcDir, "chapter1.md");
        await File.WriteAllTextAsync(noteFile, "# Chapter 1\n\nDetailed study notes.");

        // 1. Explicit --kind markdown stages into notes/<stem>_<hash8>.md and deduplicates
        var first = await addAsset.HandleAsync(new AddAssetCommand(null, noteFile, stageDir, Kind: "markdown"));
        Assert.True(first.IsSuccess, first.Error?.Description);
        Assert.False(first.Value.AlreadyExisted);
        Assert.StartsWith("notes/chapter1_", first.Value.RelativeAssetPath);
        Assert.EndsWith(".md", first.Value.RelativeAssetPath);
        Assert.True(File.Exists(first.Value.FullPath));

        var second = await addAsset.HandleAsync(new AddAssetCommand(null, noteFile, stageDir, Kind: "auto"));
        Assert.True(second.IsSuccess, second.Error?.Description);
        Assert.True(second.Value.AlreadyExisted);
        Assert.Equal(first.Value.RelativeAssetPath, second.Value.RelativeAssetPath);

        // 2. Reject 0-byte markdown file
        var emptyMd = Path.Combine(srcDir, "empty.md");
        await File.WriteAllTextAsync(emptyMd, string.Empty);
        var emptyRes = await addAsset.HandleAsync(new AddAssetCommand(null, emptyMd, stageDir, Kind: "markdown"));
        Assert.False(emptyRes.IsSuccess);
        Assert.Equal("File.Empty", emptyRes.Error!.Code);

        // 3. Reject binary file disguised as .md
        var binMd = Path.Combine(srcDir, "corrupt.md");
        await File.WriteAllBytesAsync(binMd, [0x00, 0xFF, 0xFE, 0x00, 0x89]);
        var binRes = await addAsset.HandleAsync(new AddAssetCommand(null, binMd, stageDir, Kind: "markdown"));
        Assert.False(binRes.IsSuccess);
        Assert.Equal("File.InvalidMarkdown", binRes.Error!.Code);

        // 4. Reject default --kind image on .md file (preserves existing behavior)
        var defaultKindRes = await addAsset.HandleAsync(new AddAssetCommand(null, noteFile, stageDir));
        Assert.False(defaultKindRes.IsSuccess);
        Assert.Equal("File.InvalidImage", defaultKindRes.Error!.Code);
    }

    [Fact]
    public async Task DiscoverWebApps_SingleBundleDirectory_CountsAnalysisReportsAndExcludesVerifyLatestJson()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var discover = scope.ServiceProvider.GetRequiredService<DiscoverWebAppsHandler>();

        var singleBundle = _fx.SubDir("single_webapp_bundle");
        await File.WriteAllTextAsync(Path.Combine(singleBundle, "index.html"), "<html></html>");
        await File.WriteAllTextAsync(Path.Combine(singleBundle, "app.js"), "console.log('ok');");

        var reportsDir = Path.Combine(singleBundle, "reports");
        Directory.CreateDirectory(reportsDir);

        await File.WriteAllTextAsync(Path.Combine(reportsDir, "verify.latest.json"), """{"passed":true}""");
        await File.WriteAllTextAsync(Path.Combine(reportsDir, "run1.analysis.json"), """
        {
          "schemaVersion": "0.0",
          "workspaceId": "Session_20261129_100000_000",
          "title": "Single Bundle",
          "startedAtUtc": "2026-11-29T09:00:00Z",
          "completedAtUtc": "2026-11-29T09:05:00Z",
          "totalDurationMs": 1000,
          "summary": { "totalSlides": 1, "mcqTotal": 0, "mcqCorrectFirstTry": 0, "mcqCorrectFinal": 0, "mcqAccuracyPercent": 0, "flashcardTotal": 0, "flashcardKnown": 0, "flashcardNeedsReview": 0, "articleSlidesViewed": 1 },
          "slides": [],
          "weakItemIds": []
        }
        """);

        var discovered = await discover.DiscoverWebAppsAsync(singleBundle);
        Assert.True(discovered.IsSuccess, discovered.Error?.Description);
        var item = Assert.Single(discovered.Value);
        Assert.Equal(Path.GetFullPath(singleBundle), Path.GetFullPath(item.Path));
        Assert.Equal(1, item.ReportCount);
        Assert.Equal("2026-11-29T09:05:00Z", item.LatestCompletedAtUtc);
    }

    [Fact]
    public async Task DiscoverWebApps_ScansReportsDirectoryOnly_AndIgnoresMalformedReports()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var discover = scope.ServiceProvider.GetRequiredService<DiscoverWebAppsHandler>();

        var bundleDir = _fx.SubDir("root_and_reports_bundle");
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "index.html"), "<html></html>");
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "app.js"), "console.log('ok');");

        // Root-level analysis files are ignored (only reports/*.analysis.json is canonical)
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "root_run.analysis.json"), """
        {
          "schemaVersion": "0.0",
          "workspaceId": "Session_20261129_100000_000",
          "title": "Bundle",
          "startedAtUtc": "2026-11-29T08:00:00Z",
          "completedAtUtc": "2026-11-29T08:05:00Z",
          "totalDurationMs": 1000,
          "summary": { "totalSlides": 1, "mcqTotal": 1, "mcqCorrectFirstTry": 1, "mcqCorrectFinal": 1, "mcqAccuracyPercent": 100, "flashcardTotal": 0, "flashcardKnown": 0, "flashcardNeedsReview": 0, "articleSlidesViewed": 0 },
          "slides": [],
          "weakItemIds": []
        }
        """);

        var reportsDir = Path.Combine(bundleDir, "reports");
        Directory.CreateDirectory(reportsDir);
        // Malformed analysis file in reports/ must be ignored rather than inflating reportCount
        await File.WriteAllTextAsync(Path.Combine(reportsDir, "corrupt.analysis.json"), "{bad json");
        await File.WriteAllTextAsync(Path.Combine(reportsDir, "sub_run.analysis.json"), """
        {
          "schemaVersion": "0.0",
          "workspaceId": "Session_20261129_100000_000",
          "title": "Bundle",
          "startedAtUtc": "2026-11-29T10:00:00Z",
          "completedAtUtc": "2026-11-29T10:15:00Z",
          "totalDurationMs": 1500,
          "summary": { "totalSlides": 1, "mcqTotal": 1, "mcqCorrectFirstTry": 1, "mcqCorrectFinal": 1, "mcqAccuracyPercent": 100, "flashcardTotal": 0, "flashcardKnown": 0, "flashcardNeedsReview": 0, "articleSlidesViewed": 0 },
          "slides": [],
          "weakItemIds": []
        }
        """);

        var discovered = await discover.DiscoverWebAppsAsync(bundleDir);
        Assert.True(discovered.IsSuccess, discovered.Error?.Description);
        var item = Assert.Single(discovered.Value);
        Assert.Equal(1, item.ReportCount);
        Assert.Equal("2026-11-29T10:15:00Z", item.LatestCompletedAtUtc);
    }
}

public sealed class FileContentInspectorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mby_inspector_{Guid.NewGuid():N}");
    private readonly FileContentInspector _inspector = new();

    public FileContentInspectorTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }, ".png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 }, ".jpg")]
    [InlineData(new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x01, 0x00 }, ".gif")]
    [InlineData(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P' }, ".webp")]
    [InlineData(new byte[] { (byte)'B', (byte)'M', 0x20, 0x00 }, ".bmp")]
    public async Task CopyAndVerifyImageAsync_DetectsImagesByMagicBytes_WithoutFileExtension(byte[] headerBytes, string expectedExt)
    {
        var fileWithoutExt = Path.Combine(_tempDir, $"upload_{Guid.NewGuid():N}");
        await File.WriteAllBytesAsync(fileWithoutExt, headerBytes);

        var workspaceDir = Path.Combine(_tempDir, "ws");
        var res = await _inspector.CopyAndVerifyImageAsync(fileWithoutExt, workspaceDir);

        Assert.True(res.IsSuccess);
        Assert.EndsWith(expectedExt, res.Value, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(workspaceDir, res.Value)));
    }

    [Fact]
    public async Task CopyAndVerify_DetectsSvgAndMarkdownCorrectly()
    {
        var svgFile = Path.Combine(_tempDir, "vector_no_ext");
        await File.WriteAllTextAsync(svgFile, "<svg xmlns=\"http://www.w3.org/2000/svg\"><circle r=\"10\"/></svg>", Encoding.UTF8);

        var mdFile = Path.Combine(_tempDir, "notes.md");
        await File.WriteAllTextAsync(mdFile, "# Heading\n\nSome **Markdown** text.", Encoding.UTF8);

        var ws = Path.Combine(_tempDir, "ws2");
        var svgRes = await _inspector.CopyAndVerifyImageAsync(svgFile, ws);
        var mdRes = await _inspector.CopyAndVerifyMarkdownNoteWithStatusAsync(mdFile, ws);

        Assert.True(svgRes.IsSuccess);
        Assert.EndsWith(".svg", svgRes.Value);

        Assert.True(mdRes.IsSuccess);
        Assert.EndsWith(".md", mdRes.Value.RelativeAssetPath);
        Assert.Contains("**Markdown**", await File.ReadAllTextAsync(Path.Combine(ws, mdRes.Value.RelativeAssetPath)));
    }

    [Fact]
    public async Task CopyAndVerifyImageAsync_RejectsUnrecognizedBinaryFiles()
    {
        var binFile = Path.Combine(_tempDir, "random.dat");
        await File.WriteAllBytesAsync(binFile, [0x00, 0xFF, 0xFE, 0x7F, 0x01, 0x00]);

        var res = await _inspector.CopyAndVerifyImageAsync(binFile, Path.Combine(_tempDir, "ws3"));
        Assert.False(res.IsSuccess);
        Assert.Equal(ErrorType.Validation, res.Error!.Type);
        Assert.Equal("File.InvalidImage", res.Error.Code);
    }

    [Fact]
    public async Task StreamingCopyAndHeaderOnlyVerify_HandleLargeRasterAssets()
    {
        var largePng = Path.Combine(_tempDir, "large_diagram.png");
        var payload = new byte[256 * 1024];
        byte[] pngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        pngSig.CopyTo(payload, 0);
        for (int i = 8; i < payload.Length; i++)
            payload[i] = (byte)(i & 0xFF);
        await File.WriteAllBytesAsync(largePng, payload);

        var ws = Path.Combine(_tempDir, "ws_large");
        var resolved = await _inspector.CopyAndVerifyImageAsync(largePng, ws);
        Assert.True(resolved.IsSuccess);
        Assert.EndsWith(".png", resolved.Value);

        var verify = await _inspector.VerifyStoredAssetAsync(ws, resolved.Value);
        Assert.True(verify.IsSuccess);
    }

    [Fact]
    public async Task CopyAndVerifyImageAsync_IsIdempotent_ForAlreadyHashedFilename()
    {
        var srcPng = Path.Combine(_tempDir, "fig.png");
        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03, 0x04];
        await File.WriteAllBytesAsync(srcPng, pngBytes);

        var ws1 = Path.Combine(_tempDir, "ws_idem_1");
        var first = await _inspector.CopyAndVerifyImageAsync(srcPng, ws1);
        Assert.True(first.IsSuccess);
        Assert.StartsWith("assets/fig_", first.Value, StringComparison.Ordinal);
        Assert.EndsWith(".png", first.Value, StringComparison.Ordinal);

        var hashedFullPath = Path.Combine(ws1, first.Value.Replace('/', Path.DirectorySeparatorChar));
        var secondSameWs = await _inspector.CopyAndVerifyImageAsync(hashedFullPath, ws1);
        Assert.True(secondSameWs.IsSuccess);
        Assert.Equal(first.Value, secondSameWs.Value);

        var ws2 = Path.Combine(_tempDir, "ws_idem_2");
        var secondOtherWs = await _inspector.CopyAndVerifyImageAsync(hashedFullPath, ws2);
        Assert.True(secondOtherWs.IsSuccess);
        Assert.Equal(first.Value, secondOtherWs.Value);
    }
}

public sealed class PersistenceAndPackagingTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_persist_pkg");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Sqlite_LoadsSchema_And_ListWorkspacesIgnoresCorruptSubdirDb()
    {
        var wsRoot = _fx.SubDir("ws_root");
        var sessionId = "Session_20261120_100000_001";
        var sessionDir = Path.Combine(wsRoot, sessionId);
        Directory.CreateDirectory(Path.Combine(sessionDir, "assets"));
        var dbPath = Path.Combine(sessionDir, $"{sessionId}.db");

        await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE WorkspaceMeta (Id TEXT PRIMARY KEY, Kind TEXT NOT NULL, SubType TEXT NOT NULL, ActiveComponentId TEXT NULL, Name TEXT NULL, Description TEXT NULL);
                CREATE TABLE Components (Id TEXT PRIMARY KEY, SortIndex INTEGER NOT NULL, Kind TEXT NOT NULL, QuizType TEXT NULL, LayoutOverridesJson TEXT NULL, Title TEXT NULL, RefKey TEXT NULL, LinksJson TEXT NULL);
                CREATE TABLE ArticleBlocks (Id TEXT PRIMARY KEY, ComponentId TEXT NOT NULL, SortIndex INTEGER NOT NULL, BlockKind TEXT NOT NULL, TextContent TEXT NULL, ImagePath TEXT NULL, RefKey TEXT NULL, Caption TEXT NULL, Alt TEXT NULL, CalloutTone TEXT NULL, Title TEXT NULL, PayloadJson TEXT NULL);
                CREATE TABLE Questions (Id TEXT PRIMARY KEY, ContainerId TEXT NOT NULL, SortIndex INTEGER NOT NULL, QuestionType TEXT NOT NULL, LayoutOverridesJson TEXT NULL, RefKey TEXT NULL, PayloadJson TEXT NOT NULL);
                INSERT INTO WorkspaceMeta VALUES ('Session_20261120_100000_001', 'session', 'session', 'Component_20261120_100000_002', 'Test Session', 'Full schema DB');
                INSERT INTO Components VALUES ('Component_20261120_100000_002', 1, 'Article', NULL, '{}', 'Notes', 'notes', NULL);
                INSERT INTO ArticleBlocks VALUES ('ArtComp_20261120_100000_003', 'Component_20261120_100000_002', 1, 'Text', 'Initial text content', NULL, 'blk', NULL, NULL, NULL, NULL, NULL);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Corrupt extra .db inside storage subdir must not crash workspace listing
        var corruptDir = Path.Combine(wsRoot, "Session_corrupt_fake");
        Directory.CreateDirectory(corruptDir);
        await File.WriteAllTextAsync(Path.Combine(corruptDir, "Session_corrupt_fake.db"), "not-sqlite");

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var list = scope.ServiceProvider.GetRequiredService<ListWorkspacesHandler>();

        var listed = await repo.ListWorkspacesAsync(wsRoot);
        Assert.Contains(listed, w => w.Id == sessionId);
        Assert.True((await list.HandleAsync(new ListWorkspacesQuery(wsRoot))).IsSuccess);

        var found = await repo.FindSessionAsync(sessionId);
        Assert.NotNull(found);
        var block = found!.Session.Components[0].ArticleBlocks[0];
        Assert.Equal("Initial text content", block.TextContent);
        Assert.Null(block.PayloadJson);

        const string samplePayload = """{"version":2,"headers":["A"],"rows":[["1"]],"stickyFirstCol":true}""";
        var tableBlock = found.Session.Components[0].AddTableBlock("tbl_1", samplePayload).Value;
        await repo.SaveSessionAsync(found.Session);

        var reloaded = await repo.FindSessionAsync(sessionId);
        Assert.Equal(samplePayload, reloaded!.Session.Components[0].ArticleBlocks.Single(b => b.Id == tableBlock.Id).PayloadJson);

        var listedBefore = await repo.ListWorkspacesAsync(wsRoot);
        Assert.Equal(1, Assert.Single(listedBefore, w => w.Id == sessionId).ItemCount);

        await using (var mutConn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await mutConn.OpenAsync();
            await using var insCmd = mutConn.CreateCommand();
            insCmd.CommandText = "INSERT INTO Components VALUES ('Component_20261120_100000_009', 2, 'Article', NULL, '{}', 'Second', 'second-notes', NULL);";
            await insCmd.ExecuteNonQueryAsync();
        }
        File.SetLastWriteTimeUtc(dbPath, DateTime.UtcNow.AddMinutes(2));

        var listedAfter = await repo.ListWorkspacesAsync(wsRoot);
        Assert.Equal(2, Assert.Single(listedAfter, w => w.Id == sessionId).ItemCount);

        // Verify IX_EntityIndex_WorkspaceId secondary index exists in app_settings.db
        await using (var appConn = new SqliteConnection($"Data Source={Path.Combine(_fx.AppDataDir, "app_settings.db")};Pooling=False"))
        {
            await appConn.OpenAsync();
            await using var idxCmd = appConn.CreateCommand();
            idxCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND name = 'IX_EntityIndex_WorkspaceId';";
            Assert.Equal("IX_EntityIndex_WorkspaceId", (await idxCmd.ExecuteScalarAsync())?.ToString());
        }
    }

    [Fact]
    public async Task Mbypkg_V2RoundTripsAllComponentsAndAssets_And_ImportsV1AndBomArchives()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var export = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var import = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("pkg_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "img.png"));
        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "All Components Pack",
              "components": [
                {
                  "id": "art_pack",
                  "kind": "article",
                  "title": "Article",
                  "specs": [
                    { "id": "s_img", "topic": "image", "data": { "imagePath": "img.png", "caption": "Fig. 1 $\\Delta G$", "alt": "Diag" } },
                    { "id": "s_call", "topic": "callout", "data": { "tone": "pearl", "title": "Pearl Title", "text": "Pearl text." } },
                    { "id": "s_tbl", "topic": "table", "data": { "title": "Tbl", "hideableCols": [2], "headers": ["A", "B"], "rows": [["1", "2"]] } },
                    { "id": "s_diag", "topic": "diagram-explore", "data": { "imagePath": "img.png", "title": "Expl", "hotspots": [{ "label": "Node", "rect": [0.1, 0.1, 0.2, 0.2], "note": "Important" }] } },
                    { "id": "s_rev", "topic": "reveal", "data": { "title": "Rev", "steps": [{ "heading": "Step 1", "body": "Body" }] } },
                    { "id": "s_lnk", "topic": "link", "data": { "id": "card_ref", "title": "Card", "imagePath": "img.png", "text": "Card body" } },
                    { "id": "s_txt", "topic": "text", "data": { "text": "See [Card](mby://card/card_ref)." } }
                  ]
                },
                {
                  "id": "quiz_pack",
                  "kind": "quiz",
                  "title": "Quiz",
                  "specs": [
                    { "id": "s_mcq", "topic": "mcq", "data": { "text": "Q?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } },
                    { "id": "s_fc", "topic": "flashcard", "data": { "front": { "text": "F" }, "back": { "text": "B" } } },
                    { "id": "s_fb", "topic": "fill-blank", "data": { "text": "Ans {{42}}." } },
                    { "id": "s_ar", "topic": "assertion-reason", "data": { "assertion": "A", "reason": "R", "answer": "both-explain", "scheme": "4opt" } },
                    { "id": "s_se", "topic": "spot-error", "data": { "imagePath": "img.png", "text": "In [a], [~~b~~ -> c]." } },
                    { "id": "s_diff", "topic": "diff", "data": { "mode": "spot-wrong", "headers": ["A", "B"], "rows": [["~~1~~ -> 2", "3"]] } },
                    { "id": "s_mech", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "Step 1" }, { "orderGroup": 2, "text": "Step 2" }] } },
                    { "id": "s_rel", "topic": "relabel", "data": { "imagePath": "img.png", "mode": "bank", "style": "blur", "boxes": [{ "label": "Node", "rect": [0.1, 0.1, 0.2, 0.2] }] } },
                    { "id": "s_cls", "topic": "classify", "data": { "buckets": ["B1", "B2"], "items": [{ "bucket": "B1", "text": "I1" }, { "bucket": "B2", "text": "I2" }] } },
                    { "id": "s_mat", "topic": "match", "data": { "pairs": [{ "left": "L1", "right": "R1" }, { "left": "L2", "right": "R2" }] } },
                    { "id": "s_num", "topic": "numeric", "data": { "prompt": "Num?", "answer": 10, "tolerance": 1, "toleranceMode": "absolute" } },
                    { "id": "s_case", "topic": "case", "data": { "stem": "Stem.", "questions": [{ "topic": "mcq", "data": { "text": "S1?", "options": [{ "text": "X", "isCorrect": true }, { "text": "Y", "isCorrect": false }] } }, { "topic": "numeric", "data": { "prompt": "S2?", "answer": 5, "tolerance": 1, "toleranceMode": "absolute" } }] } }
                  ]
                }
              ]
            }
            """);

        var applied = (await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir))).Value;
        var pkgV2 = Path.Combine(_fx.TempRoot, "all_v2.mbypkg");
        Assert.True((await export.HandleAsync(new ExportPackageCommand(applied.TargetId, pkgV2, "android"))).IsSuccess);

        using (var zip = ZipFile.OpenRead(pkgV2))
        {
            using var manifestDoc = JsonDocument.Parse(await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "manifest.json"));
            Assert.Equal("0.0", manifestDoc.RootElement.GetProperty("packageVersion").GetString());
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith("assets/img_", StringComparison.OrdinalIgnoreCase));
            var wsJson = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json");
            Assert.Contains("Pearl Title", wsJson);
        }

        // Re-import v0 + verify persisted fields
        var impV2Dir = _fx.SubDir("imp_v2");
        Assert.True((await import.HandleAsync(new ImportPackageCommand(pkgV2, impV2Dir))).IsSuccess);
        var loaded = (await repo.FindSessionAsync(applied.TargetId))!.Session;
        var callout = Assert.Single(loaded.Components[0].ArticleBlocks, b => b.Kind == ArticleBlockKind.Callout);
        Assert.Equal(CalloutTone.Pearl, callout.CalloutTone);
        Assert.Equal("Pearl Title", callout.Title);
        Assert.Equal(12, loaded.Components[1].Quiz!.Questions.Count);

        // Export simple quiz for v2 null-omission + BOM import check
        var simple = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Simple Quiz","components":[{"id":"simple_quiz","kind":"quiz","title":"Simple Quiz","specs":[{"id":"q_add","topic":"mcq","data":{"text":"2+2?","options":[{"text":"4","isCorrect":true},{"text":"5","isCorrect":false}]}}]}]}""", _fx.WorkDir))).Value;
        var simplePkg = Path.Combine(_fx.TempRoot, "simple.mbypkg");
        Assert.True((await export.HandleAsync(new ExportPackageCommand(simple.TargetId, simplePkg, "android"))).IsSuccess);
        using (var zip = ZipFile.OpenRead(simplePkg))
        {
            var wsJson = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json");
            Assert.DoesNotContain("payloadJson", wsJson, StringComparison.OrdinalIgnoreCase);
        }

        var bomPkg = Path.Combine(_fx.TempRoot, "bom.mbypkg");
        var bomId = "Session_20261124_120000_991";
        await WorkspaceTestFixture.MutateZipAsync(simplePkg, bomPkg, async zip =>
        {
            var m = (await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "manifest.json")).Replace(simple.TargetId, bomId, StringComparison.Ordinal);
            var w = (await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json")).Replace(simple.TargetId, bomId, StringComparison.Ordinal);
            await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, "manifest.json", m, prependUtf8Bom: true);
            await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, "workspace.json", w, prependUtf8Bom: true);
        });
        Assert.True((await import.HandleAsync(new ImportPackageCommand(bomPkg, _fx.SubDir("imp_bom")))).IsSuccess);

        // Unsupported packageVersion archives are rejected (packageVersion 0.0 only)
        var pkgBadVer = await WorkspaceTestFixture.WritePackageAsync(
            Path.Combine(_fx.TempRoot, "bad_ver.mbypkg"), "session", "Session_20261120_100100_001",
            """{"id":"Session_20261120_100100_001","components":[]}""",
            packageVersion: "9.9");
        var impBadVer = await import.HandleAsync(new ImportPackageCommand(pkgBadVer, _fx.SubDir("imp_bad_ver")));
        Assert.False(impBadVer.IsSuccess);
        Assert.Equal("Package.UnsupportedVersion", impBadVer.Error!.Code);
    }

    [Fact]
    public async Task ImportPackage_ReturnsTargetPlatformAndIncludedLayout()
    {
        using var sp = _fx.CreateProvider("appdata_pkg_meta");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var export = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var import = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var applied = (await apply.HandleAsync(new ApplySpecCommand(
            null,
            """{"schemaVersion":"0.0","title":"Meta Quiz","components":[{"id":"meta_quiz","kind":"quiz","title":"Meta Quiz","specs":[{"id":"q_meta","topic":"mcq","data":{"text":"1+1?","options":[{"text":"2","isCorrect":true},{"text":"3","isCorrect":false}]}}]}]}""",
            _fx.WorkDir))).Value;

        var androidPkg = Path.Combine(_fx.TempRoot, "android_with_layout.mbypkg");
        var desktopPkg = Path.Combine(_fx.TempRoot, "desktop_no_layout.mbypkg");
        Assert.True((await export.HandleAsync(new ExportPackageCommand(applied.TargetId, androidPkg, "android", IncludeLayout: true))).IsSuccess);
        Assert.True((await export.HandleAsync(new ExportPackageCommand(applied.TargetId, desktopPkg, "desktop", IncludeLayout: false))).IsSuccess);

        using var spImp1 = _fx.CreateProvider("appdata_pkg_meta_imp1");
        using var scopeImp1 = spImp1.CreateScope();
        var imp1 = await scopeImp1.ServiceProvider.GetRequiredService<ImportPackageHandler>()
            .HandleAsync(new ImportPackageCommand(androidPkg, _fx.SubDir("imp_android_meta")));
        Assert.True(imp1.IsSuccess, imp1.Error?.Description);
        Assert.Equal("android", imp1.Value.TargetPlatform);
        Assert.True(imp1.Value.IncludedLayout);

        using var spImp2 = _fx.CreateProvider("appdata_pkg_meta_imp2");
        using var scopeImp2 = spImp2.CreateScope();
        var imp2 = await scopeImp2.ServiceProvider.GetRequiredService<ImportPackageHandler>()
            .HandleAsync(new ImportPackageCommand(desktopPkg, _fx.SubDir("imp_desktop_meta")));
        Assert.True(imp2.IsSuccess, imp2.Error?.Description);
        Assert.Equal("desktop", imp2.Value.TargetPlatform);
        Assert.False(imp2.Value.IncludedLayout);
    }
    [Theory]
    [MemberData(nameof(InvalidPackageCases))]
    public async Task Mbypkg_Import_RejectsCorruptTamperedAndInvalidArchives(
        string fileName, string version, string kind, string id, string workspaceJson, string? layoutsJson, string? extraEntry, string expectedCode)
    {
        using var sp = _fx.CreateProvider("appdata_bad_pkg");
        using var scope = sp.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var extra = extraEntry is null ? null : new[] { (extraEntry, "bad") };
        var pkgPath = await WorkspaceTestFixture.WritePackageAsync(
            Path.Combine(_fx.TempRoot, fileName), kind, id, workspaceJson, version, layoutsJson, extra);

        var res = await importer.HandleAsync(new ImportPackageCommand(pkgPath, _fx.SubDir("dest_" + Path.GetFileNameWithoutExtension(fileName))));
        Assert.False(res.IsSuccess);
        Assert.Equal(expectedCode, res.Error!.Code);
    }

    public static IEnumerable<object?[]> InvalidPackageCases()
    {
        yield return ["bad_ver.mbypkg", "9.9", "session", "Session_20261120_100200_001", """{"id":"Session_20261120_100200_001","components":[]}""", null, null, "Package.UnsupportedVersion"];
        yield return ["evil_id.mbypkg", "0.0", "session", "../escaped", """{"id":"../escaped","components":[]}""", null, null, "Package.InvalidManifest"];
        yield return ["legacy_quiz_kind.mbypkg", "0.0", "quiz", "Set_20261120_100200_002", """{"id":"Set_20261120_100200_002","quizType":"Mcq","questions":[]}""", null, null, "Package.InvalidManifest"];
        yield return ["zipslip.mbypkg", "0.0", "session", "Session_20261120_000000_001", """{"id":"Session_20261120_000000_001","components":[]}""", null, "../../pwn.txt", "Package.Invalid"];
        yield return ["bad_layouts.mbypkg", "0.0", "session", "Session_20261120_120000_001", """{"id":"Session_20261120_120000_001","components":[]}""", """{"mcq":{"cardMaxWidthPx":"999999"}}""", null, "Layout.OutOfBounds"];
        yield return ["bad_table.mbypkg", "0.0", "session", "Session_20261124_010000_001", """{"id":"Session_20261124_010000_001","components":[{"id":"Component_20261124_010000_001","index":1,"kind":"Article","articleBlocks":[{"id":"ArtComp_20261124_010000_001","index":1,"kind":"Table","payloadJson":"{bad"}]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["null_quiz.mbypkg", "0.0", "session", "Session_20261124_010000_002", """{"id":"Session_20261124_010000_002","components":[{"id":"Component_20261124_010000_002","index":1,"kind":"Quiz","quiz":null,"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["mismatch_quiz.mbypkg", "0.0", "session", "Session_20261124_010000_003", """{"id":"Session_20261124_010000_003","components":[{"id":"Component_20261124_010000_003","index":1,"kind":"Quiz","quiz":{"id":"Component_OTHER","quizType":"Mcq","questions":[]},"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["art_with_quiz.mbypkg", "0.0", "session", "Session_20261124_010000_004", """{"id":"Session_20261124_010000_004","components":[{"id":"Component_20261124_010000_004","index":1,"kind":"Article","quiz":{"id":"Component_20261124_010000_004","quizType":"Mcq","questions":[]},"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["bad_enum.mbypkg", "0.0", "session", "Session_20261124_010000_005", """{"id":"Session_20261124_010000_005","components":[{"id":"Component_20261124_010000_005","index":1,"kind":"Quiz","quiz":{"id":"Component_20261124_010000_005","quizType":"999","questions":[]},"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["bad_side_enum.mbypkg", "0.0", "session", "Session_20261124_010000_006", """{"id":"Session_20261124_010000_006","components":[{"id":"Component_20261124_010000_006","index":1,"kind":"Quiz","quiz":{"id":"Component_20261124_010000_006","quizType":"Flashcard","questions":[{"id":"Q_20261124_010000_006","index":1,"questionType":"flashcard","front":{"text":"F","position":"999"},"back":{"text":"B","position":"belowImage"}}]},"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["bad_diff.mbypkg", "0.0", "session", "Session_20261124_200000_001", """{"id":"Session_20261124_200000_001","components":[{"id":"Component_20261124_200000_001","index":1,"kind":"Quiz","quiz":{"id":"Component_20261124_200000_001","quizType":"Mixed","questions":[{"id":"Q_20261124_200000_001","index":1,"questionType":"diff","payloadJson":"{\"mode\":\"fill\",\"headers\":[\"A\",\"B\"],\"rows\":null}"}]},"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
        yield return ["null_blanks.mbypkg", "0.0", "session", "Session_20261124_120000_992", """{"id":"Session_20261124_120000_992","components":[{"id":"Component_20261124_120000_992","index":1,"kind":"Quiz","quiz":{"id":"Component_20261124_120000_992","quizType":"Mixed","questions":[{"id":"Q_20261124_120000_992","index":1,"questionType":"fill-blank","payloadJson":"{\"template\":\"Enzyme is {{PFK-1}}.\"}"}]},"articleBlocks":[]}]}""", null, null, "Package.InvalidWorkspace"];
    }

    [Fact]
    public async Task Mbypkg_Import_PreservesNestedAssetsSubdirectories_AndRejectsDuplicateTargetAssetPaths()
    {
        using var sp = _fx.CreateProvider("appdata_nested_pkg");
        using var scope = sp.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var wsId = "Session_20261129_120000_001";
        var nestedPkg = Path.Combine(_fx.TempRoot, "nested_assets.mbypkg");
        using (var za = ZipFile.Open(nestedPkg, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(za.CreateEntry("manifest.json").Open()))
                await w.WriteAsync($$"""{"packageVersion":"0.0","kind":"session","id":"{{wsId}}","exportedAtUtc":"2026-11-29T00:00:00Z","assets":["assets/subA/fig.png","assets/subB/fig.png"],"targetPlatform":"desktop"}""");
            using (var w = new StreamWriter(za.CreateEntry("workspace.json").Open()))
                await w.WriteAsync($$"""
                {
                  "id": "{{wsId}}",
                  "components": [
                    {
                      "id": "Component_20261129_120000_002",
                      "index": 1,
                      "kind": "Article",
                      "articleBlocks": [
                        { "id": "ArtComp_20261129_120000_003", "index": 1, "kind": "Image", "imagePath": "assets/subA/fig.png" },
                        { "id": "ArtComp_20261129_120000_004", "index": 2, "kind": "Image", "imagePath": "assets/subB/fig.png" }
                      ]
                    }
                  ]
                }
                """);

            await using (var s1 = za.CreateEntry("assets/subA/fig.png").Open())
                await s1.WriteAsync((byte[])[.. TestAssets.ValidPngBytes, 0x01]);
            await using (var s2 = za.CreateEntry("assets/subB/fig.png").Open())
                await s2.WriteAsync((byte[])[.. TestAssets.ValidPngBytes, 0x02]);
        }

        var destDir = _fx.SubDir("imp_nested_ok");
        var impRes = await importer.HandleAsync(new ImportPackageCommand(nestedPkg, destDir));
        Assert.True(impRes.IsSuccess, impRes.Error?.Description);

        var fileA = Path.Combine(destDir, wsId, "assets", "subA", "fig.png");
        var fileB = Path.Combine(destDir, wsId, "assets", "subB", "fig.png");
        Assert.True(File.Exists(fileA));
        Assert.True(File.Exists(fileB));
        Assert.Equal(0x01, (await File.ReadAllBytesAsync(fileA))[^1]);
        Assert.Equal(0x02, (await File.ReadAllBytesAsync(fileB))[^1]);

        // Duplicate target asset path in archive is rejected instead of silently overwriting
        var dupWsId = "Session_20261129_120000_010";
        var dupPkg = Path.Combine(_fx.TempRoot, "dup_assets.mbypkg");
        using (var za = ZipFile.Open(dupPkg, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(za.CreateEntry("manifest.json").Open()))
                await w.WriteAsync($$"""{"packageVersion":"0.0","kind":"session","id":"{{dupWsId}}","exportedAtUtc":"2026-11-29T00:00:00Z","assets":["assets/sub/fig.png"],"targetPlatform":"desktop"}""");
            using (var w = new StreamWriter(za.CreateEntry("workspace.json").Open()))
                await w.WriteAsync($$"""{"id":"{{dupWsId}}","components":[]}""");

            await using (var s1 = za.CreateEntry("assets/sub/fig.png").Open())
                await s1.WriteAsync(TestAssets.ValidPngBytes);
            await using (var s2 = za.CreateEntry("assets\\sub\\fig.png").Open())
                await s2.WriteAsync((byte[])[.. TestAssets.ValidPngBytes, 0x09]);
        }

        var dupRes = await importer.HandleAsync(new ImportPackageCommand(dupPkg, _fx.SubDir("imp_nested_dup")));
        Assert.False(dupRes.IsSuccess);
        Assert.Equal("Package.Invalid", dupRes.Error!.Code);
    }
}
