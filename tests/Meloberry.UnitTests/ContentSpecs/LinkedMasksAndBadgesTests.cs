using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.DiagramExplore;
using Meloberry.Domain.ContentSpecs.Specs.Relabel;
using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Specs;
using Xunit;

namespace Meloberry.UnitTests.ContentSpecs;

public sealed class LinkedMasksAndBadgesTests
{
    private const string VirchowSidecarJson = """
    {
      "pixelWidth": 1000,
      "pixelHeight": 500,
      "appliedMasks": [
        { "text": "ABNORMAL", "pixelX": 40, "pixelY": 100, "pixelWidth": 140, "pixelHeight": 28 },
        { "text": "BLOOD FLOW", "pixelX": 40, "pixelY": 134, "pixelWidth": 160, "pixelHeight": 28 },
        { "text": "Stasis", "pixelX": 40, "pixelY": 180, "pixelWidth": 90, "pixelHeight": 26 },
        { "text": "(e.g., atrial fibrilation, bed rest)", "pixelX": 40, "pixelY": 212, "pixelWidth": 260, "pixelHeight": 30 },
        { "text": "THROMBOSIS", "pixelX": 420, "pixelY": 220, "pixelWidth": 180, "pixelHeight": 36 }
      ]
    }
    """;

    [Fact]
    public void ParseMaskSidecarJson_LinksMultipleMasksIntoSingleRelabelBox()
    {
        var include = new List<RelabelIncludeEntry>
        {
            new("Stasis", ["Stasis", "(e.g., atrial fibrilation, bed rest)"]),
            new(null, ["ABNORMAL", "BLOOD FLOW"]),
            RelabelIncludeEntry.Single("THROMBOSIS")
        };

        var res = PayloadRules.ParseMaskSidecarJson(VirchowSidecarJson, include);

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.Equal(3, res.Value.Count);

        var stasis = res.Value[0];
        Assert.Equal(1, stasis.Index);
        Assert.Equal("Stasis", stasis.Label);
        Assert.NotNull(stasis.Rects);
        Assert.Equal(2, stasis.Rects!.Count);
        Assert.Equal(stasis.Rects[0], stasis.Rect);
        Assert.Equal(2, stasis.EffectiveRects.Count);

        var abnormalFlow = res.Value[1];
        Assert.Equal(2, abnormalFlow.Index);
        Assert.Equal("ABNORMAL BLOOD FLOW", abnormalFlow.Label);
        Assert.NotNull(abnormalFlow.Rects);
        Assert.Equal(2, abnormalFlow.Rects!.Count);

        var thrombosis = res.Value[2];
        Assert.Equal(3, thrombosis.Index);
        Assert.Equal("THROMBOSIS", thrombosis.Label);
        Assert.Null(thrombosis.Rects);
        Assert.Single(thrombosis.EffectiveRects);
    }

    [Fact]
    public void ParseMaskSidecarJson_FailsWhenAnyLinkedMaskIsMissing()
    {
        var include = new List<RelabelIncludeEntry>
        {
            new("Stasis", ["Stasis", "NON_EXISTENT_LABEL"])
        };

        var res = PayloadRules.ParseMaskSidecarJson(VirchowSidecarJson, include);

        Assert.False(res.IsSuccess);
        Assert.Equal("Relabel.UnmatchedLinkedMask", res.Error?.Code);
    }

    [Fact]
    public void RelabelImagePayload_DeserializesMixedIncludeEntries()
    {
        const string json = """
        {
          "imagePath": "assets/fig.png",
          "mode": "bank",
          "style": "solid",
          "masksPath": "assets/fig.meta.json",
          "include": [
            "THROMBOSIS",
            { "label": "Stasis", "masks": ["Stasis", "(e.g., atrial fibrilation, bed rest)"] },
            ["ABNORMAL", "BLOOD FLOW"]
          ]
        }
        """;

        Assert.True(PayloadCodec.TryDeserialize<RelabelImagePayload>(json, out var payload));
        Assert.NotNull(payload);
        Assert.NotNull(payload!.Include);
        Assert.Equal(3, payload.Include!.Count);
        Assert.True(payload.Include[0].IsSingle);
        Assert.Equal("THROMBOSIS", payload.Include[0].Masks[0]);
        Assert.Equal("Stasis", payload.Include[1].Label);
        Assert.Equal(2, payload.Include[1].Masks.Count);
        Assert.Null(payload.Include[2].Label);
        Assert.Equal(2, payload.Include[2].Masks.Count);
    }

