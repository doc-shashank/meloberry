using System.Text.Json;
using Meloberry.Application.Drafting;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class MediaRefactorAndFeaturesTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_media_refactor");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task IngestPdfWithCache_PersistsAndReusesVaultMelomgCacheKey_AndRecoversOnCacheEviction()
    {
        var fakePort = new CachingFakePdfPort();
        using var sp = _fx.CreateProvider("appdata_pdf_cache", services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var upload = scope.ServiceProvider.GetRequiredService<UploadSessionAssetHandler>();
        var ingest = scope.ServiceProvider.GetRequiredService<IngestPdfWithCacheHandler>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Cardiology"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Physiology"))).Value;

        var srcPdf = Path.Combine(_fx.SubDir("pdf_in"), "cardiac.pdf");
        await File.WriteAllBytesAsync(srcPdf, "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n"u8.ToArray());

        var up1 = (await upload.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, srcPdf))).Value;
        var up2 = (await upload.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, srcPdf))).Value;
        Assert.True(up2.Deduplicated);

        // 1. First ingest runs melomg and persists MelomgCacheKey on the Vault asset
        var r1 = await ingest.HandleAsync(new IngestPdfWithCacheCommand(up1.VaultFilePath, s1.StorageDirectory));
        Assert.True(r1.IsSuccess, r1.Error?.Description);
        Assert.False(r1.Value.ReusedFromVaultCache);
        Assert.Equal("Doc_Cached_001", r1.Value.Summary.DocumentId);
        Assert.Equal(1, fakePort.IngestCalls);
        Assert.Equal("Doc_Cached_001", await vault.GetMelomgCacheKeyAsync(up1.Sha256));

        // 2. Second ingest for the identical PDF in another session hits Vault cache instantly without re-running ingest
        var r2 = await ingest.HandleAsync(new IngestPdfWithCacheCommand(up2.VaultFilePath, s2.StorageDirectory));
        Assert.True(r2.IsSuccess, r2.Error?.Description);
        Assert.True(r2.Value.ReusedFromVaultCache);
        Assert.Equal("Doc_Cached_001", r2.Value.Summary.DocumentId);
        Assert.Equal(1, fakePort.IngestCalls);
        Assert.Equal(1, fakePort.GetSummaryCalls);

        // 3. If MELOMG cache is cleared (GetDocumentSummary returns NotFound), handler transparently re-ingests
        fakePort.SimulateCacheEvicted = true;
        var r3 = await ingest.HandleAsync(new IngestPdfWithCacheCommand(up2.VaultFilePath, s2.StorageDirectory));
        Assert.True(r3.IsSuccess, r3.Error?.Description);
        Assert.False(r3.Value.ReusedFromVaultCache);
        Assert.Equal(2, fakePort.IngestCalls);
    }

    [Fact]
    public async Task UnpackPdf_UsesSinglePassBundle_WhenAvailable_AndPersistsCacheKey()
    {
        var fakePort = new BundlingFakePdfPort();
        using var sp = _fx.CreateProvider("appdata_bundle_unpack", services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });
        using var scope = sp.CreateScope();

        var unpack = scope.ServiceProvider.GetRequiredService<UnpackPdfHandler>();
        var ws = _fx.SubDir("bundle_ws");
        var pdfPath = Path.Combine(ws, "renal.pdf");
        await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n%%EOF\n"u8.ToArray());

        var res = await unpack.HandleAsync(new UnpackPdfCommand(
            PdfPath: pdfPath,
            WorkspaceDirectory: ws,
            Pattern: "sections",
            SplitPanels: true,
            PreserveVectors: true,
            EmitCoords: true,
            TableFormat: "both"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.True(res.Value.UsedSinglePassBundle);
        Assert.Equal(1, fakePort.BundleCalls);
        Assert.Equal(0, fakePort.IngestCalls);
        Assert.NotNull(fakePort.LastBundleRequest);
        Assert.True(fakePort.LastBundleRequest!.SplitPanels);
        Assert.True(fakePort.LastBundleRequest.PreserveVectors);
        Assert.True(fakePort.LastBundleRequest.EmitCoords);
        Assert.Equal("both", fakePort.LastBundleRequest.TableFormat);

        Assert.Equal(1, res.Value.SectionCount);
        Assert.Equal(1, res.Value.FigureCount);
        var fig = Assert.Single(res.Value.Sections[0].Figures!);
        Assert.Equal("A", fig.PanelLabel);
        Assert.NotNull(fig.VectorSvgPath);
        Assert.NotNull(fig.CoordsPath);
        Assert.True(File.Exists(Path.Combine(ws, res.Value.IndexPath.Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(ws, res.Value.ManifestPath.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public async Task ExtractPdfFigures_ForwardsNewExtractionSwitches_AndTracksCompanionOutputs()
    {
        var fakePort = new BundlingFakePdfPort();
        using var sp = _fx.CreateProvider("appdata_extract_switches", services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });
        using var scope = sp.CreateScope();

        var extract = scope.ServiceProvider.GetRequiredService<ExtractPdfFiguresHandler>();
        var ws = _fx.SubDir("extract_ws");
        var pdfPath = Path.Combine(ws, "neuro.pdf");
        await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n"u8.ToArray());

        var res = await extract.HandleAsync(new ExtractPdfFiguresCommand(
            WorkspaceDirectory: ws,
            PdfPath: pdfPath,
            Selectors: ["all"],
            OutputSubdirectory: "assets/neuro",
            TableFormat: "both",
            EmitCoords: true,
            TightLabelMasks: true,
            MaskPaddingPx: 3,
            SplitPanels: true,
            PreserveVectors: true,
            SuppressSignal: true));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.NotNull(fakePort.LastExtractRequest);
        Assert.Equal("both", fakePort.LastExtractRequest!.TableFormat);
        Assert.True(fakePort.LastExtractRequest.EmitCoords);
        Assert.True(fakePort.LastExtractRequest.TightLabelMasks);
        Assert.Equal(3, fakePort.LastExtractRequest.MaskPaddingPx);
        Assert.True(fakePort.LastExtractRequest.SplitPanels);
        Assert.True(fakePort.LastExtractRequest.PreserveVectors);

        var art = Assert.Single(res.Value.Figures);
        Assert.Equal("table", art.Category);
        Assert.NotNull(art.OutputMarkdownPath);
        Assert.NotNull(art.CoordsJsonPath);
        Assert.NotNull(art.VectorSvgPath);
        Assert.Equal("A", art.PanelLabel);
        Assert.Contains(art.CoordsJsonPath!, res.Value.ChangedRelativePaths);
        Assert.Contains(art.VectorSvgPath!, res.Value.ChangedRelativePaths);
    }

    [Fact]
    public async Task SessionAssetHygiene_DetectsAndPrunesUnusedAssets_WhilePreservingReferencedAndSidecars()
    {
        using var sp = _fx.CreateProvider("appdata_hygiene");
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var draftRepo = scope.ServiceProvider.GetRequiredService<IDraftRepository>();
        var scanHandler = scope.ServiceProvider.GetRequiredService<ScanUnusedSessionAssetsHandler>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Hygiene Session",
            EnsureDefaultComponent: true))).Value;

        var assetsDir = Path.Combine(created.StorageDirectory, "assets");
        var usedImg = Path.Combine(assetsDir, "used_fig.png");
        var usedSidecar = Path.Combine(assetsDir, "used_fig.coords.json");
        var unusedImg = Path.Combine(assetsDir, "stale_fig.png");
        var unusedSidecar = Path.Combine(assetsDir, "stale_fig.meta.json");

        await TestAssets.WritePngAsync(usedImg);
        await File.WriteAllTextAsync(usedSidecar, """{"labels":[]}""");
        await TestAssets.WritePngAsync(unusedImg);
        await File.WriteAllTextAsync(unusedSidecar, """{"boxes":[]}""");

        // Reference only used_fig.png inside the draft
        var draft = (await draftRepo.LoadOrCreateDefaultAsync(created.StorageDirectory)).Value;
        var specRes = draft.AddSpec(
            draft.Components[0].Id,
            "image",
            1,
            null,
            null,
            null,
            new BlueprintContentSource(
                BlueprintContentMode.Data,
                JsonDocument.Parse("""{"imagePath":"assets/used_fig.png"}""").RootElement.Clone()));
        Assert.True(specRes.IsSuccess, specRes.Error?.Description);
        await draftRepo.SaveAsync(created.StorageDirectory, draft);

        var scanRes = await scanHandler.HandleAsync(new ScanUnusedSessionAssetsCommand(SessionId: created.SessionId));
        Assert.True(scanRes.IsSuccess, scanRes.Error?.Description);
        Assert.Equal(4, scanRes.Value.TotalAssetFileCount);
        Assert.Equal(2, scanRes.Value.ReferencedAssetCount); // used_fig.png + its companion used_fig.coords.json
        Assert.Equal(1, scanRes.Value.UnusedAssetCount);

        var unused = Assert.Single(scanRes.Value.UnusedAssets);
        Assert.Equal("assets/stale_fig.png", unused.RelativePath);
        Assert.Contains("assets/stale_fig.meta.json", unused.CompanionPaths);

        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(SessionId: created.SessionId));
        Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
        Assert.Equal(2, pruneRes.Value.RemovedFileCount); // stale_fig.png + stale_fig.meta.json
        Assert.True(File.Exists(usedImg));
        Assert.True(File.Exists(usedSidecar));
        Assert.False(File.Exists(unusedImg));
        Assert.False(File.Exists(unusedSidecar));
    }

    [Fact]
    public async Task NativeImageProcessor_ProbesDimensions_GeneratesCachedThumbnail_AndOptimizesOversizedImage()
    {
        var opts = new MeloberryStorageOptions { AppDataDirectory = _fx.SubDir("appdata_imgproc") };
        var processor = new NativeImageProcessor(opts);

        // Write a 320x200 valid PNG from TestAssets
        var srcPng = Path.Combine(_fx.SubDir("img_src"), "sample.png");
        await TestAssets.WritePngAsync(srcPng);

        var probe = await processor.ProbeDimensionsAsync(srcPng);
        Assert.True(probe.IsSuccess, probe.Error?.Description);
        Assert.Equal(320, probe.Value.Width);
        Assert.Equal(200, probe.Value.Height);

        if (!processor.IsSupported)
            return;

        // Thumbnail at max 120px should downscale to 120x75 and cache on second call
        var t1 = await processor.GetOrCreateThumbnailAsync(srcPng, cacheKey: "sample_thumb_key", maxDimensionPx: 120);
        Assert.True(t1.IsSuccess, t1.Error?.Description);
        Assert.Equal(120, t1.Value.Width);
        Assert.Equal(75, t1.Value.Height);
        Assert.True(File.Exists(t1.Value.ThumbnailFilePath));

        var t2 = await processor.GetOrCreateThumbnailAsync(srcPng, cacheKey: "sample_thumb_key", maxDimensionPx: 120);
        Assert.True(t2.IsSuccess);
        Assert.True(t2.Value.FromCache);
        Assert.Equal(t1.Value.ThumbnailFilePath, t2.Value.ThumbnailFilePath);

        // Optimize with maxDimension=256 (minimum clamp) should resize 320x200 -> 256x160
        var optOutDir = _fx.SubDir("img_opt");
        var optRes = await processor.OptimizeImageAsync(
            srcPng,
            optOutDir,
            new ImageOptimizationOptions(MaxDimensionPx: 256, JpegQuality: 85, ConvertLargePngPhotosToJpeg: false));
        Assert.True(optRes.IsSuccess, optRes.Error?.Description);
        Assert.True(optRes.Value.WasModified);
        Assert.Equal(256, optRes.Value.OptimizedWidth);
        Assert.Equal(160, optRes.Value.OptimizedHeight);
        Assert.True(File.Exists(optRes.Value.OutputFilePath));
    }

    [Fact]
    public async Task MediaLibrary_ComputesDeduplicationSavings_AndPdfDiscoverySurfacesVaultPdfs()
    {
        using var sp = _fx.CreateProvider("appdata_media_lib");
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var upload = scope.ServiceProvider.GetRequiredService<UploadSessionAssetHandler>();
        var libHandler = scope.ServiceProvider.GetRequiredService<GetMediaLibraryHandler>();
        var discovery = scope.ServiceProvider.GetRequiredService<DiscoverWorkspacePdfsHandler>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Anatomy A"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Anatomy B"))).Value;

        var pdfPath = Path.Combine(_fx.SubDir("lib_in"), "atlas.pdf");
        await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n"u8.ToArray().Concat(new byte[4096]).ToArray());

        var up1 = (await upload.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, pdfPath))).Value;
        await upload.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, pdfPath));
        await vault.SetMelomgCacheKeyAsync(up1.Sha256, "Doc_Atlas_77");

        var overview = await libHandler.HandleAsync(new GetMediaLibraryQuery());
        Assert.Equal(1, overview.UniqueAssetCount);
        Assert.Equal(2, overview.TotalReferenceCount);
        Assert.Equal(up1.ByteLength, overview.UniqueBytes);
        Assert.Equal(up1.ByteLength * 2, overview.LogicalReferencedBytes);
        Assert.Equal(up1.ByteLength, overview.SavedBytes);
        Assert.Equal("Doc_Atlas_77", overview.Assets[0].MelomgCacheKey);

        // WorkspacePdfDiscoveryService should surface Vault-linked PDFs for a managed session directory
        var foundPdfs = await discovery.HandleAsync(new DiscoverWorkspacePdfsQuery(s1.StorageDirectory));
        Assert.True(foundPdfs.IsSuccess, foundPdfs.Error?.Description);
        var discovered = Assert.Single(foundPdfs.Value);
        Assert.Equal("vault", discovered.Source);
        Assert.Equal("atlas.pdf", discovered.FileName);
        Assert.Equal("Doc_Atlas_77", discovered.MelomgCacheKey);
    }

    [Fact]
    public void MelomgJsonParser_ParseFigureMasksWithDpi_RespectsConfiguredDpiInsteadOfHardcoded150()
    {
        const string figureJson = """
            {
              "pageWidthPts": 600,
              "pageHeightPts": 800,
              "boundingBoxPts": { "x": 100, "y": 100, "width": 200, "height": 200 },
              "labelMasks": [
                {
                  "index": 0,
                  "labelText": "Aorta",
                  "style": "solid",
                  "boundingBoxPts": { "x": 120, "y": 120, "width": 40, "height": 20 }
                }
              ]
            }
            """;

        using var doc = JsonDocument.Parse(figureJson);
        var at150 = ProcessMelomgAdapter.ParseFigureMasksWithDpi(doc.RootElement, paddingPx: 15, effectiveDpi: 150);
        var at300 = ProcessMelomgAdapter.ParseFigureMasksWithDpi(doc.RootElement, paddingPx: 15, effectiveDpi: 300);

        Assert.Single(at150);
        Assert.Single(at300);
        // At 300 DPI, 15px padding is half as many PDF points as at 150 DPI, so the expanded figure box is smaller
        // and the normalized label width is slightly larger than at 150 DPI.
        Assert.True(at300[0].Width > at150[0].Width, $"Expected 300 DPI width ({at300[0].Width}) > 150 DPI width ({at150[0].Width}).");
    }

    private sealed class CachingFakePdfPort : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;
        public int IngestCalls { get; private set; }
        public int GetSummaryCalls { get; private set; }
        public bool SimulateCacheEvicted { get; set; }

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(true, "cpu", "onnx-cpu", "1.0", Path.GetTempPath(), "yolo", "m.onnx", true, "m.onnx", 1024)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);

        public Task<Result<PdfDocumentSummaryDto>> GetDocumentSummaryAsync(string documentId, string? sourcePdfPath = null, CancellationToken ct = default)
        {
            GetSummaryCalls++;
            if (SimulateCacheEvicted)
                return Task.FromResult(Result<PdfDocumentSummaryDto>.Failure(new Error("Document.NotFound", "Cached document was pruned.", ErrorType.NotFound)));

            return Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                DocumentId: documentId,
                Title: "Cardiac Cycle",
                WorkspaceDirectory: Path.GetTempPath(),
                StoredPdfPath: sourcePdfPath ?? string.Empty,
                PageCount: 12,
                FigureCount: 1,
                ModelName: "doclayout_yolo",
                ConfidenceThreshold: 0.25,
                InferenceEngine: "cached",
                Figures: [new(1, "Fig_1", "1.1", 2, "figure", "Figure 1.1", "Wiggers diagram")])));
        }

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
            string pdfPath,
            string workspaceDirectory,
            double? confidenceOverride = null,
            bool refresh = false,
            Action<PdfProgressDto>? onProgress = null,
            CancellationToken ct = default)
        {
            IngestCalls++;
            return Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                DocumentId: "Doc_Cached_001",
                Title: "Cardiac Cycle",
                WorkspaceDirectory: workspaceDirectory,
                StoredPdfPath: pdfPath,
                PageCount: 12,
                FigureCount: 1,
                ModelName: "doclayout_yolo",
                ConfidenceThreshold: confidenceOverride ?? 0.25,
                InferenceEngine: "onnx-cpu",
                Figures: [new(1, "Fig_1", "1.1", 2, "figure", "Figure 1.1", "Wiggers diagram")])));
        }

        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Success([]));

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([]));
    }

    private sealed class BundlingFakePdfPort : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;
        public int BundleCalls { get; private set; }
        public int IngestCalls { get; private set; }
        public PdfBundleRequest? LastBundleRequest { get; private set; }
        public PdfExtractRequest? LastExtractRequest { get; private set; }

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(true, "cpu", "onnx-cpu", "1.0", Path.GetTempPath(), "yolo", "m.onnx", true, "m.onnx", 1024)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, bool refresh = false, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            IngestCalls++;
            return Task.FromResult(Result<PdfDocumentSummaryDto>.Failure(new Error("Test.Unexpected", "Expected single-pass bundle", ErrorType.Failure)));
        }

        public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            LastExtractRequest = request;
            var outDir = request.OutputDirectory ?? Path.GetTempPath();
            Directory.CreateDirectory(outDir);

            var imgPath = Path.Combine(outDir, "table_1_a.png");
            var mdPath = Path.Combine(outDir, "table_1_a.md");
            var coordsPath = Path.Combine(outDir, "table_1_a.coords.json");
            var svgPath = Path.Combine(outDir, "table_1_a.svg");

            await TestAssets.WritePngAsync(imgPath);
            await File.WriteAllTextAsync(mdPath, "| Col A | Col B |\n|---|---|\n| 1 | 2 |\n", ct);
            await File.WriteAllTextAsync(coordsPath, """{"labels":[{"text":"Nephron","rect":[0.1,0.2,0.2,0.1]}]}""", ct);
            await File.WriteAllTextAsync(svgPath, """<svg xmlns="http://www.w3.org/2000/svg"><rect width="10" height="10"/></svg>""", ct);

            return Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(
            [
                new PdfExtractedFigureDto(
                    FigureId: "Fig_Tbl_1_A",
                    PageNumber: 2,
                    ImagePath: imgPath,
                    PixelWidth: 320,
                    PixelHeight: 200,
                    Caption: "Renal filtration values",
                    Label: "Table 1.1",
                    FigureNumber: "1.1",
                    Masks: [new(0, 0.1, 0.2, 0.2, 0.1, "Nephron", "solid")],
                    Category: "table",
                    OutputMarkdownPath: mdPath,
                    CoordsJsonPath: coordsPath,
                    VectorSvgPath: svgPath,
                    ParentFigureId: "Fig_Tbl_1",
                    PanelLabel: "A")
            ]);
        }

        public async Task<Result<PdfBundleResultDto>> BundleDocumentAsync(PdfBundleRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            BundleCalls++;
            LastBundleRequest = request;
            var outDir = request.OutputDirectory ?? Path.GetTempPath();
            var secDir = Path.Combine(outDir, "01_glomerulus");
            Directory.CreateDirectory(secDir);

            var mdPath = Path.Combine(secDir, "content.md");
            var imgPath = Path.Combine(secDir, "fig_1a.png");
            var coordsPath = Path.Combine(secDir, "fig_1a.coords.json");
            var svgPath = Path.Combine(secDir, "fig_1a.svg");

            await File.WriteAllTextAsync(mdPath, "# Glomerular Filtration\n\nPodocytes form filtration slits.\n", ct);
            await TestAssets.WritePngAsync(imgPath);
            await File.WriteAllTextAsync(coordsPath, """{"labels":[]}""", ct);
            await File.WriteAllTextAsync(svgPath, """<svg xmlns="http://www.w3.org/2000/svg"></svg>""", ct);

            return Result<PdfBundleResultDto>.Success(new PdfBundleResultDto(
                DocumentId: "Doc_Bundle_001",
                SourcePdfPath: request.Target,
                OutputDirectory: outDir,
                SplitMode: request.SplitMode,
                SplitLevel: request.SplitLevel,
                FolderThreshold: request.FolderThreshold,
                AssetLayout: request.AssetLayout,
                TableFormat: request.TableFormat,
                PageCount: 5,
                SectionCount: 1,
                AssetCount: 1,
                ManifestPath: Path.Combine(outDir, "bundle.manifest.json"),
                BulkAssetsDirectory: null,
                Sections:
                [
                    new PdfBundleSectionDto(
                        Index: 1,
                        Level: 1,
                        Title: "Glomerular Filtration",
                        Slug: "01_glomerulus",
                        IsFolder: true,
                        ParentHeadings: [],
                        StartPage: 1,
                        EndPage: 5,
                        ContentPath: mdPath,
                        FolderPath: secDir,
                        BlockCount: 2,
                        Assets:
                        [
                            new PdfBundleAssetDto(
                                FigureId: "Fig_1_A",
                                Category: "diagram",
                                FigureNumber: "1.1",
                                PageNumber: 2,
                                Caption: "Filtration barrier",
                                ImagePath: imgPath,
                                MarkdownPath: null,
                                CoordsPath: coordsPath,
                                VectorSvgPath: svgPath,
                                ParentFigureId: "Fig_1",
                                PanelLabel: "A")
                        ])
                ]));
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([]));
    }
}
