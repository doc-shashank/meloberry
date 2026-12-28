using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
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
    public void SessionAuthoringErrors_InvalidTopic_IncludesComponentContextAndOppositeKindHint()
    {
        var err = SessionAuthoringErrors.InvalidTopic("mechanism", ComponentKind.Article, "a2", "Hemostasis");
        Assert.Equal("Session.InvalidTopic", err.Code);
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
        var pythonDoc = files["docs/python-sdk.md"];
        var blocksDoc = files["docs/article-blocks.md"];
        var questionsDoc = files["docs/quiz-questions.md"];
        var agentsMd = AgentsMdRenderer.Render(new AgentsMdRenderInput("mby", "0.4.0", ".", CliCommandCount: 12), registry);

        Assert.Contains("class Session:", sdk);
        Assert.Contains("class Article(_ComponentBase):", sdk);
        Assert.Contains("class Quiz(_ComponentBase):", sdk);
        Assert.Contains("class CaseStudy(_ComponentBase):", sdk);
        Assert.DoesNotContain("class CaseBuilder:", sdk);
        Assert.DoesNotContain("def case(", sdk);
        Assert.Contains("case_study(", pythonDoc);
        Assert.DoesNotContain("q.case(", pythonDoc);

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
    public async Task ActivateWorkspace_WithPresetId_PrePopulatesSessionAndEmitsDocsAndSdk()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();

        var ws = Path.Combine(_fx.WorkDir, "preset_ws");
        var res = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Title: "Cardiology",
            HasTitle: true,
            PresetId: "session-standard-study"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.NotNull(res.Value.Session);
        Assert.Equal("Cardiology", res.Value.Session!.Title);
        Assert.NotNull(res.Value.Session.Components);
        Assert.Equal(2, res.Value.Session.Components!.Count);
        Assert.True(File.Exists(Path.Combine(ws, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(ws, "mby_builder.py")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "INDEX.md")));

        // Re-activating with a different PresetId must NOT clobber existing components
        var res2 = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            SessionId: res.Value.Session.SessionId,
            PresetId: "quiz-exam-drill"));
        Assert.True(res2.IsSuccess, res2.Error?.Description);
        Assert.Equal(2, res2.Value.Session!.Components!.Count);
        Assert.Equal("Core Concepts", res2.Value.Session.Components[0].Title);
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
            WorkspacePath: ws,
            Force: true));
        Assert.True(primeRes.IsSuccess, primeRes.Error?.Description);

        var agentsMd = await File.ReadAllTextAsync(Path.Combine(ws, "AGENTS.md"));
        Assert.Contains("## 5. CLI & PDF Extraction Workflow", agentsMd);
        Assert.DoesNotContain("## 6. Editing Existing `.mbypkg` Package", agentsMd);
    }

    [Fact]
    public async Task SessionAuthoring_RunsFullContentLint_And_OutOfBoundsErrorReportsValuesAndRange()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var created = (await create.HandleAsync(new CreateManagedSessionCommand(Title: "Lint Coverage Check", Subject: "General", Topic: "Lint"))).Value;
        var ws = created.StorageDirectory;
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig1.png"));

        var aId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Art"), created.SessionId))).Value.TargetComponentId!;
        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(aId, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "See [missing](mby://card/nonexistent_card)." })), created.SessionId));
        var diagMut = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(aId, "diagram-explore", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new
                {
                    imagePath = "assets/fig1.png",
                    hotspots = new[] { new { label = "A", rect = new[] { 120.0, 40.0, 80.0, 30.0 }, note = "Pixel coords" } }
                })), created.SessionId));
        Assert.True(diagMut.IsSuccess);

        var qId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quiz"), created.SessionId))).Value.TargetComponentId!;
        var matchMut = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(qId, "match", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new
                {
                    pairs = new[]
                    {
                        new { left = "Alpha", right = "Same" },
                        new { left = "Beta", right = "Same" }
                    }
                })), created.SessionId));
        Assert.True(matchMut.IsSuccess);

        var allSpecs = matchMut.Value.Readiness.Components.SelectMany(c => c.Specs).ToList();
        Assert.Contains(allSpecs, s => s.ValidationErrorCode == "Lint.DuplicateMatchItem");
        Assert.Contains(allSpecs, s => s.ValidationErrorCode == "Lint.MissingLinkCard");
        var boundsSpec = Assert.Single(allSpecs, s => s.Topic == "diagram-explore");
        Assert.False(boundsSpec.IsValid);
        Assert.Contains("[120, 40, 80, 30]", boundsSpec.Reason ?? string.Empty);
        Assert.Contains("0..1", boundsSpec.Reason ?? string.Empty);

        // N3: Slugify truncates cleanly on word boundary up to 48 chars
        var slug = RefKeyValidator.Slugify("Hemostasis and Thrombosis Coagulation Cascade Clinical Review", "study_module");
        Assert.True(slug.Length <= 48, $"Slug too long: {slug}");
        Assert.Equal("hemostasis_and_thrombosis_coagulation_cascade", slug);
    }
}
