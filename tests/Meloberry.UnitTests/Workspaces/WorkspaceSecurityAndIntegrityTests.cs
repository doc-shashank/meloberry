using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Domain.Workspaces.Presets;
using Meloberry.Infrastructure.Analytics;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure.WebApp;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Xunit;

namespace Meloberry.UnitTests.Workspaces;

public sealed class WorkspaceInputSecurityTests : IDisposable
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
            var html = Meloberry.Infrastructure.WebApp.Pipeline.WebMarkdownRenderer.RenderSafeMarkdownHtml(md);
            Assert.DoesNotContain("file:///", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("//evil.example", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("script:", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("106avascript", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("href=\"#\"", html, StringComparison.Ordinal);
        }

        // Safe links still preserved
        var safeHtml = Meloberry.Infrastructure.WebApp.Pipeline.WebMarkdownRenderer.RenderSafeMarkdownHtml("[web](https://example.com) [mail](mailto:test@example.com) [sec](#heading)");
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

public sealed class SessionBoundaryValidationTests : IDisposable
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

public sealed class AuthoringValidationRegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_unit_qa_remediation");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task SessionAuthoring_DefaultQuizId_AvoidsReservedPositionalSlug()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var created = (await create.HandleAsync(new CreateManagedSessionCommand(Title: "Slug Test", Subject: "General", Topic: "Slugs"))).Value;
        var addRes = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quick Check"), created.SessionId));
        Assert.True(addRes.IsSuccess, addRes.Error?.Description);
        Assert.Equal("quiz_1", addRes.Value.TargetComponentId);
        Assert.True(RefKeyValidator.ValidateAndNormalize(addRes.Value.TargetComponentId).IsSuccess);
    }

    [Fact]
    public async Task WebAppGenerator_EmitsRefKeyForAll12QuizQuestionTypes()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();
        var webGen = scope.ServiceProvider.GetRequiredService<IWebAppGenerator>();
        var wsDir = _fx.SubDir("all12_refkeys_ws");
        await TestAssets.WritePngAsync(Path.Combine(wsDir, "assets", "fig.png"));

        var json = """
            {
              "schemaVersion": "0.0",
              "title": "All 12 RefKeys",
              "components": [
                {
                  "id": "quiz_all12",
                  "kind": "quiz",
                  "title": "All 12",
                  "specs": [
                    { "id": "rk_mcq", "topic": "mcq", "data": { "text": "MCQ?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } },
                    { "id": "rk_fc", "topic": "flashcard", "data": { "front": { "text": "F" }, "back": { "text": "B" } } },
                    { "id": "rk_fb", "topic": "fill-blank", "data": { "text": "Answer is {{alpha}}." } },
                    { "id": "rk_ar", "topic": "assertion-reason", "data": { "assertion": "A", "reason": "R", "answer": "both-explain" } },
                    { "id": "rk_se", "topic": "spot-error", "data": { "text": "The [~~wrong~~ -> right] [term]." } },
                    { "id": "rk_diff", "topic": "diff", "data": { "mode": "fill", "headers": ["F", "A", "B"], "rows": [["R", "{{X}}", "{{Y}}"]] } },
                    { "id": "rk_mech", "topic": "mechanism", "data": { "steps": [{ "text": "S1" }, { "text": "S2" }] } },
                    { "id": "rk_rel", "topic": "relabel", "data": { "imagePath": "assets/fig.png", "boxes": [{ "label": "L1", "rect": [0.1, 0.1, 0.2, 0.2] }] } },
                    { "id": "rk_cls", "topic": "classify", "data": { "buckets": ["B1", "B2"], "items": [{ "text": "I1", "bucket": "B1" }, { "text": "I2", "bucket": "B2" }] } },
                    { "id": "rk_mat", "topic": "match", "data": { "pairs": [{ "left": "L1", "right": "R1" }, { "left": "L2", "right": "R2" }] } },
                    { "id": "rk_num", "topic": "numeric", "data": { "prompt": "Val?", "answer": 10, "tolerance": 1, "toleranceMode": "absolute" } }
                  ]
                },
                {
                  "id": "rk_case",
                  "kind": "caseStudy",
                  "title": "Case",
                  "specs": [
                    { "id": "rk_cs_stem", "topic": "text", "data": { "text": "Stem" } },
                    { "id": "rk_cs_q1", "topic": "mcq", "data": { "text": "Sub1?", "options": [{ "text": "Y", "isCorrect": true }, { "text": "N", "isCorrect": false }] } },
                    { "id": "rk_cs_q2", "topic": "numeric", "data": { "prompt": "Sub2?", "answer": 5, "tolerance": 1, "toleranceMode": "absolute" } }
                  ]
                }
              ]
            }
            """;

        var loadRes = await loader.LoadJsonAsync(json, wsDir);
        Assert.True(loadRes.IsSuccess, string.Join("; ", loadRes.Issues.Select(i => i.Message)));

        // Build session via apply handler + webgen
        var apply = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Workspaces.WorkspaceApplyHandler>();
        var applied = await apply.HandleAsync(new Meloberry.Application.Workspaces.ApplyWorkspaceSpecCommand(
            JsonFilePath: null, InlineJson: json, WorkingDirectory: wsDir, AssetBaseDirectoryOverride: wsDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var outDir = _fx.SubDir("all12_web");
        var genRes = await webGen.GenerateForSessionAsync(
            applied.Value.InMemorySession!,
            applied.Value.StorageDirectory,
            new Dictionary<string, Meloberry.Domain.Layouts.LayoutProfile>(),
            outDir);
        Assert.True(genRes.IsSuccess, genRes.Error?.Description);

        var appJs = await File.ReadAllTextAsync(Path.Combine(outDir, "app.js"));
        foreach (var expectedRef in new[]
        {
            "rk_mcq", "rk_fc", "rk_fb", "rk_ar", "rk_se", "rk_diff",
            "rk_mech", "rk_rel", "rk_cls", "rk_mat", "rk_num", "rk_case"
        })
        {
            Assert.Contains($"\"refKey\":\"{expectedRef}\"", appJs, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PdfDocument_SeparatesTableAndFigureNamespaces_And_AcceptsQualifiedSelectors()
    {
        var page = PdfPageInfo.Create(1, 612, 792).Value;
        var doc = PdfDocument.Create("Doc_ns1", "Ch 3", "a.pdf", "a.pdf", "sha", _fx.WorkDir, "m", 0.5, DateTimeOffset.UtcNow, [page]).Value;

        Assert.True(doc.AddFigure("Fig_1", 1, FigureCategory.Figure, new BoundingBox(50, 50, 200, 150), 0.9, "Figure 3.1: Cells", "Figure 3.1", DetectionSource.OnnxModel).IsSuccess);
        Assert.True(doc.AddFigure("Fig_2", 1, FigureCategory.Table, new BoundingBox(50, 250, 200, 150), 0.9, "Table 3.1: Mediators", "Table 3.1", DetectionSource.OnnxModel).IsSuccess);

        var (figMatches, _) = doc.FindFiguresByNumber("Figure 3.1");
        Assert.Single(figMatches);
        Assert.Equal("Fig_1", figMatches[0].Id);

        var (tblMatches, _) = doc.FindFiguresByNumber("Table 3.1");
        Assert.Single(tblMatches);
        Assert.Equal("Fig_2", tblMatches[0].Id);

        // FigureSequenceAnalyzer must not report a duplicate-number false positive across Figure vs Table
        var anomalies = FigureSequenceAnalyzer.Analyze(doc);
        Assert.DoesNotContain(anomalies.Anomalies, a => a.Code == "Anomaly.DuplicateNumber");

        // FigureQueryParser accepts both #f1 and Doc_ns1#f1
        var bare = FigureQueryParser.ParseSelector("#f1");
        Assert.True(bare.IsSuccess);
        Assert.Equal(FigureSelectorKind.FigureIndex, bare.Value.Kind);
        Assert.Equal(1, bare.Value.IndexOrPage);

        var qual = FigureQueryParser.ParseSelector("Doc_ns1#f2");
        Assert.True(qual.IsSuccess);
        Assert.Equal(FigureSelectorKind.FigureIndex, qual.Value.Kind);
        Assert.Equal(2, qual.Value.IndexOrPage);
    }

    [Fact]
    public void PdfTextAndTableExtractors_HandleSubscriptsLigaturesDropCapsAndSingleColumnTables()
    {
        // 1. Pre-merge subscript & ligature folding: H2O2 and PGI2
        var spans = new List<ParsedTextSpan>
        {
            new(72, 100, 24, 10.0, "H O", Height: 10.0),
            new(80, 104, 4, 7.0, "2", Height: 7.0),
            new(96, 104, 4, 7.0, "2", Height: 7.0),
            new(130, 100, 22, 10.0, "PGI", Height: 10.0),
            new(152, 104, 4, 7.0, "2", Height: 7.0),
            new(160, 100, 70, 10.0, "(prostacyclin)", Height: 10.0),
        };
        var folded = PdfTextStructureExtractor.FoldScriptAndLigatureSpansBeforeMerge(spans, pageW: 612);
        var joined = string.Join(" ", folded.Select(s => s.Text));
        Assert.Contains("H2O2", joined);
        Assert.Contains("PGI2", joined);
        Assert.Contains("(prostacyclin)", joined);

        // 2. Single-column table on a 2-column page must not swallow right-column prose
        var pageInfo = PdfPageInfo.Create(1, 612, 792).Value;
        var tableSpans = new List<ParsedTextSpan>
        {
            new(50, 110, 60, 10, "Mediator", IsBold: true, Height: 10),
            new(140, 110, 80, 10, "Action", IsBold: true, Height: 10),
            new(50, 130, 60, 9.5, "Histamine", Height: 9.5),
            new(140, 130, 90, 9.5, "Vasodilation", Height: 9.5),
            // Adjacent right-column prose inside an over-wide bounding box
            new(340, 115, 210, 10, "Serous Inflammation is marked by", Height: 10),
            new(340, 130, 210, 10, "transudation of cell-poor fluid.", Height: 10)
        };
        var rules = new List<ParsedVectorShape>
        {
            new(IsRectangle: false, new BoundingBox(48, 105, 240, 1.5), SegmentCount: 1),
            new(IsRectangle: false, new BoundingBox(48, 123, 240, 1.5), SegmentCount: 1),
            new(IsRectangle: false, new BoundingBox(48, 145, 240, 1.5), SegmentCount: 1)
        };
        var scene = new ParsedPageScene(pageInfo, [], rules, tableSpans);
        var overWideRegion = new BoundingBox(45, 100, 520, 60);

        var table = PdfTableStructureExtractor.ReconstructFromScene(scene, overWideRegion, "Fig_t1", "Table 3.8", "3.8");
        var md = table.ToMarkdown();
        Assert.Contains("Histamine", md);
        Assert.Contains("Vasodilation", md);
        Assert.DoesNotContain("Serous Inflammation", md);
        Assert.DoesNotContain("cell-poor fluid", md);
    }

    [Fact]
    public void MeloberryStorageOptions_TempEnvVar_PreservesPermanentOnnxBaseDirectory()
    {
        var prevFull = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        var prevTemp = Environment.GetEnvironmentVariable("MBY_APP_DATA_TEMP");
        try
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", null);
            var tempDir = _fx.SubDir("temp_appdata_iso");
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", tempDir);

            var storage = new MeloberryStorageOptions();
            Assert.Equal(Path.GetFullPath(tempDir), storage.AppDataDirectory);
            var expectedOnnx = Path.Combine(MeloberryStorageOptions.CanonicalDefaultAppDataDirectory, "onnx");
            Assert.Equal(expectedOnnx, storage.OnnxBaseDirectory);

            var pdfOpts = new PdfInfrastructureOptions
            {
                AppDataDirectory = storage.AppDataDirectory,
                OnnxBaseDirectory = storage.OnnxBaseDirectory
            };
            Assert.StartsWith(expectedOnnx, pdfOpts.OnnxRuntimeBaseDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(expectedOnnx, pdfOpts.OnnxModelsDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(Path.GetFullPath(tempDir), pdfOpts.PdfCacheDirectory, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", prevFull);
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", prevTemp);
        }
    }

    [Fact]
    public void AnalysisReportStore_RejectsMalformedSubItemResultsMissingSubItemId()
    {
        var store = new AnalysisReportStore(new WorkingDirectoryProvider(), Meloberry.Domain.ContentSpecs.DomainContentSpecRegistry.QuestionKindCatalog);
        var badJson = """
            {
              "schemaVersion": "1.0",
              "workspaceId": "Session_1",
              "sessionMode": "standard",
              "summary": { "totalQuestions": 1, "correctCount": 0, "incorrectCount": 1, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 } },
              "slides": [
                {
                  "slideIndex": 1,
                  "slideId": "q_1",
                  "kind": "relabel",
                  "timeSpentMs": 1000,
                  "attempts": 1,
                  "subItemResults": [
                    { "index": 0, "kind": "relabel", "passed": false }
                  ]
                }
              ]
            }
            """;

        var res = store.ParseAndValidateReport(badJson);
        Assert.False(res.IsSuccess);
        Assert.Equal("Analytics.InvalidReport", res.Error!.Code);
        Assert.Contains("subItemId", res.Error.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FoldScriptAndLigatureSpansBeforeMerge_AppendsTrailingOverlappingLigatureGlyph()
    {
        var spans = new List<ParsedTextSpan>
        {
            new(330.33, 577.11, 104.55, 9.0, "express integrins in a low-af", Height: 8.72),
            new(428.08, 577.11, 6.80, 9.0, "f", Height: 6.42)
        };

        var folded = PdfTextStructureExtractor.FoldScriptAndLigatureSpansBeforeMerge(spans, 612.0);
        Assert.Single(folded);
        Assert.Equal("express integrins in a low-aff", folded[0].Text);
    }
}

public sealed class LayoutAndMediaParityTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_phase3_5_unit");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase3_MarkdownAssetExtractor_ProtectsMarkdownImages_DuringPruneAndCollection()
    {
        var md = """
            Here is an inline image ![diagram](assets/ref_md.png "caption")
            and an HTML img <img src="./assets/html_img.png?v=1" alt="x"/>.
            ```markdown
            ![ignored](assets/in_code_block.png)
            ```
            """;

        var extracted = new List<string>();
        MarkdownAssetReferenceExtractor.ExtractAssetPaths(md, extracted);
        Assert.Contains("assets/ref_md.png", extracted);
        Assert.Contains("assets/html_img.png", extracted);
        Assert.DoesNotContain("assets/in_code_block.png", extracted);

        // End-to-end hygiene test: Markdown-referenced image in inline data & bodyFile survives prune
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "MD Prune",
            Subject: "Media",
            Topic: "Markdown"))).Value;
        var ws = created.StorageDirectory;
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        var refInline = Path.Combine(assetsDir, "ref_inline.png");
        var refBody = Path.Combine(assetsDir, "ref_body.png");
        var unused = Path.Combine(assetsDir, "orphan.png");
        await TestAssets.WritePngAsync(refInline);
        await TestAssets.WritePngAsync(refBody);
        await TestAssets.WritePngAsync(unused);

        var bodyPath = Path.Combine(ws, "notes.md");
        await File.WriteAllTextAsync(bodyPath, "See ![body diagram](assets/ref_body.png)");

        var compId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Notes"), created.SessionId))).Value.TargetComponentId!;
        using var inlineDoc = JsonDocument.Parse("""{"text":"Look at ![inline](assets/ref_inline.png)"}""");
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text", 1, ContentMode: SpecContentMode.Data, Data: inlineDoc.RootElement.Clone()), created.SessionId))).IsSuccess);
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text", 1, ContentMode: SpecContentMode.BodyFile, BodyFile: "notes.md"), created.SessionId))).IsSuccess);

        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(SessionId: created.SessionId));
        Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
        Assert.True(File.Exists(refInline), "Inline Markdown image must be protected.");
        Assert.True(File.Exists(refBody), "BodyFile Markdown image must be protected.");
        Assert.False(File.Exists(unused), "Unreferenced asset should be pruned.");

        // WorkspaceAssetCollector also extracts Markdown images from StudySession
        var block = ArticleBlock.CreateText("b1", "c1", "Text with ![chart](assets/ref_inline.png)").Value;
        var comp = SessionComponent.Rehydrate("c1", "Session_1", 1, ComponentKind.Article, null, [block]);
        var session = StudySession.Rehydrate("Session_1", ws, null, [comp], "Test");
        var sessionAssets = WorkspaceAssetCollector.CollectSessionAssets(session);
        Assert.Contains("assets/ref_inline.png", sessionAssets);
    }

    [Fact]
    public async Task Phase3_TruncatedRasterFiles_RejectedByInspectorAndVault_And_NativeProcessorRejectsInvalid()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var inspector = scope.ServiceProvider.GetRequiredService<IContentInspector>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();

        var dir = _fx.SubDir("truncated_imgs");
        var truncPng = Path.Combine(dir, "trunc.png");
        await File.WriteAllBytesAsync(truncPng, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0]);
        var truncJpg = Path.Combine(dir, "trunc.jpg");
        await File.WriteAllBytesAsync(truncJpg, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1]);

        var insPng = await inspector.CopyAndVerifyImageAsync(truncPng, _fx.SubDir("ws_trunc"));
        Assert.False(insPng.IsSuccess);
        Assert.Equal(ErrorType.Validation, insPng.Error!.Type);

        var insJpg = await inspector.CopyAndVerifyImageAsync(truncJpg, _fx.SubDir("ws_trunc2"));
        Assert.False(insJpg.IsSuccess);
        Assert.Equal(ErrorType.Validation, insJpg.Error!.Type);

        var vPng = await vault.IngestFileAsync(truncPng);
        Assert.False(vPng.IsSuccess);
        Assert.Equal(ErrorType.Validation, vPng.Error!.Type);

        var vJpg = await vault.IngestFileAsync(truncJpg);
        Assert.False(vJpg.IsSuccess);
        Assert.Equal(ErrorType.Validation, vJpg.Error!.Type);

        // VER-35: NativeImageProcessor fails with Validation on .txt, 0-byte .png, and corrupt .png
        var proc = new NativeImageProcessor(new MeloberryStorageOptions { AppDataDirectory = _fx.SubDir("imgproc_appdata") });
        if (proc.IsSupported)
        {
            var txtFile = Path.Combine(dir, "not_img.txt");
            await File.WriteAllTextAsync(txtFile, "hello world");
            var zeroPng = Path.Combine(dir, "zero.png");
            await File.WriteAllBytesAsync(zeroPng, []);

            var rTxt = await proc.OptimizeImageAsync(txtFile, _fx.SubDir("opt_out"));
            Assert.False(rTxt.IsSuccess);
            Assert.Equal("Media.InvalidImage", rTxt.Error!.Code);

            var rZero = await proc.OptimizeImageAsync(zeroPng, _fx.SubDir("opt_out"));
            Assert.False(rZero.IsSuccess);
            Assert.Equal("Media.InvalidImage", rZero.Error!.Code);

            var rTrunc = await proc.OptimizeImageAsync(truncPng, _fx.SubDir("opt_out"));
            Assert.False(rTrunc.IsSuccess);
            Assert.Equal("Media.InvalidImage", rTrunc.Error!.Code);
        }
    }

    [Fact]
    public async Task Phase3_VaultOptimizeToJpeg_UpdatesAliases_CleansOptTmp_And_PruneReclaimsVaultOrphans()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var upload = scope.ServiceProvider.GetRequiredService<UploadSessionAssetHandler>();
        var optimize = scope.ServiceProvider.GetRequiredService<OptimizeMediaImageHandler>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();
        var storage = scope.ServiceProvider.GetRequiredService<IStoragePathProvider>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Opt Sync", Subject: "Media", Topic: "Optimization"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Orphan Source", Subject: "Media", Topic: "Cleanup"))).Value;

        var srcPng = Path.Combine(_fx.SubDir("opt_src"), "photo.png");
        await WriteOpaqueRgbPngAsync(srcPng, 320, 200);
        var up1 = (await upload.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, srcPng, "asset"))).Value;

        var optRes = await optimize.HandleAsync(new OptimizeMediaImageCommand(
            Sha256: up1.Sha256,
            MaxDimensionPx: 256,
            JpegQuality: 85,
            ConvertLargePngPhotosToJpeg: true));
        Assert.True(optRes.IsSuccess, optRes.Error?.Description);
        Assert.True(optRes.Value.WasModified);

        // VER-34: SessionAssetLinks alias & session assets copy updated to .jpg
        var links = await vault.ListSessionUploadsAsync(s1.SessionId);
        Assert.Single(links);
        Assert.EndsWith(".jpg", links[0].AssetAlias, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(s1.StorageDirectory, "assets", links[0].AssetAlias)));
        Assert.False(File.Exists(Path.Combine(s1.StorageDirectory, "assets", "photo.png")));

        // VER-88: No leftover .opt_tmp directories under uploads/
        var optTmpDirs = Directory.GetDirectories(storage.UploadsDirectory, ".opt_tmp*");
        Assert.Empty(optTmpDirs);

        // VER-39 & VER-68: Deleting s2 leaves a Vault orphan; pruning s1 with 0 unused local files still reclaims Vault orphans
        var orphanPdf = Path.Combine(_fx.SubDir("orphan_src"), "notes.md");
        await File.WriteAllTextAsync(orphanPdf, "# Orphan note");
        await upload.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, orphanPdf, "source"));
        await repo.DeleteSessionAsync(s2.SessionId);

        var emptySession = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Empty Prune", Subject: "Media", Topic: "Cleanup"))).Value;
        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(SessionId: emptySession.SessionId, PruneVaultOrphans: true));
        Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
        Assert.Equal(0, pruneRes.Value.RemovedFileCount);
        Assert.Equal(1, pruneRes.Value.VaultOrphansRemoved);
    }

    [Fact]
    public async Task Phase4_AttachSourceAtomicity_LayoutInheritance_RawPresetSave_And_ThemeGuard()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var applyHandler = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var setLayout = scope.ServiceProvider.GetRequiredService<SetLayoutPropertyHandler>();
        var resetLayout = scope.ServiceProvider.GetRequiredService<ResetLayoutProfileHandler>();
        var getLayout = scope.ServiceProvider.GetRequiredService<GetLayoutBoundsHandler>();
        var savePreset = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();

        // VER-06: save with missing --attach-source fails before creating any orphan session
        var orphanWs = _fx.SubDir("orphan_save_ws");
        var irJson = """{"schemaVersion":"0.0","title":"A","components":[{"id":"a1","kind":"article","title":"A","specs":[{"id":"t1","topic":"text","data":{"text":"Hello world"}}]}]}""";
        var beforeSessions = await repo.ListRecentSessionsAsync(100);
        var badAttach = await applyHandler.HandleAsync(new ApplySpecCommand(
            JsonFilePath: null,
            InlineJson: irJson,
            WorkingDirectory: orphanWs,
            AttachSourcePaths: [Path.Combine(orphanWs, "does_not_exist.pdf")]));
        Assert.False(badAttach.IsSuccess);
        Assert.Equal(ErrorType.NotFound, badAttach.Error!.Type);
        var afterSessions = await repo.ListRecentSessionsAsync(100);
        Assert.Equal(beforeSessions.Count, afterSessions.Count);

        // VER-18: layout reset on Tier-2 callout preserves Tier-1 article override "36"
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("article", "blockSpacingPx", "36"))).IsSuccess);
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("callout", "blockSpacingPx", "28"))).IsSuccess);
        var resetRes = await resetLayout.HandleAsync(new ResetLayoutProfileCommand("callout"));
        Assert.True(resetRes.IsSuccess, resetRes.Error?.Description);
        Assert.Equal("36", resetRes.Value.GetValue("blockSpacingPx"));

        var calloutBounds = (await getLayout.HandleAsync(new GetLayoutBoundsQuery("callout"))).Value;
        Assert.Equal("36", calloutBounds.Properties.First(p => p.Property == "blockSpacingPx").CurrentValue);

        // VER-43: SavePresetHandler accepts raw WorkflowPreset JSON
        var rawPresetJson = JsonSerializer.Serialize(new WorkflowPreset(
            Id: "custom_raw_test",
            Name: "Custom Raw Preset",
            Description: "From preset show",
            Components: [new PresetComponent("a1", ComponentKind.Article, "Intro", [])]), MeloberryJsonOptions.StrictCamelCase);
        var savedPreset = await savePreset.HandleAsync(new SavePresetCommand(InlineJson: rawPresetJson));
        Assert.True(savedPreset.IsSuccess, savedPreset.Error?.Description);
        Assert.Equal("Custom Raw Preset", savedPreset.Value.Name);

        // Theme allowlist + multi-mode subtype joining
        Assert.False(ThemeTokens.ValidateOptionalTheme("neon").IsSuccess);
        Assert.True(ThemeTokens.ValidateOptionalTheme("dark").IsSuccess);

        var sCheck = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Check Modes", Subject: "General", Topic: "Modes"))).Value;
        var qCompId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quiz"), sCheck.SessionId))).Value.TargetComponentId!;
        var multiModeAdd = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(qCompId, "mcq", 1, Subtype: null, Modes: ["clinical", "vignette"]), sCheck.SessionId));
        Assert.True(multiModeAdd.IsSuccess, multiModeAdd.Error?.Description);
        Assert.Equal("clinical vignette", multiModeAdd.Value.Session.Components![0].OrderedItems[0].Subtype);
    }

    private static async Task WriteOpaqueRgbPngAsync(string path, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var rawScanlines = new byte[height * (1 + width * 3)];
        for (int y = 0; y < height; y++)
        {
            int rowStart = y * (1 + width * 3);
            rawScanlines[rowStart] = 0;
            for (int x = 0; x < width; x++)
            {
                int px = rowStart + 1 + x * 3;
                rawScanlines[px] = (byte)((x * 255) / Math.Max(1, width - 1));
                rawScanlines[px + 1] = (byte)((y * 255) / Math.Max(1, height - 1));
                rawScanlines[px + 2] = (byte)(((x + y) * 127) / Math.Max(1, width + height - 2));
            }
        }

        byte[] idatPayload;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            idatPayload = ms.ToArray();
        }

        using var outMs = new MemoryStream();
        outMs.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        WritePngChunk(outMs, "IHDR", ihdr);
        WritePngChunk(outMs, "IDAT", idatPayload);
        WritePngChunk(outMs, "IEND", []);
        await File.WriteAllBytesAsync(path, outMs.ToArray());
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        s.Write(lenBuf);

        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);

        uint crc = 0xFFFFFFFFu;
        foreach (byte b in typeBytes) crc = UpdateCrc32(crc, b);
        foreach (byte b in data) crc = UpdateCrc32(crc, b);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBuf = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        s.Write(crcBuf);
    }

    private static uint UpdateCrc32(uint crc, byte b)
    {
        crc ^= b;
        for (int k = 0; k < 8; k++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
    }
}
