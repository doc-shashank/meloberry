using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.Infrastructure.Pdf;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class FigureQueryParserAndDedupTests
{
    private static PdfDocument CreateSampleDoc()
    {
        var pages = new[]
        {
            PdfPageInfo.Create(1, 612, 792).Value,
            PdfPageInfo.Create(2, 612, 792).Value
        };

        var doc = PdfDocument.Create(
            "Doc_20261129_100000_001",
            "Natural Query Paper",
            "C:\\docs\\paper.pdf",
            "C:\\docs\\paper.pdf",
            "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
            "C:\\work\\Doc_20261129_100000_001",
            OnnxModelProfile.BuiltInModelName,
            0.35,
            DateTimeOffset.UtcNow,
            pages).Value;

        var box = BoundingBox.Create(40, 40, 200, 140).Value;
        Assert.True(doc.AddFigure("Fig_1", 1, FigureCategory.Figure, box, 0.92, "Figure 2.1: Architecture", "Fig. 2.1", DetectionSource.Hybrid, vocabPrefix: "Figure", figureNumber: "2.1").IsSuccess);
        Assert.True(doc.AddFigure("Fig_2", 1, FigureCategory.Diagram, box, 0.89, "Diagram 2.2: Flow", "Diagram 2.2", DetectionSource.Hybrid, vocabPrefix: "Diagram", figureNumber: "2.2").IsSuccess);
        Assert.True(doc.AddFigure("Fig_3", 2, FigureCategory.Chart, box, 0.88, "Chart 3.1: Benchmarks", "Chart 3.1", DetectionSource.Hybrid, vocabPrefix: "Chart", figureNumber: "3.1").IsSuccess);
        Assert.True(doc.AddFigure("Fig_4", 2, FigureCategory.Figure, box, 0.86, "Plate 4: Microscopy", "Plate 4", DetectionSource.Hybrid, vocabPrefix: "Plate", figureNumber: "4").IsSuccess);
        return doc;
    }

    [Theory]
    [InlineData("Figure 2.1", "2.1")]
    [InlineData("Fig. 2.1", "2.1")]
    [InlineData("Fig 2.1", "2.1")]
    [InlineData("Diagram 2.2", "2.2")]
    [InlineData("Chart 3.1", "3.1")]
    [InlineData("Plate 4", "4")]
    [InlineData("Image 2.1", "2.1")]
    [InlineData("#2.1", "2.1")]
    [InlineData("#Fig. 2.1", "2.1")]
    [InlineData("Figure #2.1", "2.1")]
    [InlineData("all", "all")]
    [InlineData("f2", "f2")]
    [InlineData("p1", "p1")]
    [InlineData("n:2.1", "n:2.1")]
    public void StripNaturalPrefix_StripsVisualPrefixesWhilePreservingReservedSelectors(string input, string expected)
    {
        Assert.Equal(expected, FigureQueryParser.StripNaturalPrefix(input));
    }

    [Fact]
    public void ParseSelector_PreservesReservedSelectors_AndStripsNaturalPrefixes()
    {
        var all = FigureQueryParser.ParseSelector("all");
        Assert.True(all.IsSuccess);
        Assert.Equal(FigureSelectorKind.All, all.Value.Kind);

        var idx = FigureQueryParser.ParseSelector("f2");
        Assert.True(idx.IsSuccess);
        Assert.Equal(FigureSelectorKind.FigureIndex, idx.Value.Kind);
        Assert.Equal(2, idx.Value.IndexOrPage);

        var page = FigureQueryParser.ParseSelector("p2");
        Assert.True(page.IsSuccess);
        Assert.Equal(FigureSelectorKind.Page, page.Value.Kind);
        Assert.Equal(2, page.Value.IndexOrPage);

        var lit = FigureQueryParser.ParseSelector("n:p2");
        Assert.True(lit.IsSuccess);
        Assert.Equal(FigureSelectorKind.LiteralNumber, lit.Value.Kind);
        Assert.Equal("p2", lit.Value.Value);

        var nat = FigureQueryParser.ParseSelector("Diagram #2.2");
        Assert.True(nat.IsSuccess);
        Assert.Equal(FigureSelectorKind.Number, nat.Value.Kind);
        Assert.Equal("2.2", nat.Value.Value);
    }

    [Fact]
    public void ResolveSelectors_CoalescesSplitNaturalPrefixTokens_AndResolvesAllModes()
    {
        var doc = CreateSampleDoc();

        // Split tokens as passed unquoted on CLI: ["Fig.", "2.1", "Diagram", "2.2", "Chart", "#3.1", "Plate", "4"]
        var multiRes = AddressResolver.ResolveSelectors(doc, ["Fig.", "2.1", "Diagram", "2.2", "Chart", "#3.1", "Plate", "4"]);
        Assert.True(multiRes.IsSuccess, multiRes.Error?.Description);
        Assert.Equal(["Fig_1", "Fig_2", "Fig_3", "Fig_4"], multiRes.Value.Select(f => f.Id).ToArray());

        // Quoted/natural forms + leading '#' + reserved selectors (fN, pN, n:..., all)
        var imageRes = AddressResolver.ResolveSelectors(doc, ["Image 2.1", "#2.2"]);
        Assert.True(imageRes.IsSuccess);
        Assert.Equal(["Fig_1", "Fig_2"], imageRes.Value.Select(f => f.Id).ToArray());

        var reservedRes = AddressResolver.ResolveSelectors(doc, ["f1", "p2", "n:2.2"]);
        Assert.True(reservedRes.IsSuccess);
        Assert.Equal(["Fig_1", "Fig_3", "Fig_4", "Fig_2"], reservedRes.Value.Select(f => f.Id).ToArray());

        var allRes = AddressResolver.ResolveSelectors(doc, ["all"]);
        Assert.True(allRes.IsSuccess);
        Assert.Equal(4, allRes.Value.Count);
    }

    [Fact]
    public void AddressResolver_Parse_AcceptsNaturalPrefixInHashFragment()
    {
        var parsed = AddressResolver.Parse("Doc_20261129_100000_001#Figure 2.1");
        Assert.True(parsed.IsSuccess);
        Assert.Equal(AddressKind.FigureNumber, parsed.Value.Kind);
        Assert.Equal("2.1", parsed.Value.RawNumber);
        Assert.False(parsed.Value.IsLiteralNumber);
    }

    [Fact]
    public void LiteralSelector_BypassesVisualPrefixStripping()
    {
        var doc = CreateSampleDoc();

        // Natural query strips "Fig." and matches "2.1"
        var natRes = AddressResolver.ResolveSelectors(doc, ["Fig. 2.1"]);
        Assert.True(natRes.IsSuccess);
        Assert.Equal(["Fig_1"], natRes.Value.Select(f => f.Id).ToArray());

        // Literal "n:Fig. 2.1" does NOT strip "Fig." and therefore must not match figure "2.1"
        var litPrefixedRes = AddressResolver.ResolveSelectors(doc, ["n:Fig. 2.1"]);
        Assert.False(litPrefixedRes.IsSuccess);

        // Literal "n:2.1" still matches exact number "2.1"
        var litExactRes = AddressResolver.ResolveSelectors(doc, ["n:2.1"]);
        Assert.True(litExactRes.IsSuccess);
        Assert.Equal(["Fig_1"], litExactRes.Value.Select(f => f.Id).ToArray());

        var parsedLit = AddressResolver.Parse("Doc_20261129_100000_001#n:Fig. 2.1");
        Assert.True(parsedLit.IsSuccess);
        Assert.Equal(AddressKind.FigureNumber, parsedLit.Value.Kind);
        Assert.Equal("Fig. 2.1", parsedLit.Value.RawNumber);
        Assert.True(parsedLit.Value.IsLiteralNumber);
    }

    [Fact]
    public async Task FindDocumentBySourcePdfAsync_DoesNotReuseStaleStore_WhenSameSizeAndMtimeButDifferentSha256()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "melomg_dedup_sha_" + Guid.NewGuid().ToString("N"));
        var appData = Path.Combine(tempRoot, "appdata");
        var workDir = Path.Combine(tempRoot, "work");
        var pdfPath = Path.Combine(tempRoot, "chapter.pdf");
        Directory.CreateDirectory(workDir);

        try
        {
            await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n%%EOF\n"u8.ToArray());
            var fi = new FileInfo(pdfPath);
            var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);

            var pdfOpts = new PdfInfrastructureOptions { AppDataDirectory = appData };
            var workingDir = new WorkingDirectoryProvider();
            var settingsDb = new PdfSettingsDatabase(pdfOpts);
            var wsRepo = new SqliteDocumentWorkspaceRepository(settingsDb, workingDir);

            string originalSha = "1111111111111111111111111111111111111111111111111111111111111111";
            string modifiedSha = "2222222222222222222222222222222222222222222222222222222222222222";
            var doc = PdfDocument.Create(
                "Doc_20261129_100500_001",
                "Chapter",
                pdfPath,
                pdfPath,
                originalSha,
                Path.Combine(workDir, "Doc_20261129_100500_001"),
                OnnxModelProfile.BuiltInModelName,
                0.35,
                DateTimeOffset.UtcNow,
                [PdfPageInfo.Create(1, 612, 792).Value],
                WorkspaceMode.Standard,
                retainDatabase: true,
                sourceCanonicalPath: pdfPath,
                sourceSha256: originalSha,
                sourceFileSizeBytes: fi.Length,
                sourceLastWriteTimeUtc: mtime).Value;

            await wsRepo.CreateDocumentAsync(doc);

            // Matching SHA-256 reuses store
            var hit = await wsRepo.FindDocumentBySourcePdfAsync(pdfPath, originalSha, fi.Length, mtime);
            Assert.NotNull(hit);
            Assert.Equal(doc.Id, hit!.Document.Id);

            // Same canonical path, size, and mtime, but different SHA-256 -> must NOT reuse stale store
            var miss = await wsRepo.FindDocumentBySourcePdfAsync(pdfPath, modifiedSha, fi.Length, mtime);
            Assert.Null(miss);

            // When SHA-256 is omitted (null), canonical path + size + mtime fallback still matches
            var fallbackHit = await wsRepo.FindDocumentBySourcePdfAsync(pdfPath, null, fi.Length, mtime);
            Assert.NotNull(fallbackHit);
            Assert.Equal(doc.Id, fallbackHit!.Document.Id);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}

