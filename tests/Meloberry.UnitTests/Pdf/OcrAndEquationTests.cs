using System.Text;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Analysis;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class OcrAndEquationTests
{
    [Fact]
    public async Task WindowsOcrAdapter_RecognizesRenderedPdfTextOnWindows()
    {
        var adapter = new WindowsOcrAdapter();
        if (!OperatingSystem.IsWindows() || !adapter.IsAvailable)
            return;

        string tmpDir = Path.Combine(Path.GetTempPath(), $"mby_ocr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            string pdfPath = Path.Combine(tmpDir, "ocr_sample.pdf");
            byte[] content = Encoding.Latin1.GetBytes(
                "BT /F1 28 Tf 60 660 Td (Mitosis Phase) Tj ET\n" +
                "BT /F1 24 Tf 60 610 Td (Cardiology Atlas) Tj ET\n");
            await File.WriteAllBytesAsync(pdfPath, BuildSinglePagePdf(content));

            var renderer = new PdfiumPageRenderer();
            var sessionRes = await renderer.OpenSessionAsync(pdfPath);
            Assert.True(sessionRes.IsSuccess, sessionRes.Error?.Description);
            await using (sessionRes.Value)
            {
                var bmpRes = await sessionRes.Value.RenderPageAsync(1, dpi: 150);
                Assert.True(bmpRes.IsSuccess, bmpRes.Error?.Description);

                var ocrRes = await adapter.RecognizeBitmapAsync(bmpRes.Value);
                Assert.True(ocrRes.IsSuccess, ocrRes.Error?.Description);
                Assert.Equal("windows-ocr", ocrRes.Value.Engine);
                Assert.Contains("Mitosis", ocrRes.Value.FullText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Cardiology", ocrRes.Value.FullText, StringComparison.OrdinalIgnoreCase);
                Assert.NotEmpty(ocrRes.Value.Lines);
                Assert.All(ocrRes.Value.Lines, l => Assert.NotEmpty(l.Words));
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FormulaToLatexConverter_ReconstructsFractionSuperscriptSubscriptAndSymbols()
    {
        // E = mc^2 with superscript '2'
        var einsteinSpans = new List<ParsedTextSpan>
        {
            new(50, 100, 32, 12, "E = mc", Height: 12),
            new(83, 95, 6, 8, "2", Height: 8)
        };
        var einsteinRes = FormulaToLatexConverter.ConvertSpansToLatex(einsteinSpans, [], "pdfium-geometry");
        Assert.Contains("^{2}", einsteinRes.Latex);
        Assert.False(einsteinRes.RecommendImageFallback);

        // H_2O with subscript '2'
        var waterSpans = new List<ParsedTextSpan>
        {
            new(50, 100, 10, 12, "H", Height: 12),
            new(61, 108, 6, 8, "2", Height: 8),
            new(68, 100, 10, 12, "O", Height: 12)
        };
        var waterRes = FormulaToLatexConverter.ConvertSpansToLatex(waterSpans, [], "pdfium-geometry");
        Assert.Contains("_{2}", waterRes.Latex);

        // Fraction: (a + b) / c across horizontal bar
        var fracSpans = new List<ParsedTextSpan>
        {
            new(105, 84, 30, 11, "a + b", Height: 11),
            new(115, 106, 10, 11, "c", Height: 11)
        };
        var bar = new BoundingBox(100, 100, 40, 1.0);
        var fracRes = FormulaToLatexConverter.ConvertSpansToLatex(fracSpans, [bar], "pdfium-geometry");
        Assert.Contains(@"\frac{a + b}{c}", fracRes.Latex);

        // Greek & math Unicode symbols
        var thermoSpans = new List<ParsedTextSpan>
        {
            new(50, 100, 120, 12, "ΔG = ΔH − TΔS ≤ ∞", Height: 12)
        };
        var thermoRes = FormulaToLatexConverter.ConvertSpansToLatex(thermoSpans, [], "pdfium-geometry");
        Assert.Contains(@"\Delta", thermoRes.Latex);
        Assert.Contains(@"\le", thermoRes.Latex);
        Assert.Contains(@"\infty", thermoRes.Latex);

        // Empty region advises image fallback
        var emptyRes = FormulaToLatexConverter.ConvertSpansToLatex([], [], "none");
        Assert.True(emptyRes.RecommendImageFallback);
    }

    private static byte[] BuildSinglePagePdf(byte[] content)
    {
        using var ms = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new long[6];
        offs[1] = ms.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offs[2] = ms.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        offs[3] = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        offs[4] = ms.Position; W("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        offs[5] = ms.Position; W($"5 0 obj\n<< /Length {content.Length} >>\nstream\n"); ms.Write(content); W("\nendstream\nendobj\n");
        long xref = ms.Position;
        W("xref\n0 6\n0000000000 65535 f \n");
        for (int i = 1; i <= 5; i++) W($"{offs[i]:D10} 00000 n \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
