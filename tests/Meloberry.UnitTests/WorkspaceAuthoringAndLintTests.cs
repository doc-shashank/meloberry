using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class AddressPatchAndLintTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_addr_lint");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task LintMatrix_CoversAllBlockAndQuestionTypes_Links_Warnings_And_ExportBuildGuards()
    {
        using var sp = _fx.CreateProvider("appdata_lint");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();
        var export = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("lint_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "img.png"));

        // 1. Export/build blocked by Lint.Failed, succeed once fixed
        var mcqApply = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"kind":"quiz","quizType":"mcq","questions":[{"type":"mcq","text":"temp","options":[{"text":"3"},{"text":"4"}]}]}""", _fx.WorkDir))).Value;
        Assert.Equal("Lint.Failed", (await export.HandleAsync(new ExportPackageCommand(mcqApply.TargetId))).Error!.Code);
        Assert.Equal("Lint.Failed", (await build.HandleAsync(new BuildWebAppCommand(mcqApply.TargetId))).Error!.Code);
        var fixedMcqApply = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"kind":"quiz","quizType":"mcq","questions":[{"type":"mcq","text":"2+2?","options":[{"text":"3","isCorrect":false},{"text":"4","isCorrect":true}]}]}""", _fx.WorkDir))).Value;
        var fixedLint = (await lint.HandleAsync(new LintCommand(fixedMcqApply.TargetId))).Value;
        Assert.True(fixedLint.IsClean && fixedLint.WarningCount == 1);

        // 2. Comprehensive invalid session exercising every lint code across Phase 1-3 + native links
        var badSpecPath = await WriteTempJsonAsync(srcDir, "broken_all.json", """
        {
          "kind": "session",
          "title": "Broken All",
          "components": [
            {
              "kind": "article",
              "title": "Bad Article",
              "blocks": [
                { "kind": "text", "text": "Bad [c](mby://card/missing), [a](mby://article/nope), [s](mby://session/Session_Future_001)." },
                { "kind": "table", "headers": ["  ", ""], "alignments": ["diagonal"], "hideableCols": [1, 1, 5], "rows": [["a", "b"]] },
                { "kind": "diagram-explore", "imagePath": "img.png", "hotspots": [{ "label": "Out", "note": "", "rect": [0.85, 0.2, 0.3, 0.1] }] },
                { "kind": "reveal", "steps": [] }
              ]
            },
            {
              "kind": "quiz",
              "quizType": "mixed",
              "title": "Bad Quiz",
              "questions": [
                { "type": "fill-blank", "text": "No blanks." },
                { "type": "fill-blank", "text": "Unbalanced {{blank" },
                { "type": "fill-blank", "text": "Empty {{ | }} blank." },
                { "type": "assertion-reason", "assertion": "A", "reason": "", "answer": "both-explain" },
                { "type": "assertion-reason", "assertion": "A", "reason": "R", "answer": "maybe" },
                { "type": "assertion-reason", "assertion": "A", "reason": "R", "answer": "both-false", "scheme": "4opt" },
                { "type": "spot-error", "text": "Only [~~one~~ -> two]." },
                { "type": "spot-error", "text": "Two [clean] [spans]." },
                { "type": "spot-error", "noError": true, "allowNoError": false, "text": "In [valid] and [~~bad~~ -> good]." },
                { "type": "spot-error", "text": "Empty [valid] and [~~bad~~ -> ]." },
                { "type": "diff", "mode": "bogus", "headers": ["A", "B"], "rows": [["1", "2"]] },
                { "type": "diff", "mode": "fill", "headers": ["A", "B"], "rows": [["1", "2"]] },
                { "type": "diff", "mode": "spot-wrong", "allowNoError": false, "headers": ["A", "B"], "rows": [["1", "2"]] },
                { "type": "diff", "mode": "rearrange", "headers": ["Feature", "OnlyOne"], "rows": [["X", "Y"]] },
                { "type": "mechanism", "steps": [{ "orderGroup": 1, "text": "Only one" }, { "isDistractor": true, "text": "Decoy" }] },
                { "type": "mechanism", "steps": [{ "orderGroup": 1, "text": "Same" }, { "orderGroup": 2, "text": "same" }] },
                { "type": "mechanism", "steps": [{ "orderGroup": 1, "text": "Valid" }, { "orderGroup": 2, "text": "   " }] },
                { "type": "mechanism", "steps": [{ "orderGroup": 1, "text": "O1" }, { "orderGroup": 2, "text": "O2" }, { "isDistractor": true, "text": "D1" }, { "isDistractor": true, "text": "D2" }, { "isDistractor": true, "text": "D3" }] },
                { "type": "relabel", "imagePath": "img.png", "mode": "bad", "style": "neon", "boxes": [{ "label": "Out", "rect": [0.8, 0.2, 0.5, 0.1] }, { "label": "   ", "rect": [0.1, 0.1, 0.2, 0.1] }] },
                { "type": "relabel", "imagePath": "img.png", "mode": "bank", "style": "solid", "boxes": [] },
                { "type": "classify", "buckets": ["OnlyOne"], "items": [{ "bucket": "OnlyOne", "text": "Solo" }] },
                { "type": "classify", "buckets": ["B1", "B2"], "items": [{ "bucket": "B1", "text": "Dup" }, { "bucket": "B2", "text": "Dup" }] },
                { "type": "match", "pairs": [{ "left": "Only1", "right": "R1" }], "distractors": ["D1", "D2"] },
                { "type": "numeric", "prompt": "", "answer": 10, "tolerance": -1 },
                { "type": "case", "stem": "Short", "questions": [{ "type": "numeric", "prompt": "", "answer": 5, "tolerance": 1 }] }
              ]
            }
          ]
        }
        """);

        var badApplied = (await apply.HandleAsync(new ApplySpecCommand(badSpecPath, WorkingDirectory: _fx.WorkDir))).Value;
        var report = (await lint.HandleAsync(new LintCommand(badApplied.TargetId))).Value;
        Assert.False(report.IsClean);

        foreach (var code in new[]
        {
            "Lint.MissingLinkCard", "Lint.UnresolvedArticleLink", "Lint.UnresolvedSessionLink",
            "Lint.InvalidTablePayload", "Lint.InvalidTableHideableCol",
            "Lint.InvalidDiagramHotspotBounds", "Lint.EmptyDiagramHotspotNote", "Lint.EmptyRevealSteps",
            "Lint.NoFillBlanks", "Lint.UnbalancedBlankDelimiters", "Lint.EmptyBlankAnswer",
            "Lint.EmptyAssertionOrReason", "Lint.InvalidAssertionReasonAnswer", "Lint.InvalidAssertionReasonScheme",
            "Lint.InsufficientSpotErrorSpans", "Lint.SpotErrorMissingFault", "Lint.SpotErrorConflictingNoError", "Lint.SpotErrorEmptyCorrection",
            "Lint.InvalidDiffMode", "Lint.DiffMissingBlanks", "Lint.DiffMissingFaults", "Lint.InvalidDiffTable",
            "Lint.InsufficientMechanismSteps", "Lint.DuplicateMechanismStep", "Lint.EmptyMechanismStep", "Lint.ExcessiveMechanismDistractors",
            "Lint.InvalidRelabelMode", "Lint.InvalidRelabelStyle", "Lint.InvalidRelabelBoxBounds", "Lint.EmptyRelabelLabel", "Lint.EmptyRelabelBoxes",
            "Lint.InsufficientClassifyBuckets", "Lint.DuplicateClassifyItem",
            "Lint.InsufficientMatchPairs", "Lint.ExcessiveMatchDistractors",
            "Lint.InvalidNumericTolerance", "Lint.InsufficientCaseQuestions"
        })
        {
            Assert.Contains(report.Issues, i => i.Code == code);
        }
        Assert.Contains(report.Issues, i => i.TargetId.Contains(":sub-0"));

        // 3. Broken image file on disk + null Quiz component + corrupt in-DB FillBlank payload
        foreach (var file in Directory.GetFiles(Path.Combine(badApplied.StorageDirectory, "assets")))
            File.Delete(file);
        var brokenImgReport = (await lint.HandleAsync(new LintCommand(badApplied.TargetId))).Value;
        Assert.Contains(brokenImgReport.Issues, i => i.Code == "Lint.BrokenImageFile");

        var nullQuizStorage = _fx.SubDir("work", "Session_20261124_000001_001");
        Directory.CreateDirectory(Path.Combine(nullQuizStorage, "assets"));
        var nullComp = SessionComponent.Rehydrate("Component_20261124_000001_001", "Session_20261124_000001_001", 1, ComponentKind.Quiz, quiz: null, articleBlocks: []);
        await repo.CreateSessionAsync(StudySession.Rehydrate("Session_20261124_000001_001", nullQuizStorage, nullComp.Id, [nullComp], "Null Quiz"));
        Assert.Contains((await lint.HandleAsync(new LintCommand("Session_20261124_000001_001"))).Value.Issues, i => i.Code == "Lint.EmptyComponent");

        var corruptStorage = _fx.SubDir("work", "Session_20261124_120000_993");
        Directory.CreateDirectory(Path.Combine(corruptStorage, "assets"));
        var corruptQuiz = Quiz.Rehydrate("Component_20261124_120000_993", QuizType.Mixed, corruptStorage,
            [PayloadQuestion.Rehydrate("Q_20261124_120000_993", "Component_20261124_120000_993", 1, QuestionType.FillBlank, """{"text":"Enzyme is {{PFK-1}}."}""")], "Corrupt");
        var corruptComp = SessionComponent.Rehydrate("Component_20261124_120000_993", "Session_20261124_120000_993", 1, ComponentKind.Quiz, corruptQuiz, [], title: "Corrupt");
        await repo.CreateSessionAsync(StudySession.Rehydrate("Session_20261124_120000_993", corruptStorage, corruptComp.Id, [corruptComp], "Corrupt"));
        Assert.Contains((await lint.HandleAsync(new LintCommand("Session_20261124_120000_993"))).Value.Issues, i => i.Code == "Lint.InvalidQuestionPayload");

        // 4. Phase 3 Max* lint warnings when density thresholds are exceeded
        var denseHotspots = string.Join(",", Enumerable.Range(1, PayloadRules.MaxHotspots + 1).Select(idx => $"{{\"label\":\"H{idx}\",\"note\":\"Note {idx}\",\"rect\":[0.1,0.1,0.1,0.1]}}"));
        var denseSteps = string.Join(",", Enumerable.Range(1, PayloadRules.MaxRevealSteps + 1).Select(idx => $"{{\"heading\":\"S{idx}\",\"body\":\"B{idx}\"}}"));
        var denseBuckets = string.Join(",", Enumerable.Range(1, PayloadRules.MaxClassifyBuckets + 1).Select(idx => $"\"B{idx}\""));
        var denseItems = string.Join(",", Enumerable.Range(1, PayloadRules.MaxClassifyItems + 1).Select(idx => $"{{\"bucket\":\"B{(idx % (PayloadRules.MaxClassifyBuckets + 1)) + 1}\",\"text\":\"Item {idx}\"}}"));
        var densePairs = string.Join(",", Enumerable.Range(1, PayloadRules.MaxMatchPairs + 1).Select(idx => $"{{\"left\":\"L{idx}\",\"right\":\"R{idx}\"}}"));
        var denseSubQs = string.Join(",", Enumerable.Range(1, PayloadRules.MaxCaseQuestions + 1).Select(idx => $"{{\"type\":\"numeric\",\"prompt\":\"Q{idx}\",\"answer\":{idx}}}"));
        var denseSpecPath = await WriteTempJsonAsync(srcDir, "dense_warnings.json", $$"""
        {
          "kind": "session",
          "title": "Dense Warnings",
          "components": [
            {
              "kind": "article",
              "title": "Dense Article",
              "blocks": [
                { "kind": "diagram-explore", "imagePath": "img.png", "hotspots": [{{denseHotspots}}] },
                { "kind": "reveal", "steps": [{{denseSteps}}] }
              ]
            },
            {
              "kind": "quiz",
              "quizType": "mixed",
              "title": "Dense Quiz",
              "questions": [
                { "type": "classify", "buckets": [{{denseBuckets}}], "items": [{{denseItems}}] },
                { "type": "match", "pairs": [{{densePairs}}] },
                { "type": "case", "stem": "Dense stem.", "questions": [{{denseSubQs}}] }
              ]
            }
          ]
        }
        """);
        var denseApplied = (await apply.HandleAsync(new ApplySpecCommand(denseSpecPath, WorkingDirectory: _fx.WorkDir))).Value;
        var denseReport = (await lint.HandleAsync(new LintCommand(denseApplied.TargetId))).Value;
        Assert.True(denseReport.IsClean);
        foreach (var warnCode in new[]
        {
            "Lint.ExcessiveDiagramHotspots",
            "Lint.ExcessiveRevealSteps",
            "Lint.ExcessiveClassifyBuckets",
            "Lint.ExcessiveClassifyItems",
            "Lint.ExcessiveMatchPairs",
            "Lint.ExcessiveCaseQuestions"
        })
        {
            Assert.Single(denseReport.Issues, i => i.Severity == "Warning" && i.Code == warnCode);
        }
    }

    [Fact]
    public async Task AddressResolver_ResolvesExternalWorkspaceFolderPath()
    {
        var externalParent = _fx.SubDir("external_unregistered_parent");
        var externalWorkspaces = Path.Combine(externalParent, ".meloberry", "workspaces");
        string storageDir;
        string sessionId;

        using (var sp1 = _fx.CreateProvider("appdata_creator"))
        using (var scope1 = sp1.CreateScope())
        {
            var apply = scope1.ServiceProvider.GetRequiredService<ApplySpecHandler>();
            var applied = await apply.HandleAsync(new ApplySpecCommand(
                null,
                """{"kind":"session","title":"External","components":[{"kind":"article","ref":"intro","title":"Intro","blocks":[{"kind":"text","ref":"b1","text":"Hello external"}]}]}""",
                WorkingDirectory: externalWorkspaces));
            Assert.True(applied.IsSuccess);
            storageDir = applied.Value.StorageDirectory;
            sessionId = applied.Value.TargetId;
        }

        // Resolve using a completely fresh app_settings.db without prior discovery
        using var sp2 = _fx.CreateProvider("appdata_fresh_resolver");
        using var scope2 = sp2.CreateScope();
        var resolver = scope2.ServiceProvider.GetRequiredService<EntityAddressResolver>();

        var directRes = await resolver.ResolveAsync(storageDir);
        Assert.True(directRes.IsSuccess, directRes.Error?.Description);
        Assert.Equal("session", directRes.Value.EntityKind);
        Assert.Equal(sessionId, directRes.Value.WorkspaceId);

        var subRes = await resolver.ResolveAsync($"{storageDir}#c1.b1");
        Assert.True(subRes.IsSuccess, subRes.Error?.Description);
        Assert.Equal("articleBlock", subRes.Value.EntityKind);
        Assert.Equal("Hello external", subRes.Value.ArticleBlock?.TextContent);

        var refRes = await resolver.ResolveAsync($"{storageDir}#b1");
        Assert.True(refRes.IsSuccess, refRes.Error?.Description);
        Assert.Equal("articleBlock", refRes.Value.EntityKind);

        // Also resolve bare unregistered folder name + #subPath directly from CWD
        using var sp3 = _fx.CreateProvider("appdata_fresh_cwd_bare", services =>
        {
            services.AddSingleton<IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(externalParent));
        });
        using var scope3 = sp3.CreateScope();
        var cwdResolver = scope3.ServiceProvider.GetRequiredService<EntityAddressResolver>();
        var bareSubRes = await cwdResolver.ResolveAsync($"{sessionId}#c1.b1");
        Assert.True(bareSubRes.IsSuccess, bareSubRes.Error?.Description);
        Assert.Equal("articleBlock", bareSubRes.Value.EntityKind);
        Assert.Equal("Hello external", bareSubRes.Value.ArticleBlock?.TextContent);
    }

    [Fact]
    public async Task Lint_DetectsDuplicateLinkCardIdAcrossArticles_And_RejectsDuplicateClassifyBucketIds()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        // Fix #6: Duplicate hover link card IDs across two articles in one session
        var dupDir = _fx.SubDir("dup_link_cards");
        await File.WriteAllTextAsync(Path.Combine(dupDir, "_session.md"), "---\nkind: session\ntitle: Dup Links\norder:\n  - 01-a.md\n  - 02-b.md\n---\n");
        await File.WriteAllTextAsync(Path.Combine(dupDir, "01-a.md"), """
            ---
            title: Article A
            ---
            See [note](mby://card/dup-note).

            :::link{id="dup-note" title="First"}
            First body.
            :::
            """);
        await File.WriteAllTextAsync(Path.Combine(dupDir, "02-b.md"), """
            ---
            title: Article B
            ---
            See [note](mby://card/dup-note).

            :::link{id="dup-note" title="Second"}
            Second body.
            :::
            """);
        var dupApply = await apply.HandleAsync(new ApplySpecCommand(dupDir, WorkingDirectory: _fx.WorkDir));
        Assert.True(dupApply.IsSuccess, dupApply.Error?.Description);
        var dupLint = await lint.HandleAsync(new LintCommand(dupApply.Value.TargetId));
        Assert.True(dupLint.IsSuccess);
        Assert.Contains(dupLint.Value.Issues, i => i.Code == "Lint.DuplicateLinkCardId");

        // Non-canonical object classify buckets / bucketId rejected on apply
        var objectBucketApplyJson = """
        {
          "kind": "quiz",
          "quizType": "mixed",
          "title": "Object Classify Apply",
          "questions": [
            {
              "type": "classify",
              "title": "Sort Ions",
              "buckets": [
                { "bucketId": 0, "name": "Cations" },
                { "bucketId": 1, "name": "Anions" }
              ],
              "items": [
                { "text": "Na+", "bucketId": 0 }
              ]
            }
          ]
        }
        """;
        var objectBucketApplyRes = await apply.HandleAsync(new ApplySpecCommand(null, objectBucketApplyJson, _fx.WorkDir));
        Assert.False(objectBucketApplyRes.IsSuccess);

        var validClassifyJson = """
        {
          "kind": "quiz",
          "quizType": "mixed",
          "title": "Valid Classify",
          "questions": [
            {
              "type": "classify",
              "title": "Sort Ions",
              "buckets": ["Cations", "Anions"],
              "items": [
                { "text": "Na+", "bucket": "Cations" },
                { "text": "Cl-", "bucket": "Anions" }
              ]
            }
          ]
        }
        """;
        var validApplyRes = await apply.HandleAsync(new ApplySpecCommand(null, validClassifyJson, _fx.WorkDir));
        Assert.True(validApplyRes.IsSuccess, validApplyRes.Error?.Description);
        var quizId = validApplyRes.Value.TargetId;

        // Fix #9c: Corrupted DB with duplicate classify bucketId caught by Lint
        var loadedSession = await repo.FindSessionAsync(quizId);
        Assert.NotNull(loadedSession);
        var pq = Assert.IsType<PayloadQuestion>(loadedSession!.Session.Components[0].Quiz!.Questions[0]);
        var corruptedPayload = PayloadCodec.Serialize(new ClassifyPayload(
            "Sort Ions",
            [new ClassifyBucket(0, "Cations"), new ClassifyBucket(0, "Anions")],
            [new ClassifyItem(0, 0, "Na+"), new ClassifyItem(1, 0, "Cl-")],
            null));
        Assert.True(pq.SetPayloadJson(corruptedPayload).IsSuccess);
        await repo.UpdateQuestionAsync(loadedSession.Session, pq);

        var corruptLint = await lint.HandleAsync(new LintCommand(quizId));
        Assert.True(corruptLint.IsSuccess);
        Assert.Contains(corruptLint.Value.Issues, i => i.Code == "Lint.DuplicateClassifyBucket" && i.Message.Contains("bucketId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MarkdownProjection_RoundTripsBracketAlt()
    {
        using var sp = _fx.CreateProvider("appdata_md_assets_and_alt");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("md_alt_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "ph_curve.png"));

        var initialSpec = """
        {
          "kind": "session",
          "title": "Acid-Base",
          "components": [
            {
              "kind": "article",
              "title": "Acid-Base",
              "blocks": [
                { "kind": "image", "imagePath": "ph_curve.png", "alt": "Graph of [H+] vs pH" }
              ]
            }
          ]
        }
        """;
        var applied = await apply.HandleAsync(new ApplySpecCommand(null, initialSpec, _fx.WorkDir, AssetBaseDirectoryOverride: srcDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        var wsId = applied.Value.TargetId;

        var wsRecord = await repo.FindSessionAsync(wsId);
        Assert.NotNull(wsRecord);

        // B10: Markdown projection -> apply round-trips image alt containing [H+]
        var exportDir = _fx.SubDir("md_alt_roundtrip_export");
        var mdFiles = WorkspaceMarkdownProjector.ProjectSessionToFiles(wsRecord!.Session);
        foreach (var (name, content) in mdFiles)
            await File.WriteAllTextAsync(Path.Combine(exportDir, name), content);
        var assetsSrc = Path.Combine(wsRecord.StorageDirectory, "assets");
        if (Directory.Exists(assetsSrc))
        {
            var assetsDst = Path.Combine(exportDir, "assets");
            Directory.CreateDirectory(assetsDst);
            foreach (var f in Directory.GetFiles(assetsSrc))
                File.Copy(f, Path.Combine(assetsDst, Path.GetFileName(f)), overwrite: true);
        }
        Assert.Contains(mdFiles.Values, content => content.Contains(@"![Graph of [H+\] vs pH]", StringComparison.Ordinal));

        var roundTripped = await apply.HandleAsync(new ApplySpecCommand(exportDir, WorkingDirectory: _fx.WorkDir));
        Assert.True(roundTripped.IsSuccess, roundTripped.Error?.Description);

        var rtSession = await repo.FindSessionAsync(roundTripped.Value.TargetId);
        Assert.NotNull(rtSession);
        Assert.Equal("Graph of [H+] vs pH", rtSession!.Session.Components[0].ArticleBlocks[0].Alt);
    }

    [Fact]
    public async Task DeletedWorkspaceEntityIndex_BehavesCleanly()
    {
        var cwdDir = _fx.SubDir("patch_cwd");
        await TestAssets.WritePngAsync(Path.Combine(cwdDir, "cwd_diagram.png"));

        using var sp = _fx.CreateProvider("appdata_links_and_index", s =>
            s.AddSingleton<IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(cwdDir)));
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var applied = await apply.HandleAsync(new ApplySpecCommand(null, """
        {
          "kind": "session",
          "title": "Links & Index",
          "components": [
            {
              "kind": "article",
              "title": "Art",
              "blocks": [
                { "kind": "text", "text": "See [card](mby://card/c1)." },
                { "kind": "diagram-explore", "imagePath": "cwd_diagram.png", "hotspots": [ { "label": "Node", "note": "N", "rect": [0.1, 0.1, 0.2, 0.2] } ] }
              ],
              "links": [
                { "id": "c1", "title": "Old", "text": "Old body" }
              ]
            }
          ]
        }
        """, WorkingDirectory: _fx.WorkDir, AssetBaseDirectoryOverride: cwdDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        var wsId = applied.Value.TargetId;

        // Verify deleted workspaces are cleanly ignored by session lookup and session-scoped addressing
        var sessionCtx = await repo.FindSessionAsync(wsId);
        Assert.NotNull(sessionCtx);
        var resolver = scope.ServiceProvider.GetRequiredService<EntityAddressResolver>();
        var compId = sessionCtx!.Session.Components[0].Id;

        var unscopedRes = await resolver.ResolveAsync(compId);
        Assert.False(unscopedRes.IsSuccess);

        var scopedBeforeDelete = await resolver.ResolveAsync($"{wsId}#c1");
        Assert.True(scopedBeforeDelete.IsSuccess, scopedBeforeDelete.Error?.Description);

        Directory.Delete(sessionCtx.StorageDirectory, recursive: true);
        Assert.Null(await repo.FindSessionAsync(wsId));
        var scopedAfterDelete = await resolver.ResolveAsync($"{wsId}#c1");
        Assert.False(scopedAfterDelete.IsSuccess);
    }

    private sealed class FixedWorkingDirectoryProvider(string currentDir) : IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => currentDir;
        public string NormalizeDirectoryPath(string? explicitPath)
        {
            if (string.IsNullOrWhiteSpace(explicitPath))
                return currentDir;
            var trimmed = explicitPath.Trim();
            return Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(currentDir, trimmed));
        }
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private static async Task<string> WriteTempJsonAsync(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        await File.WriteAllTextAsync(path, content);
        return path;
    }
}