public sealed class PageFigureDetectorTests
{
    [Fact]
    public void DetectFiguresOnPage_HonorsConfiguredIouThresholdBelow045_DuringNms()
    {
        var onnx = new OnnxProtobufEngine();
        var scene = new ParsedPageScene(
            new PdfPageInfo(1, 600, 800, 0),
            ImagePlacements: [],
            VectorShapes: [],
            TextSpans: []);

        // Two 240x320 boxes on a 600x800 page:
        // Box A: [60..300, 80..400], Box B: [150..390, 160..480]
        // Intersection = 150x240 = 36,000; Union = 117,600 => IoU = 0.3061 (containment = 0.4688 < 0.72)
        var neuralLayout = new NeuralLayoutOutput(
            [
                new NeuralFigureBox(new BoundingBox(0.10, 0.10, 0.40, 0.40), 0.95, FigureCategory.Figure, "figure"),
                new NeuralFigureBox(new BoundingBox(0.25, 0.20, 0.40, 0.40), 0.85, FigureCategory.Figure, "figure")
            ],
            CaptionNormalizedBoxes: []);

        var strictNms = PageFigureDetector.DetectFiguresOnPage(
            onnx,
            scene,
            mergedTextSpans: [],
            pageBitmap: null,
            confidenceThreshold: 0.35,
            iouThreshold: 0.20,
            neuralLayout: neuralLayout);

        Assert.Single(strictNms);
        Assert.Equal(0.95, strictNms[0].Confidence, precision: 2);

        var relaxedNms = PageFigureDetector.DetectFiguresOnPage(
            onnx,
            scene,
            mergedTextSpans: [],
            pageBitmap: null,
            confidenceThreshold: 0.35,
            iouThreshold: 0.45,
            neuralLayout: neuralLayout);

        Assert.Equal(2, relaxedNms.Count);
    }

