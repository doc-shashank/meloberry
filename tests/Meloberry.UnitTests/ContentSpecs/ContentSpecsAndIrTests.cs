using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs.Specs.Mcq;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Layouts;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.ContentSpecs.Parsers;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.Infrastructure.Layouts;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;
using System.Text.Json;
using Xunit;

namespace Meloberry.UnitTests.ContentSpecs;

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
    public async Task SessionIrLoader_All18Specs_ApplyAndProjectRoundTrip_PreservesAllContent()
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
              "title": "All 18 Specs IR",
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
                    { "id": "s_cls", "topic": "classify", "data": { "buckets": ["G1", "G2"], "items": [{ "bucket": "G1", "text": "I1" }, { "bucket": "G2", "text": "I2" }] } },
                    { "id": "s_mat", "topic": "match", "data": { "pairs": [{ "left": "L1", "right": "R1" }, { "left": "L2", "right": "R2" }] } },
                    { "id": "s_num", "topic": "numeric", "data": { "prompt": "Val?", "answer": 42, "tolerance": 5, "toleranceMode": "percent", "unit": "u" } }
                  ]
                },
                {
                  "id": "case_1",
                  "kind": "caseStudy",
                  "title": "Case Study",
                  "specs": [
                    { "id": "cs_txt", "topic": "text", "data": { "text": "Vignette." } },
                    { "id": "cs_mcq", "topic": "mcq", "data": { "text": "Dx?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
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
        Assert.Equal(3, loaded!.Session.Components.Count);
        Assert.Equal(6, loaded.Session.Components[0].ArticleBlocks.Count);
        Assert.Single(loaded.Session.Components[0].LinkCards);
        Assert.Equal(11, loaded.Session.Components[1].Quiz!.Questions.Count);
        Assert.Equal(ComponentKind.CaseStudy, loaded.Session.Components[2].Kind);
        Assert.Single(loaded.Session.Components[2].ArticleBlocks);
        Assert.Single(loaded.Session.Components[2].Quiz!.Questions);

        // Project back to canonical IR JSON and re-load strictly
        var projectedJson = WorkspaceIrProjector.ProjectSessionToIrJson(loaded.Session);
        var rtDir = _fx.SubDir("all19_roundtrip");
        Directory.CreateDirectory(Path.Combine(rtDir, "assets"));
        await TestAssets.WritePngAsync(Path.Combine(rtDir, "assets", "fig.png"));
        var rtPath = Path.Combine(rtDir, "session.json");
        await File.WriteAllTextAsync(rtPath, projectedJson);

        var reloaded = await irLoader.LoadFileAsync(rtPath);
        Assert.True(reloaded.IsSuccess, string.Join("; ", reloaded.Issues.Select(i => $"{i.Path}: {i.Message}")));
        Assert.Equal(3, reloaded.Spec!.Components!.Count);
        Assert.Equal(6, reloaded.Spec.Components[0].Blocks!.Count);
        Assert.Equal(11, reloaded.Spec.Components[1].Questions!.Count);
        Assert.Single(reloaded.Spec.Components[2].Blocks!);
        Assert.Single(reloaded.Spec.Components[2].Questions!);
    }

    [Fact]
    public async Task ContentSpecStarterFactory_ProducesValidStarterDataForAll18Topics()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var irLoader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();

        var ws = _fx.SubDir("starters_19_ws");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "placeholder.png"));

        foreach (var topic in ContentTopicCatalog.AllTopics)
        {
            bool reqPh = false;
            var node = ContentSpecStarterFactory.BuildPlaceholderData(topic, null, $"{topic}_1", ref reqPh);
            Assert.NotNull(node);
            Assert.True(node.Count > 0, $"Starter for '{topic}' was empty.");

            var el = WorkspaceIrProjector.ToJsonElement(node);
            var parsed = await irLoader.ParseSpecDataAsync(topic, el, null, ws);
            Assert.True(parsed.IsSuccess, $"Starter for '{topic}' failed IR parsing: {parsed.Error?.Description}");
        }

        // Relabel default style is aligned to 'solid' across starter, parser, and schema
        bool relPh = false;
        var relStarter = ContentSpecStarterFactory.BuildPlaceholderData("relabel", null, "rel_1", ref relPh);
        Assert.Equal("solid", relStarter["style"]?.GetValue<string>());
    }

    [Fact]
    public async Task SessionIrLoader_RejectsHollowDataAcrossAll18Specs()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var irLoader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();
        var hollowObj = JsonSerializer.SerializeToElement(new { title = "Placeholder title only" });
        foreach (var topic in ContentTopicCatalog.AllTopics)
        {
            var res = await irLoader.ParseSpecDataAsync(topic, hollowObj, null, _fx.WorkDir);
            Assert.False(res.IsSuccess, $"Topic '{topic}' should reject hollow data lacking core fields.");
        }
    }

    [Fact]
    public async Task SessionAuthoring_ResolvesMasksPathInsideCaseStudyRelabel_AndLabelsDiagramSidecarErrors()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var sidecarReader = scope.ServiceProvider.GetRequiredService<ISidecarFileReader>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Case Relabel Sidecar",
            Subject: "Renal",
            Topic: "Nephron"))).Value;
        var ws = created.StorageDirectory;
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "nephron.png"));
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "nephron.meta.json"), """
            {
              "pixelWidth": 1000,
              "pixelHeight": 500,
              "appliedMasks": [
                { "text": "Glomerulus", "pixelX": 100, "pixelY": 50, "pixelWidth": 200, "pixelHeight": 100 }
              ]
            }
            """);

        var addComp = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.CaseStudy, "Renal Case"), created.SessionId));
        var cid = addComp.Value.TargetComponentId!;
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(cid, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Patient presents with proteinuria." })), created.SessionId))).IsSuccess);
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(cid, "relabel", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new
                {
                    imagePath = "assets/nephron.png",
                    mode = "bank",
                    style = "solid",
                    masksPath = "assets/nephron.meta.json"
                })), created.SessionId))).IsSuccess);
        var lastMut = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(cid, "numeric", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new
                {
                    prompt = "Normal GFR (mL/min)?",
                    answer = 120,
                    tolerance = 10,
                    toleranceMode = "percent"
                })), created.SessionId));
        Assert.True(lastMut.IsSuccess, lastMut.Error?.Description);
        Assert.True(lastMut.Value.Readiness.IsReady);

        // Diagram-explore sidecar error reports 'Diagram-explore' (not 'Relabel')
        var missingDiagSidecar = await SpecMaterializer.ResolveDiagramHotspotsFromSidecarAsync(
            "assets/missing.meta.json",
            [new DiagramHotspot(0, "Glomerulus", "Note", [])],
            ws,
            sidecarReader);
        Assert.False(missingDiagSidecar.IsSuccess);
        Assert.Contains("Diagram-explore", missingDiagSidecar.Error!.Description);
        Assert.DoesNotContain("Relabel", missingDiagSidecar.Error.Description);
    }

    [Fact]
    public async Task GetSchemaHandler_SupportsContributors_VariantSubtypes_ModuleNestedTypes_AndFullJsonSchema()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var schemaHandler = scope.ServiceProvider.GetRequiredService<GetSchemaHandler>();

        // Contributed non-content topics resolve cleanly via ISchemaTopicContributor
        var contribRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["preset", "build", "pkg", "review"]));
        Assert.True(contribRes.IsSuccess, contribRes.Error?.Description);
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "preset");
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "build");
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "pkg");
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "review");

        // Variant-aware starter templates via Subtype
        var mcqMultiRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["mcq"], IncludeTemplates: true, IncludeNested: true, Subtype: "multi"));
        Assert.True(mcqMultiRes.IsSuccess, mcqMultiRes.Error?.Description);
        var mcqStarter = Assert.Single(mcqMultiRes.Value.Schemas).StarterData!.Value;
        Assert.True(mcqStarter.GetProperty("isMultiCorrect").GetBoolean());
        Assert.NotNull(mcqMultiRes.Value.NestedTypes);
        Assert.True(mcqMultiRes.Value.NestedTypes!.ContainsKey("mcqOption"));

        var diffSpotRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["diff"], IncludeTemplates: true, Subtype: "spot-wrong bank"));
        Assert.True(diffSpotRes.IsSuccess, diffSpotRes.Error?.Description);
        var diffStarter = Assert.Single(diffSpotRes.Value.Schemas).StarterData!.Value;
        Assert.Equal("spot-wrong", diffStarter.GetProperty("mode").GetString());
        Assert.True(diffStarter.GetProperty("bank").GetBoolean());

        // Full Draft 2020-12 JSON Schema emits per-topic specData_* $defs and allOf discriminators for all 18 specs
        var fullSchemaRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["session-ir"], IncludeJsonSchema: true));
        Assert.True(fullSchemaRes.IsSuccess, fullSchemaRes.Error?.Description);
        var jsonSchema = fullSchemaRes.Value.SessionIrJsonSchema!.Value;
        var defs = jsonSchema.GetProperty("$defs");
        foreach (var topic in ContentTopicCatalog.AllTopics)
        {
            var defKey = $"specData_{topic.Replace('-', '_')}";
            Assert.True(defs.TryGetProperty(defKey, out var topicDataDef), $"Missing $defs.{defKey} in strict JSON Schema.");
            Assert.Equal("object", topicDataDef.GetProperty("type").GetString());
        }
        var specAllOf = defs.GetProperty("spec").GetProperty("allOf");
        Assert.Equal(ContentTopicCatalog.AllTopics.Count, specAllOf.GetArrayLength());
    }

    [Fact]
    public async Task SessionIrLoader_SuggestsClosestPropertyNameOnTypo()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();

        var typoJson = """
            {
              "schemaVersion": "0.0",
              "title": "Typo Hints",
              "components": [
                {
                  "id": "a1",
                  "kind": "article",
                  "title": "Art",
                  "specs": [
                    { "id": "img1", "topic": "image", "data": { "imgPath": "assets/a.png", "ImagePath": "assets/a.png" } }
                  ]
                },
                {
                  "id": "q1",
                  "kind": "quiz",
                  "title": "Quiz",
                  "specs": [
                    {
                      "id": "m1",
                      "topic": "mcq",
                      "data": {
                        "text": "Q?",
                        "explanationText": "Because.",
                        "zzzTotallyUnrelated": 1,
                        "options": [
                          { "text": "A", "isCorrect": true },
                          { "text": "B", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """;

        var res = await loader.LoadJsonAsync(typoJson, _fx.WorkDir);
        Assert.False(res.IsSuccess);

        var imgPathIssue = Assert.Single(res.Issues, i => i.Path.EndsWith(".imgPath", StringComparison.Ordinal));
        Assert.Equal("Did you mean 'imagePath'?", imgPathIssue.Hint);

        var caseIssue = Assert.Single(res.Issues, i => i.Path.EndsWith(".ImagePath", StringComparison.Ordinal));
        Assert.Equal("Did you mean 'imagePath'?", caseIssue.Hint);

        var expIssue = Assert.Single(res.Issues, i => i.Path.EndsWith(".explanationText", StringComparison.Ordinal));
        Assert.Equal("Did you mean 'explanation'?", expIssue.Hint);

        var unrelatedIssue = Assert.Single(res.Issues, i => i.Path.EndsWith(".zzzTotallyUnrelated", StringComparison.Ordinal));
        Assert.Null(unrelatedIssue.Hint);
    }

    [Fact]
    public async Task SmarterLinter_SessionCensus_And_SubtypeRoundTrip_WorkTogether()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("smart_lint_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "fig.png"));

        var json = """
            {
              "schemaVersion": "0.0",
              "title": "Smart Lint & Census",
              "components": [
                {
                  "id": "art_main",
                  "kind": "article",
                  "title": "Article",
                  "specs": [
                    { "id": "s_txt", "topic": "text", "data": { "text": "Review $E = mc^2$ and [used](mby://card/used_card)." } },
                    { "id": "s_call", "topic": "callout", "data": { "tone": "warning", "text": "Watch out." } },
                    {
                      "id": "s_diag",
                      "topic": "diagram-explore",
                      "data": {
                        "imagePath": "fig.png",
                        "hotspots": [
                          { "label": "Node A", "note": "First", "rect": [0.1, 0.1, 0.2, 0.2] },
                          { "label": "node a", "note": "Duplicate label", "rect": [0.4, 0.1, 0.2, 0.2] }
                        ]
                      }
                    },
                    { "id": "l_used", "topic": "link", "data": { "id": "used_card", "text": "Used card body." } },
                    { "id": "l_unused", "topic": "link", "data": { "id": "orphan_card", "text": "Never referenced." } }
                  ]
                },
                {
                  "id": "quiz_main",
                  "kind": "quiz",
                  "title": "Quiz",
                  "specs": [
                    {
                      "id": "q_mcq",
                      "topic": "mcq",
                      "data": {
                        "text": "Pick one?",
                        "isMultiCorrect": true,
                        "explanation": "See [missing card](mby://card/ghost_card) and [missing art](mby://article/no_such_art).",
                        "options": [
                          { "text": "Same", "isCorrect": true },
                          { "text": "same", "isCorrect": false }
                        ]
                      }
                    },
                    {
                      "id": "q_rel",
                      "topic": "relabel",
                      "data": {
                        "imagePath": "fig.png",
                        "mode": "recall",
                        "boxes": [
                          { "label": "Aorta", "rect": [0.1, 0.1, 0.2, 0.2] },
                          { "label": "aorta", "rect": [0.5, 0.1, 0.2, 0.2] }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """;

        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, json);

        var applied = await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var lintRes = await lint.HandleAsync(new LintCommand(applied.Value.TargetId));
        Assert.True(lintRes.IsSuccess, lintRes.Error?.Description);
        var report = lintRes.Value;

        Assert.Contains(report.Issues, i => i.Code == "Lint.UnusedLinkCard" && i.Severity == "Warning");
        var missingCardIssue = Assert.Single(report.Issues, i => i.Code == "Lint.MissingLinkCard");
        Assert.DoesNotContain(":::link", missingCardIssue.Message);
        Assert.Contains("topic 'link'", missingCardIssue.Message);
        Assert.Contains(report.Issues, i => i.Code == "Lint.UnresolvedArticleLink");
        Assert.Contains(report.Issues, i => i.Code == "Lint.MultiCorrectSingleAnswer" && i.Severity == "Warning");
        Assert.Contains(report.Issues, i => i.Code == "Lint.DuplicateMcqOption" && i.Severity == "Warning");
        Assert.Contains(report.Issues, i => i.Code == "Lint.DuplicateDiagramHotspot" && i.Severity == "Warning");
        Assert.Contains(report.Issues, i => i.Code == "Lint.DuplicateRelabelBox" && i.Severity == "Warning");

        // Census is attached directly to session lint reports
        Assert.NotNull(report.Census);
        var census = report.Census!;
        Assert.Equal(2, census.ComponentCount);
        Assert.Equal(1, census.ArticleCount);
        Assert.Equal(1, census.QuizCount);
        Assert.Equal(3, census.BlockCount);
        Assert.Equal(2, census.LinkCardCount);
        Assert.Equal(2, census.QuestionCount);
        Assert.Equal(7, census.TotalSpecs);
        Assert.Equal(1, census.UniqueAssetCount);
        Assert.Equal(2, census.HotspotCount);
        Assert.Equal(2, census.RelabelBoxCount);
        Assert.True(census.HasMath);
        Assert.True(census.WordCount > 20);
        Assert.True(census.EstimatedReadingMinutes >= 1);

        // Projected IR preserves inferred subtypes across both blocks and questions
        var loaded = await repo.FindSessionAsync(applied.Value.TargetId);
        Assert.NotNull(loaded);
        using var projectedDoc = JsonDocument.Parse(WorkspaceIrProjector.ProjectSessionToIrJson(loaded!.Session));
        var comps = projectedDoc.RootElement.GetProperty("components");
        var calloutSpec = comps[0].GetProperty("specs").EnumerateArray().Single(s => s.GetProperty("topic").GetString() == "callout");
        Assert.Equal("warning", calloutSpec.GetProperty("subtype").GetString());
        var mcqSpec = comps[1].GetProperty("specs").EnumerateArray().Single(s => s.GetProperty("topic").GetString() == "mcq");
        Assert.Equal("multi", mcqSpec.GetProperty("subtype").GetString());
        var relSpec = comps[1].GetProperty("specs").EnumerateArray().Single(s => s.GetProperty("topic").GetString() == "relabel");
        Assert.Equal("recall", relSpec.GetProperty("subtype").GetString());
    }
}

