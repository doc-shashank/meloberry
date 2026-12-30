using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;
using Meloberry.Infrastructure.Pdf.Analysis;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class PdfMaskGroupingAndOcrFallbackTests
{
    [Fact]
    public void OcrLabelGrouper_IsTrivialPanelMarkerSet_DetectsEmptyAndPanelLettersOnly()
    {
        Assert.True(OcrLabelGrouper.IsTrivialPanelMarkerSet([]));
        Assert.True(OcrLabelGrouper.IsTrivialPanelMarkerSet([
            new DetectedTextLabel(new BoundingBox(10, 10, 10, 10), "A", 10),
            new DetectedTextLabel(new BoundingBox(100, 10, 10, 10), "(B)", 10)
        ]));
        Assert.False(OcrLabelGrouper.IsTrivialPanelMarkerSet([
            new DetectedTextLabel(new BoundingBox(10, 10, 60, 10), "THROMBOSIS", 10)
        ]));
    }

    [Fact]
    public void OcrLabelGrouper_GroupOcrWordsIntoLabels_SplitsWideHorizontalGaps_GroupsMultiLine_AndEliminatesPaddingDrift()
    {
        var page = new PdfPageInfo(1, 600, 800);
        var figBox = new BoundingBox(100, 100, 200, 100);
        var cropBox = OcrLabelGrouper.ComputeRenderedCropBoxPts(figBox, page, dpi: 144, paddingPx: 4);

        // 4px at 144 DPI = 2pt padding on every side
        Assert.Equal(98.0, cropBox.X, 3);
        Assert.Equal(98.0, cropBox.Y, 3);
        Assert.Equal(204.0, cropBox.Width, 3);
        Assert.Equal(104.0, cropBox.Height, 3);

        // Bitmap is 408x208 (2 px per pt). Place two separate labels on the same OCR line
        // and a wrapped continuation line under the first label.
        var ocr = new PdfOcrResult(
            "von Willebrand GpIb factor",
            [
                new PdfOcrLine("von Willebrand GpIb", new BoundingBox(20, 40, 260, 16), [
                    new PdfOcrWord("von", new BoundingBox(20, 40, 24, 16)),
                    new PdfOcrWord("Willebrand", new BoundingBox(49, 40, 70, 16)),
                    new PdfOcrWord("GpIb", new BoundingBox(240, 40, 40, 16))
                ]),
                new PdfOcrLine("factor", new BoundingBox(20, 60, 42, 16), [
                    new PdfOcrWord("factor", new BoundingBox(20, 60, 42, 16))
                ])
            ],
            0.92,
            "windows-ocr");

        var grouped = OcrLabelGrouper.GroupOcrWordsIntoLabels(ocr, cropBox, bitmapWidth: 408, bitmapHeight: 208);

        Assert.Equal(2, grouped.Count);
        var vwf = Assert.Single(grouped, l => l.Text == "von Willebrand factor");
        var gpib = Assert.Single(grouped, l => l.Text == "GpIb");

        // Pixel X=20 on cropBox.X=98 at 2px/pt => 98 + 10 = 108pt (no padding drift)
        Assert.Equal(108.0, vwf.BoundingBox.X, 1);
        Assert.Equal(218.0, gpib.BoundingBox.X, 1);
    }

    [Fact]
    public void DiagramLabelGrouper_FoldsSubscripts_SeparatesHorizontalLabels_AndGroupsMultiLineSemantically()
    {
        var region = new BoundingBox(0, 0, 500, 400);
        var spans = new List<ParsedTextSpan>
        {
            // Stacked ALL-CAPS -> should merge into "ABNORMAL BLOOD FLOW"
            new(20, 20, 45, 7, "ABNORMAL", IsBold: true, Height: 7),
            new(16, 30, 53, 7, "BLOOD FLOW", IsBold: true, Height: 7),

            // Stacked Title-Case standalone nouns -> should STAY SEPARATE
            new(180, 20, 76, 7, "Hypercholesterolemia", Height: 7),
            new(196, 30, 44, 7, "Inflammation", Height: 7),

            // Two separate horizontal labels 10pt apart -> should STAY SEPARATE
            new(20, 100, 50, 7, "Prothrombin", Height: 7),
            new(80, 100, 40, 7, "Thrombin", Height: 7),

            // Inline embedded subscript "2" inside "Na+ and H O" -> should fold into single box
            new(20, 160, 60, 7, "Na+ and H O", Height: 7),
            new(68, 163, 4, 5, "2", Height: 5),

            // Parenthetical continuation "(e.g., disseminated" + "cancer)" -> should merge
            new(200, 160, 66, 7, "(e.g., disseminated", Height: 7),
            new(240, 170, 26, 7, "cancer)", Height: 7)
        };

        var labels = DiagramLabelGrouper.DetectAndGroupLabels(spans, region, pageW: 600, pageH: 800);

        Assert.Contains(labels, l => l.Text == "ABNORMAL BLOOD FLOW");
        Assert.Contains(labels, l => l.Text == "Hypercholesterolemia");
        Assert.Contains(labels, l => l.Text == "Inflammation");
        Assert.Contains(labels, l => l.Text == "Prothrombin");
        Assert.Contains(labels, l => l.Text == "Thrombin");
        Assert.DoesNotContain(labels, l => l.Text == "Prothrombin Thrombin");
        Assert.Contains(labels, l => l.Text == "Na+ and H2O");
        Assert.DoesNotContain(labels, l => l.Text == "2");
        Assert.Contains(labels, l => l.Text == "(e.g., disseminated cancer)");
    }

    [Fact]
    public void VisualBoxRefiner_SnapBoxEdgesToVisualInk_CapturesShortCenteredBottomLineWithoutCrossingCaption()
    {
        // 500x300 page at 1px/pt: wide figure (460pt wide) with a short 24px-wide second label line
        // sitting 2pt below the initial box bottom, and a caption 18pt below.
        int w = 500, h = 300;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)255);

        void FillRect(int x0, int y0, int x1, int y1)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int idx = (y * w + x) * 3;
                    rgb[idx] = 20; rgb[idx + 1] = 20; rgb[idx + 2] = 20;
                }
        }

        // Main artwork band
        FillRect(20, 40, 480, 180);
        // Short centered second text line 2pt below bottom (y=183..190, only 24px wide on a 460px row!)
        FillRect(238, 183, 262, 190);
        // Caption block below (y=205..220)
        FillRect(60, 205, 440, 220);

        var bmp = new RenderedRgbBitmap(w, h, 72, rgb, "test");
        var initial = new BoundingBox(20, 40, 460, 141); // bottom = 181
        var caption = new BoundingBox(60, 205, 380, 15);

        var refined = VisualBoxRefiner.SnapBoxEdgesToVisualInk(initial, bmp, caption, pageW: 500, pageH: 300);

        Assert.True(refined.Bottom >= 190, $"Expected refined bottom >= 190 to include short bottom line, got {refined.Bottom}");
        Assert.True(refined.Bottom < caption.Y, $"Expected refined bottom < caption.Y ({caption.Y}), got {refined.Bottom}");
    }

    [Fact]
    public void FigureQueryParser_And_AddressResolver_DisambiguateCategoryPrefixedSelectors()
    {
        var docRes = PdfDocument.Create(
            "Doc_20261230_120000_001",
            "Cat Test",
            "C:\\work\\test.pdf",
            "C:\\work\\Doc_20261230_120000_001\\source.pdf",
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            "C:\\work\\Doc_20261230_120000_001",
            "builtin",
            0.35,
            DateTimeOffset.UtcNow,
            [PdfPageInfo.Create(1, 600, 800).Value]);
        Assert.True(docRes.IsSuccess);
        var doc = docRes.Value;

        Assert.True(doc.AddFigure("Fig_1", 1, FigureCategory.Figure, new BoundingBox(20, 20, 200, 150), 0.9, "Fig. 4.1 Caption", "Fig. 4.1", DetectionSource.OnnxModel, vocabPrefix: "Fig.", figureNumber: "4.1").IsSuccess);
        Assert.True(doc.AddFigure("Fig_2", 1, FigureCategory.Table, new BoundingBox(20, 220, 200, 150), 0.9, "Table 4.1 Caption", "Table 4.1", DetectionSource.OnnxModel, vocabPrefix: "Table", figureNumber: "4.1").IsSuccess);

        // Bare "4.1" is ambiguous
        var amb = AddressResolver.ResolveSelectors(doc, ["4.1"]);
        Assert.False(amb.IsSuccess);
        Assert.Equal("Figure.AmbiguousNumber", amb.Error!.Code);

        // Category-prefixed selectors disambiguate cleanly
        var figRes = AddressResolver.ResolveSelectors(doc, ["fig:4.1"]);
        Assert.True(figRes.IsSuccess);
        Assert.Single(figRes.Value);
        Assert.Equal(FigureCategory.Figure, figRes.Value[0].Category);

        var tblRes = AddressResolver.ResolveSelectors(doc, ["tbl:4.1"]);
        Assert.True(tblRes.IsSuccess);
        Assert.Single(tblRes.Value);
        Assert.Equal(FigureCategory.Table, tblRes.Value[0].Category);
    }

    [Fact]
    public void PayloadRules_SidecarMatching_ToleratesWhitespaceHyphenSlashAndOcrSpacing()
    {
        string sidecarJson = """
            {
              "pixelWidth": 1000,
              "pixelHeight": 500,
              "appliedMasks": [
                { "pixelX": 100, "pixelY": 100, "pixelWidth": 80, "pixelHeight": 30, "text": "Gp Ib" },
                { "pixelX": 200, "pixelY": 100, "pixelWidth": 120, "pixelHeight": 30, "text": "P2Y 12" },
                { "pixelX": 400, "pixelY": 100, "pixelWidth": 140, "pixelHeight": 30, "text": "GpIIb / IIIa complex" }
              ]
            }
            """;

        var relabelRes = PayloadRules.ParseMaskSidecarJson(sidecarJson, ["GpIb", "P2Y12", "GpIIb/IIIa complex"]);
        Assert.True(relabelRes.IsSuccess, relabelRes.Error?.Description);
        Assert.Equal(3, relabelRes.Value.Count);

        var allBoxes = PayloadRules.ParseMaskSidecarJson(sidecarJson).Value;
        var hotspotsRes = PayloadRules.ResolveHotspotsFromSidecar(allBoxes, [
            new DiagramHotspotAnnotation("GpIb", "Binds vWF"),
            new DiagramHotspotAnnotation("P2Y12", "ADP receptor"),
            new DiagramHotspotAnnotation("GpIIb/IIIa complex", "Binds fibrinogen")
        ]);
        Assert.True(hotspotsRes.IsSuccess, hotspotsRes.Error?.Description);
        Assert.Equal(3, hotspotsRes.Value.Count);
    }

    [Fact]
    public void ExtractionOptions_DefaultsTo2pxVectorMaskPadding_AndEnablesOcrFallback()
    {
        var optsRes = ExtractionOptions.Create(detectLabelsOnly: true);
        Assert.True(optsRes.IsSuccess);
        Assert.Equal(2, optsRes.Value.MaskPaddingPx);
        Assert.True(optsRes.Value.UseOcrFallback);
        Assert.False(optsRes.Value.ForceOcr);
    }
}