    [Fact]
    public void ResolveHotspotsFromSidecar_LinksMultipleMasksIntoSingleHotspot()
    {
        var allBoxes = PayloadRules.ParseMaskSidecarJson(VirchowSidecarJson).Value;
        var annotations = new List<DiagramHotspotAnnotation>
        {
            new("Stasis", "Venous pooling promotes clotting.", ["Stasis", "(e.g., atrial fibrilation, bed rest)"]),
            new("THROMBOSIS", "Central pathological endpoint.")
        };

        var res = PayloadRules.ResolveHotspotsFromSidecar(allBoxes, annotations);

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.Equal(2, res.Value.Count);
        Assert.Equal("Stasis", res.Value[0].Label);
        Assert.NotNull(res.Value[0].Rects);
        Assert.Equal(2, res.Value[0].Rects!.Count);
        Assert.Equal(res.Value[0].Rects![0], res.Value[0].Rect);
        Assert.Null(res.Value[1].Rects);
    }

    [Fact]
    public void WebAppRenderModels_IncludeRectsOnlyForLinkedBoxes()
    {
        var singleBox = new RelabelBox(1, "THROMBOSIS", [], [0.42, 0.44, 0.18, 0.072]);
        var linkedBox = new RelabelBox(2, "Stasis", [], [0.04, 0.36, 0.09, 0.052], [
            [0.04, 0.36, 0.09, 0.052],
            [0.04, 0.424, 0.26, 0.06]
        ]);
        var payload = new RelabelImagePayload("assets/fig.png", "Identify Virchow triad.", "bank", "solid", [singleBox, linkedBox], [], true, false, null);
        var question = PayloadQuestion.Rehydrate("q1", "c1", 1, QuestionType.RelabelImage, PayloadCodec.Serialize(payload));

        var ctx = new WebSpecRenderContext(
            md => md,
            md => md,
            t => t,
            p => p,
            (_, _, _) => throw new NotSupportedException(),
            (_, _, _) => new Dictionary<string, string>(),
            (_, _) => new Dictionary<string, string>());
        var slide = Meloberry.Infrastructure.WebApp.Specs.Questions.RelabelWebSpecPlugin.Instance.BuildQuestionSlide(
            question,
            new Dictionary<string, Meloberry.Domain.Layouts.LayoutProfile>(),
            null,
            null,
            new Dictionary<string, string>(),
            ctx);

        var relabel = Assert.IsType<Meloberry.Infrastructure.WebApp.Contracts.RelabelRenderModel>(slide.SpecData);
        Assert.Equal(2, relabel.Boxes.Count);
        Assert.Null(relabel.Boxes[0].Rects);
        Assert.NotNull(relabel.Boxes[1].Rects);
        Assert.Equal(2, relabel.Boxes[1].Rects!.Count);
    }

    [Fact]
    public void ComputeUnmaskedAvoidRects_ReturnsOnlyUnselectedSidecarTextBoxes()
    {
        var allBoxes = PayloadRules.ParseMaskSidecarJson(VirchowSidecarJson).Value;
        var selected = PayloadRules.ParseMaskSidecarJson(
            VirchowSidecarJson,
            [new RelabelIncludeEntry("Stasis", ["Stasis", "(e.g., atrial fibrilation, bed rest)"])]).Value;

        var avoid = PayloadRules.ComputeUnmaskedAvoidRects(
            allBoxes,
            selected.SelectMany(b => b.EffectiveRects));

        Assert.NotNull(avoid);
        // 5 total boxes in VirchowSidecarJson minus 2 used by Stasis = 3 unmasked text boxes to avoid
        Assert.Equal(3, avoid!.Count);
    }
}