public sealed class ContentSpecFinalizationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_spec_finalization");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PdfSpecBridge_Relabel_WithPolygonMasks_ProducesValidIrWithoutPolygonProperty_AndClearsStaleSidecarFields()
    {
        var dataObj = new JsonObject
        {
            ["masksPath"] = "assets/old.meta.json",
            ["include"] = new JsonArray("Glomerulus"),
            ["mode"] = "bank",
            ["style"] = "blur"
        };

        var masks = new List<NormalizedMaskBoxDto>
        {
            new(
                Index: 0,
                X: 0.12,
                Y: 0.24,
                Width: 0.18,
                Height: 0.08,
                LabelText: "Glomerulus",
                Style: "solid",
                Polygon: [[0.12, 0.24], [0.30, 0.24], [0.30, 0.32], [0.12, 0.32]])
        };

        var mapRes = ApplyPdfToSpecHandler.ApplyPresetDataMapping(
            specTopic: "relabel",
            dataObj: dataObj,
            relImagePath: "assets/nephron.png",
            cleanCaption: "Nephron",
            cleanLabel: "Fig. 1",
            masks: masks,
            outputMarkdownPath: null);

        Assert.True(mapRes.IsSuccess, mapRes.Error?.Description);
        Assert.False(dataObj.ContainsKey("masksPath"), "Re-applying PDF boxes must clear stale 'masksPath'.");
        Assert.False(dataObj.ContainsKey("include"), "Re-applying PDF boxes must clear stale 'include'.");

        var boxes = Assert.IsType<JsonArray>(dataObj["boxes"]);
        var firstBox = Assert.IsType<JsonObject>(boxes[0]);
        Assert.False(firstBox.ContainsKey("polygon"), "Relabel boxes must not emit unsupported 'polygon' key.");

        using var doc = JsonDocument.Parse(dataObj.ToJsonString());
        var loader = new SessionIrLoader();
        var parseRes = await loader.ParseSpecDataAsync("relabel", doc.RootElement.Clone(), null, _fx.WorkDir);
        Assert.True(parseRes.IsSuccess, parseRes.Error?.Description);
    }

    [Fact]
    public async Task PdfSpecBridge_DiagramExplore_ClearsStaleMasksPathOnReapply()
    {
        var dataObj = new JsonObject
        {
            ["masksPath"] = "assets/old.meta.json",
            ["hotspots"] = new JsonArray(new JsonObject { ["label"] = "Old", ["note"] = "Old note" })
        };

        var masks = new List<NormalizedMaskBoxDto>
        {
            new(0, 0.15, 0.20, 0.22, 0.10, "Aorta", "solid")
        };

        var mapRes = ApplyPdfToSpecHandler.ApplyPresetDataMapping(
            specTopic: "diagram-explore",
            dataObj: dataObj,
            relImagePath: "assets/heart.png",
            cleanCaption: "Heart",
            cleanLabel: "Fig. 2",
            masks: masks,
            outputMarkdownPath: null);

        Assert.True(mapRes.IsSuccess, mapRes.Error?.Description);
        Assert.False(dataObj.ContainsKey("masksPath"), "Re-applying PDF hotspots must clear stale 'masksPath'.");

        using var doc = JsonDocument.Parse(dataObj.ToJsonString());
        var loader = new SessionIrLoader();
        var parseRes = await loader.ParseSpecDataAsync("diagram-explore", doc.RootElement.Clone(), null, _fx.WorkDir);
        Assert.True(parseRes.IsSuccess, parseRes.Error?.Description);
    }

    [Fact]
    public async Task PdfSpecBridge_Flashcard_WritesFrontImagePathNotTopLevel()
    {
        var dataObj = new JsonObject
        {
            ["front"] = new JsonObject { ["text"] = "Identify this structure" },
            ["back"] = new JsonObject { ["text"] = "Left anterior descending artery" }
        };

        var mapRes = ApplyPdfToSpecHandler.ApplyPresetDataMapping(
            specTopic: "flashcard",
            dataObj: dataObj,
            relImagePath: "assets/coronary.png",
            cleanCaption: "Coronary angiogram",
            cleanLabel: "Fig. 3",
            masks: null,
            outputMarkdownPath: null);

        Assert.True(mapRes.IsSuccess, mapRes.Error?.Description);
        Assert.False(dataObj.ContainsKey("imagePath"), "Flashcard data must not have top-level 'imagePath'.");
        var front = Assert.IsType<JsonObject>(dataObj["front"]);
        Assert.Equal("assets/coronary.png", front["imagePath"]?.GetValue<string>());

        using var doc = JsonDocument.Parse(dataObj.ToJsonString());
        var loader = new SessionIrLoader();
        var parseRes = await loader.ParseSpecDataAsync("flashcard", doc.RootElement.Clone(), null, _fx.WorkDir);
        Assert.True(parseRes.IsSuccess, parseRes.Error?.Description);
    }

    [Fact]
    public async Task PdfSpecBridge_RejectsRemovedCaseTopic()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ApplyPdfToSpecHandler>();

        var res = await handler.HandleAsync(new ApplyPdfToSpecCommand(
            Target: "fig_dummy",
            WorkspaceDirectory: _fx.WorkDir,
            SpecTopic: "case"));

        Assert.False(res.IsSuccess);
        Assert.Equal("Pdf.InvalidTopic", res.Error?.Code);
        Assert.DoesNotContain(", case", res.Error?.Description ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mcq_ImageOnlyStem_PassesLintAndSchemaAllowsOptionalText()
    {
        var schema = McqSpecModule.Instance.BuildSchemaDefinition();
        var textField = Assert.Single(schema.Fields, f => f.Name == "text");
        Assert.False(textField.Required, "MCQ schema should allow image-only stems (text or imagePath).");

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();

        var srcDir = _fx.SubDir("mcq_img_only");
        Directory.CreateDirectory(Path.Combine(srcDir, "assets"));
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "assets", "stem.png"));

        var jsonPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(jsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Image Stem MCQ",
              "components": [
                {
                  "id": "q_img",
                  "kind": "quiz",
                  "title": "Visual Quiz",
                  "specs": [
                    {
                      "id": "mcq_1",
                      "topic": "mcq",
                      "data": {
                        "imagePath": "assets/stem.png",
                        "options": [
                          { "text": "Option A", "isCorrect": true },
                          { "text": "Option B", "isCorrect": false },
                          { "text": "Option C", "isCorrect": false },
                          { "text": "Option D", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var applyRes = await apply.HandleAsync(new ApplySpecCommand(jsonPath, WorkingDirectory: srcDir));
        Assert.True(applyRes.IsSuccess, applyRes.Error?.Description);

        var lintRes = await lint.HandleAsync(new LintCommand(applyRes.Value.TargetId));
        Assert.True(lintRes.IsSuccess, lintRes.Error?.Description);
        Assert.True(lintRes.Value.IsClean, string.Join("; ", lintRes.Value.Issues.Select(i => $"{i.Code}: {i.Message}")));
        Assert.DoesNotContain(lintRes.Value.Issues, i => i.Code == "Lint.EmptyQuestionPrompt");
    }

    [Fact]
    public void LayoutEditorHttpRouter_AcceptsCaseStudy_RejectsLegacyCase_AndLists18Specs()
    {
        var csRes = LayoutEditorHttpRouter.ResolveTarget("case-study");
        Assert.True(csRes.IsSuccess, csRes.Error?.Description);

        var legacyCaseRes = LayoutEditorHttpRouter.ResolveTarget("case");
        Assert.False(legacyCaseRes.IsSuccess);
        var errText = legacyCaseRes.Error!.Description;
        var allowedListSection = errText[errText.IndexOf("Use one of", StringComparison.OrdinalIgnoreCase)..];
        Assert.Contains("18 content specs", allowedListSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("19 content specs", allowedListSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("'case'", allowedListSection, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'case-study'", allowedListSection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ContentSpecs_MetadataIconsAndIrContext_CleanlyReflect18SpecsWithoutCaseLeakage()
    {
        Assert.Equal(18, DomainContentSpecRegistry.All.Count);
        Assert.Equal(18, ContentTopicCatalog.AllTopics.Count);
        Assert.DoesNotContain("case", ContentTopicCatalog.AllTopics, StringComparer.OrdinalIgnoreCase);

        var icons = new EmbeddedSpecIconProvider().GetIcons();
        Assert.False(icons.ContainsKey("case"), "Orphaned SpecIcons/case.svg should be removed.");

        Assert.Null(typeof(QuizSpecParseContext).GetProperty("CaseDepth"));
    }
}

public sealed class CaseStudyComponentTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_case_study_tests");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task CaseStudy_UnifiedStoreToMbypkgToWebApp_AndSrsReviewDeckVignetteAttachment_WorkEndToEnd()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var buildWeb = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var exportPkg = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var importPkg = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var reviewDeck = scope.ServiceProvider.GetRequiredService<BuildReviewDeckWorkflow>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Acute Coronary Syndrome",
            Subject: "Cardiology",
            Topic: "Ischemic Heart Disease"))).Value;

        var ws = created.StorageDirectory;
        var ecgPath = Path.Combine(ws, "assets", "ecg_stemi.png");
        await TestAssets.WritePngAsync(ecgPath);

        // 1. Add first-class CaseStudy component
        var addComp = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.CaseStudy, "Anterior STEMI Case"), created.SessionId));
        Assert.True(addComp.IsSuccess, addComp.Error?.Description);
        var caseCompId = addComp.Value.TargetComponentId!;

        // Legacy 'case' question subtype is cleanly rejected
        var legacyCase = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(caseCompId, "case", 1), created.SessionId));
        Assert.False(legacyCase.IsSuccess);

        // Add vignette text + image blocks (still incomplete without questions)
        using var textDoc = JsonDocument.Parse("""{"text":"A 58-year-old male presents with crushing substernal chest pain and diaphoresis."}""");
        using var imgDoc = JsonDocument.Parse("""{"imagePath":"assets/ecg_stemi.png","caption":"12-lead ECG showing ST elevation in V1-V4."}""");
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(caseCompId, "text", 1, ContentMode: SpecContentMode.Data, Data: textDoc.RootElement.Clone()), created.SessionId))).IsSuccess);
        var imgAdd = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(caseCompId, "image", 1, ContentMode: SpecContentMode.Data, Data: imgDoc.RootElement.Clone()), created.SessionId));
        Assert.True(imgAdd.IsSuccess, imgAdd.Error?.Description);

        // Readiness must be false until at least 1 question is present
        Assert.False(imgAdd.Value.Readiness.IsReady);

        // Add native Case Study MCQ question
        using var mcqDoc = JsonDocument.Parse("""
            {
              "text": "Which coronary artery is most likely occluded?",
              "options": [
                { "text": "Left anterior descending (LAD)", "isCorrect": true },
                { "text": "Right coronary artery (RCA)", "isCorrect": false }
              ],
              "explanation": "ST elevations in V1-V4 localize to the anterior wall supplied by the LAD."
            }
            """);
        var mcqAdd = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(caseCompId, "mcq", 1, ContentMode: SpecContentMode.Data, Data: mcqDoc.RootElement.Clone()), created.SessionId));
        Assert.True(mcqAdd.IsSuccess, mcqAdd.Error?.Description);
        Assert.True(mcqAdd.Value.Readiness.IsReady);

        // 2. Build WebApp directly from unified <SessionId>.db -> verify case-study slide + split-pane player assets
        var webOut = _fx.SubDir("case_web_out");
        var buildRes = await buildWeb.HandleAsync(new BuildWebAppCommand(
            Address: created.SessionId,
            OutputDirectory: webOut,
            IncludeAllThemes: true));
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Description);
        Assert.True(File.Exists(Path.Combine(webOut, "components", "questions", "case.js")));
        Assert.True(File.Exists(Path.Combine(webOut, "components", "questions", "case.css")));
        var appJs = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        Assert.Contains("\"kind\":\"case-study\"", appJs);
        Assert.Contains("Anterior STEMI Case", appJs);

        // 3. Reload from SQLite and round-trip through .mbypkg
        var loaded = await repo.FindSessionAsync(created.SessionId);
        Assert.NotNull(loaded);
        var loadedComp = Assert.Single(loaded!.Session.Components);
        Assert.Equal(ComponentKind.CaseStudy, loadedComp.Kind);
        Assert.Equal(2, loadedComp.ArticleBlocks.Count);
        Assert.Single(loadedComp.Quiz!.Questions);

        var pkgPath = Path.Combine(_fx.TempRoot, "case_study.mbypkg");
        var expRes = await exportPkg.HandleAsync(new ExportPackageCommand(created.SessionId, pkgPath, "desktop"));
        Assert.True(expRes.IsSuccess, expRes.Error?.Description);

        var impDest = _fx.SubDir("case_pkg_imported");
        var impRes = await importPkg.HandleAsync(new ImportPackageCommand(pkgPath, impDest, PackageConflictPolicy.Copy));
        Assert.True(impRes.IsSuccess, impRes.Error?.Description);
        var importedSession = await repo.FindSessionAsync(impRes.Value.ImportedId);
        Assert.NotNull(importedSession);
        Assert.Equal(ComponentKind.CaseStudy, importedSession!.Session.Components[0].Kind);
        Assert.Equal(2, importedSession.Session.Components[0].ArticleBlocks.Count);
        Assert.Single(importedSession.Session.Components[0].Quiz!.Questions);

        // 4. SRS Review Deck automatically attaches parent Case Vignette when a Case question comes due
        var caseQuestionId = loadedComp.Quiz.Questions[0].Id;
        var pastTime = DateTimeOffset.UtcNow.AddDays(-2);
        var report = new SessionAnalysisReport(
            SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
            WorkspaceId: created.SessionId,
            Title: "Acute Coronary Syndrome",
            StartedAtUtc: pastTime.AddMinutes(-2).ToString("O"),
            CompletedAtUtc: pastTime.ToString("O"),
            TotalDurationMs: 18_000,
            Summary: new SessionAnalysisSummary(1, 1, 0, 0, 0.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            Slides:
            [
                new SlideAnalysisEntry(1, caseQuestionId, "mcq", 18_000, 1, CheckAttempts: 1, FirstTryCorrect: false, IsCorrect: false, ComponentId: loadedComp.Id, TopicTitle: "Anterior STEMI Case")
            ],
            WeakItemIds: [caseQuestionId],
            Subject: "Cardiology",
            Topic: "Ischemic Heart Disease");

        var recRes = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report, ReviewedAtUtcOverride: pastTime));
        Assert.True(recRes.IsSuccess, recRes.Error?.Description);

        var reviewOut = _fx.SubDir("case_review_deck_web");
        var reviewRes = await reviewDeck.BuildWebAppAsync(new BuildReviewDeckCommand(
            Limit: 10,
            WorkspaceId: created.SessionId,
            OutputDirectory: reviewOut,
            IncludeAllThemes: true));
        Assert.True(reviewRes.IsSuccess, reviewRes.Error?.Description);
        Assert.Equal(1, reviewRes.Value.IncludedCount);

        var reviewAppJs = await File.ReadAllTextAsync(Path.Combine(reviewOut, "app.js"));
        Assert.Contains("\"kind\":\"case-study\"", reviewAppJs);
        Assert.Contains("crushing substernal chest pain", reviewAppJs);
        Assert.Contains("Left anterior descending (LAD)", reviewAppJs);
        Assert.True(File.Exists(Path.Combine(reviewOut, "components", "questions", "case.js")));
    }
}
