using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class ContentSpecsAndMarkdownTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_specs_ir");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void PayloadRules_InlineMicroSyntax_And_NormalizedRects_Work()
    {
        // Fill-blank {{primary | alias}} parsing
        var fb = PayloadRules.ParseFillBlankTemplate("The ion is {{sodium | Na+}} and channel is {{Nav1.5}}.");
        Assert.True(fb.IsSuccess, fb.Error?.Description);
        Assert.Equal(2, fb.Value.Count);

        // Spot-error [~~wrong~~ -> fix] parsing
        var se = PayloadRules.ParseSpotErrorTemplate("The [left ventricle] pumps into [~~pulmonary artery~~ -> aorta].");
        Assert.True(se.IsSuccess, se.Error?.Description);
        var candidates = se.Value.Where(s => s.IsCandidate).ToList();
        Assert.Equal(2, candidates.Count);
        Assert.False(candidates[0].IsError);
        Assert.True(candidates[1].IsError);

        // RelabelBox uses canonical rect:[x,y,w,h]
        var b1 = new RelabelBox(0, "Aorta", ["Arch"], [0.1, 0.2, 0.3, 0.15]);
        var b2 = new RelabelBox(1, "Vena Cava", [], [0.5, 0.2, 0.25, 0.15]);
        var resolved = PayloadRules.ResolveHotspotsFromSidecar(
            [b1, b2],
            [new DiagramHotspotAnnotation("Aorta", "Main systemic artery")]);
        Assert.True(resolved.IsSuccess, resolved.Error?.Description);
        Assert.Single(resolved.Value);
        Assert.Equal([0.1, 0.2, 0.3, 0.15], resolved.Value[0].Rect);

        // Numeric tolerance (absolute and percent)
        var absNum = new NumericPayload("Prompt", 10.0, 0.5, "absolute", "mg/dL", null, null, null);
        Assert.Equal("absolute", absNum.ToleranceMode);
        var pctNum = new NumericPayload("Prompt", 100.0, 5.0, "percent", "%", null, null, null);
        Assert.Equal("percent", pctNum.ToleranceMode);
    }

    [Fact]
    public async Task SessionIrLoader_All19Specs_ApplyAndProjectRoundTrip_PreservesAllContent()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var irLoader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("all19_ir");
        Directory.CreateDirectory(Path.Combine(srcDir, "assets"));
        Directory.CreateDirectory(Path.Combine(srcDir, "content"));
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "assets", "fig.png"));
        await File.WriteAllTextAsync(Path.Combine(srcDir, "content", "intro.md"), "## Overview\n\nSee [vWF](mby://card/vwf_card).");

        var sessionJson = """
            {
              "schemaVersion": "0.0",
              "title": "All 19 Specs IR",
              "description": "Round-trip test",
              "components": [
                {
                  "id": "art_main",
                  "kind": "article",
                  "title": "Article",
                  "specs": [
                    { "id": "s_text", "topic": "text", "bodyFile": "content/intro.md" },
                    { "id": "s_img", "topic": "image", "data": { "imagePath": "assets/fig.png", "caption": "Fig 1", "alt": "Diagram" } },
                    { "id": "s_call", "topic": "callout", "data": { "tone": "clinical", "title": "Pearl", "text": "Key point." } },
                    { "id": "s_tbl", "topic": "table", "data": { "title": "Table", "headers": ["A", "B"], "rows": [["1", "2"]] } },
                    { "id": "s_diag", "topic": "diagram-explore", "data": { "title": "Map", "imagePath": "assets/fig.png", "hotspots": [{ "label": "P1", "note": "Note 1", "rect": [0.1, 0.1, 0.2, 0.2] }] } },
                    { "id": "s_rev", "topic": "reveal", "data": { "title": "Steps", "showFirst": true, "steps": [{ "heading": "S1", "body": "B1" }] } },
                    { "id": "s_lnk", "topic": "link", "data": { "id": "vwf_card", "title": "vWF", "text": "Bridges collagen." } }
                  ]
                },
                {
                  "id": "quiz_main",
                  "kind": "quiz",
                  "title": "Quiz",
                  "specs": [
                    { "id": "s_mcq", "topic": "mcq", "data": { "text": "Q?", "options": [{ "text": "Yes", "isCorrect": true }, { "text": "No", "isCorrect": false }] } },
                    { "id": "s_fc", "topic": "flashcard", "data": { "front": { "text": "F" }, "back": { "text": "B" } } },
                    { "id": "s_fb", "topic": "fill-blank", "data": { "text": "Ion is {{Na+}}." } },
                    { "id": "s_ar", "topic": "assertion-reason", "data": { "assertion": "A", "reason": "R", "answer": "both-explain", "scheme": "4opt" } },
                    { "id": "s_se", "topic": "spot-error", "data": { "text": "The [heart] pumps [~~air~~ -> blood]." } },
                    { "id": "s_diff", "topic": "diff", "data": { "mode": "fill", "headers": ["F", "A", "B"], "rows": [["X", "{{1}}", "{{2}}"]] } },
                    { "id": "s_mech", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "Step 1" }, { "orderGroup": 2, "text": "Step 2" }] } },
                    { "id": "s_rel", "topic": "relabel", "data": { "imagePath": "assets/fig.png", "boxes": [{ "label": "L1", "rect": [0.1, 0.1, 0.2, 0.2] }] } },
                    { "id": "s_case", "topic": "case", "data": { "title": "Case", "stem": "Vignette.", "questions": [{ "topic": "mcq", "data": { "text": "Dx?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }] } },
                    { "id": "s_cls", "topic": "classify", "data": { "buckets": ["G1", "G2"], "items": [{ "bucket": "G1", "text": "I1" }, { "bucket": "G2", "text": "I2" }] } },
                    { "id": "s_mat", "topic": "match", "data": { "pairs": [{ "left": "L1", "right": "R1" }, { "left": "L2", "right": "R2" }] } },
                    { "id": "s_num", "topic": "numeric", "data": { "prompt": "Val?", "answer": 42, "tolerance": 5, "toleranceMode": "percent", "unit": "u" } }
                  ]
                }
              ]
            }
            """;

        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, sessionJson);

        var applied = await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var loaded = await repo.FindSessionAsync(applied.Value.TargetId);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Session.Components.Count);
        Assert.Equal(6, loaded.Session.Components[0].ArticleBlocks.Count);
        Assert.Single(loaded.Session.Components[0].LinkCards);
        Assert.Equal(12, loaded.Session.Components[1].Quiz!.Questions.Count);

        // Project back to canonical IR JSON and re-load strictly
        var projectedJson = WorkspaceIrProjector.ProjectSessionToIrJson(loaded.Session);
        var rtDir = _fx.SubDir("all19_roundtrip");
        Directory.CreateDirectory(Path.Combine(rtDir, "assets"));
        await TestAssets.WritePngAsync(Path.Combine(rtDir, "assets", "fig.png"));
        var rtPath = Path.Combine(rtDir, "session.json");
        await File.WriteAllTextAsync(rtPath, projectedJson);

        var reloaded = await irLoader.LoadFileAsync(rtPath);
        Assert.True(reloaded.IsSuccess, string.Join("; ", reloaded.Issues.Select(i => $"{i.Path}: {i.Message}")));
        Assert.Equal(2, reloaded.Spec!.Components!.Count);
        Assert.Equal(6, reloaded.Spec.Components[0].Blocks!.Count);
        Assert.Equal(12, reloaded.Spec.Components[1].Questions!.Count);
    }

    [Fact]
    public async Task GenerateScaffoldHandler_EmitsValidCanonicalSessionJson_ForAll19Specs()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var scaffold = scope.ServiceProvider.GetRequiredService<GenerateScaffoldHandler>();
        var irLoader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();

        var ws = _fx.SubDir("scaffold_19");
        var components = new List<BlueprintComponent>
        {
            new("art_1", BlueprintComponentKind.Article, "All Article Specs",
                ContentTopicCatalog.ArticleTopics.Select((t, i) => new BlueprintSpecInstance($"a_{i + 1}", t, i + 1)).ToList()),
            new("quiz_1", BlueprintComponentKind.Quiz, "All Quiz Specs",
                ContentTopicCatalog.QuizTopics.Select((t, i) => new BlueprintSpecInstance($"q_{i + 1}", t, i + 1)).ToList())
        };
        var draft = WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Title: "Scaffold 19",
            Description: "Desc",
            WorkingDirectory: ws,
            Components: components), ws);

        var outPath = Path.Combine(_fx.SubDir("scaffold_out"), "session.json");
        var genRes = await scaffold.HandleAsync(new GenerateScaffoldCommand(
            InlineJson: JsonSerializer.Serialize(draft.ToSnapshot(), Meloberry.Application.Kernel.MeloberryJsonOptions.StrictCamelCase),
            OutputPath: outPath,
            AllowPlaceholders: true,
            BaseDirectoryOverride: ws));
        Assert.True(genRes.IsSuccess, genRes.Error?.Description);
        Assert.True(File.Exists(outPath));

        var loaded = await irLoader.LoadFileAsync(outPath);
        Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Issues.Select(i => $"{i.Path}: {i.Message}")));
        Assert.Equal(2, loaded.Spec!.Components!.Count);
    }

    [Fact]
    public void ContentSpecStarterFactory_ProducesValidStarterDataForAll19Topics()
    {
        foreach (var topic in ContentTopicCatalog.AllTopics)
        {
            bool reqPh = false;
            var node = ContentSpecStarterFactory.BuildPlaceholderData(topic, null, $"{topic}_1", ref reqPh);
            Assert.NotNull(node);
            Assert.True(node.Count > 0, $"Starter for '{topic}' was empty.");
        }
    }
}
