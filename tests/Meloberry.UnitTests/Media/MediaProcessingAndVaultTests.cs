using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Pdf.Extraction;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace Meloberry.UnitTests.Media;

public sealed class MediaRefactorAndFeaturesTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_media_refactor");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task IngestPdfWithCache_PersistsAndReusesVaultPdfCacheKey_AndRecoversOnCacheEviction()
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

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Cardiology", Subject: "Cardiology", Topic: "Hemodynamics"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Physiology", Subject: "Physiology", Topic: "Circulation"))).Value;

        var srcPdf = Path.Combine(_fx.SubDir("pdf_in"), "cardiac.pdf");
        await File.WriteAllBytesAsync(srcPdf, "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n"u8.ToArray());

        var up1 = (await upload.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, srcPdf))).Value;
        var up2 = (await upload.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, srcPdf))).Value;
        Assert.True(up2.Deduplicated);

        // 1. First ingest runs native PDF engine and persists PdfCacheKey on the Vault asset
        var r1 = await ingest.HandleAsync(new IngestPdfWithCacheCommand(up1.VaultFilePath, s1.StorageDirectory));
        Assert.True(r1.IsSuccess, r1.Error?.Description);
        Assert.False(r1.Value.ReusedFromVaultCache);
        Assert.Equal("Doc_Cached_001", r1.Value.Summary.DocumentId);
        Assert.Equal(1, fakePort.IngestCalls);
        Assert.Equal("Doc_Cached_001", await vault.GetPdfCacheKeyAsync(up1.Sha256));

        // 2. Second ingest for the identical PDF in another session hits Vault cache instantly without re-running ingest
        var r2 = await ingest.HandleAsync(new IngestPdfWithCacheCommand(up2.VaultFilePath, s2.StorageDirectory));
        Assert.True(r2.IsSuccess, r2.Error?.Description);
        Assert.True(r2.Value.ReusedFromVaultCache);
        Assert.Equal("Doc_Cached_001", r2.Value.Summary.DocumentId);
        Assert.Equal(1, fakePort.IngestCalls);
        Assert.Equal(1, fakePort.GetSummaryCalls);

        // 3. If PDF cache is cleared (GetDocumentSummary returns NotFound), handler transparently re-ingests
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
            PreserveVectors: true));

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
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var scanHandler = scope.ServiceProvider.GetRequiredService<ScanUnusedSessionAssetsHandler>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Hygiene Session",
            EnsureDefaultComponent: true,
            Subject: "Media",
            Topic: "Hygiene"))).Value;

        var assetsDir = Path.Combine(created.StorageDirectory, "assets");
        var usedImg = Path.Combine(assetsDir, "used_fig.png");
        var usedSidecar = Path.Combine(assetsDir, "used_fig.coords.json");
        var unusedImg = Path.Combine(assetsDir, "stale_fig.png");
        var unusedSidecar = Path.Combine(assetsDir, "stale_fig.meta.json");

        await TestAssets.WritePngAsync(usedImg);
        await File.WriteAllTextAsync(usedSidecar, """{"labels":[]}""");
        await TestAssets.WritePngAsync(unusedImg);
        await File.WriteAllTextAsync(unusedSidecar, """{"boxes":[]}""");

        // Reference only used_fig.png inside the unified session store
        var specRes = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(
                created.Session.Components![0].Id,
                "image",
                1,
                ContentMode: SpecContentMode.Data,
                Data: JsonDocument.Parse("""{"imagePath":"assets/used_fig.png"}""").RootElement.Clone()),
            created.SessionId));
        Assert.True(specRes.IsSuccess, specRes.Error?.Description);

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

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Anatomy A", Subject: "Anatomy", Topic: "Thorax"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Anatomy B", Subject: "Anatomy", Topic: "Abdomen"))).Value;

        var pdfPath = Path.Combine(_fx.SubDir("lib_in"), "atlas.pdf");
        await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n"u8.ToArray().Concat(new byte[4096]).ToArray());

        var up1 = (await upload.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, pdfPath))).Value;
        await upload.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, pdfPath));
        await vault.SetPdfCacheKeyAsync(up1.Sha256, "Doc_Atlas_77");

        var overview = await libHandler.HandleAsync(new GetMediaLibraryQuery());
        Assert.Equal(1, overview.UniqueAssetCount);
        Assert.Equal(2, overview.TotalReferenceCount);
        Assert.Equal(up1.ByteLength, overview.UniqueBytes);
        Assert.Equal(up1.ByteLength * 2, overview.LogicalReferencedBytes);
        Assert.Equal(up1.ByteLength, overview.SavedBytes);
        Assert.Equal("Doc_Atlas_77", overview.Assets[0].PdfCacheKey);

        // WorkspacePdfDiscoveryService should surface Vault-linked PDFs for a managed session directory
        var foundPdfs = await discovery.HandleAsync(new DiscoverWorkspacePdfsQuery(s1.StorageDirectory));
        Assert.True(foundPdfs.IsSuccess, foundPdfs.Error?.Description);
        var discovered = Assert.Single(foundPdfs.Value);
        Assert.Equal("vault", discovered.Source);
        Assert.Equal("atlas.pdf", discovered.FileName);
        Assert.Equal("Doc_Atlas_77", discovered.PdfCacheKey);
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

public sealed class SkiaSharpAndMiniSearchTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_skia_minisearch");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void RgbImageEncoder_EncodesPngJpegAndWebp_WithValidMagicBytesAndDimensions()
    {
        const int w = 64, h = 48;
        var rgb = BuildGradientRgb(w, h);

        // PNG with DPI pHYs chunk
        var pngBytes = RgbImageEncoder.EncodeRgb(rgb, w, h, "png", dpi: 220, quality: 90);
        Assert.True(pngBytes.Length > 32);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], pngBytes[..8]);
        var pngPath = Path.Combine(_fx.SubDir("enc"), "out.png");
        File.WriteAllBytes(pngPath, pngBytes);
        Assert.True(MediaFileProbe.TryProbeRasterDimensions(pngPath, out int pw, out int ph));
        Assert.Equal(w, pw);
        Assert.Equal(h, ph);
        Assert.True(ContainsChunk(pngBytes, "pHYs"u8), "PNG output must preserve pHYs DPI metadata chunk.");

        // JPEG
        var jpgBytes = RgbImageEncoder.EncodeRgb(rgb, w, h, "jpg", dpi: 150, quality: 85);
        Assert.True(jpgBytes.Length > 32);
        Assert.Equal(0xFF, jpgBytes[0]);
        Assert.Equal(0xD8, jpgBytes[1]);
        var jpgPath = Path.Combine(_fx.SubDir("enc"), "out.jpg");
        File.WriteAllBytes(jpgPath, jpgBytes);
        Assert.True(MediaFileProbe.TryProbeRasterDimensions(jpgPath, out int jw, out int jh));
        Assert.Equal(w, jw);
        Assert.Equal(h, jh);

        // WebP (RIFF....WEBP)
        var webpBytes = RgbImageEncoder.EncodeRgb(rgb, w, h, "webp", dpi: 150, quality: 85);
        Assert.True(webpBytes.Length > 20);
        Assert.Equal("RIFF"u8.ToArray(), webpBytes[..4]);
        Assert.Equal("WEBP"u8.ToArray(), webpBytes[8..12]);
        var webpPath = Path.Combine(_fx.SubDir("enc"), "out.webp");
        File.WriteAllBytes(webpPath, webpBytes);
        Assert.True(MediaFileProbe.TryProbeRasterDimensions(webpPath, out int ww, out int wh));
        Assert.Equal(w, ww);
        Assert.Equal(h, wh);
    }

    [Fact]
    public async Task NativeImageProcessor_GeneratesCachedThumbnailAndOptimizes_WebpSourceImages()
    {
        var opts = new MeloberryStorageOptions { AppDataDirectory = _fx.SubDir("appdata_webp") };
        var processor = new NativeImageProcessor(opts);
        Assert.True(processor.IsSupported);

        var webpPath = Path.Combine(_fx.SubDir("webp_src"), "diagram.webp");
        var rgb = BuildGradientRgb(320, 200);
        var webpBytes = RgbImageEncoder.EncodeRgb(rgb, 320, 200, "webp", dpi: 150, quality: 85);
        Assert.Equal("WEBP"u8.ToArray(), webpBytes[8..12]);
        await File.WriteAllBytesAsync(webpPath, webpBytes);

        var probe = await processor.ProbeDimensionsAsync(webpPath);
        Assert.True(probe.IsSuccess, probe.Error?.Description);
        Assert.Equal(320, probe.Value.Width);
        Assert.Equal(200, probe.Value.Height);

        var thumb = await processor.GetOrCreateThumbnailAsync(webpPath, cacheKey: "webp_thumb_test", maxDimensionPx: 120);
        Assert.True(thumb.IsSuccess, thumb.Error?.Description);
        Assert.Equal(120, thumb.Value.Width);
        Assert.Equal(75, thumb.Value.Height);
        Assert.NotEqual(Path.GetFullPath(webpPath), Path.GetFullPath(thumb.Value.ThumbnailFilePath));
        Assert.True(File.Exists(thumb.Value.ThumbnailFilePath));

        var optDir = _fx.SubDir("webp_opt");
        var opt = await processor.OptimizeImageAsync(
            webpPath,
            optDir,
            new ImageOptimizationOptions(MaxDimensionPx: 256, JpegQuality: 85, ConvertLargePngPhotosToJpeg: false));
        Assert.True(opt.IsSuccess, opt.Error?.Description);
        Assert.True(opt.Value.WasModified);
        Assert.Equal(256, opt.Value.OptimizedWidth);
        Assert.Equal(160, opt.Value.OptimizedHeight);
        Assert.True(File.Exists(opt.Value.OutputFilePath));
    }

    [Fact]
    public void OverlayDrawer_DrawPageOverlay_DrawsFigureCaptionAndMaskAnnotations()
    {
        const int w = 240, h = 240;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)255);
        var original = (byte[])rgb.Clone();

        var page = PdfPageInfo.Create(1, 240, 240).Value;
        var fig = DocumentFigure.Create(
            "fig_1",
            "doc_1",
            1,
            FigureCategory.Diagram,
            new BoundingBox(40, 40, 140, 120),
            page,
            0.95,
            caption: null,
            label: "Figure 1",
            source: DetectionSource.Manual,
            captionBoundingBox: new BoundingBox(40, 165, 140, 25)).Value;
        Assert.True(fig.AddLabelMask(new BoundingBox(60, 60, 40, 20), page, style: ObfuscationStyle.Solid).IsSuccess);
        Assert.True(fig.AddLabelMask(
            PolygonRegion.Create([new PdfPoint(135, 90), new PdfPoint(160, 130), new PdfPoint(110, 130)]).Value,
            page,
            style: ObfuscationStyle.Blur).IsSuccess);

        OverlayDrawer.DrawPageOverlay(rgb, w, h, page, [fig]);

        // Corners untouched
        Assert.Equal(original[0], rgb[0]);
        Assert.Equal(original[1], rgb[1]);
        Assert.Equal(original[2], rgb[2]);

        // Figure outline / badge area must be modified
        bool anyChanged = false;
        for (int i = 0; i < rgb.Length; i++)
        {
            if (rgb[i] != original[i]) { anyChanged = true; break; }
        }
        Assert.True(anyChanged, "OverlayDrawer should paint figure, caption, and mask annotations.");
    }

    [Fact]
    public async Task WebAppGenerator_BundlesMinisearchInMultiFileAndSingleFileOutputs()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();

        var appliedRes = await apply.HandleAsync(new ApplySpecCommand(
            null,
            """{"schemaVersion":"0.0","title":"Pharmacology","components":[{"id":"art_1","kind":"article","title":"Cholinergic Drugs","specs":[{"id":"b1","topic":"callout","data":{"tone":"pearl","title":"Synaptic Transmission","text":"Acetylcholinesterase inhibitors increase acetylcholine at the synaptic cleft."}}]}]}""",
            _fx.WorkDir));
        Assert.True(appliedRes.IsSuccess, appliedRes.Error?.Description);
        var applied = appliedRes.Value;

        // 1. Multi-file WebApp output
        var multiOut = Path.Combine(_fx.TempRoot, "web_minisearch_multi");
        var multiRes = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, multiOut, StaticVerifyOnly: true));
        Assert.True(multiRes.IsSuccess, multiRes.Error?.Description);
        var miniJsPath = Path.Combine(multiOut, "minisearch", "minisearch.min.js");
        Assert.True(File.Exists(miniJsPath), "Multi-file WebApp must emit minisearch/minisearch.min.js.");
        var multiHtml = await File.ReadAllTextAsync(Path.Combine(multiOut, "index.html"));
        Assert.Contains("src=\"minisearch/minisearch.min.js\"", multiHtml, StringComparison.Ordinal);
        Assert.Contains("src=\"components/features/search.js\"", multiHtml, StringComparison.Ordinal);
        var searchFeatureJs = await File.ReadAllTextAsync(Path.Combine(multiOut, "components", "features", "search.js"));
        Assert.Contains("MiniSearch", searchFeatureJs, StringComparison.Ordinal);

        // 2. Single-file HTML output
        var singleOut = Path.Combine(_fx.TempRoot, "web_minisearch_single.html");
        var singleRes = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, singleOut, SingleFile: true, StaticVerifyOnly: true));
        Assert.True(singleRes.IsSuccess, singleRes.Error?.Description);
        var singleHtml = await File.ReadAllTextAsync(singleOut);
        Assert.Contains("MiniSearch", singleHtml, StringComparison.Ordinal);
        Assert.Contains("new MiniSearch", singleHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenSourceNotice_ExistsAtRepoRoot_InInstaller_AndInGuiSettings()
    {
        var repoRoot = FindRepoRoot();
        var noticePath = Path.Combine(repoRoot, "NOTICE.txt");
        Assert.True(File.Exists(noticePath), "Repository root must contain NOTICE.txt.");

        var noticeText = File.ReadAllText(noticePath);
        Assert.Contains("SkiaSharp", noticeText, StringComparison.Ordinal);
        Assert.Contains("MiniSearch", noticeText, StringComparison.Ordinal);
        Assert.Contains("KaTeX", noticeText, StringComparison.Ordinal);
        Assert.Contains("Markdig", noticeText, StringComparison.Ordinal);
        Assert.Contains("PDFiumCore", noticeText, StringComparison.Ordinal);
        Assert.Contains("Microsoft.ML.OnnxRuntime.Managed", noticeText, StringComparison.Ordinal);
        Assert.Contains("Microsoft.Web.WebView2", noticeText, StringComparison.Ordinal);
        Assert.Contains("MIT License", noticeText, StringComparison.OrdinalIgnoreCase);

        var issText = File.ReadAllText(Path.Combine(repoRoot, "installer", "meloberry.iss"));
        Assert.Contains("NOTICE.txt", issText, StringComparison.Ordinal);

        var settingsJs = File.ReadAllText(Path.Combine(repoRoot, "src", "apps", "Meloberry.Gui", "WebAssets", "js", "domains", "shell", "settings-modal.js"));
        Assert.Contains("Open Source Notice", settingsJs, StringComparison.Ordinal);
        Assert.Contains("shell.notices.get", settingsJs, StringComparison.Ordinal);
    }

    private static byte[] BuildGradientRgb(int w, int h)
    {
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                rgb[i] = (byte)((x * 255) / Math.Max(1, w - 1));
                rgb[i + 1] = (byte)((y * 255) / Math.Max(1, h - 1));
                rgb[i + 2] = (byte)((x + y) % 256);
            }
        }
        return rgb;
    }

    private static bool ContainsChunk(byte[] png, ReadOnlySpan<byte> chunkType)
    {
        for (int i = 8; i <= png.Length - 4; i++)
        {
            if (png.AsSpan(i, 4).SequenceEqual(chunkType))
                return true;
        }
        return false;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Meloberry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Meloberry.sln from test output directory.");
    }
}