    [Fact]
    public void AbsorbContainedSubFigures_PreservesCaptionedInnerFigureInsideUncaptionedOuterFrame()
    {
        var uncaptionedOuterFrame = new DetectedFigureCandidate(
            PageNumber: 4,
            Category: FigureCategory.Diagram,
            BoundingBox: new BoundingBox(50, 50, 300, 300),
            Confidence: 0.90,
            Caption: null,
            Label: "Diagram p4.1",
            Source: DetectionSource.Hybrid);

        var captionedInnerFigure = new DetectedFigureCandidate(
            PageNumber: 4,
            Category: FigureCategory.Figure,
            BoundingBox: new BoundingBox(80, 80, 140, 140),
            Confidence: 0.88,
            Caption: "Fig. 4.2 Detailed cellular pathway.",
            Label: "Fig. 4.2",
            Source: DetectionSource.Hybrid,
            VocabPrefix: "Fig.",
            FigureNumber: "4.2");

        var uncaptionedInnerSubPanel = new DetectedFigureCandidate(
            PageNumber: 4,
            Category: FigureCategory.Figure,
            BoundingBox: new BoundingBox(230, 80, 90, 90),
            Confidence: 0.93,
            Caption: null,
            Label: "Figure p4.3",
            Source: DetectionSource.PageLayout);

        var kept = PageFigureDetector.AbsorbContainedSubFigures(
            [uncaptionedOuterFrame, captionedInnerFigure, uncaptionedInnerSubPanel],
            pageWidthPts: 612);

        Assert.Equal(2, kept.Count);
        Assert.Contains(kept, c => c.Label == "Diagram p4.1");
        Assert.Contains(kept, c => c.Label == "Fig. 4.2");
        Assert.DoesNotContain(kept, c => c.Label == "Figure p4.3");
    }
}

