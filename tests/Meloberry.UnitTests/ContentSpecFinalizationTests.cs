using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.ContentSpecs.Specs.Mcq;
using Meloberry.Application.Layouts;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.Infrastructure.ContentSpecs.Parsers;
using Meloberry.Infrastructure.Layouts;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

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

        var layoutsSummary = new LayoutsSchemaTopicContributor().BuildSchemaDefinition().Summary;
        Assert.DoesNotContain("19 content specs", layoutsSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("18 content specs", layoutsSummary, StringComparison.OrdinalIgnoreCase);
    }
}
