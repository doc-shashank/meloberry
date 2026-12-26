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

            var el = WorkspaceIrProjector.ToJsonElement(node);
            var (isFilled, reason) = DraftReadinessEvaluator.EvaluateSpecContent(
                new BlueprintSpecInstance($"{topic}_1", topic, 1, Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: el)));
            Assert.True(isFilled, $"Starter for '{topic}' failed draft readiness: {reason}");
        }

        // Relabel default style is aligned to 'solid' across starter, parser, and schema
        bool relPh = false;
        var relStarter = ContentSpecStarterFactory.BuildPlaceholderData("relabel", null, "rel_1", ref relPh);
        Assert.Equal("solid", relStarter["style"]?.GetValue<string>());
    }

    [Fact]
    public void DraftReadinessEvaluator_ValidatesCoreFieldsAcrossAll19Specs()
    {
        var hollowObj = JsonSerializer.SerializeToElement(new { title = "Placeholder title only" });
        foreach (var topic in ContentTopicCatalog.AllTopics)
        {
            var (isFilled, reason) = DraftReadinessEvaluator.EvaluateSpecContent(
                new BlueprintSpecInstance($"{topic}_1", topic, 1, Content: new BlueprintContentSource(BlueprintContentMode.Data, Data: hollowObj)));
            Assert.False(isFilled, $"Topic '{topic}' should reject hollow data lacking core fields.");
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
    }

    [Fact]
    public async Task DraftContentValidator_ResolvesMasksPathInsideNestedCaseRelabel_AndLabelsDiagramSidecarErrors()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IDraftContentValidator>();
        var sidecarReader = scope.ServiceProvider.GetRequiredService<ISidecarFileReader>();

        var ws = _fx.SubDir("case_relabel_ws");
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

        var draft = WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Title: "Case Relabel Sidecar",
            WorkingDirectory: ws,
            Components:
            [
                new BlueprintComponent("case_1", BlueprintComponentKind.CaseStudy, "Renal Case",
                [
                    new BlueprintSpecInstance("v1", "text", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.Data,
                        Data: JsonSerializer.SerializeToElement(new { text = "Patient presents with proteinuria." }))),
                    new BlueprintSpecInstance("r1", "relabel", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.Data,
                        Data: JsonSerializer.SerializeToElement(new
                        {
                            imagePath = "assets/nephron.png",
                            mode = "bank",
                            style = "solid",
                            masksPath = "assets/nephron.meta.json"
                        }))),
                    new BlueprintSpecInstance("n1", "numeric", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.Data,
                        Data: JsonSerializer.SerializeToElement(new
                        {
                            prompt = "Normal GFR (mL/min)?",
                            answer = 120,
                            tolerance = 10,
                            toleranceMode = "percent"
                        })))
                ])
            ]), ws);

        var issues = await validator.ValidateDraftAsync(draft, ws);
        Assert.Empty(issues);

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
        var contribRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["layouts", "build", "pkg", "verify", "analyze"]));
        Assert.True(contribRes.IsSuccess, contribRes.Error?.Description);
        Assert.NotNull(contribRes.Value.LayoutProperties);
        Assert.NotEmpty(contribRes.Value.LayoutProperties!);
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "build");
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "pkg");
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "verify");
        Assert.Contains(contribRes.Value.Schemas, s => s.Topic == "analyze");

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

        // Full Draft 2020-12 JSON Schema emits per-topic specData_* $defs and allOf discriminators for all 19 specs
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
        var censusHandler = scope.ServiceProvider.GetRequiredService<GetSessionCensusHandler>();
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

        // Census is attached to session lint reports and available via GetSessionCensusHandler
        Assert.NotNull(report.Census);
        var censusRes = await censusHandler.HandleAsync(new GetSessionCensusQuery(applied.Value.TargetId));
        Assert.True(censusRes.IsSuccess, censusRes.Error?.Description);
        var census = censusRes.Value.Census;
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
