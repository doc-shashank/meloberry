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

        // 1. Export/build blocked by Lint.Failed (e.g. broken native link), succeed once fixed
        var mcqApply = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Broken Link","components":[{"id":"art_bad","kind":"article","title":"Art","specs":[{"id":"s_txt","topic":"text","data":{"text":"See [missing](mby://card/nope)."}}]}]}""", _fx.WorkDir))).Value;
        Assert.Equal("Lint.Failed", (await export.HandleAsync(new ExportPackageCommand(mcqApply.TargetId))).Error!.Code);
        Assert.Equal("Lint.Failed", (await build.HandleAsync(new BuildWebAppCommand(mcqApply.TargetId))).Error!.Code);
        var fixedMcqApply = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Good Quiz","components":[{"id":"q_good","kind":"quiz","title":"Quiz","specs":[{"id":"s_mcq","topic":"mcq","data":{"text":"2+2?","options":[{"text":"3","isCorrect":false},{"text":"4","isCorrect":true}]}}]}]}""", _fx.WorkDir))).Value;
        var fixedLint = (await lint.HandleAsync(new LintCommand(fixedMcqApply.TargetId))).Value;
        Assert.True(fixedLint.IsClean && fixedLint.WarningCount == 1);

        // 2. Session with lint-level errors (unresolved links, duplicate classify/match items, excessive distractors, insufficient case sub-questions)
        var badSpecPath = await WriteTempJsonAsync(srcDir, "broken_all.json", """
        {
          "schemaVersion": "0.0",
          "title": "Broken All",
          "components": [
            {
              "id": "bad_art",
              "kind": "article",
              "title": "Bad Article",
              "specs": [
                { "id": "s_links", "topic": "text", "data": { "text": "Bad [c](mby://card/missing), [a](mby://article/nope), [s](mby://session/Session_Future_001)." } },
                { "id": "s_img", "topic": "image", "data": { "imagePath": "img.png", "alt": "Diag" } }
              ]
            },
            {
              "id": "bad_quiz",
              "kind": "quiz",
              "title": "Bad Quiz",
              "specs": [
                { "id": "s_mech_dup", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "Same" }, { "orderGroup": 2, "text": "same" }] } },
                { "id": "s_mech_dist", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "O1" }, { "orderGroup": 2, "text": "O2" }, { "isDistractor": true, "text": "D1" }, { "isDistractor": true, "text": "D2" }, { "isDistractor": true, "text": "D3" }] } },
                { "id": "s_cls_dup", "topic": "classify", "data": { "buckets": ["B1", "B2"], "items": [{ "bucket": "B1", "text": "Dup" }, { "bucket": "B2", "text": "Dup" }] } },
                { "id": "s_case_short", "topic": "case", "data": { "stem": "Short", "questions": [{ "topic": "numeric", "data": { "prompt": "Q?", "answer": 5, "tolerance": 1, "toleranceMode": "absolute" } }] } }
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
            "Lint.DuplicateMechanismStep", "Lint.ExcessiveMechanismDistractors",
            "Lint.DuplicateClassifyItem", "Lint.InsufficientCaseQuestions"
        })
        {
            Assert.Contains(report.Issues, i => i.Code == code);
        }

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
        var denseSubQs = string.Join(",", Enumerable.Range(1, PayloadRules.MaxCaseQuestions + 1).Select(idx => $"{{\"topic\":\"numeric\",\"data\":{{\"prompt\":\"Q{idx}\",\"answer\":{idx},\"tolerance\":0,\"toleranceMode\":\"absolute\"}}}}"));
        var denseSpecPath = await WriteTempJsonAsync(srcDir, "dense_warnings.json", $$"""
        {
          "schemaVersion": "0.0",
          "title": "Dense Warnings",
          "components": [
            {
              "id": "dense_art",
              "kind": "article",
              "title": "Dense Article",
              "specs": [
                { "id": "s_diag", "topic": "diagram-explore", "data": { "imagePath": "img.png", "hotspots": [{{denseHotspots}}] } },
                { "id": "s_rev", "topic": "reveal", "data": { "steps": [{{denseSteps}}] } }
              ]
            },
            {
              "id": "dense_quiz",
              "kind": "quiz",
              "title": "Dense Quiz",
              "specs": [
                { "id": "s_cls", "topic": "classify", "data": { "buckets": [{{denseBuckets}}], "items": [{{denseItems}}] } },
                { "id": "s_mat", "topic": "match", "data": { "pairs": [{{densePairs}}] } },
                { "id": "s_case", "topic": "case", "data": { "stem": "Dense stem.", "questions": [{{denseSubQs}}] } }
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
                """{"schemaVersion":"0.0","title":"External","components":[{"id":"intro","kind":"article","title":"Intro","specs":[{"id":"b_intro","topic":"text","data":{"text":"Hello external"}}]}]}""",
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

        var refRes = await resolver.ResolveAsync($"{storageDir}#b_intro");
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
        var dupIrPath = Path.Combine(dupDir, "session.json");
        await File.WriteAllTextAsync(dupIrPath, """
            {
              "schemaVersion": "0.0",
              "title": "Dup Links",
              "components": [
                {
                  "id": "art_a",
                  "kind": "article",
                  "title": "Article A",
                  "specs": [
                    { "id": "t_a", "topic": "text", "data": { "text": "See [note](mby://card/dup-note)." } },
                    { "id": "l_a", "topic": "link", "data": { "id": "dup-note", "title": "First", "text": "First body." } }
                  ]
                },
                {
                  "id": "art_b",
                  "kind": "article",
                  "title": "Article B",
                  "specs": [
                    { "id": "t_b", "topic": "text", "data": { "text": "See [note](mby://card/dup-note)." } },
                    { "id": "l_b", "topic": "link", "data": { "id": "dup-note", "title": "Second", "text": "Second body." } }
                  ]
                }
              ]
            }
            """);
        var dupApply = await apply.HandleAsync(new ApplySpecCommand(dupIrPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(dupApply.IsSuccess, dupApply.Error?.Description);
        var dupLint = await lint.HandleAsync(new LintCommand(dupApply.Value.TargetId));
        Assert.True(dupLint.IsSuccess);
        Assert.Contains(dupLint.Value.Issues, i => i.Code == "Lint.DuplicateLinkCardId");

        // Non-canonical object classify buckets / bucketId rejected on apply
        var objectBucketApplyJson = """
        {
          "schemaVersion": "0.0",
          "title": "Object Classify Apply",
          "components": [
            {
              "id": "quiz_bad_cls",
              "kind": "quiz",
              "title": "Object Classify Apply",
              "specs": [
                {
                  "id": "s_bad_cls",
                  "topic": "classify",
                  "data": {
                    "title": "Sort Ions",
                    "buckets": [
                      { "bucketId": 0, "name": "Cations" },
                      { "bucketId": 1, "name": "Anions" }
                    ],
                    "items": [
                      { "text": "Na+", "bucketId": 0 }
                    ]
                  }
                }
              ]
            }
          ]
        }
        """;
        var objectBucketApplyRes = await apply.HandleAsync(new ApplySpecCommand(null, objectBucketApplyJson, _fx.WorkDir));
        Assert.False(objectBucketApplyRes.IsSuccess);

        var validClassifyJson = """
        {
          "schemaVersion": "0.0",
          "title": "Valid Classify",
          "components": [
            {
              "id": "quiz_cls",
              "kind": "quiz",
              "title": "Valid Classify",
              "specs": [
                {
                  "id": "s_cls",
                  "topic": "classify",
                  "data": {
                    "title": "Sort Ions",
                    "buckets": ["Cations", "Anions"],
                    "items": [
                      { "text": "Na+", "bucket": "Cations" },
                      { "text": "Cl-", "bucket": "Anions" }
                    ]
                  }
                }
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
          "schemaVersion": "0.0",
          "title": "Acid-Base",
          "components": [
            {
              "id": "art_ab",
              "kind": "article",
              "title": "Acid-Base",
              "specs": [
                { "id": "img_ph", "topic": "image", "data": { "imagePath": "ph_curve.png", "alt": "Graph of [H+] vs pH" } }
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

        // B10: JSON Session IR projection -> apply round-trips image alt containing [H+]
        var exportDir = _fx.SubDir("ir_alt_roundtrip_export");
        var irJson = WorkspaceIrProjector.ProjectSessionToIrJson(wsRecord!.Session);
        var irPath = Path.Combine(exportDir, "session.json");
        await File.WriteAllTextAsync(irPath, irJson);
        var assetsSrc = Path.Combine(wsRecord.StorageDirectory, "assets");
        if (Directory.Exists(assetsSrc))
        {
            var assetsDst = Path.Combine(exportDir, "assets");
            Directory.CreateDirectory(assetsDst);
            foreach (var f in Directory.GetFiles(assetsSrc))
                File.Copy(f, Path.Combine(assetsDst, Path.GetFileName(f)), overwrite: true);
        }
        Assert.Contains("Graph of [H+] vs pH", irJson, StringComparison.Ordinal);

        var roundTripped = await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir));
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
          "schemaVersion": "0.0",
          "title": "Links & Index",
          "components": [
            {
              "id": "art_idx",
              "kind": "article",
              "title": "Art",
              "specs": [
                { "id": "s_txt", "topic": "text", "data": { "text": "See [card](mby://card/card_old)." } },
                { "id": "s_diag", "topic": "diagram-explore", "data": { "imagePath": "cwd_diagram.png", "hotspots": [ { "label": "Node", "note": "N", "rect": [0.1, 0.1, 0.2, 0.2] } ] } },
                { "id": "s_lnk", "topic": "link", "data": { "id": "card_old", "title": "Old", "text": "Old body" } }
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