public sealed class VisualAndCaptionRefinerTests
{
    [Fact]
    public void SnapBoxEdgesToVisualInk_ReturnsOriginalBox_WhenBitmapHasZeroDimensionsOrShortBuffer()
    {
        var box = new BoundingBox(40, 60, 180, 140);
        var caption = new BoundingBox(40, 205, 180, 16);

        var zeroWidth = new RenderedRgbBitmap(0, 100, 72, new byte[300], "test");
        var zeroHeight = new RenderedRgbBitmap(100, 0, 72, new byte[300], "test");
        var shortBuffer = new RenderedRgbBitmap(100, 100, 72, new byte[10], "test");

        Assert.Equal(box, VisualBoxRefiner.SnapBoxEdgesToVisualInk(box, zeroWidth, caption, 612, 792));
        Assert.Equal(box, VisualBoxRefiner.SnapBoxEdgesToVisualInk(box, zeroHeight, caption, 612, 792));
        Assert.Equal(box, VisualBoxRefiner.SnapBoxEdgesToVisualInk(box, shortBuffer, caption, 612, 792));
    }

    [Fact]
    public void ExpandBoxWithAttachedLabels_RespectsTopAndBottomCaptionBarriers_WithoutHorizontalBleed()
    {
        // Artwork box [100..220, 120..220] with a top caption at y=[104..118] and bottom caption at y=[222..236]
        var artwork = new BoundingBox(100, 120, 120, 100);
        var topCaption = new BoundingBox(100, 104, 120, 14);
        var bottomCaption = new BoundingBox(100, 222, 120, 14);

        var topSpans = new List<ParsedTextSpan>
        {
            // Valid interior/adjacent diagram callout label within artwork Y-band -> should expand right edge to 233
            new(195, 150, 38, 8, "Mitosis", 10),
            // Non-caption fragment sitting inside the top caption band extending left -> must NOT expand left or top
            new(86, 106, 20, 8, "(A)", 10)
        };

        var expandedWithTop = VisualBoxRefiner.ExpandBoxWithAttachedLabels(artwork, topSpans, topCaption, 612, 792);
        Assert.Equal(100.0, expandedWithTop.X, precision: 2);
        Assert.Equal(120.0, expandedWithTop.Y, precision: 2);
        Assert.Equal(233.0, expandedWithTop.Right, precision: 2);

        var bottomSpans = new List<ParsedTextSpan>
        {
            new(195, 150, 38, 8, "Mitosis", 10),
            // Non-caption fragment sitting inside the bottom caption band extending right -> must NOT expand right (233 -> 240) or bottom (220 -> 234)
            new(210, 224, 30, 8, "(B)", 10)
        };

        var expandedWithBottom = VisualBoxRefiner.ExpandBoxWithAttachedLabels(artwork, bottomSpans, bottomCaption, 612, 792);
        Assert.Equal(100.0, expandedWithBottom.X, precision: 2);
        Assert.Equal(220.0, expandedWithBottom.Bottom, precision: 2);
        Assert.Equal(233.0, expandedWithBottom.Right, precision: 2);
    }

