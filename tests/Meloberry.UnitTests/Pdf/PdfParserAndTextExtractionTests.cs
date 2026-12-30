using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Extraction;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.Infrastructure.Pdf;
using System.Text.Json;
using System.Text;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class PdfParserUnitTests
{
    [Fact]
    public void PdfiumDocumentReader_NormalizesInvertedBoxes_AndReadsMetadataTitle()
    {
        byte[] pdfBytes = BuildSyntheticPdf(
            [
                (1, "<< /Type /Catalog /Pages 2 0 R >>", null),
                (2, "<< /Type /Pages /MediaBox [612 792 0 0] /Kids [3 0 R 4 0 R] /Count 2 >>", null),
                (3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>", null),
                (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /CropBox [500 700 100 100] /Contents 5 0 R >>", null),
                (5, "<< /Length 0 >>", []),
                (6, @"<< /Title (Cell \(Injury\) Atlas) >>", null)
            ],
            infoObjId: 6);

        var metaRes = PdfiumDocumentReader.ReadDocumentMetadata(pdfBytes, "inverted_boxes.pdf");
        Assert.True(metaRes.IsSuccess, metaRes.Error?.Description);
        Assert.Equal("Cell (Injury) Atlas", metaRes.Value.SuggestedTitle);
        Assert.Equal(2, metaRes.Value.PageCount);

        var page1 = PdfiumDocumentReader.ParseSinglePageScene(pdfBytes, 1, "inverted_boxes.pdf");
        Assert.True(page1.IsSuccess, page1.Error?.Description);
        Assert.Equal(612.0, page1.Value.PageInfo.WidthPts);
        Assert.Equal(792.0, page1.Value.PageInfo.HeightPts);

        var page2 = PdfiumDocumentReader.ParseSinglePageScene(pdfBytes, 2, "inverted_boxes.pdf");
        Assert.True(page2.IsSuccess, page2.Error?.Description);
        Assert.Equal(400.0, page2.Value.PageInfo.WidthPts);
        Assert.Equal(600.0, page2.Value.PageInfo.HeightPts);
    }

    [Fact]
    public void PdfiumDocumentReader_HandlesToUnicodeCmap_AndGraphicsStateSaveRestore()
    {
        byte[] cmapBytes = Encoding.Latin1.GetBytes(
            "/CIDInit /ProcSet findresource begin\n" +
            "12 dict begin begincmap\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
            "2 beginbfchar\n" +
            "<41> <0046>\n" +
            "<42> <0069>\n" +
            "endbfchar\n" +
            "endcmap CMapName currentdict /CMap defineresource pop end end\n");

        byte[] content = Encoding.Latin1.GetBytes(
            "q\n" +
            "2 0 0 2 50 50 cm\n" +
            "BT /F2 6 Tf 100 200 Td (Inner) Tj ET\n" +
            "Q\n" +
            "BT /F1 12 Tf 100 680 Td <4142> Tj ET\n");

        byte[] pdfBytes = BuildSyntheticPdf(
            [
                (1, "<< /Type /Catalog /Pages 2 0 R >>", null),
                (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null),
                (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 7 0 R >>", null),
                (4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>", null),
                (5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", null),
                (6, $"<< /Length {cmapBytes.Length} >>", cmapBytes),
                (7, $"<< /Length {content.Length} >>", content)
            ]);

        var sceneRes = PdfiumDocumentReader.ParseSinglePageScene(pdfBytes, 1, "q_state.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);
        Assert.Contains(sceneRes.Value.TextSpans, s => s.Text == "Inner");
        Assert.Contains(sceneRes.Value.TextSpans, s => s.Text == "Fi");
    }

    [Theory]
    [InlineData(0, 612, 792)]
    [InlineData(90, 792, 612)]
    [InlineData(180, 612, 792)]
    [InlineData(270, 792, 612)]
    public void PdfiumDocumentReader_MapsRotatedPagesIntoDisplayCoordinates(int rotate, double expectedW, double expectedH)
    {
        byte[] content = Encoding.Latin1.GetBytes("BT /F1 12 Tf 100 600 Td (RotatedPageLabel) Tj ET\n");
        byte[] pdfBytes = BuildSyntheticPdf(
            [
                (1, "<< /Type /Catalog /Pages 2 0 R >>", null),
                (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null),
                (3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate {rotate} /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>", null),
                (4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", null),
                (5, $"<< /Length {content.Length} >>", content)
            ]);

        var sceneRes = PdfiumDocumentReader.ParseSinglePageScene(pdfBytes, 1, $"rot_{rotate}.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);
        Assert.Equal(expectedW, sceneRes.Value.PageInfo.WidthPts);
        Assert.Equal(expectedH, sceneRes.Value.PageInfo.HeightPts);
        var span = Assert.Single(sceneRes.Value.TextSpans, s => s.Text == "RotatedPageLabel");
        Assert.InRange(span.X, 0, expectedW);
        Assert.InRange(span.Y, 0, expectedH);
    }

    [Fact]
    public void PdfiumDocumentReader_ExtractsNestedBookmarksOutlineTree()
    {
        byte[] empty = [];
        byte[] pdfBytes = BuildSyntheticPdf(
            [
                (1, "<< /Type /Catalog /Pages 2 0 R /Outlines 6 0 R >>", null),
                (2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>", null),
                (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>", null),
                (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>", null),
                (5, "<< /Length 0 >>", empty),
                (6, "<< /Type /Outlines /First 7 0 R /Last 9 0 R /Count 3 >>", null),
                (7, "<< /Title (Chapter 1: Cell Biology) /Parent 6 0 R /Next 9 0 R /First 8 0 R /Last 8 0 R /Count 1 /Dest [3 0 R /Fit] >>", null),
                (8, "<< /Title (1.1 Membranes) /Parent 7 0 R /Dest [3 0 R /Fit] >>", null),
                (9, "<< /Title (Chapter 2: Metabolism) /Parent 6 0 R /Prev 7 0 R /Dest [4 0 R /Fit] >>", null)
            ]);

        var bmRes = PdfiumDocumentReader.ExtractBookmarks(pdfBytes, "outline.pdf");
        Assert.True(bmRes.IsSuccess, bmRes.Error?.Description);
        Assert.Equal(2, bmRes.Value.Count);
        Assert.Equal("Chapter 1: Cell Biology", bmRes.Value[0].Title);
        Assert.Equal(1, bmRes.Value[0].PageNumber);
        var child = Assert.Single(bmRes.Value[0].Children);
        Assert.Equal("1.1 Membranes", child.Title);
        Assert.Equal(1, child.PageNumber);
        Assert.Equal("Chapter 2: Metabolism", bmRes.Value[1].Title);
        Assert.Equal(2, bmRes.Value[1].PageNumber);
    }

    private static byte[] BuildSyntheticPdf(
        IReadOnlyList<(int Id, string Dict, byte[]? Stream)> objects,
        int? infoObjId = null)
    {
        using var ms = new MemoryStream();
        void WriteAscii(string text)
        {
            byte[] b = Encoding.Latin1.GetBytes(text);
            ms.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n");
        int maxId = objects.Max(o => o.Id);
        var offsets = new long[maxId + 1];

        foreach (var (id, dict, stream) in objects.OrderBy(o => o.Id))
        {
            offsets[id] = ms.Position;
            WriteAscii($"{id} 0 obj\n{dict}\n");
            if (stream is not null)
            {
                WriteAscii("stream\n");
                ms.Write(stream, 0, stream.Length);
                WriteAscii("\nendstream\n");
            }
            WriteAscii("endobj\n");
        }

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {maxId + 1}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i <= maxId; i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");

        string infoPart = infoObjId.HasValue ? $" /Info {infoObjId.Value} 0 R" : string.Empty;
        WriteAscii($"trailer\n<< /Size {maxId + 1} /Root 1 0 R{infoPart} >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }
}

public sealed class PdfTextAndContourExtractionTests
{
    [Fact]
    public void CaptionAnchorMatcher_MergedSameBaselineSpans_PreservesFontSizeAndMultiLineContinuations()
    {
        // Regression for Phase 1 Bug #1: swapped FontSize and Height in MergeSameBaselineSpans
        var spans = new List<ParsedTextSpan>
        {
            new(60, 400, 44, 9.5, "Fig. 2.1:", 12.5, IsBold: true),
            new(108, 400, 180, 9.5, "Overview of the nephron filtration", 12.5),
            new(60, 415, 220, 9.5, "barrier across the glomerular capillaries.", 12.5)
        };

        var anchors = CaptionAnchorMatcher.ExtractPageCaptionAnchors(spans, 612, 792);
        var anchor = Assert.Single(anchors);
        Assert.Contains("Fig. 2.1:", anchor.Text);
        Assert.Contains("glomerular capillaries", anchor.Text);
    }

    [Fact]
    public void PolygonObfuscation_AllStyles_ModifyInteriorAndPreserveExteriorPixels()
    {
        int w = 100, h = 100;
        var triangle = new List<(double X, double Y)> { (50, 15), (85, 85), (15, 85) };

        foreach (var style in new[] { ObfuscationStyle.Solid, ObfuscationStyle.Whiteout, ObfuscationStyle.Blur, ObfuscationStyle.Pixelate })
        {
            var rgb = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    // Distinct checkerboard pattern inside and outside so blur/pixelate/whiteout visibly change interior
                    bool dark = ((x / 3) + (y / 3)) % 2 == 0;
                    rgb[idx] = dark ? (byte)20 : (byte)230;
                    rgb[idx + 1] = dark ? (byte)40 : (byte)220;
                    rgb[idx + 2] = dark ? (byte)80 : (byte)240;
                }
            }
            var snapshot = (byte[])rgb.Clone();

            ImageObfuscator.ApplyPolygonMask(rgb, w, h, triangle, style, "#102030");

            // Corner (5,5) is far outside the triangle — must be 100% untouched
            int extIdx = (5 * w + 5) * 3;
            Assert.Equal(snapshot[extIdx], rgb[extIdx]);
            Assert.Equal(snapshot[extIdx + 1], rgb[extIdx + 1]);
            Assert.Equal(snapshot[extIdx + 2], rgb[extIdx + 2]);

            // Top-right corner (95,5) is outside — must be untouched
            int extIdx2 = (5 * w + 95) * 3;
            Assert.Equal(snapshot[extIdx2], rgb[extIdx2]);
            Assert.Equal(snapshot[extIdx2 + 1], rgb[extIdx2 + 1]);
            Assert.Equal(snapshot[extIdx2 + 2], rgb[extIdx2 + 2]);

            // Interior center (50, 60) must be modified
            int changedInterior = 0;
            for (int y = 45; y <= 75; y++)
            {
                for (int x = 40; x <= 60; x++)
                {
                    int idx = (y * w + x) * 3;
                    if (rgb[idx] != snapshot[idx] || rgb[idx + 1] != snapshot[idx + 1] || rgb[idx + 2] != snapshot[idx + 2])
                        changedInterior++;
                }
            }
            Assert.True(changedInterior > 200, $"Expected polygon interior pixels to change for style {style}, got {changedInterior}.");
        }
    }

    [Fact]
    public void PixelContourExtractor_TrimsWhitespaceToExactInkBounds_AndTracesCircleContour()
    {
        int w = 120, h = 120;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)252);

        // Draw filled circle centered at (60, 60) with radius 25 -> exact bounds [35..85]
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int dx = x - 60, dy = y - 60;
                if (dx * dx + dy * dy <= 25 * 25)
                {
                    int idx = (y * w + x) * 3;
                    rgb[idx] = 30;
                    rgb[idx + 1] = 90;
                    rgb[idx + 2] = 170;
                }
            }
        }

        var (bx, by, bw, bh) = PixelContourExtractor.ComputeTightPixelBounds(rgb, w, h);
        Assert.Equal(35, bx);
        Assert.Equal(35, by);
        Assert.Equal(51, bw);
        Assert.Equal(51, bh);

        var bg = PixelContourExtractor.EstimateBorderBackground(rgb, w, h);
        var fg = PixelContourExtractor.ExtractForegroundMask(rgb, w, h, bg);
        var contour = PixelContourExtractor.TraceOuterContour(fg, w, h, rdpEpsilon: 1.5);
        Assert.True(contour.Count >= 6, $"Expected simplified polygon contour with >=6 vertices, got {contour.Count}.");
        Assert.All(contour, pt =>
        {
            double dist = double.Hypot(pt.X - 60, pt.Y - 60);
            Assert.InRange(dist, 21.0, 29.0);
        });
    }

    [Fact]
    public async Task PdfTextStructureExtractor_ExtractsHeadingsParagraphsDeHyphenationLigatures_AndExcludesHeaders()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-text-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string pdfPath = Path.Combine(tempRoot, "structured.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildTwoPageStructuredPdf());

            var opts = new MeloberryStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var engine = new HybridOnnxPdfIngestionEngine(new OnnxProtobufEngine(), new PdfiumPageRenderer());
            var extractor = new PdfTextStructureExtractor(engine);

            var textOpts = DocumentTextExtractionOptions.Create(format: "markdown", includeCaptions: false, excludeHeadersFooters: true, deHyphenate: true, normalizeLigatures: true).Value;
            var res = await extractor.ExtractTextAsync(pdfPath, null, knownFigures: null, textOpts);
            Assert.True(res.IsSuccess, res.Error?.Description);

            var doc = res.Value;
            Assert.Equal(2, doc.PageCount);
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Heading && b.Text.Contains("Renal Physiology"));
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Paragraph && b.Text.Contains("filtration"));
            Assert.DoesNotContain(doc.Blocks, b => b.Text.Contains("Running Chapter Header"));

            string md = doc.ToMarkdown();
            Assert.Contains("# Renal Physiology", md);
            Assert.Contains("filtration", md);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildTwoPageStructuredPdf()
    {
        byte[] p1 = Encoding.Latin1.GetBytes(
            "BT /F1 9 Tf 72 770 Td (Running Chapter Header 1) Tj ET\n" +
            "BT /F2 18 Tf 72 700 Td (Renal Physiology) Tj ET\n" +
            "BT /F1 10 Tf 72 670 Td (The nephron performs plasma filtra-) Tj 0 -13 Td (tion across the glomerular basement membrane.) Tj ET\n");

        byte[] p2 = Encoding.Latin1.GetBytes(
            "BT /F1 9 Tf 72 770 Td (Running Chapter Header 2) Tj ET\n" +
            "BT /F2 14 Tf 72 700 Td (Tubular Reabsorption) Tj ET\n" +
            "BT /F1 10 Tf 72 675 Td (Proximal convoluted tubules reabsorb glucose and amino acids.) Tj ET\n");

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }

        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 7 0 R /F2 8 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        Obj(4); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 7 0 R /F2 8 0 R >> >> /Contents 6 0 R >>\nendobj\n");
        Obj(5); W($"<< /Length {p1.Length} >>\nstream\n"); pdf.Write(p1); W("\nendstream\nendobj\n");
        Obj(6); W($"<< /Length {p2.Length} >>\nstream\n"); pdf.Write(p2); W("\nendstream\nendobj\n");
        Obj(7); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        Obj(8); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\nendobj\n");

        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}

public sealed class PdfExpandedExtractionTests
{
    [Fact]
    public void DocumentSectionPartitioner_HigherLevelSingleFile_And_LowerLevelFlatFoldersWithParentBreadcrumbs()
    {
        var blocks = new List<DocumentTextBlock>
        {
            new(1, 1, TextBlockKind.Heading, 1, "Chapter 1: Cell Biology", new BoundingBox(60, 50, 300, 20), 18, true),
            new(2, 1, TextBlockKind.Heading, 2, "1.1 Membrane Structure", new BoundingBox(60, 90, 260, 16), 14, true),
            new(3, 1, TextBlockKind.Paragraph, null, "Phospholipids form a fluid bilayer.", new BoundingBox(60, 120, 420, 14), 10),
            new(4, 2, TextBlockKind.Heading, 2, "1.2 Organelles", new BoundingBox(60, 60, 220, 16), 14, true),
            new(5, 2, TextBlockKind.Paragraph, null, "Mitochondria generate ATP.", new BoundingBox(60, 90, 420, 14), 10)
        };

        // Higher-level split (splitLevel=1, folderThreshold=2) -> 1 singular file encompassing entire H1
        var h1Sections = DocumentSectionPartitioner.Partition(blocks, SectionSplitMode.Heading, splitLevel: 1, folderThreshold: 2);
        Assert.Single(h1Sections);
        Assert.False(h1Sections[0].IsFolder);
        Assert.Empty(h1Sections[0].ParentHeadings);
        Assert.Equal(5, h1Sections[0].Blocks.Count);

        // Lower-level split (splitLevel=2, folderThreshold=2) -> 2 flat folders, each carrying H1 parent breadcrumb
        var h2Sections = DocumentSectionPartitioner.Partition(blocks, SectionSplitMode.Heading, splitLevel: 2, folderThreshold: 2);
        Assert.Equal(2, h2Sections.Count);
        Assert.All(h2Sections, s => Assert.True(s.IsFolder));
        Assert.Equal(["# Chapter 1: Cell Biology"], h2Sections[0].ParentHeadings);
        Assert.Equal(["# Chapter 1: Cell Biology"], h2Sections[1].ParentHeadings);

        string md0 = h2Sections[0].RenderMarkdown();
        Assert.StartsWith("> **Part of:** # Chapter 1: Cell Biology", md0);
        Assert.Contains("## 1.1 Membrane Structure", md0);
        Assert.Contains("Phospholipids form a fluid bilayer.", md0);

        // Heading filter narrows to matching section only
        var filtered = DocumentSectionPartitioner.FilterByHeading(blocks, headingQuery: "Organelles", headingLevel: 2);
        Assert.Equal(2, filtered.Count);
        Assert.Contains(filtered, b => b.Text.Contains("Mitochondria"));
        Assert.DoesNotContain(filtered, b => b.Text.Contains("Phospholipids"));

        // Page-wise split produces per-page flat folders with active heading breadcrumb
        var pageSections = DocumentSectionPartitioner.Partition(blocks, SectionSplitMode.Page, totalPages: 2);
        Assert.Equal(2, pageSections.Count);
        Assert.Equal("page_001", pageSections[0].Slug);
        Assert.Equal("page_002", pageSections[1].Slug);
        Assert.All(pageSections, s => Assert.True(s.IsFolder));
        Assert.Contains("# Chapter 1: Cell Biology", pageSections[1].ParentHeadings);
    }

    [Fact]
    public void PdfTableStructureExtractor_ReconstructsRuledTableIntoMarkdown()
    {
        var page = new PdfPageInfo(1, 612, 792);
        var shapes = new List<ParsedVectorShape>
        {
            new(false, new BoundingBox(60, 100, 360, 1), 1, [new ParsedVectorSegment(60, 100, 420, 100)]),
            new(false, new BoundingBox(60, 125, 360, 1), 1, [new ParsedVectorSegment(60, 125, 420, 125)]),
            new(false, new BoundingBox(60, 150, 360, 1), 1, [new ParsedVectorSegment(60, 150, 420, 150)]),
            new(false, new BoundingBox(60, 100, 1, 50), 1, [new ParsedVectorSegment(60, 100, 60, 150)]),
            new(false, new BoundingBox(240, 100, 1, 50), 1, [new ParsedVectorSegment(240, 100, 240, 150)]),
            new(false, new BoundingBox(420, 100, 1, 50), 1, [new ParsedVectorSegment(420, 100, 420, 150)])
        };
        var spans = new List<ParsedTextSpan>
        {
            new(70, 108, 45, 10, "Metric", IsBold: true),
            new(250, 108, 40, 10, "Value", IsBold: true),
            new(70, 132, 30, 10, "ATP"),
            new(250, 132, 35, 10, "100%")
        };
        var scene = new ParsedPageScene(page, [], shapes, spans);
        var tbl = PdfTableStructureExtractor.ReconstructFromScene(
            scene, new BoundingBox(58, 98, 364, 54), "Fig_T1", "Table 1.1: Energy", "1.1");

        Assert.Equal(2, tbl.RowCount);
        Assert.Equal(2, tbl.ColumnCount);
        string md = tbl.ToMarkdown();
        Assert.Contains("| Metric | Value |", md);
        Assert.Contains("| --- | --- |", md);
        Assert.Contains("| ATP | 100% |", md);
    }

    [Fact]
    public void PixelContourExtractor_SnapMaskRectToInk_TightensOntoGlyphPixels_And_FitOrientedQuad()
    {
        int w = 60, h = 40;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)255); // white background

        // Paint dark glyph ink strictly inside x=[18..34], y=[14..22]
        for (int py = 14; py <= 22; py++)
            for (int px = 18; px <= 34; px++)
            {
                int idx = (py * w + px) * 3;
                rgb[idx] = 15; rgb[idx + 1] = 15; rgb[idx + 2] = 15;
            }

        var (sx, sy, sw, sh) = PixelContourExtractor.SnapMaskRectToInk(rgb, w, h, 10, 8, 36, 24, marginPx: 0);
        Assert.Equal(18, sx);
        Assert.Equal(14, sy);
        Assert.Equal(17, sw);
        Assert.Equal(9, sh);

        // Verify oriented quad fitting on a 45-degree diagonal cluster
        var diagPts = Enumerable.Range(0, 20).Select(i => ((double)i, (double)i)).ToList();
        var quad = PixelContourExtractor.FitOrientedQuad(diagPts);
        Assert.NotNull(quad);
        Assert.Equal(4, quad!.Count);
    }

    [Fact]
    public async Task PngJpegFigureExtractor_SupportsTableBoth_CoordsSidecar_SplitPanels_And_PreserveVectors()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "melomg_exp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string pdfPath = Path.Combine(tempRoot, "rich_content.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildRichTestPdfBytes());

            var opts = new PdfInfrastructureOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var onnx = new OnnxProtobufEngine();
            var renderer = new PdfiumPageRenderer();
            using var host = new NativeOnnxRuntimeSessionHost();
            var rt = new OnnxRuntimeManager(opts, onnx, host);
            var engine = new HybridOnnxPdfIngestionEngine(onnx, renderer, host, rt);
            var tableExt = new PdfTableStructureExtractor(engine);
            var vecExp = new PdfVectorSvgExporter(engine);
            var panelDet = new SubPanelDetector(engine);
            var extractor = new PngJpegFigureExtractor(renderer, engine, tableExt, vecExp, panelDet);

            var page = new PdfPageInfo(1, 612, 792);
            var doc = PdfDocument.Create("Doc_Exp", "Rich", pdfPath, pdfPath, "sha256", tempRoot, "builtin", 0.35, DateTimeOffset.UtcNow, [page]).Value;

            // 1. Table region (top of page: PDF y=610..730 => top-left y=62..182)
            Assert.True(doc.AddFigure("Fig_Tbl", 1, FigureCategory.Table, new BoundingBox(58, 60, 484, 124), 0.92, "Table 1.1: ATP", "Table 1.1", DetectionSource.Hybrid, vocabPrefix: "Table", figureNumber: "1.1").IsSuccess);
            // 2. Multi-panel vector diagram with (a)/(b) markers & labels (PDF y=200..400 => top-left y=392..592)
            Assert.True(doc.AddFigure("Fig_Multi", 1, FigureCategory.Diagram, new BoundingBox(58, 390, 484, 210), 0.94, "Fig. 2.1: Dual Panel", "Fig. 2.1", DetectionSource.Hybrid, vocabPrefix: "Fig.", figureNumber: "2.1").IsSuccess);

            string outDir = Path.Combine(tempRoot, "out");
            var extOpts = ExtractionOptions.Create(
                format: "png",
                dpi: 120,
                paddingPx: 4,
                tableFormat: "both",
                emitCoords: true,
                tightLabelMasks: false,
                splitPanels: true,
                preserveVectors: true).Value;

            Assert.False(extOpts.TightLabelMasks); // off by default
            var res = await extractor.ExtractFiguresAsync(doc, doc.Figures, extOpts, outDir);
            Assert.True(res.IsSuccess, res.Error?.Description);

            // Expect Table (image + .md + .coords.json + .svg), Parent Diagram (image + .coords.json + .svg), and 2 sub-panels (a & b)
            var tblArt = res.Value.First(a => a.FigureId == "Fig_Tbl");
            Assert.True(File.Exists(tblArt.OutputImagePath));
            Assert.NotNull(tblArt.OutputMarkdownPath);
            Assert.True(File.Exists(tblArt.OutputMarkdownPath));
            string tblMd = await File.ReadAllTextAsync(tblArt.OutputMarkdownPath!);
            Assert.Contains("| Metric |", tblMd);
            Assert.Contains("| ATP |", tblMd);

            var figArt = res.Value.First(a => a.FigureId == "Fig_Multi");
            Assert.NotNull(figArt.CoordsJsonPath);
            Assert.True(File.Exists(figArt.CoordsJsonPath));
            Assert.NotNull(figArt.VectorSvgPath);
            Assert.True(File.Exists(figArt.VectorSvgPath));
            Assert.Contains("<svg", await File.ReadAllTextAsync(figArt.VectorSvgPath!));

            // Coords file is standalone lightweight JSON array of elements
            using (var cj = JsonDocument.Parse(await File.ReadAllTextAsync(figArt.CoordsJsonPath!)))
            {
                Assert.Equal("1.0", cj.RootElement.GetProperty("schemaVersion").GetString());
                Assert.True(cj.RootElement.GetProperty("elements").GetArrayLength() >= 2);
                var el0 = cj.RootElement.GetProperty("elements")[0];
                Assert.Equal(4, el0.GetProperty("bboxPx").GetArrayLength());
                Assert.Equal(4, el0.GetProperty("bboxNorm").GetArrayLength());
            }

            // Sub-panels (a) and (b) were split out
            Assert.Contains(res.Value, a => a.ParentFigureId == "Fig_Multi" && a.PanelLabel == "a" && File.Exists(a.OutputImagePath));
            Assert.Contains(res.Value, a => a.ParentFigureId == "Fig_Multi" && a.PanelLabel == "b" && File.Exists(a.OutputImagePath));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildRichTestPdfBytes()
    {
        var sb = new StringBuilder();
        // Table 1.1 (PDF y=610..730)
        sb.Append("0.1 0.1 0.1 RG 1 w\n");
        foreach (int y in new[] { 610, 650, 690, 730 })
            sb.Append($"60 {y} m 540 {y} l S\n");
        foreach (int x in new[] { 60, 260, 540 })
            sb.Append($"{x} 610 m {x} 730 l S\n");
        sb.Append("BT /F1 10 Tf 75 705 Td (Metric) Tj ET\n");
        sb.Append("BT /F1 10 Tf 275 705 Td (Value) Tj ET\n");
        sb.Append("BT /F1 10 Tf 75 665 Td (ATP) Tj ET\n");
        sb.Append("BT /F1 10 Tf 275 665 Td (100%) Tj ET\n");

        // Multi-panel diagram (PDF y=200..400 -> top-left y=392..592) with (a) and (b) markers
        sb.Append("0.2 0.4 0.8 RG 2 w 80 260 150 110 re S\n");
        sb.Append("0.8 0.3 0.2 RG 2 w 340 260 150 110 re S\n");
        sb.Append("0 0 0 rg\n");
        sb.Append("BT /F1 10 Tf 82 378 Td ((a)) Tj ET\n");
        sb.Append("BT /F1 10 Tf 342 378 Td ((b)) Tj ET\n");
        sb.Append("BT /F1 10 Tf 110 310 Td (LeftLabel) Tj ET\n");
        sb.Append("BT /F1 10 Tf 370 310 Td (RightLabel) Tj ET\n");

        byte[] pBytes = Encoding.Latin1.GetBytes(sb.ToString());
        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {pBytes.Length} >>\nstream\n"); pdf.Write(pBytes, 0, pBytes.Length); W("\nendstream\nendobj\n");
        Obj(5); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offs) W($"{off:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
