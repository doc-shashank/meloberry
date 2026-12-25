using System.Text;
using Meloberry.Infrastructure.Pdf.Analysis;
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