    [Fact]
    public void TrimRunningHeaderAndFooter_SeparatesBottomFooterAcrossWideWhitespaceGap()
    {
        const int pageW = 612;
        const int pageH = 792;
        var rgb = new byte[pageW * pageH * 3];
        Array.Fill(rgb, (byte)255);

        void PaintBand(int y0, int y1, int x0, int x1, byte val)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int idx = (y * pageW + x) * 3;
                    rgb[idx] = val;
                    rgb[idx + 1] = val;
                    rgb[idx + 2] = val;
                }
            }
        }

        // Figure ink at y=500..700, wide clean whitespace gap y=701..759 (extends past yEnd = pageH - 72 = 720),
        // and running footer ink at y=760..774
        PaintBand(500, 700, 60, 540, 85);
        PaintBand(760, 774, 60, 540, 40);

        var bmp = new RenderedRgbBitmap(pageW, pageH, 72, rgb, "test");
        var spans = new List<ParsedTextSpan>
        {
            new(60, 760, 180, 9, "Robbins Basic Pathology â€¢ 760", 11)
        };

        var noisyBox = new BoundingBox(58, 498, 484, 294);
        var trimmed = VisualBoxRefiner.TrimRunningHeaderAndFooter(noisyBox, bmp, spans, pageW, pageH);

        Assert.Equal(noisyBox.Y, trimmed.Y, precision: 2);
        Assert.InRange(trimmed.Bottom, 700.0, 722.0);
    }

    [Fact]
    public void TryScoreCaptionMatch_RejectsHorizontallyOverlappingSideCaptions_AndReusesPrecomputedAnchors()
    {
        // Figure box [60..260, 100..240]
        var figBox = new BoundingBox(60, 100, 200, 140);
        // Overlapping caption vertically in the middle of the box (not above/below, and horizontally overlapping X=[150..310])
        var overlappingAnchor = new PageCaptionAnchor(
            "Fig. 3.1 Overlapping text",
            new BoundingBox(150, 150, 160, 20),
            new ParsedFigureCaption("Fig.", "3.1", "Fig. 3.1", "Overlapping text"));

        Assert.False(CaptionAnchorMatcher.TryScoreCaptionMatch(figBox, overlappingAnchor, "Fig.", out _));

        // Disjoint side-column caption strictly to the right (X=275 >= figBox.Right=260) should match
        var disjointSideAnchor = new PageCaptionAnchor(
            "Fig. 3.2 Adjacent column caption",
            new BoundingBox(275, 150, 160, 20),
            new ParsedFigureCaption("Fig.", "3.2", "Fig. 3.2", "Adjacent column caption"));

        Assert.True(CaptionAnchorMatcher.TryScoreCaptionMatch(figBox, disjointSideAnchor, "Fig.", out double sideScore));
        Assert.Equal(31.0, sideScore, precision: 2); // horizGap (15) + 22 - 6 (dominant prefix bonus)

        // Precomputed anchors passed to AssignCaptionsToPageFigures should be used directly even if textSpans is empty
        var regions = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)>
        {
            (figBox, 0.92, FigureCategory.Figure, DetectionSource.Hybrid)
        };
        var assigned = CaptionAnchorMatcher.AssignCaptionsToPageFigures(
            regions,
            textSpans: [],
            pageW: 612,
            pageH: 792,
            dominantVocabPrefix: "Fig.",
            precomputedAnchors: [disjointSideAnchor]);

        var single = Assert.Single(assigned);
        Assert.Equal("3.2", single.Anchor?.Parsed.Number);
    }

    [Fact]
    public void SymbolFontMapping_CaptionDehyphenation_And_NeedsReviewPrecision()
    {
        // Elsevier MathematicalPi / MathPiOneItalic / YorkChemistryPi2 mappings
        Assert.Equal("α", PdfiumDocumentReader.NormalizeSymbolFontChar('a', "MathematicalPi-One"));
        Assert.Equal("β", PdfiumDocumentReader.NormalizeSymbolFontChar('b', "MathPiOneItalic"));
        Assert.Equal("+", PdfiumDocumentReader.NormalizeSymbolFontChar('1', "MathematicalPi-One"));
        Assert.Equal("−", PdfiumDocumentReader.NormalizeSymbolFontChar('2', "MathematicalPi-One"));
        Assert.Equal("→", PdfiumDocumentReader.NormalizeSymbolFontChar('n', "YorkChemistryPi2"));
        Assert.Equal("a", PdfiumDocumentReader.NormalizeSymbolFontChar('a', "MinionPro-Regular"));

        // 2-column caption bleed guard & de-hyphenation
        var spans = new List<ParsedTextSpan>
        {
            new(40, 300, 240, 9.5, "Fig. 2.11 Liquefactive necrosis. Showing dissolu-"),
            new(40, 312, 160, 9.5, "tion of brain tissue."),
            new(315, 300, 240, 9.5, "Fig. 2.13 Fat necrosis. Chalky deposits of saponi-"),
            new(315, 312, 180, 9.5, "fication in adipose tissue.")
        };
        var anchors = CaptionAnchorMatcher.ExtractPageCaptionAnchors(spans, pageW: 612, pageH: 792);
        var cap211 = Assert.Single(anchors, a => a.Parsed.Number == "2.11");
        var cap213 = Assert.Single(anchors, a => a.Parsed.Number == "2.13");
        Assert.Contains("dissolution", cap211.Text);
        Assert.DoesNotContain("saponification", cap211.Text);
        Assert.Contains("saponification", cap213.Text);

        // NeedsReview precision: normal English ("Hofstra") is NOT flagged; real corruption IS flagged
        var (_, hofstraReview) = Meloberry.Application.Media.PdfTextNormalizer.NormalizeLigaturesAndCheckReview(
            "Department of Pathology, Hofstra Northwell School of Medicine.");
        Assert.False(hofstraReview);

        var (_, fbrinReview) = Meloberry.Application.Media.PdfTextNormalizer.NormalizeLigaturesAndCheckReview(
            "Platelet fbrin plug and elevated Ca21.");
        Assert.True(fbrinReview);
    }

    [Fact]
    public void BoxMarkdownExtraction_ReconstructsVectorBoxAndStripsDoubleBullets()
    {
        var page = new PdfPageInfo(1, 612, 792);
        var boxBounds = new BoundingBox(40, 100, 260, 160);
        var fig = DocumentFigure.Create(
            "Fig_Box_1", "Doc_1", 1, FigureCategory.Box, boxBounds, page, 0.95,
            caption: null, label: "Box p1.1", DetectionSource.OnnxModel).Value;

        var scene = new ParsedPageScene(
            page,
            ImagePlacements: [],
            VectorShapes: [],
            TextSpans:
            [
                new(50, 110, 120, 11.0, "KEY CONCEPTS", IsBold: true),
                new(50, 128, 6, 9.5, "•"),
                new(62, 127.5, 220, 9.5, "Coagulative necrosis preserves tissue architec-"),
                new(62, 139, 180, 9.5, "ture for days.")
            ]);

        Assert.True(PdfTextStructureExtractor.IsTextCalloutBox(scene, fig));
        var md = PdfTextStructureExtractor.ExtractBoxMarkdown(scene, fig, deHyphenate: true, normalizeLigatures: true, bodyMedianFont: 9.5);
        Assert.Contains("> **[Box p1.1]**", md);
        Assert.Contains("> **KEY CONCEPTS**", md);
        Assert.Contains("> - Coagulative necrosis preserves tissue architecture for days.", md);
        Assert.DoesNotContain("- •", md);
    }
}
