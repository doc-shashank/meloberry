using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.Workspaces;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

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
            (p, _) => Task.FromResult(Meloberry.Domain.Kernel.Result<string?>.Success(p)));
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

        // Verify SlidingWebAppGenerator render models carry SourceCitation
        var blockRender = SlidingWebAppGenerator.BuildArticleBlockRenderModel(reloadedBlock);
        Assert.NotNull(blockRender.SourceCitation);
        Assert.Equal("Cardiology Atlas · p. 14", blockRender.SourceCitation!.Label);
        Assert.Equal("Fig_abc123", blockRender.SourceCitation.FigureId);

        var layouts = new Dictionary<string, LayoutProfile>(StringComparer.OrdinalIgnoreCase);
        var qRender = SlidingWebAppGenerator.BuildQuestionSlide(reloadedQuestion, layouts, null);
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
