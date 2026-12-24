using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class SessionManifestAndDocsTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_manifest_docs");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void DraftErrors_InvalidTopic_IncludesComponentContextAndOppositeKindHint()
    {
        var err = DraftErrors.InvalidTopic("mechanism", BlueprintComponentKind.Article, "a2", "Hemostasis");
        Assert.Equal("Draft.InvalidTopic", err.Code);
        Assert.Contains("a2", err.Description);
        Assert.Contains("Hemostasis", err.Description);
        Assert.NotNull(err.Hint);
        Assert.Contains("quiz-only", err.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WorkspaceDocsRenderer_EmitsAllFiveFilesIncludingPythonSdk_InParityWithContentSpecRegistry()
    {
        var registry = ContentSpecRegistry.Default;
        var files = WorkspaceDocsRenderer.RenderAll(registry);
        Assert.Equal(5, files.Count);
        Assert.True(files.ContainsKey("mby_builder.py"));
        Assert.True(files.ContainsKey("docs/INDEX.md"));
        Assert.True(files.ContainsKey("docs/python-sdk.md"));
        Assert.True(files.ContainsKey("docs/article-blocks.md"));
        Assert.True(files.ContainsKey("docs/quiz-questions.md"));

        var sdk = files["mby_builder.py"];
        var indexDoc = files["docs/INDEX.md"];
        var blocksDoc = files["docs/article-blocks.md"];
        var questionsDoc = files["docs/quiz-questions.md"];
        var agentsMd = AgentsMdRenderer.Render(new AgentsMdRenderInput("mby", "0.4.0", ".", CliCommandCount: 12), registry);

        Assert.Contains("class Session:", sdk);
        Assert.Contains("class Article(_ComponentBase):", sdk);
        Assert.Contains("class Quiz(_ComponentBase):", sdk);
        Assert.Contains("class CaseBuilder:", sdk);

        foreach (var module in registry.All)
        {
            var topicToken = $"`{module.Topic}`";
            var pyMethod = module.Topic.Replace('-', '_');
            Assert.Contains(topicToken, indexDoc);
            Assert.Contains(topicToken, agentsMd);
            Assert.Contains($"def {pyMethod}(", sdk);

            if (string.Equals(module.Category, "block", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains(topicToken, blocksDoc);
            }
            else if (string.Equals(module.Category, "question", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains(topicToken, questionsDoc);
                if (!string.Equals(module.Topic, "case", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.Contains($"def add_{pyMethod}(", sdk);
                }
            }
        }
    }

    [Fact]
    public async Task SessionIrLoader_ParsesValidJson_AndCollectsAllErrorsOnInvalidIr()
    {
        var ws = _fx.SubDir("ir_ws");
        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(contentDir);
        await File.WriteAllTextAsync(Path.Combine(contentDir, "intro.md"), "## Intro\n\nHemostasis overview.");

        var validJson = """
            {
              "schemaVersion": "0.0",
              "title": "Hemostasis",
              "description": "Coagulation module",
              "components": [
                {
                  "kind": "article",
                  "id": "art_hemo",
                  "title": "Primary Hemostasis",
                  "specs": [
                    { "id": "intro_block", "topic": "text", "bodyFile": "content/intro.md" }
                  ]
                },
                {
                  "kind": "quiz",
                  "id": "quiz_hemo",
                  "title": "Check",
                  "specs": [
                    {
                      "id": "q_gp1b",
                      "topic": "mcq",
                      "data": {
                        "text": "Platelet receptor?",
                        "options": [
                          { "text": "GpIb", "isCorrect": true },
                          { "text": "GpIa", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """;

        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, validJson);

        var loader = new SessionIrLoader();
        var ok = await loader.LoadFileAsync(irPath, ws);
        Assert.Empty(ok.Issues);
        Assert.NotNull(ok.Document);
        Assert.Equal("Hemostasis", ok.Document!.Title);
        Assert.Equal(2, ok.Document.Components.Count);
        Assert.Equal("intro_block", ok.Document.Components[0].Specs[0].Id);
        Assert.Equal("q_gp1b", ok.Document.Components[1].Specs[0].Id);

        // Invalid IR with 2 scope errors -> both collected at once
        var badJson = """
            {
              "schemaVersion": "0.0",
              "title": "Broken",
              "components": [
                {
                  "kind": "article",
                  "id": "a1",
                  "title": "Art 1",
                  "specs": [
                    { "id": "bad_mech", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "A" }, { "orderGroup": 2, "text": "B" }] } },
                    { "id": "bad_diff", "topic": "diff", "data": { "mode": "fill", "headers": ["F", "A"], "rows": [["X", "{{Y}}"]] } }
                  ]
                }
              ]
            }
            """;
        var badPath = Path.Combine(ws, "bad.json");
        await File.WriteAllTextAsync(badPath, badJson);
        var bad = await loader.LoadFileAsync(badPath, ws);
        Assert.Equal(2, bad.Issues.Count);
        Assert.All(bad.Issues, i => Assert.Equal("Draft.InvalidTopic", i.ErrorCode));
        Assert.All(bad.Issues, i => Assert.Contains("quiz-only", i.Hint ?? "", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ActivateWorkspace_WithPresetId_PrePopulatesDraftAndEmitsDocsAndSdk()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();

        var ws = Path.Combine(_fx.WorkDir, "preset_ws");
        var res = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Title: "Cardiology",
            PresetId: "session-standard-study"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.Equal("Cardiology", res.Value.Draft.Title);
        Assert.NotNull(res.Value.Draft.Components);
        Assert.Equal(2, res.Value.Draft.Components!.Count);
        Assert.True(File.Exists(Path.Combine(ws, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(ws, "mby_builder.py")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "INDEX.md")));

        // Re-activating with a different PresetId must NOT clobber existing components
        var res2 = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            PresetId: "quiz-exam-drill"));
        Assert.True(res2.IsSuccess, res2.Error?.Description);
        Assert.Equal(2, res2.Value.Draft.Components!.Count);
        Assert.Equal("Core Concepts", res2.Value.Draft.Components[0].Title);
    }

    [Fact]
    public async Task SessionIrLoader_PreservesNotesAndSubtype_AndRejectsUnmappedKeysAndBadSchemaVersion()
    {
        var ws = _fx.SubDir("ir_edge_ws");
        Directory.CreateDirectory(Path.Combine(ws, "content"));
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(ws, "content", "intro.md"), "## Kinematics\n\nVelocity formula.");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig1.png"));

        var json = """
            {
              "schemaVersion": "0.0",
              "title": "Wave \\nu Overview",
              "description": "Path C:\\new\\test",
              "components": [
                {
                  "kind": "article",
                  "id": "art_1",
                  "title": "First Article",
                  "specs": [
                    {
                      "id": "s1",
                      "topic": "text",
                      "notes": "High yield focus",
                      "subtype": "compact",
                      "bodyFile": "content/intro.md"
                    }
                  ]
                },
                {
                  "kind": "article",
                  "id": "art_2",
                  "title": "Second Article",
                  "specs": [
                    {
                      "id": "s2",
                      "topic": "text",
                      "data": { "text": "Line 1\nLine 2" }
                    }
                  ]
                }
              ]
            }
            """;
        var path = Path.Combine(ws, "valid_edges.json");
        await File.WriteAllTextAsync(path, json);

        var loader = new SessionIrLoader();
        var ok = await loader.LoadFileAsync(path, ws);
        Assert.Empty(ok.Issues);
        Assert.NotNull(ok.Document);
        Assert.Equal(@"Wave \nu Overview", ok.Document!.Title);
        Assert.Equal(@"Path C:\new\test", ok.Document.Description);
        var textItem = Assert.Single(ok.Document.Components[0].Specs, i => i.Topic == "text");
        Assert.Equal("High yield focus", textItem.Notes);
        Assert.Equal("compact", textItem.Subtype);
        Assert.Equal("content/intro.md", textItem.BodyFile);

        // 2. Unmapped property & wrong schemaVersion rejected with exact JSON paths
        var badJson = """
            {
              "schemaVersion": "1.0",
              "title": "Bad",
              "unknownTop": true,
              "components": [
                {
                  "kind": "quiz",
                  "id": "quiz_1",
                  "title": "Quiz",
                  "specs": [
                    { "id": "q_bad", "topic": "mcq", "data": { "text": "Q?", "extraField": 123, "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                  ]
                }
              ]
            }
            """;
        var badPath = Path.Combine(ws, "bad_edges.json");
        await File.WriteAllTextAsync(badPath, badJson);
        var bad = await loader.LoadFileAsync(badPath, ws);
        Assert.Contains(bad.Issues, i => i.Path == "$.schemaVersion");
        Assert.Contains(bad.Issues, i => i.Path == "$.unknownTop" && i.ErrorCode == "Json.UnknownProperty");
        Assert.Contains(bad.Issues, i => i.Path.Contains("extraField") && i.ErrorCode == "Json.UnknownProperty");
    }

    [Fact]
    public async Task PrimeDocsExport_PreservesExistingStudioExtraSectionsInAgentsMd()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var exportDocs = scope.ServiceProvider.GetRequiredService<ExportWorkspaceDocsHandler>();

        var ws = Path.Combine(_fx.WorkDir, "prime_preserve_ws");
        var actRes = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Title: "Preserve Test",
            SourcePackagePath: Path.Combine(ws, "orig.mbypkg")));
        Assert.True(actRes.IsSuccess, actRes.Error?.Description);

        var primeRes = await exportDocs.HandleAsync(new ExportWorkspaceDocsCommand(
            WorkspacePath: ws));
        Assert.True(primeRes.IsSuccess, primeRes.Error?.Description);

        var agentsMd = await File.ReadAllTextAsync(Path.Combine(ws, "AGENTS.md"));
        Assert.Contains("## 5. Live CLI & Workspace Sync Workflow", agentsMd);
        Assert.DoesNotContain("## 6. Editing Existing `.mbypkg` Package", agentsMd);
    }

    [Fact]
    public async Task DraftContentValidator_RunsFullContentLint_And_OutOfBoundsErrorReportsValuesAndRange()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Drafting.IDraftContentValidator>();
        var ws = _fx.SubDir("full_lint_ws");
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig1.png"));

        var snap = new WorkspaceDraftSnapshot(
            Title: "Lint Coverage Check",
            WorkingDirectory: ws,
            Components:
            [
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Art",
                [
                    new BlueprintSpecInstance("s_txt", "text", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.Data, Data: JsonSerializer.SerializeToElement(new { text = "See [missing](mby://card/nonexistent_card)." }))),
                    new BlueprintSpecInstance("s_diag", "diagram-explore", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.Data,
                        Data: JsonSerializer.SerializeToElement(new
                        {
                            imagePath = "assets/fig1.png",
                            hotspots = new[] { new { label = "A", rect = new[] { 120.0, 40.0, 80.0, 30.0 }, note = "Pixel coords" } }
                        })))
                ]),
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Quiz",
                [
                    new BlueprintSpecInstance("s_match", "match", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.Data,
                        Data: JsonSerializer.SerializeToElement(new
                        {
                            pairs = new[]
                            {
                                new { left = "Alpha", right = "Same" },
                                new { left = "Beta", right = "Same" }
                            }
                        })))
                ])
            ]);
        var draft = WorkspaceDraft.Rehydrate(snap, ws);
        var issues = await validator.ValidateDraftAsync(draft, ws);

        Assert.Contains(issues, i => i.ErrorCode == "Lint.DuplicateMatchItem");
        Assert.Contains(issues, i => i.ErrorCode == "Lint.MissingLinkCard");
        var boundsIssue = Assert.Single(issues, i => i.ErrorCode == "Json.InvalidSpec");
        Assert.Contains("[120, 40, 80, 30]", boundsIssue.Message);
        Assert.Contains("0..1", boundsIssue.Message);
        Assert.NotNull(boundsIssue.Hint);
        Assert.Contains("not pixel", boundsIssue.Hint, StringComparison.OrdinalIgnoreCase);

        // N3: Slugify truncates cleanly on word boundary up to 48 chars
        var slug = RefKeyValidator.Slugify("Hemostasis and Thrombosis Coagulation Cascade Clinical Review", "study_module");
        Assert.True(slug.Length <= 48, $"Slug too long: {slug}");
        Assert.Equal("hemostasis_and_thrombosis_coagulation_cascade", slug);
    }
}
