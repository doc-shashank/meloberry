using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Application.UseCases.Json;
using Meloberry.Application.UseCases.Quizzes;
using Meloberry.TestSupport;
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
        var batch = scope.ServiceProvider.GetRequiredService<BatchOperationsHandler>();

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

        // 5. Rollback deletes newly staged markdown file
        var rollbackNote = Path.Combine(srcDir, "rollback_me.md");
        await File.WriteAllTextAsync(rollbackNote, "# Rollback Test");
        var rollbackStageDir = _fx.SubDir("rollback_stage");

        var failBatch = $$"""
        [
          { "op": "asset-add", "dir": {{System.Text.Json.JsonSerializer.Serialize(rollbackStageDir)}}, "file": {{System.Text.Json.JsonSerializer.Serialize(rollbackNote)}}, "kind": "markdown" },
          { "op": "check", "addr": "Session_99999999_000000_000" }
        ]
        """;
        var batchRes = await batch.HandleAsync(new BatchOperationsCommand(InlineJson: failBatch));
        Assert.False(batchRes.IsSuccess);

        var notesDir = Path.Combine(rollbackStageDir, "notes");
        if (Directory.Exists(notesDir))
            Assert.Empty(Directory.GetFiles(notesDir, "rollback_me_*.md"));
    }

    [Fact]
    public async Task DiscoverWebApps_SingleBundleDirectory_CountsAnalysisReportsAndExcludesVerifyLatestJson()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var list = scope.ServiceProvider.GetRequiredService<ListWorkspacesHandler>();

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
          "summary": { "totalSlides": 1, "mcqTotal": 0, "mcqCorrectFirstTry": 0, "mcqCorrectFinal": 0, "mcqAccuracyPercent": 0, "flashcardTotal": 0, "flashcardKnown": 0, "flashcardNeedsReview": 0, "articleSlidesViewed": 1 },
          "slides": [],
          "weakItemIds": []
        }
        """);

        var discovered = await list.DiscoverWebAppsAsync(singleBundle);
        Assert.True(discovered.IsSuccess, discovered.Error?.Description);
        var item = Assert.Single(discovered.Value);
        Assert.Equal(Path.GetFullPath(singleBundle), Path.GetFullPath(item.Path));
        Assert.Equal(1, item.ReportCount);
        Assert.Equal("2026-11-29T09:05:00Z", item.LatestCompletedAtUtc);
    }

    [Fact]
    public async Task DiscoverWebApps_CountsRootAndReportsAnalysisFiles_AndIgnoresMalformedReports()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var list = scope.ServiceProvider.GetRequiredService<ListWorkspacesHandler>();

        var bundleDir = _fx.SubDir("root_and_reports_bundle");
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "index.html"), "<html></html>");
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "app.js"), "console.log('ok');");

        // Valid root-level analysis report
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "root_run.analysis.json"), """
        {
          "schemaVersion": "1.0",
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

        // Malformed root-level analysis file must be ignored rather than inflating reportCount
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "corrupt.analysis.json"), "{bad json");

        var reportsDir = Path.Combine(bundleDir, "reports");
        Directory.CreateDirectory(reportsDir);
        await File.WriteAllTextAsync(Path.Combine(reportsDir, "sub_run.analysis.json"), """
        {
          "schemaVersion": "1.0",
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

        var discovered = await list.DiscoverWebAppsAsync(bundleDir);
        Assert.True(discovered.IsSuccess, discovered.Error?.Description);
        var item = Assert.Single(discovered.Value);
        Assert.Equal(2, item.ReportCount);
        Assert.Equal("2026-11-29T10:15:00Z", item.LatestCompletedAtUtc);
    }
}
