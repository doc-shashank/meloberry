using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf.Configuration;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Extraction;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.Workspaces;
using System.Text;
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

public sealed class CitationAndUnpackTests : IDisposable
{
    private readonly string _tempDir;

    public CitationAndUnpackTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Meloberry_CiteTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task SourceCitation_RoundTripsThroughIrLoader_Materializer_Sqlite_And_WebAppRenderModel()
    {
        string rawSessionJson = """
            {
              "schemaVersion": "0.0",
              "title": "Cardiology Review",
              "components": [
                {
                  "id": "comp_art1",
                  "kind": "article",
                  "title": "Heart Valves",
                  "specs": [
                    {
                      "id": "spec_txt1",
                      "topic": "text",
                      "data": {
                        "text": "The mitral valve separates the left atrium from the left ventricle.",
                        "sourceCitation": {
                          "documentId": "Doc_cardio1",
                          "sourceTitle": "Cardiology Atlas",
                          "sourcePath": "C:\\books\\cardio.pdf",
                          "pageNumber": 14,
                          "figureId": "Fig_abc123",
                          "region": [0.1, 0.2, 0.5, 0.4]
                        }
                      }
                    }
                  ]
                },
                {
                  "id": "comp_quiz1",
                  "kind": "quiz",
                  "title": "Valve Quiz",
                  "specs": [
                    {
                      "id": "spec_mcq1",
                      "topic": "mcq",
                      "data": {
                        "text": "Which valve is bicuspid?",
                        "options": [
                          { "text": "Mitral valve", "isCorrect": true },
                          { "text": "Tricuspid valve", "isCorrect": false }
                        ],
                        "sourceCitation": {
                          "documentId": "Doc_cardio1",
                          "sourceTitle": "Cardiology Atlas",
                          "pageNumber": 15
                        }
                      }
                    }
                  ]
                }
              ]
            }
            """;

        var loader = new SessionIrLoader();
        var loadRes = await loader.LoadJsonAsync(rawSessionJson, _tempDir);
        Assert.True(loadRes.IsSuccess, string.Join("; ", loadRes.Issues.Select(i => i.Message)));
        Assert.NotNull(loadRes.Spec);

        var artSpec = loadRes.Spec!.Components![0];
        Assert.NotNull(artSpec.Blocks![0].SourceCitation);
        Assert.Equal(14, artSpec.Blocks[0].SourceCitation!.PageNumber);
        Assert.Equal("Doc_cardio1", artSpec.Blocks[0].SourceCitation!.DocumentId);
        Assert.Equal("Fig_abc123", artSpec.Blocks[0].SourceCitation!.FigureId);

        var quizSpec = loadRes.Spec.Components[1];
        Assert.NotNull(quizSpec.Questions![0].SourceCitation);
        Assert.Equal(15, quizSpec.Questions[0].SourceCitation!.PageNumber);

        // Materialize into domain session
        var session = StudySession.Create("sess_cite1", _tempDir).Value;
        session.SetName("Cardiology Review");
        var artComp = session.AddComponent("comp_art1", ComponentKind.Article, null).Value;
        artComp.SetTitle("Heart Valves");
        var fsReader = new FileSystemSidecarFileReader();
        var blockMat = await SpecMaterializer.MaterializeArticleBlockAsync(
            artComp, "blk_1", artSpec.Blocks[0], _tempDir, _tempDir, fsReader,
            (p, _) => Task.FromResult(Meloberry.Domain.Kernel.Result<string?>.Success(p)));
        Assert.True(blockMat.IsSuccess);
        Assert.NotNull(blockMat.Value.SourceCitation);
        Assert.Equal(14, blockMat.Value.SourceCitation!.PageNumber);

        var quizComp = session.AddComponent("comp_quiz1", ComponentKind.Quiz, QuizType.Mcq).Value;
        quizComp.SetTitle("Valve Quiz");
        var qMat = await SpecMaterializer.MaterializeQuestionAsync(
            "q_1", quizComp.Quiz!.Id, 1, quizSpec.Questions[0], _tempDir, _tempDir, fsReader,
            (p, _) => Task.FromResult(Meloberry.Domain.Kernel.Result<string?>.Success(p)),
            Meloberry.Domain.Layouts.LayoutBoundsCatalog.EntityOverrideValidator);
        Assert.True(qMat.IsSuccess);
        Assert.NotNull(qMat.Value.SourceCitation);
        Assert.Equal(15, qMat.Value.SourceCitation!.PageNumber);
        quizComp.Quiz.InsertQuestion(qMat.Value);

        // Verify CloneWithNewId preserves SourceCitation
        var clonedBlock = blockMat.Value.CloneWithNewId("blk_clone", artComp.Id);
        Assert.Equal(14, clonedBlock.SourceCitation?.PageNumber);
        var clonedQ = qMat.Value.CloneWithNewId("q_clone", quizComp.Quiz.Id);
        Assert.Equal(15, clonedQ.SourceCitation?.PageNumber);

        // Persist to SQLite and rehydrate
        var store = new WorkspaceSessionDbStore();
        await store.SaveSessionAsync(session);
        var reloaded = await store.LoadSessionAsync(Path.Combine(_tempDir, "sess_cite1.db"), _tempDir);
        Assert.NotNull(reloaded);

        var reloadedBlock = reloaded!.Components[0].ArticleBlocks[0];
        Assert.NotNull(reloadedBlock.SourceCitation);
        Assert.Equal(14, reloadedBlock.SourceCitation!.PageNumber);
        Assert.Equal("Cardiology Atlas", reloadedBlock.SourceCitation.SourceTitle);
        Assert.Equal(4, reloadedBlock.SourceCitation.Region?.Length);

        var reloadedQuestion = reloaded.Components[1].Quiz!.Questions[0];
        Assert.NotNull(reloadedQuestion.SourceCitation);
        Assert.Equal(15, reloadedQuestion.SourceCitation!.PageNumber);
        Assert.Equal("Cardiology Atlas · p. 15", reloadedQuestion.SourceCitation.ToDisplayLabel());

        // Verify WebPayloadBuilder render models carry SourceCitation
        var blockRender = Meloberry.Infrastructure.WebApp.Pipeline.WebPayloadBuilder.BuildArticleBlockRenderModel(reloadedBlock);
        Assert.NotNull(blockRender.SourceCitation);
        Assert.Equal("Cardiology Atlas · p. 14", blockRender.SourceCitation!.Label);
        Assert.Equal("Fig_abc123", blockRender.SourceCitation.FigureId);

        var layouts = new Dictionary<string, LayoutProfile>(StringComparer.OrdinalIgnoreCase);
        var qRender = Meloberry.Infrastructure.WebApp.Pipeline.WebPayloadBuilder.BuildQuestionSlide(reloadedQuestion, layouts, null);
        Assert.NotNull(qRender.SourceCitation);
        Assert.Equal(15, qRender.SourceCitation!.PageNumber);
        Assert.Equal("Cardiology Atlas · p. 15", qRender.SourceCitation.Label);
    }

