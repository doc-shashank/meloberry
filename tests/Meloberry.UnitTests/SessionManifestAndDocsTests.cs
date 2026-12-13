using Meloberry.Application.AgentBridge;
using Meloberry.Application.Drafting;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.AgentBridge;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Drafting;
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
    public void WorkspaceDocsRenderer_EmitsAllFiveFilesIncludingPythonSdk()
    {
        var files = WorkspaceDocsRenderer.RenderAll();
        Assert.Equal(5, files.Count);
        Assert.True(files.ContainsKey("mby_builder.py"));
        Assert.True(files.ContainsKey("docs/INDEX.md"));
        Assert.True(files.ContainsKey("docs/python-sdk.md"));
        Assert.True(files.ContainsKey("docs/article-blocks.md"));
        Assert.True(files.ContainsKey("docs/quiz-questions.md"));
        Assert.Contains("class Session:", files["mby_builder.py"]);
        Assert.Contains("class Article(_ComponentBase):", files["mby_builder.py"]);
        Assert.Contains("class Quiz(_ComponentBase):", files["mby_builder.py"]);
    }

    [Fact]
    public async Task SessionManifestParser_ParsesValidYaml_AndCollectsAllErrorsOnInvalidManifest()
    {
        var ws = _fx.SubDir("manifest_ws");
        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(contentDir);
        await File.WriteAllTextAsync(Path.Combine(contentDir, "intro.md"), "## Intro\n\nHemostasis overview.");
        await File.WriteAllTextAsync(Path.Combine(contentDir, "q1.md"), ":::mcq\nPlatelet receptor?\n- [x] GpIb\n- [ ] GpIa\n:::");

        var validYaml = """
            title: "Hemostasis"
            description: "Coagulation module"
            components:
              - kind: article
                id: art_hemo
                title: "Primary Hemostasis"
                specs:
                  - { id: intro_block, topic: text, file: content/intro.md }
              - kind: quiz
                id: quiz_hemo
                title: "Check"
                specs:
                  - id: q_gp1b
                    topic: mcq
                    file: content/q1.md
            """;

        var manifestPath = Path.Combine(ws, "session.yaml");
        await File.WriteAllTextAsync(manifestPath, validYaml);

        var parser = new SessionManifestParser();
        var ok = await parser.ParseFileAsync(manifestPath, ws);
        Assert.Empty(ok.Issues);
        Assert.NotNull(ok.Draft);
        Assert.Equal("Hemostasis", ok.Draft!.Title);
        Assert.Equal(2, ok.Draft.Components.Count);
        Assert.Equal("intro_block", ok.Draft.Components[0].OrderedItems![0].Id);
        Assert.Equal("q_gp1b", ok.Draft.Components[1].OrderedItems![0].Id);

        // Invalid manifest with 2 scope errors -> both collected at once
        var badYaml = """
            title: "Broken"
            components:
              - kind: article
                id: a1
                title: "Art 1"
                specs:
                  - { id: bad_mech, topic: mechanism, file: content/intro.md }
                  - { id: bad_diff, topic: diff, file: content/intro.md }
            """;
        var badPath = Path.Combine(ws, "bad.yaml");
        await File.WriteAllTextAsync(badPath, badYaml);
        var bad = await parser.ParseFileAsync(badPath, ws);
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
    public async Task SessionManifestParser_PreservesNotesModes_HandlesEscapesCommentsAndCollisions_AndCatchesConflicts()
    {
        var ws = _fx.SubDir("manifest_edge_ws");
        Directory.CreateDirectory(Path.Combine(ws, "content"));
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(ws, "content", "intro.md"), "## Kinematics\n\nVelocity formula.");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig1.png"));

        // 1. Escapes (\\nu), trailing comments after quotes, notes/modes preservation, and explicit a1 after omitted-id article
        var yaml = """
            title: "Wave \\nu Overview" # trailing comment
            description: "Path C:\\new\\test" # comment
            components:
              - kind: article
                title: "First Auto"
                specs:
                  - id: s1
                    topic: text
                    notes: "High yield focus"
                    modes: [compact, visual]
                    file: content/intro.md # inline comment
              - kind: article
                id: a1
                title: "Explicit A1"
                specs:
                  - id: s2
                    topic: text
                    raw: |
                        Indented first line
                      Under-indented second line
            """;
        var path = Path.Combine(ws, "valid_edges.yaml");
        await File.WriteAllTextAsync(path, yaml);

        var parser = new SessionManifestParser();
        var ok = await parser.ParseFileAsync(path, ws);
        Assert.Empty(ok.Issues);
        Assert.NotNull(ok.Draft);
        Assert.Equal(@"Wave \nu Overview", ok.Draft!.Title);
        Assert.Equal(@"Path C:\new\test", ok.Draft.Description);
        Assert.Equal("a2", ok.Draft.Components[0].Id);
        Assert.Equal("a1", ok.Draft.Components[1].Id);
        var textItem = Assert.Single(ok.Draft.Components[0].OrderedItems!, i => i.Topic == "text");
        Assert.Equal("High yield focus", textItem.Notes);
        Assert.NotNull(textItem.Subtype);
        Assert.Contains("compact", textItem.Subtype);
        Assert.Contains("visual", textItem.Subtype);
        Assert.Contains("Under-indented second line", ok.Draft.Components[1].OrderedItems![0].Content!.RawText);

        // 2. Conflicting content fields, invalid component id, and image-without-raw on mcq
        var badYaml = """
            title: "Conflicts"
            components:
              - kind: quiz
                id: "Bad Comp!"
                specs:
                  - id: conflict_1
                    topic: mcq
                    file: content/intro.md
                    image: assets/fig1.png
                  - id: img_no_raw
                    topic: mcq
                    image: assets/fig1.png
            """;
        var badPath = Path.Combine(ws, "bad_edges.yaml");
        await File.WriteAllTextAsync(badPath, badYaml);
        var bad = await parser.ParseFileAsync(badPath, ws);
        Assert.Contains(bad.Issues, i => i.ErrorCode == "Manifest.InvalidComponentId");
        Assert.Contains(bad.Issues, i => i.ErrorCode == "Manifest.ConflictingContent");
        Assert.Contains(bad.Issues, i => i.ErrorCode == "Draft.MissingBody");
    }

    [Fact]
    public async Task PrimeDocsExport_PreservesExistingStudioExtraSectionsInAgentsMd()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var prime = scope.ServiceProvider.GetRequiredService<Meloberry.Application.AgentBridge.GetPrimeGuideHandler>();

        var ws = Path.Combine(_fx.WorkDir, "prime_preserve_ws");
        var actRes = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Title: "Preserve Test",
            SourcePackagePath: Path.Combine(ws, "orig.mbypkg")));
        Assert.True(actRes.IsSuccess, actRes.Error?.Description);

        var primeRes = await prime.HandleAsync(new Meloberry.Application.AgentBridge.GetPrimeGuideQuery(
            Format: "docs",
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
                        BlueprintContentMode.RawText, RawText: "See [missing](mby://card/nonexistent_card).")),
                    new BlueprintSpecInstance("s_diag", "diagram-explore", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.RawText,
                        RawText: ":::diagram-explore{image=\"assets/fig1.png\"}\nboxes:\n  - label: \"A\"\n    rect: [120, 40, 80, 30]\n    note: \"Pixel coords\"\n:::"))
                ]),
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Quiz",
                [
                    new BlueprintSpecInstance("s_match", "match", 1, Content: new BlueprintContentSource(
                        BlueprintContentMode.RawText,
                        RawText: ":::match\n- Alpha :: Same\n- Beta :: Same\n:::"))
                ])
            ]);
        var draft = WorkspaceDraft.Rehydrate(snap, ws);
        var issues = await validator.ValidateDraftAsync(draft, ws);

        Assert.Contains(issues, i => i.ErrorCode == "Lint.DuplicateMatchItem");
        Assert.Contains(issues, i => i.ErrorCode == "Lint.MissingLinkCard");
        var boundsIssue = Assert.Single(issues, i => i.ErrorCode == "Markdown.InvalidDiagramExplore");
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
