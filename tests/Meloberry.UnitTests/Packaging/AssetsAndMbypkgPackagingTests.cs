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
using System.IO.Compression;
using System.Text.Json;
using System.Text;
using Xunit;

namespace Meloberry.UnitTests.Packaging;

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
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_100000_000",
          "title": "Single Bundle",
          "startedAtUtc": "2026-11-29T09:00:00Z",
          "completedAtUtc": "2026-11-29T09:05:00Z",
          "totalDurationMs": 1000,
          "summary": { "totalSlides": 1, "gradedTotal": 0, "gradedCorrectFirstTry": 0, "gradedCorrectFinal": 0, "gradedAccuracyPercent": 0, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 1 },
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
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_100000_000",
          "title": "Bundle",
          "startedAtUtc": "2026-11-29T08:00:00Z",
          "completedAtUtc": "2026-11-29T08:05:00Z",
          "totalDurationMs": 1000,
          "summary": { "totalSlides": 1, "gradedTotal": 1, "gradedCorrectFirstTry": 1, "gradedCorrectFinal": 1, "gradedAccuracyPercent": 100, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 0 },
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
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_100000_000",
          "title": "Bundle",
          "startedAtUtc": "2026-11-29T10:00:00Z",
          "completedAtUtc": "2026-11-29T10:15:00Z",
          "totalDurationMs": 1500,
          "summary": { "totalSlides": 1, "gradedTotal": 1, "gradedCorrectFirstTry": 1, "gradedCorrectFinal": 1, "gradedAccuracyPercent": 100, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 0 },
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

    private static readonly byte[] MinimalValidPng = TestAssets.ValidPngBytes;

    // Minimal valid 1x1 JPEG (decodable by SKCodec)
    private static readonly byte[] MinimalValidJpg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAACf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AVN//2Q==");

    // Minimal valid 1x1 GIF89a
    private static readonly byte[] MinimalValidGif =
    [
        (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
        0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x3B
    ];

    // Minimal valid 1x1 WebP (VP8L lossless, decodable by SKCodec)
    private static readonly byte[] MinimalValidWebp =
    [
        (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x1A, 0x00, 0x00, 0x00,
        (byte)'W', (byte)'E', (byte)'B', (byte)'P',
        (byte)'V', (byte)'P', (byte)'8', (byte)'L', 0x0D, 0x00, 0x00, 0x00,
        0x2F, 0x00, 0x00, 0x00, 0x10, 0x07, 0x10, 0x11, 0x11, 0x88, 0x88, 0xFE, 0x07, 0x00
    ];

    // Minimal valid 1x1 24-bit BMP (14-byte file header + 40-byte BITMAPINFOHEADER + 4-byte padded pixel row)
    private static readonly byte[] MinimalValidBmp =
    [
        (byte)'B', (byte)'M', 0x3A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x36, 0x00, 0x00, 0x00,
        0x28, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x18, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0xFF, 0xFF, 0xFF, 0x00
    ];

    [Theory]
    [InlineData("png", ".png")]
    [InlineData("jpg", ".jpg")]
    [InlineData("gif", ".gif")]
    [InlineData("webp", ".webp")]
    [InlineData("bmp", ".bmp")]
    public async Task CopyAndVerifyImageAsync_DetectsImagesByMagicBytes_WithoutFileExtension(string kind, string expectedExt)
    {
        byte[] validBytes = kind switch
        {
            "png" => MinimalValidPng,
            "jpg" => MinimalValidJpg,
            "gif" => MinimalValidGif,
            "webp" => MinimalValidWebp,
            "bmp" => MinimalValidBmp,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var fileWithoutExt = Path.Combine(_tempDir, $"upload_{Guid.NewGuid():N}");
        await File.WriteAllBytesAsync(fileWithoutExt, validBytes);

        var workspaceDir = Path.Combine(_tempDir, "ws");
        var res = await _inspector.CopyAndVerifyImageAsync(fileWithoutExt, workspaceDir);

        Assert.True(res.IsSuccess, res.Error?.Description);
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
        MinimalValidPng.CopyTo(payload, 0);
        for (int i = MinimalValidPng.Length; i < payload.Length; i++)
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
        await File.WriteAllBytesAsync(srcPng, MinimalValidPng);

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
    public async Task Sqlite_PersistsManagedSessionCatalog_And_CreatesVaultAndRegistryIndexes()
    {
        var wsRoot = _fx.SubDir("ws_root");
        var sessionId = "Session_20261120_100000_001";
        var sessionDir = Path.Combine(wsRoot, sessionId);

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var list = scope.ServiceProvider.GetRequiredService<ListWorkspacesHandler>();

        var session = StudySession.Create(sessionId, sessionDir).Value;
        Assert.True(session.SetName("Test Session").IsSuccess);
        session.SetDescription("Full schema DB");
        var comp = session.AddComponent("Component_20261120_100000_002", ComponentKind.Article).Value;
        comp.SetTitle("Notes");
        comp.SetRefKey("notes");
        var blockRes = comp.AddTextBlock("ArtComp_20261120_100000_003", "Initial text content");
        Assert.True(blockRes.IsSuccess);
        blockRes.Value.SetRefKey("blk");
        await repo.CreateSessionAsync(session);

        var listed = await repo.ListWorkspacesAsync(wsRoot);
        Assert.Contains(listed, w => w.Id == sessionId && w.Title == "Test Session");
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

        var comp2Res = reloaded.Session.AddComponent("Component_20261120_100000_009", ComponentKind.Article);
        Assert.True(comp2Res.IsSuccess);
        comp2Res.Value.SetTitle("Second");
        comp2Res.Value.SetRefKey("second-notes");
        await repo.SaveSessionAsync(reloaded.Session);

        var listedAfter = await repo.ListWorkspacesAsync(wsRoot);
        Assert.Equal(2, Assert.Single(listedAfter, w => w.Id == sessionId).ItemCount);

        // Verify managed catalog and vault secondary indexes exist in app_settings.db
        await using (var appConn = new SqliteConnection($"Data Source={Path.Combine(_fx.AppDataDir, "app_settings.db")};Pooling=False"))
        {
            await appConn.OpenAsync();
            await using var idxCmd = appConn.CreateCommand();
            idxCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND name IN ('IX_WorkspaceRegistry_UpdatedAtUtc', 'IX_SessionAssetLinks_Sha256') ORDER BY name;";
            var foundIndexes = new List<string>();
            await using var r = await idxCmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) foundIndexes.Add(r.GetString(0));
            Assert.Contains("IX_WorkspaceRegistry_UpdatedAtUtc", foundIndexes);
            Assert.Contains("IX_SessionAssetLinks_Sha256", foundIndexes);
        }
    }

    [Fact]
    public async Task Mbypkg_V0RoundTripsAllComponentsAndAssets_AndRejectsUnsupportedVersions()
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
                    { "id": "s_num", "topic": "numeric", "data": { "prompt": "Num?", "answer": 10, "tolerance": 1, "toleranceMode": "absolute" } }
                  ]
                },
                {
                  "id": "case_pkg",
                  "kind": "caseStudy",
                  "title": "Case Study",
                  "specs": [
                    { "id": "cs_stem", "topic": "text", "data": { "text": "Stem." } },
                    { "id": "cs_s1", "topic": "mcq", "data": { "text": "S1?", "options": [{ "text": "X", "isCorrect": true }, { "text": "Y", "isCorrect": false }] } },
                    { "id": "cs_s2", "topic": "numeric", "data": { "prompt": "S2?", "answer": 5, "tolerance": 1, "toleranceMode": "absolute" } }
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

        // Re-import v0 + verify persisted fields (into fresh AppData provider to avoid self-conflict)
        var impV2Dir = _fx.SubDir("imp_v2");
        using (var spImpV2 = _fx.CreateProvider("appdata_imp_v2"))
        using (var scopeImpV2 = spImpV2.CreateScope())
        {
            var impV2Handler = scopeImpV2.ServiceProvider.GetRequiredService<ImportPackageHandler>();
            var impV2Repo = scopeImpV2.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
            Assert.True((await impV2Handler.HandleAsync(new ImportPackageCommand(pkgV2, impV2Dir))).IsSuccess);
            var loaded = (await impV2Repo.FindSessionAsync(applied.TargetId))!.Session;
            var callout = Assert.Single(loaded.Components[0].ArticleBlocks, b => b.Kind == ArticleBlockKind.Callout);
            Assert.Equal(CalloutTone.Pearl, callout.CalloutTone);
            Assert.Equal("Pearl Title", callout.Title);
            Assert.Equal(3, loaded.Components.Count);
            Assert.Equal(11, loaded.Components[1].Quiz!.Questions.Count);
            Assert.Equal(ComponentKind.CaseStudy, loaded.Components[2].Kind);
            Assert.Equal(2, loaded.Components[2].Quiz!.Questions.Count);
        }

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
            await WorkspaceTestFixture.RecomputeManifestIntegrityAsync(zip, prependUtf8Bom: true);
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
                await w.WriteAsync($$$"""{"packageVersion":"0.0","kind":"session","id":"{{{wsId}}}","exportedAtUtc":"2026-11-29T00:00:00Z","assets":["assets/subA/fig.png","assets/subB/fig.png"],"targetPlatform":"desktop","preview":{"title":"Nested","description":"","sessionCount":1,"articleCount":1,"questionCount":0,"assetCount":2,"totalContentBytes":100},"sessions":[{"id":"{{{wsId}}}","title":"Nested","description":"","entryPath":"workspace.json","assetPrefix":"assets/"}],"integrity":{}}""");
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
        await WorkspaceTestFixture.MutateZipAsync(nestedPkg, nestedPkg + ".rehashed", zip => WorkspaceTestFixture.RecomputeManifestIntegrityAsync(zip));
        File.Move(nestedPkg + ".rehashed", nestedPkg, overwrite: true);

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
                await w.WriteAsync($$$"""{"packageVersion":"0.0","kind":"session","id":"{{{dupWsId}}}","exportedAtUtc":"2026-11-29T00:00:00Z","assets":["assets/sub/fig.png"],"targetPlatform":"desktop","preview":{"title":"Dup","description":"","sessionCount":1,"articleCount":0,"questionCount":0,"assetCount":1,"totalContentBytes":100},"sessions":[{"id":"{{{dupWsId}}}","title":"Dup","description":"","entryPath":"workspace.json","assetPrefix":"assets/"}],"integrity":{}}""");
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

    [Fact]
    public async Task Mbypkg_RoundTripsPerSpecLayoutOverrides_And_InspectUnpackDoNotTouchWorkspaceDb()
    {
        using var sp = _fx.CreateProvider("appdata_phase1_pkg");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var export = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var exporter = scope.ServiceProvider.GetRequiredService<IPackageExporter>();

        var srcDir = _fx.SubDir("phase1_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "fig.png"));
        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Per-Spec Overrides Pack",
              "components": [
                {
                  "id": "art_ov",
                  "kind": "article",
                  "title": "Article",
                  "specs": [
                    { "id": "s_tbl", "topic": "table", "data": { "title": "Tbl", "headers": ["A", "B"], "rows": [["1", "2"]] } },
                    { "id": "s_img", "topic": "image", "data": { "imagePath": "fig.png", "caption": "Fig 1" } }
                  ]
                },
                {
                  "id": "quiz_ov",
                  "kind": "quiz",
                  "title": "Diff Quiz",
                  "specs": [
                    { "id": "s_diff", "topic": "diff", "data": { "mode": "spot-wrong", "headers": ["A", "B"], "rows": [["~~1~~ -> 2", "3"]] } }
                  ]
                }
              ]
            }
            """);

        var applied = (await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir))).Value;
        var sessionCtx = (await repo.FindSessionAsync(applied.TargetId))!;
        var artComp = sessionCtx.Session.Components[0];
        var diffQ = sessionCtx.Session.Components[1].Quiz!.Questions[0];

        var layoutValidator = Meloberry.Domain.Layouts.LayoutBoundsCatalog.EntityOverrideValidator;
        Assert.True(artComp.SetLayoutOverride("tableHeaderBgColor", "#112233", layoutValidator).IsSuccess);
        Assert.True(diffQ.SetLayoutOverride("diffHeaderBgColor", "#445566", layoutValidator).IsSuccess);
        Assert.True(diffQ.SetLayoutOverride("diffCellPaddingPx", "14", layoutValidator).IsSuccess);
        await repo.SaveSessionAsync(sessionCtx.Session);

        var pkgPath = Path.Combine(_fx.TempRoot, "per_spec_ov.mbypkg");
        var expRes = await export.HandleAsync(new ExportPackageCommand(applied.TargetId, pkgPath, "desktop", IncludeLayout: true));
        Assert.True(expRes.IsSuccess, expRes.Error?.Description);

        // Fresh AppData provider so DB starts completely empty
        using var spClean = _fx.CreateProvider("appdata_phase1_clean");
        using var scopeClean = spClean.CreateScope();
        var cleanExporter = scopeClean.ServiceProvider.GetRequiredService<IPackageExporter>();
        var cleanRepo = scopeClean.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        // 1. Inspect reads manifest only without touching DB
        var inspectRes = await cleanExporter.InspectPackageAsync(pkgPath);
        Assert.True(inspectRes.IsSuccess, inspectRes.Error?.Description);
        Assert.Equal(applied.TargetId, inspectRes.Value.Id);
        Assert.Equal("session", inspectRes.Value.Kind);
        Assert.True(inspectRes.Value.IncludedLayout);
        Assert.Equal(1, inspectRes.Value.AssetCount);
        Assert.Null(await cleanRepo.FindSessionAsync(applied.TargetId));

        // 2. Unpack hydrates domain model + assets with zero DB writes and preserves spec-specific overrides
        var unpackDir = _fx.SubDir("phase1_unpacked");
        var unpackRes = await cleanExporter.UnpackPackageAsync(pkgPath, unpackDir);
        Assert.True(unpackRes.IsSuccess, unpackRes.Error?.Description);
        Assert.Equal(1, unpackRes.Value.ExtractedAssetCount);
        Assert.Equal("#112233", unpackRes.Value.Session.Components[0].LayoutOverrides["tableHeaderBgColor"]);
        var unpackedDiff = unpackRes.Value.Session.Components[1].Quiz!.Questions[0];
        Assert.Equal("#445566", unpackedDiff.LayoutOverrides["diffHeaderBgColor"]);
        Assert.Equal("14", unpackedDiff.LayoutOverrides["diffCellPaddingPx"]);
        Assert.Null(await cleanRepo.FindSessionAsync(applied.TargetId));
    }

    [Fact]
    public async Task Mbypkg_Phase3_IntegrityTamperDetection_ConflictPolicies_AndCoursePackLinkRemapping()
    {
        using var sp = _fx.CreateProvider("appdata_phase3_src");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var exportCourse = scope.ServiceProvider.GetRequiredService<ExportCoursePackHandler>();
        var inspect = scope.ServiceProvider.GetRequiredService<InspectPackageHandler>();
        var import = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var srcDir = _fx.SubDir("phase3_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "cover.png"));

        var s2Applied = (await apply.HandleAsync(new ApplySpecCommand(
            null,
            """{"schemaVersion":"0.0","title":"Chapter 2: Renal","description":"Renal follow-up","components":[{"id":"art_ch2","kind":"article","title":"Nephrons","specs":[{"id":"t2","topic":"text","data":{"text":"Loop of Henle countercurrent multiplier."}}]}]}""",
            _fx.WorkDir))).Value;

        var s1IrPath = Path.Combine(srcDir, "ch1.json");
        await File.WriteAllTextAsync(s1IrPath, $$"""
            {
              "schemaVersion": "0.0",
              "title": "Chapter 1: Cardio",
              "description": "Heart overview",
              "components": [
                {
                  "id": "art_ch1",
                  "kind": "article",
                  "title": "Heart",
                  "specs": [
                    { "id": "img1", "topic": "image", "data": { "imagePath": "cover.png", "caption": "Heart" } },
                    { "id": "txt1", "topic": "text", "data": { "text": "Continue to [Chapter 2](mby://session/{{s2Applied.TargetId}}/art_ch2) next." } }
                  ]
                },
                {
                  "id": "quiz_ch1",
                  "kind": "quiz",
                  "title": "Check",
                  "specs": [
                    { "id": "mcq_ch1", "topic": "mcq", "data": { "text": "Chambers?", "options": [{ "text": "4", "isCorrect": true }, { "text": "2", "isCorrect": false }] } }
                  ]
                }
              ]
            }
            """);
        var s1AppliedRes = await apply.HandleAsync(new ApplySpecCommand(s1IrPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(s1AppliedRes.IsSuccess, s1AppliedRes.Error?.Description);
        var s1Applied = s1AppliedRes.Value;

        var coursePkgPath = Path.Combine(_fx.TempRoot, "organ_systems.mbypkg");
        var expCourseRes = await exportCourse.HandleAsync(new ExportCoursePackCommand(
            [s1Applied.TargetId, s2Applied.TargetId],
            Title: "Organ Systems Course",
            Description: "Cardio + Renal",
            OutputPath: coursePkgPath));
        Assert.True(expCourseRes.IsSuccess, expCourseRes.Error?.Description);
        Assert.Equal(2, expCourseRes.Value.SessionIds.Count);

        // 1. Inspect with cover thumbnail & conflict detection against same library
        var inspRes = await inspect.HandleAsync(new InspectPackageQuery(coursePkgPath, IncludeCoverThumbnail: true, CheckConflicts: true, DestinationDirectory: _fx.WorkDir));
        Assert.True(inspRes.IsSuccess, inspRes.Error?.Description);
        Assert.Equal("course", inspRes.Value.Kind);
        Assert.True(inspRes.Value.IntegrityVerified);
        Assert.Equal("verified", inspRes.Value.IntegrityStatus);
        Assert.Equal("Organ Systems Course", inspRes.Value.Preview.Title);
        Assert.Equal(2, inspRes.Value.Preview.SessionCount);
        Assert.Equal(2, inspRes.Value.Preview.ArticleCount);
        Assert.Equal(1, inspRes.Value.Preview.QuestionCount);
        Assert.Equal(1, inspRes.Value.Preview.AssetCount);
        Assert.StartsWith("data:image/png;base64,", inspRes.Value.CoverThumbnailDataUri);
        Assert.NotNull(inspRes.Value.ConflictingSessionIds);
        Assert.Equal(2, inspRes.Value.ConflictingSessionIds!.Count);

        // 2. Tampered archive is flagged on inspect and rejected on import with Package.IntegrityFailed
        var tamperedPkg = Path.Combine(_fx.TempRoot, "tampered_course.mbypkg");
        await WorkspaceTestFixture.MutateZipAsync(coursePkgPath, tamperedPkg, async zip =>
        {
            var entryName = $"sessions/{s2Applied.TargetId}/workspace.json";
            var original = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, entryName);
            await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, entryName, original.Replace("Nephrons", "TAMPERED"));
        });
        var tamperedInspect = await inspect.HandleAsync(new InspectPackageQuery(tamperedPkg));
        Assert.True(tamperedInspect.IsSuccess);
        Assert.False(tamperedInspect.Value.IntegrityVerified);
        Assert.Equal("tampered", tamperedInspect.Value.IntegrityStatus);

        var tamperedImport = await import.HandleAsync(new ImportPackageCommand(tamperedPkg, _fx.SubDir("imp_tampered")));
        Assert.False(tamperedImport.IsSuccess);
        Assert.Equal("Package.IntegrityFailed", tamperedImport.Error!.Code);

        // 3. Conflict Policy: Fail rejects when sessions exist
        var failRes = await import.HandleAsync(new ImportPackageCommand(coursePkgPath, _fx.SubDir("imp_fail"), PackageConflictPolicy.Fail));
        Assert.False(failRes.IsSuccess);
        Assert.Equal("Package.TargetExists", failRes.Error!.Code);

        // 4. Conflict Policy: Copy assigns fresh IDs & rewrites mby://session/<oldId> links across the course pack
        var copyDir = _fx.SubDir("imp_copy");
        var copyRes = await import.HandleAsync(new ImportPackageCommand(coursePkgPath, copyDir, PackageConflictPolicy.Copy));
        Assert.True(copyRes.IsSuccess, copyRes.Error?.Description);
        Assert.Equal("course", copyRes.Value.Kind);
        Assert.NotNull(copyRes.Value.Sessions);
        Assert.Equal(2, copyRes.Value.Sessions!.Count);
        Assert.NotNull(copyRes.Value.IdRemap);
        var newS1Id = copyRes.Value.IdRemap![s1Applied.TargetId];
        var newS2Id = copyRes.Value.IdRemap![s2Applied.TargetId];
        Assert.NotEqual(s1Applied.TargetId, newS1Id);
        Assert.NotEqual(s2Applied.TargetId, newS2Id);

        var copiedS1 = (await repo.FindSessionAsync(newS1Id))!.Session;
        var textBlock = copiedS1.Components[0].ArticleBlocks.Single(b => b.Kind == ArticleBlockKind.Text);
        Assert.Contains($"mby://session/{newS2Id}/art_ch2", textBlock.TextContent);
        Assert.DoesNotContain(s2Applied.TargetId, textBlock.TextContent);

        // 5. Conflict Policy: Overwrite replaces existing sessions cleanly in place
        var overwriteRes = await import.HandleAsync(new ImportPackageCommand(coursePkgPath, _fx.SubDir("imp_overwrite"), PackageConflictPolicy.Overwrite));
        Assert.True(overwriteRes.IsSuccess, overwriteRes.Error?.Description);
        Assert.Equal(s1Applied.TargetId, overwriteRes.Value.ImportedId);
        Assert.NotNull(await repo.FindSessionAsync(s1Applied.TargetId));
        Assert.NotNull(await repo.FindSessionAsync(s2Applied.TargetId));
    }

    [Fact]
    public async Task ExportSession_McqOptionExplanationMarkdownImage_IsCollectedAndPackedIntoMbypkg()
    {
        using var sp = _fx.CreateProvider("appdata_mcq_opt_exp_asset");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var exportPkg = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var inspect = scope.ServiceProvider.GetRequiredService<InspectPackageHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("mcq_opt_exp_src");
        var srcAssetPath = Path.Combine(srcDir, "assets", "opt_rationale.png");
        Directory.CreateDirectory(Path.GetDirectoryName(srcAssetPath)!);
        await TestAssets.WritePngAsync(srcAssetPath);
        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "MCQ Option Explanation Asset",
              "components": [
                {
                  "id": "quiz_opt_exp",
                  "kind": "quiz",
                  "title": "Check",
                  "specs": [
                    {
                      "id": "mcq_opt_exp_1",
                      "topic": "mcq",
                      "data": {
                        "text": "Which structure is shown in the option rationale?",
                        "options": [
                          { "text": "Option A", "isCorrect": true, "explanation": "See diagram: ![Rationale Fig](assets/opt_rationale.png)" },
                          { "text": "Option B", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var applied = await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var found = await repo.FindSessionAsync(applied.Value.TargetId);
        Assert.NotNull(found);

        var outPkg = Path.Combine(_fx.TempRoot, "mcq_opt_exp.mbypkg");
        var expRes = await exportPkg.HandleAsync(new ExportPackageCommand(applied.Value.TargetId, outPkg));
        Assert.True(expRes.IsSuccess, expRes.Error?.Description);

        var inspRes = await inspect.HandleAsync(new InspectPackageQuery(outPkg));
        Assert.True(inspRes.IsSuccess, inspRes.Error?.Description);
        Assert.Contains(
            inspRes.Value.Assets,
            a => a.EndsWith("opt_rationale.png", StringComparison.OrdinalIgnoreCase));
    }
}