    [Fact]
    public async Task ResolvePdfCitationTarget_ResolvesByDocumentId_AndComputesNormalizedRegionFromFigure()
    {
        var repo = new InMemoryPdfRepo(_tempDir);

        var page3 = new PdfPageInfo(3, 600, 800, 0);
        var pdfPath = Path.Combine(_tempDir, "atlas.pdf");
        var docRes = PdfDocument.Create(
            id: "Doc_res1",
            title: "Neuroanatomy Atlas",
            sourcePdfPath: pdfPath,
            storedPdfPath: pdfPath,
            sha256Hash: "hash_res1",
            workingDirectory: _tempDir,
            modelName: "doclayout-yolo",
            confidenceThreshold: 0.25,
            ingestedAtUtc: DateTimeOffset.UtcNow,
            pages: [new PdfPageInfo(1, 600, 800, 0), new PdfPageInfo(2, 600, 800, 0), page3]);
        Assert.True(docRes.IsSuccess, docRes.Error?.Description);
        var doc = docRes.Value;
        var figRes = doc.AddFigure(
            figureId: "Fig_n1",
            pageNumber: 3,
            category: FigureCategory.Figure,
            boundingBox: new BoundingBox(60, 160, 300, 400),
            confidence: 0.95,
            caption: "Brainstem nuclei",
            label: "Figure 3.1",
            source: DetectionSource.OnnxModel);
        Assert.True(figRes.IsSuccess, figRes.Error?.Description);
        await repo.CreateDocumentAsync(doc);

        var handler = new ResolvePdfCitationTargetHandler(repo);
        var res = await handler.HandleAsync(new ResolvePdfCitationQuery(
            PageNumber: 3,
            DocumentId: "Doc_res1",
            FigureId: "Fig_n1"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.True(res.Value.ExistsInIndex);
        Assert.Equal("Doc_res1", res.Value.DocumentId);
        Assert.Equal("Neuroanatomy Atlas", res.Value.SourceTitle);
        Assert.Equal(3, res.Value.PageNumber);
        Assert.NotNull(res.Value.Region);
        Assert.Equal(0.1, res.Value.Region![0], 3);
        Assert.Equal(0.2, res.Value.Region[1], 3);
        Assert.Equal(0.5, res.Value.Region[2], 3);
        Assert.Equal(0.5, res.Value.Region[3], 3);

        var missing = await handler.HandleAsync(new ResolvePdfCitationQuery(PageNumber: 1, DocumentId: "Doc_missing"));
        Assert.False(missing.IsSuccess);
        Assert.Equal("Pdf.CitationNotFound", missing.Error?.Code);
    }

    private sealed class InMemoryPdfRepo(string storageDir) : IDocumentWorkspaceRepository
    {
        private readonly Dictionary<string, PdfDocument> _docs = new(StringComparer.Ordinal);

        public Task CreateDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default)
        {
            _docs[document.Id] = document;
            return Task.CompletedTask;
        }

        public Task SaveDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default)
        {
            _docs[document.Id] = document;
            return Task.CompletedTask;
        }

        public Task<DocumentLookupContext?> FindDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_docs.TryGetValue(documentId, out var d)
                ? new DocumentLookupContext(d, storageDir, Path.Combine(storageDir, $"{d.Id}.db"))
                : null);

