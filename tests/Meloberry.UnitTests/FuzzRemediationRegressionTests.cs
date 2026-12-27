using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.WebApp;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class FuzzRemediationRegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_fuzz_unit");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task R1_1_To_4_ManagedSessionResolver_And_StudySession_RejectTraversalReservedAndInvalidIds()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<ManagedSessionResolver>();

        string[] invalidIds =
        [
            "../../../escaped_build",
            @"..\..\..\escaped_bs",
            "Session_FAKE/../escaped_fake",
            @"sub\..\..\escaped_sub",
            @"C:\Users\Temp\abs_escaped",
            ".",
            "..",
            "CON",
            "NUL",
            "COM1",
            "LPT9",
            "CON.txt",
            "dot...",
            "trailing ",
            "a:b",
            "bad*name?",
            "sub/nested_sid",
            new string('A', 300)
        ];

        var safeWorkDir = _fx.SubDir("safe_ws");
        foreach (var badId in invalidIds)
        {
            var createRes = StudySession.Create(badId, safeWorkDir);
            Assert.False(createRes.IsSuccess, $"StudySession.Create should reject invalid session ID '{badId}'.");
            Assert.Equal("Session.InvalidId", createRes.Error!.Code);
            Assert.Equal(ErrorType.Validation, createRes.Error.Type);

            var resolveRes = await resolver.ResolveTargetSessionAsync(explicitSessionId: badId);
            Assert.False(resolveRes.IsSuccess, $"ManagedSessionResolver should reject invalid session ID '{badId}'.");
            Assert.Equal("Session.InvalidId", resolveRes.Error!.Code);
            Assert.Equal(ErrorType.Validation, resolveRes.Error.Type);
        }

        // Valid session IDs still succeed
        var validCreate = StudySession.Create("Session_20261227_120000_001", safeWorkDir);
        Assert.True(validCreate.IsSuccess, validCreate.Error?.Description);
        var validResolve = await resolver.ResolveTargetSessionAsync(explicitSessionId: "Session_20261227_120000_001");
        Assert.True(validResolve.IsSuccess, validResolve.Error?.Description);
    }

    [Fact]
    public async Task R1_2_3_SqliteWorkspaceRepository_DeleteSessionAsync_RefusesToDeleteOutsideSessionsDirectory()
    {
        var nestedAppData = _fx.SubDir("a", "b", "appdata");
        var sessionsDir = Path.Combine(nestedAppData, "sessions");
        var keepSessionDir = Path.Combine(sessionsDir, "Session_FakeKeep");
        Directory.CreateDirectory(keepSessionDir);
        var keepFile = Path.Combine(keepSessionDir, "precious.txt");
        await File.WriteAllTextAsync(keepFile, "KEEP_SESSION");

        var otherDataDir = Path.Combine(nestedAppData, "other_data");
        Directory.CreateDirectory(otherDataDir);
        var otherFile = Path.Combine(otherDataDir, "precious.txt");
        await File.WriteAllTextAsync(otherFile, "KEEP_APPDATA");

        var siblingCanaryDir = _fx.SubDir("a", "b", "canary_dir");
        var canaryFile = Path.Combine(siblingCanaryDir, "important.txt");
        await File.WriteAllTextAsync(canaryFile, "KEEP_CANARY");

        using var sp = _fx.CreateProvider(Path.Combine("a", "b", "appdata"));
        using var scope = sp.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        foreach (var dangerousId in new[] { ".", "..", "../../canary_dir", "../other_data" })
        {
            try
            {
                await repo.DeleteSessionAsync(dangerousId);
            }
            catch
            {
                // Throwing a validation/argument exception is acceptable; deleting external directories is not.
            }
        }

        Assert.True(File.Exists(keepFile), "sessions/Session_FakeKeep/precious.txt must never be deleted by DeleteSessionAsync('.').");
        Assert.True(File.Exists(otherFile), "appdata/other_data/precious.txt must never be deleted by DeleteSessionAsync('..').");
        Assert.True(File.Exists(canaryFile), "Sibling canary_dir/important.txt must never be deleted via traversal.");
    }

    [Fact]
    public async Task R1_5_CheckSessionReadiness_RejectsEscapingAbsoluteFileUriAndJunctionImagePaths()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var checker = scope.ServiceProvider.GetRequiredService<CheckSessionReadinessHandler>();

        var outsideDir = _fx.SubDir("work_secret");
        var outsidePng = Path.Combine(outsideDir, "outside_secret.png");
        await TestAssets.WritePngAsync(outsidePng);

        var ws = _fx.SubDir("deep", "nested", "ws");
        var badImagePaths = new List<string>
        {
            "../../../work_secret/outside_secret.png",
            outsidePng.Replace('\\', '/'),
            new Uri(outsidePng).AbsoluteUri
        };

        string? junctionAssets = null;
        if (OperatingSystem.IsWindows())
        {
            junctionAssets = Path.Combine(ws, "assets");
            CreateNtfsJunction(junctionAssets, outsideDir);
            badImagePaths.Add("assets/outside_secret.png");
        }

        try
        {
            foreach (var badPath in badImagePaths)
            {
                var json = JsonSerializer.Serialize(new
                {
                    schemaVersion = "0.0",
                    title = "Invalid Image Check",
                    components = new object[]
                    {
                        new
                        {
                            id = "a1",
                            kind = "article",
                            title = "Art 1",
                            specs = new object[]
                            {
                                new
                                {
                                    id = "s1",
                                    topic = "image",
                                    data = new { imagePath = badPath, caption = "Bad" }
                                }
                            }
                        }
                    }
                });

                var res = await checker.HandleAsync(new CheckSessionReadinessQuery(
                    WorkspacePath: ws,
                    InlineSessionJson: json));
                Assert.True(res.IsSuccess, res.Error?.Description);
                Assert.False(res.Value.IsReady, $"mby check must NOT report isReady=true for invalid imagePath '{badPath}'.");
                Assert.True(res.Value.InvalidSpecs > 0, $"Expected invalidSpecs > 0 for '{badPath}'.");
                Assert.Contains(
                    res.Value.Components.SelectMany(c => c.Specs),
                    s => !s.IsValid && string.Equals(s.ValidationErrorCode, "Asset.InvalidPath", StringComparison.Ordinal));
            }
        }
        finally
        {
            if (junctionAssets is not null && Directory.Exists(junctionAssets))
                Directory.Delete(junctionAssets, recursive: false);
        }
    }

    [Fact]
    public async Task R1_7_TaxonomyNameValidator_And_CreateManagedSession_RejectControlCharsAndNeverLeakOrphans()
    {
        var newlineSubject = TaxonomyNameValidator.ValidateRequired("Subj\n<script>", "subject");
        Assert.False(newlineSubject.IsSuccess, "TaxonomyNameValidator must reject control characters/newlines instead of collapsing them to spaces.");
        Assert.Equal(ErrorType.Validation, newlineSubject.Error!.Type);

        var crlfTopic = TaxonomyNameValidator.ValidateRequired("Top\r\n../../x", "topic");
        Assert.False(crlfTopic.IsSuccess);
        Assert.Equal(ErrorType.Validation, crlfTopic.Error!.Type);

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createHandler = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var taxonomyStore = scope.ServiceProvider.GetRequiredService<ITaxonomyRegistryStore>();

        // 1. Fails on invalid title -> must NOT write Subject/Topic rows to app_settings.db
        var badTitleRes = await createHandler.HandleAsync(new CreateManagedSessionCommand(
            Title: "T\t<img src=x>",
            Subject: "OrphanSubjTitle",
            Topic: "OrphanTopicTitle"));
        Assert.False(badTitleRes.IsSuccess);
        Assert.Equal("Session.InvalidTitle", badTitleRes.Error!.Code);

        // 2. Fails on unknown preset -> must NOT write Subject/Topic rows to app_settings.db
        var badPresetRes = await createHandler.HandleAsync(new CreateManagedSessionCommand(
            Title: "Valid Title",
            PresetId: "../../../evil",
            Subject: "OrphanSubjPreset",
            Topic: "OrphanTopicPreset"));
        Assert.False(badPresetRes.IsSuccess);
        Assert.Equal("Preset.NotFound", badPresetRes.Error!.Code);

        var tree = await taxonomyStore.ListTaxonomyAsync();
        Assert.Empty(tree);
    }

    [Fact]
    public async Task R1_8_R2_10_AnalysisReportStore_RejectsTraversalWorkspaceIdNegativeMetricsInvalidDates_And_DeduplicatesOmittedTimestamp()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IAnalysisReportStore>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var dashboard = scope.ServiceProvider.GetRequiredService<GetAnalyticsDashboardHandler>();

        string BuildReportJson(string workspaceId, string? completedAtUtc, int again, int hard, int slideIndex) =>
            JsonSerializer.Serialize(new
            {
                schemaVersion = "1.0",
                workspaceId,
                title = "Fuzz Report",
                startedAtUtc = "2026-12-01T00:00:00Z",
                completedAtUtc,
                totalDurationMs = 1000,
                summary = new
                {
                    totalSlides = 1,
                    gradedTotal = 1,
                    gradedCorrectFirstTry = 1,
                    gradedCorrectFinal = 1,
                    gradedAccuracyPercent = 100.0,
                    flashcardTotal = 0,
                    flashcardRatings = new { again, hard, good = 0, easy = 0 },
                    articleSlidesViewed = 0
                },
                slides = new[]
                {
                    new
                    {
                        slideIndex,
                        id = "q1",
                        kind = "mcq",
                        activeTimeSpentMs = 1000,
                        visitedCount = 1,
                        checkAttempts = 1,
                        firstTryCorrect = true,
                        isCorrect = true
                    }
                },
                weakItemIds = Array.Empty<string>()
            });

        // Traversal workspaceId rejected
        Assert.False(store.ParseAndValidateReport(BuildReportJson("../../../../pwned_rep_ws", "2026-12-01T00:05:00Z", 0, 0, 0)).IsSuccess);
        // Negative flashcardRatings.again rejected
        Assert.False(store.ParseAndValidateReport(BuildReportJson("Session_Valid_1", "2026-12-01T00:05:00Z", -5, 0, 0)).IsSuccess);
        // Extreme flashcardRatings.hard (int.MaxValue) rejected
        Assert.False(store.ParseAndValidateReport(BuildReportJson("Session_Valid_1", "2026-12-01T00:05:00Z", 0, int.MaxValue, 0)).IsSuccess);
        // Negative slideIndex rejected
        Assert.False(store.ParseAndValidateReport(BuildReportJson("Session_Valid_1", "2026-12-01T00:05:00Z", 0, 0, -1)).IsSuccess);
        // Malformed completedAtUtc rejected
        Assert.False(store.ParseAndValidateReport(BuildReportJson("Session_Valid_1", "not-a-date", 0, 0, 0)).IsSuccess);

        // Ingesting identical valid report twice when completedAtUtc is omitted must deduplicate
        var noDateJson = BuildReportJson("Session_Dedup_1", null, 0, 0, 0);
        var parsedRes = store.ParseAndValidateReport(noDateJson);
        Assert.True(parsedRes.IsSuccess, parsedRes.Error?.Description);

        var first = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(parsedRes.Value));
        Assert.True(first.IsSuccess, first.Error?.Description);
        Assert.False(first.Value.AlreadyIngested);

        var second = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(parsedRes.Value));
        Assert.True(second.IsSuccess, second.Error?.Description);
        Assert.True(second.Value.AlreadyIngested, "Re-ingesting the exact same report without completedAtUtc must return alreadyIngested=true.");

        var dash = await dashboard.HandleAsync(new GetAnalyticsDashboardQuery());
        Assert.True(dash.IsSuccess, dash.Error?.Description);
        Assert.Equal(1, dash.Value.Kpis.SessionsInWindow);
    }

    [Fact]
    public void R1_13_FigureLabelMask_Create_RejectsExcessivelyLongOrControlCharLabels()
    {
        var page = PdfPageInfo.Create(1, 612, 792).Value;
        var box = BoundingBox.Create(10, 10, 50, 20).Value;

        var longLabelRes = FigureLabelMask.Create(1, box, page, new string('L', 5000));
        Assert.False(longLabelRes.IsSuccess, "FigureLabelMask must reject 5,000-character labels.");
        Assert.Equal(ErrorType.Validation, longLabelRes.Error!.Type);

        var controlLabelRes = FigureLabelMask.Create(1, box, page, "Atrium\nEvil");
        Assert.False(controlLabelRes.IsSuccess, "FigureLabelMask must reject control characters/newlines in labels.");
        Assert.Equal(ErrorType.Validation, controlLabelRes.Error!.Type);

        var validRes = FigureLabelMask.Create(1, box, page, "Left Atrium");
        Assert.True(validRes.IsSuccess, validRes.Error?.Description);
    }

    [Fact]
    public void R2_2_MediaFileProbe_RejectsAllSvgBypassVectors_WhileAllowingCleanSvg()
    {
        string[] maliciousSvgs =
        [
            """<svg xmlns="http://www.w3.org/2000/svg"><a href="&#106;avascript:alert(1)"><rect width="10" height="10"/></a></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><a href="&#x6a;avascript&#x3a;alert(1)"><rect width="10" height="10"/></a></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><a href="java&#x0a;script:alert(1)"><rect width="10" height="10"/></a></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><a href="  java&#x09;script:alert(1)"><rect width="10" height="10"/></a></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><rect width="10" height="10"><set attributeName="onmouseover" to="alert(1)"/></rect></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><image href="data:image/svg+xml;base64,PHN2ZyBvbmxvYWQ9YWxlcnQoMSk+"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><style>@import url("https://evil.example/x.css");</style><rect width="10" height="10"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><use href="https://evil.example/x.svg#a"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><filter id="f"><feImage href="https://evil.example/track.png"/></filter></svg>""",
            """<?xml version="1.0"?><!DOCTYPE svg [<!ENTITY xxe SYSTEM "file:///C:/Windows/win.ini">]><svg xmlns="http://www.w3.org/2000/svg"><text>&xxe;</text></svg>""",
            """<?xml version="1.0"?><!DOCTYPE svg [<!ENTITY a "lol"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]><svg xmlns="http://www.w3.org/2000/svg"><text>&b;</text></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><meta http-equiv="refresh" content="0;url=https://evil.example"/></svg>"""
        ];

        foreach (var svg in maliciousSvgs)
        {
            var bytes = Encoding.UTF8.GetBytes(svg);
            Assert.False(MediaFileProbe.TryDetectImageExtension(bytes, out _), $"Malicious SVG must be rejected: {svg}");
        }

        const string cleanSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <defs>
                <linearGradient id="g1"><stop offset="0%" stop-color="#fff"/><stop offset="100%" stop-color="#000"/></linearGradient>
                <circle id="dot" cx="5" cy="5" r="4"/>
              </defs>
              <rect width="100" height="100" fill="url(#g1)"/>
              <use href="#dot" x="20" y="20"/>
            </svg>
            """;
        Assert.True(MediaFileProbe.TryDetectImageExtension(Encoding.UTF8.GetBytes(cleanSvg), out var ext));
        Assert.Equal(".svg", ext);
    }

    [Fact]
    public async Task R2_4_ExportWorkspaceDocs_BlocksNtfsJunctionEscape()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var exporter = scope.ServiceProvider.GetRequiredService<ExportWorkspaceDocsHandler>();

        var ws = _fx.SubDir("prime_ws");
        var outside = _fx.SubDir("prime_outside");
        var docsJunction = Path.Combine(ws, "docs");
        CreateNtfsJunction(docsJunction, outside);

        try
        {
            var res = await exporter.HandleAsync(new ExportWorkspaceDocsCommand(WorkspacePath: ws));
            Assert.False(res.IsSuccess, "prime docs must reject writing through an NTFS junction escaping the workspace.");
            Assert.Equal(ErrorType.Validation, res.Error!.Type);
            Assert.Empty(Directory.EnumerateFiles(outside));
        }
        finally
        {
            if (Directory.Exists(docsJunction))
                Directory.Delete(docsJunction, recursive: false);
        }
    }

    [Fact]
    public async Task R2_5_R2_9_MbypkgReader_RejectsWindowsReservedNamesTrailingDotsAndExcessiveEntryCounts()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var workspaceJson = JsonSerializer.Serialize(new
        {
            id = "Session_PkgFuzz_1",
            name = "Pkg Fuzz",
            description = string.Empty,
            components = Array.Empty<object>()
        });

        string[] badAssetEntries =
        [
            "assets/CON.png",
            "assets/NUL.png",
            "assets/dot...",
            "assets/dot.../a.png"
        ];

        var destBase = _fx.SubDir("pkg_dest");
        try
        {
            foreach (var badAsset in badAssetEntries)
            {
                var pkgPath = Path.Combine(_fx.SubDir("bad_asset_pkgs"), $"bad_{Guid.NewGuid():N}.mbypkg");
                await WriteBinaryPackageAsync(pkgPath, "Session_PkgFuzz_1", workspaceJson, [(badAsset, TestAssets.ValidPngBytes)]);

                var importDest = Path.Combine(destBase, $"out_{Guid.NewGuid():N}");
                var res = await importer.HandleAsync(new ImportPackageCommand(pkgPath, importDest, PackageConflictPolicy.Copy));
                Assert.False(res.IsSuccess, $"pkg import must reject unsafe Windows entry '{badAsset}'.");
                Assert.Equal(ErrorType.Validation, res.Error!.Type);
            }

            // R2-9: Entry count cap (> 1000 entries rejected cleanly)
            var manyPkgPath = Path.Combine(_fx.SubDir("many_pkgs"), "many_1050.mbypkg");
            var manyAssets = Enumerable.Range(1, 1050)
                .Select(i => ($"assets/img_{i:D4}.png", TestAssets.ValidPngBytes))
                .ToList();
            await WriteBinaryPackageAsync(manyPkgPath, "Session_PkgFuzz_1", workspaceJson, manyAssets);

            var manyRes = await importer.HandleAsync(new ImportPackageCommand(manyPkgPath, Path.Combine(destBase, "many_out"), PackageConflictPolicy.Copy));
            Assert.False(manyRes.IsSuccess, "pkg import must enforce an archive entry-count cap.");
            Assert.Equal("Package.TooManyEntries", manyRes.Error!.Code);
            Assert.Equal(ErrorType.Validation, manyRes.Error.Type);
        }
        finally
        {
            TryCleanupExtendedDirectory(destBase);
        }
    }

    [Fact]
    public async Task R2_6_R2_17_SessionAssetHygiene_SkipsNtfsJunctionsAndPreservesNonImageFiles()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var scanner = scope.ServiceProvider.GetRequiredService<ScanUnusedSessionAssetsHandler>();
        var pruner = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var ws = _fx.SubDir("hygiene_ws");
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);

        var orphanPng = Path.Combine(assetsDir, "orphan.png");
        await TestAssets.WritePngAsync(orphanPng);

        var nonImageFile = Path.Combine(assetsDir, "not_an_image.txt");
        await File.WriteAllTextAsync(nonImageFile, "USER_NOTES_MUST_SURVIVE");

        var outside = _fx.SubDir("hygiene_outside");
        var secretPng = Path.Combine(outside, "secret_real.png");
        await TestAssets.WritePngAsync(secretPng);

        string? loopJunction = null;
        string? outsideJunction = null;
        if (OperatingSystem.IsWindows())
        {
            loopJunction = Path.Combine(assetsDir, "loop");
            outsideJunction = Path.Combine(assetsDir, "linked_dir");
            CreateNtfsJunction(loopJunction, ws);
            CreateNtfsJunction(outsideJunction, outside);
        }

        try
        {
            var scanRes = await scanner.HandleAsync(new ScanUnusedSessionAssetsCommand(WorkspaceDirectory: ws));
            Assert.True(scanRes.IsSuccess, scanRes.Error?.Description);
            Assert.DoesNotContain(scanRes.Value.UnusedAssets, a => a.RelativePath.Contains("secret_real.png", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(scanRes.Value.UnusedAssets, a => a.RelativePath.EndsWith("not_an_image.txt", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(scanRes.Value.UnusedAssets, a => a.RelativePath.Equals("assets/orphan.png", StringComparison.OrdinalIgnoreCase));

            var pruneRes = await pruner.HandleAsync(new PruneUnusedSessionAssetsCommand(WorkspaceDirectory: ws, PruneVaultOrphans: false));
            Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
            Assert.False(File.Exists(orphanPng), "Unused image orphan.png should be pruned.");
            Assert.True(File.Exists(nonImageFile), "Arbitrary non-image file assets/not_an_image.txt must NOT be deleted by media assets prune.");
            Assert.True(File.Exists(secretPng), "Outside file behind junction must NOT be deleted.");
        }
        finally
        {
            if (loopJunction is not null && Directory.Exists(loopJunction))
                Directory.Delete(loopJunction, recursive: false);
            if (outsideJunction is not null && Directory.Exists(outsideJunction))
                Directory.Delete(outsideJunction, recursive: false);
        }
    }

    [Fact]
    public async Task R2_7_R2_8_SlidingWebAppGenerator_HandlesDeepMarkdownGracefullyAndEnforcesUrlAllowlist()
    {
        // R2-8: file:///, protocol-relative //, and percent/entity-obfuscated schemes must be neutralized to #
        string[] unsafeMarkdowns =
        [
            "[t10](file:///C:/Windows/win.ini)",
            "<file:///C:/Windows/win.ini>",
            "[proto](//evil.example/x)",
            "[enc1](java%09script:alert(1))",
            "[enc2](java%0Ascript:alert(1))",
            "[enc3](%09javascript:alert(1))",
            "[enc4](&amp;#0000106avascript:alert(1))"
        ];

        foreach (var md in unsafeMarkdowns)
        {
            var html = SlidingWebAppGenerator.RenderSafeMarkdownHtml(md);
            Assert.DoesNotContain("file:///", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("//evil.example", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("script:", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("106avascript", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("href=\"#\"", html, StringComparison.Ordinal);
        }

        // Safe links still preserved
        var safeHtml = SlidingWebAppGenerator.RenderSafeMarkdownHtml("[web](https://example.com) [mail](mailto:test@example.com) [sec](#heading)");
        Assert.Contains("href=\"https://example.com\"", safeHtml, StringComparison.Ordinal);
        Assert.Contains("href=\"mailto:test@example.com\"", safeHtml, StringComparison.Ordinal);
        Assert.Contains("href=\"#heading\"", safeHtml, StringComparison.Ordinal);

        // R2-7: Deeply nested Markdown and pathological cloze pipes return clean Validation failure instead of throwing
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var webGen = scope.ServiceProvider.GetRequiredService<IWebAppGenerator>();
        var ws = _fx.SubDir("deep_md_ws");

        string[] pathologicalMarkdowns =
        [
            string.Concat(Enumerable.Range(0, 150).Select(i => new string(' ', i * 2) + "- item\n")),
            string.Concat(Enumerable.Repeat("> ", 500)) + "deep quote",
            "{{" + string.Concat(Enumerable.Repeat("a | ", 500)) + "b}}"
        ];

        int idx = 0;
        foreach (var md in pathologicalMarkdowns)
        {
            idx++;
            var block = ArticleBlock.CreateText($"b{idx}", "a1", md).Value;
            var comp = SessionComponent.Rehydrate("a1", $"Session_DeepMd_{idx}", 1, ComponentKind.Article, null, [block]);
            var session = StudySession.Rehydrate($"Session_DeepMd_{idx}", ws, "a1", [comp], "Deep MD");

            var genRes = await webGen.GenerateForSessionAsync(
                session,
                ws,
                new Dictionary<string, LayoutProfile>(),
                _fx.SubDir($"deep_md_out_{idx}"),
                singleFile: true);

            Assert.False(genRes.IsSuccess, $"Pathological Markdown case #{idx} should return a structured Validation failure instead of throwing or succeeding unsafely.");
            Assert.Equal("Build.MarkdownTooComplex", genRes.Error!.Code);
            Assert.Equal(ErrorType.Validation, genRes.Error.Type);
        }
    }

    [Fact]
    public async Task R2_11_ExtractEquationLatex_EnforcesUpperPageBounds()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var docRepo = scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>();
        var latexHandler = scope.ServiceProvider.GetRequiredService<ExtractEquationLatexHandler>();

        var docDir = _fx.SubDir("pdf_latex_doc");
        var dummyPdf = Path.Combine(docDir, "source.pdf");
        await File.WriteAllBytesAsync(dummyPdf, "%PDF-1.4\n%%EOF\n"u8.ToArray());

        var page1 = PdfPageInfo.Create(1, 612, 783).Value;
        var doc = PdfDocument.Create(
            "Doc_20261227_010000_001",
            "Equation Bounds",
            dummyPdf,
            dummyPdf,
            new string('a', 64),
            docDir,
            OnnxModelProfile.BuiltInModelName,
            0.35,
            DateTimeOffset.UtcNow,
            [page1]).Value;
        Assert.True(doc.AddFigure("Fig_Eq_1", 1, FigureCategory.Formula, BoundingBox.Create(10, 10, 100, 30).Value, 0.9, null, null, DetectionSource.Manual).IsSuccess);
        await docRepo.CreateDocumentAsync(doc);

        var hugeBox = new BoundingBox(0, 0, 999999, 999999);
        var overflowBox = new BoundingBox(1e308, 1e308, 1e308, 1e308);

        foreach (var badBox in new[] { hugeBox, overflowBox })
        {
            var byDoc = await latexHandler.HandleAsync(new ExtractEquationLatexCommand(doc.Id, PageNumber: 1, RegionPts: badBox));
            Assert.False(byDoc.IsSuccess, $"pdf latex by docId must reject out-of-bounds box {badBox}.");
            Assert.Equal(ErrorType.Validation, byDoc.Error!.Type);
            Assert.True(byDoc.Error.Code is "Figure.BoundingBoxOutOfPageBounds" or "Figure.InvalidBoundingBox");

            var byFig = await latexHandler.HandleAsync(new ExtractEquationLatexCommand("Fig_Eq_1", PageNumber: null, RegionPts: badBox));
            Assert.False(byFig.IsSuccess, $"pdf latex by figureId with --box override must reject out-of-bounds box {badBox}.");
            Assert.Equal(ErrorType.Validation, byFig.Error!.Type);
            Assert.True(byFig.Error.Code is "Figure.BoundingBoxOutOfPageBounds" or "Figure.InvalidBoundingBox");
        }
    }

    [Fact]
    public async Task R2_13_R2_14_MediaValidation_RejectsForgedIhdrDecompressionBombAndSvgOptimize()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();
        var imgProc = scope.ServiceProvider.GetRequiredService<IImageProcessor>();

        var dir = _fx.SubDir("media_fuzz");

        // R2-13: 70-byte PNG with patched IHDR dimensions 65535x65535
        var bombPng = Path.Combine(dir, "ihdr_bomb.png");
        var forged = new byte[70];
        // PNG signature
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(forged, 0);
        // IHDR length=13, type="IHDR", width=65535, height=65535
        BinaryPrimitives.WriteInt32BigEndian(forged.AsSpan(8, 4), 13);
        forged[12] = (byte)'I'; forged[13] = (byte)'H'; forged[14] = (byte)'D'; forged[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(forged.AsSpan(16, 4), 65535);
        BinaryPrimitives.WriteInt32BigEndian(forged.AsSpan(20, 4), 65535);
        forged[24] = 8; // bit depth
        forged[25] = 2; // RGB
        await File.WriteAllBytesAsync(bombPng, forged);

        var uploadRes = await vault.IngestFileAsync(bombPng);
        Assert.False(uploadRes.IsSuccess, "media upload must reject forged 65535x65535 IHDR decompression-bomb PNG.");
        Assert.Equal(ErrorType.Validation, uploadRes.Error!.Type);

        // R2-14: media optimize on SVG returns Media.UnsupportedFormat instead of silent success
        var svgPath = Path.Combine(dir, "diagram.svg");
        await File.WriteAllTextAsync(svgPath, """<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10"/></svg>""");

        var optRes = await imgProc.OptimizeImageAsync(svgPath, _fx.SubDir("opt_svg_out"));
        Assert.False(optRes.IsSuccess, "media optimize must reject SVG instead of returning silent success with 0x0 dimensions.");
        Assert.Equal("Media.UnsupportedFormat", optRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, optRes.Error.Type);
    }

    [Fact]
    public async Task R2_15_SessionDescription_EnforcesLengthBound()
    {
        var longDesc = new string('d', 20_000);
        var session = StudySession.Create("Session_DescTest_1", _fx.SubDir("desc_ws")).Value;
        var setRes = session.SetDescription(longDesc);
        Assert.False(setRes.IsSuccess, "StudySession.SetDescription must enforce a maximum description length.");
        Assert.Equal("Session.InvalidDescription", setRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, setRes.Error.Type);

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "Desc Bounds",
            Subject: "Security",
            Topic: "Bounds"))).Value;

        var updRes = await repo.UpdateSessionMetadataAsync(
            created.SessionId,
            description: longDesc,
            hasDescription: true);
        Assert.False(updRes.IsSuccess, "session update --desc must reject 20,000-char descriptions.");
        Assert.Equal("Session.InvalidDescription", updRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, updRes.Error.Type);
    }

    private static void CreateNtfsJunction(string junctionPath, string targetDir)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{targetDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var proc = Process.Start(psi)!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
    }

    private static async Task WriteBinaryPackageAsync(
        string pkgPath,
        string sessionId,
        string workspaceJson,
        IReadOnlyList<(string EntryName, byte[] Content)> binaryEntries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pkgPath)!);
        using var za = ZipFile.Open(pkgPath, ZipArchiveMode.Create);

        var integrity = new Dictionary<string, string>(StringComparer.Ordinal);
        long totalBytes = 0;

        async Task WriteBytesAsync(string entryName, byte[] bytes)
        {
            await using var s = za.CreateEntry(entryName).Open();
            await s.WriteAsync(bytes);
            integrity[entryName.Replace('\\', '/')] = Convert.ToHexStringLower(SHA256.HashData(bytes));
            totalBytes += bytes.Length;
        }

        await WriteBytesAsync("workspace.json", Encoding.UTF8.GetBytes(workspaceJson));
        var assetNames = new List<string>(binaryEntries.Count);
        foreach (var (entryName, bytes) in binaryEntries)
        {
            await WriteBytesAsync(entryName, bytes);
            assetNames.Add(entryName.Replace('\\', '/'));
        }

        var manifestObj = new
        {
            packageVersion = "0.0",
            kind = "session",
            id = sessionId,
            exportedAtUtc = "2026-01-01T00:00:00Z",
            assets = assetNames,
            targetPlatform = "desktop",
            preview = new
            {
                title = sessionId,
                description = string.Empty,
                sessionCount = 1,
                articleCount = 0,
                questionCount = 0,
                assetCount = assetNames.Count,
                totalContentBytes = totalBytes
            },
            sessions = new[]
            {
                new
                {
                    id = sessionId,
                    title = sessionId,
                    description = string.Empty,
                    entryPath = "workspace.json",
                    assetPrefix = "assets/",
                    articleCount = 0,
                    questionCount = 0
                }
            },
            integrity
        };

        var preliminary = JsonSerializer.Serialize(manifestObj);
        var digest = Meloberry.Infrastructure.Packaging.MbypkgExporter.ComputeCanonicalManifestDigest(preliminary);
        if (!string.IsNullOrWhiteSpace(digest))
            integrity["manifest.json"] = digest;

        using var w = new StreamWriter(za.CreateEntry("manifest.json").Open());
        await w.WriteAsync(JsonSerializer.Serialize(manifestObj));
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