        public Task<DocumentLookupContext?> FindDocumentInDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<DocumentLookupContext?>(null);

        public Task<DocumentLookupContext?> FindDocumentBySourcePdfAsync(
            string canonicalPath, string? sha256Hash, long? fileSizeBytes, DateTimeOffset? lastWriteTimeUtc, CancellationToken cancellationToken = default)
        {
            var d = _docs.Values.FirstOrDefault(x => string.Equals(x.SourcePdfPath, canonicalPath, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(d is not null ? new DocumentLookupContext(d, storageDir, Path.Combine(storageDir, $"{d.Id}.db")) : null);
        }

        public Task<FigureOwnerContext?> FindFigureOwnerAsync(string figureId, CancellationToken cancellationToken = default) =>
            Task.FromResult<FigureOwnerContext?>(null);

        public Task<IReadOnlyList<DocumentListItem>> ListDocumentsAsync(string? directoryFilter = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentListItem>>([]);

        public Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DiscardWorkspaceDatabaseAsync(string documentId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

public sealed class PdfExtractionParityTests
{
    [Fact]
    public void CaptionAnchorMatcher_MergeSameBaselineSpans_PreservesFontSizeAndMultiLineContinuation()
    {
        // Regression test: previously MergeSameBaselineSpans swapped FontSize and Height,
        // causing FontSize to inflate to EffectiveHeight and rejecting multi-line caption continuations.
        var spans = new List<ParsedTextSpan>
        {
            new(40, 500, 38, 10.0, "Fig. 2.1", Height: 12.5, IsBold: true),
            new(82, 500, 140, 10.0, "Structure of the nephron", Height: 12.5),
            new(40, 514, 180, 10.0, "showing glomerulus and tubules.", Height: 12.5)
        };

        var anchors = CaptionAnchorMatcher.ExtractPageCaptionAnchors(spans, 612, 792);
        var anchor = Assert.Single(anchors);
        Assert.Contains("Fig. 2.1", anchor.Text);
        Assert.Contains("Structure of the nephron", anchor.Text);
        Assert.Contains("showing glomerulus and tubules.", anchor.Text);
    }

    [Fact]
    public void PdfContentStreamParser_UsesFontWidthsAndTjKerning_AndCapturesRotatedQuad()
    {
        // Font /F1 with explicit /Widths: 'I' (73)=200, 'W' (87)=1000
        byte[] content = Encoding.Latin1.GetBytes(
            "BT\n" +
            "/F1 10 Tf\n" +
            "1 0 0 1 50 700 Tm (III) Tj\n" +
            "1 0 0 1 50 670 Tm (WWW) Tj\n" +
            "0.7071 0.7071 -0.7071 0.7071 200 500 Tm (Angled) Tj\n" +
            "ET\n");

        var pdfBytes = BuildSimplePdf(
            content,
            fontDict: "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /FirstChar 65 /LastChar 90 /Widths [600 600 600 600 600 600 600 600 200 600 600 600 800 600 600 600 600 600 600 600 600 600 1000 600 600 600] >>");

        var sceneRes = PdfiumDocumentReader.ParseSinglePageScene(pdfBytes, 1, "widths.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);

        var spans = sceneRes.Value.TextSpans;
        var iii = Assert.Single(spans, s => s.Text == "III");
        var www = Assert.Single(spans, s => s.Text == "WWW");
        var angled = Assert.Single(spans, s => s.Text == "Angled");

        Assert.True(www.Width > iii.Width * 2.0, $"Expected WWW ({www.Width:F2}) much wider than III ({iii.Width:F2}).");
        Assert.True(iii.IsBold);
        Assert.NotNull(angled.Quad);
        Assert.False(angled.Quad!.IsAxisAligned());
    }

    [Theory]
    [InlineData(ObfuscationStyle.Solid)]
    [InlineData(ObfuscationStyle.Whiteout)]
    [InlineData(ObfuscationStyle.Blur)]
    [InlineData(ObfuscationStyle.Pixelate)]
    public void ImageObfuscator_ApplyPolygonMask_ModifiesInteriorOnly_LeavingExteriorPixelsUntouched(ObfuscationStyle style)
    {
        const int w = 100, h = 100;
        var rgb = new byte[w * h * 3];
        // Checkerboard background + distinctive red marker inside triangle
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                rgb[i] = (byte)((x * 3 + y) % 200 + 20);
                rgb[i + 1] = (byte)((x + y * 5) % 200 + 20);
                rgb[i + 2] = 180;
            }
        }
        var original = (byte[])rgb.Clone();

        // Triangle with vertices (50, 15), (85, 85), (15, 85)
        var triangle = new List<(double X, double Y)> { (50, 15), (85, 85), (15, 85) };
        ImageObfuscator.ApplyPolygonMask(rgb, w, h, triangle, style, "#112233");

        // Corners (5,5), (95,5), (5,95), (95,95) are strictly outside the triangle and must be untouched
        foreach (var (px, py) in new[] { (5, 5), (95, 5), (20, 20), (80, 20) })
        {
            int idx = (py * w + px) * 3;
            Assert.Equal(original[idx], rgb[idx]);
            Assert.Equal(original[idx + 1], rgb[idx + 1]);
            Assert.Equal(original[idx + 2], rgb[idx + 2]);
        }

        // Centroid (50, 60) is strictly inside the triangle and must be modified
        int centerIdx = (60 * w + 50) * 3;
        bool changed = rgb[centerIdx] != original[centerIdx] ||
                       rgb[centerIdx + 1] != original[centerIdx + 1] ||
                       rgb[centerIdx + 2] != original[centerIdx + 2];
        Assert.True(changed, $"Interior pixel at (50,60) should be modified for style {style}.");
    }

    [Fact]
    public void PixelContourExtractor_TrimsLooseWhitespaceAndTracesOuterContourPolygon()
    {
        const int w = 120, h = 100;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)250); // near-white background

        // Draw a solid dark shape inside x=[30..89], y=[25..74] (60x50)
        for (int y = 25; y < 75; y++)
        {
            for (int x = 30; x < 90; x++)
            {
                int i = (y * w + x) * 3;
                rgb[i] = 20; rgb[i + 1] = 40; rgb[i + 2] = 120;
            }
        }

        var (tx, ty, tw, th) = PixelContourExtractor.ComputeTightPixelBounds(rgb, w, h);
        Assert.Equal(30, tx);
        Assert.Equal(25, ty);
        Assert.Equal(60, tw);
        Assert.Equal(50, th);

        var bg = PixelContourExtractor.EstimateBorderBackground(rgb, w, h);
        var mask = PixelContourExtractor.ExtractForegroundMask(rgb, w, h, bg);
        var contour = PixelContourExtractor.TraceOuterContour(mask, w, h);
        Assert.True(contour.Count >= 4, $"Expected contour polygon with >= 4 vertices, got {contour.Count}.");
        Assert.True(contour.Min(p => p.X) <= 31 && contour.Max(p => p.X) >= 88);
        Assert.True(contour.Min(p => p.Y) <= 26 && contour.Max(p => p.Y) >= 73);
    }

    [Fact]
    public async Task PdfTextStructureExtractor_ExtractsHeadingsParagraphsDeHyphenatesAndExcludesHeadersAndFigureLabels()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-text-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            byte[] content = Encoding.Latin1.GetBytes(
                "BT\n" +
                "/F1 9 Tf 1 0 0 1 290 770 Tm (12) Tj\n" +                          // Bare page number header (Y=22) -> excluded
                "/F2 18 Tf 1 0 0 1 60 710 Tm (Chapter 1: Renal Physiology) Tj\n" +    // H1 heading
                "/F1 10 Tf 1 0 0 1 60 675 Tm (The glomerulus filters plas-) Tj\n" +  // Paragraph line 1 (hyphenated)
                "/F1 10 Tf 1 0 0 1 60 662 Tm (ma into Bowman\\047s capsule.) Tj\n" + // Paragraph line 2
                "/F1 10 Tf 1 0 0 1 150 400 Tm (Glomerulus) Tj\n" +                   // Inside figure box -> excluded
                "ET\n");

            var pdfPath = Path.Combine(tempRoot, "renal.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSimplePdf(
                content,
                fontDict: "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                secondFontDict: "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"));

            var opts = new MeloberryStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var onnx = new OnnxProtobufEngine();
            var renderer = new PdfiumPageRenderer();
            var engine = new HybridOnnxPdfIngestionEngine(onnx, renderer);
            var extractor = new PdfTextStructureExtractor(engine);

            var page = PdfPageInfo.Create(1, 612, 792).Value;
            var fig = DocumentFigure.Create("Fig_1", "Doc_1", 1, FigureCategory.Diagram, new BoundingBox(100, 350, 200, 120), page, 0.9, null, "Fig. 1", DetectionSource.Manual).Value;

            var textOpts = DocumentTextExtractionOptions.Create(format: "markdown", includeCaptions: false, excludeHeadersFooters: true, deHyphenate: true).Value;
            var res = await extractor.ExtractTextAsync(pdfPath, "Doc_1", [fig], textOpts);
            Assert.True(res.IsSuccess, res.Error?.Description);

            var doc = res.Value;
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Heading && b.Text.Contains("Renal Physiology"));
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Paragraph && b.Text.Contains("filters plasma into"));
            Assert.DoesNotContain(doc.Blocks, b => b.Text.Trim() == "12");
            Assert.DoesNotContain(doc.Blocks, b => b.Text.Trim() == "Glomerulus");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SqlitePdfDefaultsAndModelRepositories_PersistInSharedAppSettingsDb()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var appSettings = new SqliteAppSettingsStore(
                new MeloberryStorageOptions { AppDataDirectory = tempRoot },
                [new PdfAppSettingsSchemaContributor()]);
            var onnx = new OnnxProtobufEngine();
            var defaultsRepo = new SqlitePdfDefaultsRepository(appSettings);
            var repo = new SqliteModelSettingsRepository(appSettings, onnx);

            var def = await defaultsRepo.GetDefaultsAsync();
            Assert.Equal("png", def.Format);
            Assert.Equal(150, def.Dpi);

            var patchRes = def.ApplyPatch(format: "jpg", dpi: 240, tightBounds: true, extractContour: true, maskMode: "metadata-only");
            Assert.True(patchRes.IsSuccess);
            await defaultsRepo.SaveDefaultsAsync(def);

            var reloaded = await defaultsRepo.GetDefaultsAsync();
            Assert.Equal("jpg", reloaded.Format);
            Assert.Equal(240, reloaded.Dpi);
            Assert.True(reloaded.TightBounds);
            Assert.True(reloaded.ExtractContour);
            Assert.Equal(Meloberry.Domain.Pdf.Extraction.MaskOutputMode.MetadataOnly, reloaded.MaskMode);

            var active = await repo.GetActiveModelProfileAsync();
            Assert.True(active.IsBuiltIn);
            Assert.True(active.SetThresholds(0.42, 0.50).IsSuccess);
            await repo.SaveModelProfileAsync(active);
            var reloadedModel = await repo.GetActiveModelProfileAsync();
            Assert.Equal(0.42, reloadedModel.ConfidenceThreshold);
            Assert.Equal(0.50, reloadedModel.IouThreshold);
            Assert.True(File.Exists(Path.Combine(tempRoot, "app_settings.db")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildSimplePdf(byte[] content, string fontDict, string? secondFontDict = null)
    {
        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }

        string fontRes = secondFontDict is null ? "/Font << /F1 5 0 R >>" : "/Font << /F1 5 0 R /F2 6 0 R >>";
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W($"<< /Type /Page /Parent 2 0 R /Resources << {fontRes} >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {content.Length} >>\nstream\n"); pdf.Write(content); W("\nendstream\nendobj\n");
        Obj(5); W($"{fontDict}\nendobj\n");
        if (secondFontDict is not null)
        {
            Obj(6); W($"{secondFontDict}\nendobj\n");
        }

        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
