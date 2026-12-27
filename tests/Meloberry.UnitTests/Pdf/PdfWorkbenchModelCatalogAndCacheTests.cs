using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class PdfWorkbenchModelCatalogAndCacheTests
{
    private static readonly string[] DocLayNetClasses =
    [
        "Caption",
        "Footnote",
        "Formula",
        "List-item",
        "Page-footer",
        "Page-header",
        "Picture",
        "Section-header",
        "Table",
        "Text",
        "Title"
    ];

    [Fact]
    public void YoloLayoutDecoder_ClassifiesDocLayNetClasses_WithoutFalseRegionFigures()
    {
        var detections = new List<float>();
        for (int cls = 0; cls < DocLayNetClasses.Length; cls++)
        {
            float y1 = 20f + cls * 80f;
            float y2 = y1 + 60f;
            detections.AddRange([60f, y1, 940f, y2, 0.90f, cls]);
        }

        var output = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
            detections.ToArray(),
            [1, DocLayNetClasses.Length, 6],
            inputW: 1024,
            inputH: 1024,
            scale: 1f,
            padX: 0f,
            padY: 0f,
            origWidth: 1024,
            origHeight: 1024,
            confidenceThreshold: 0.35,
            iouThreshold: 0.45,
            customClasses: DocLayNetClasses);

        // Only Picture (Figure), Table (Table), and Formula (Formula) should be collected as figures.
        Assert.Equal(3, output.Figures.Count);
        Assert.Contains(output.Figures, f => f.Category == FigureCategory.Figure);
        Assert.Contains(output.Figures, f => f.Category == FigureCategory.Table);
        Assert.Contains(output.Figures, f => f.Category == FigureCategory.Formula);
        Assert.DoesNotContain(output.Figures, f => f.Category == FigureCategory.Region);

        // Caption maps to CaptionNormalizedBoxes.
        Assert.Single(output.CaptionNormalizedBoxes);

        // Title and Section-header map to title text regions; Footnote/List-item/Page-footer/Page-header/Text map to non-title text regions.
        Assert.NotNull(output.TextRegions);
        Assert.Equal(2, output.TextRegions!.Count(t => t.IsTitle));
        Assert.Equal(5, output.TextRegions.Count(t => !t.IsTitle));
    }

    [Fact]
    public async Task OnnxProtobufEngine_ResolvesDynamicInputDimsTo1024MultipleOf32_AndLoadsSiblingNamesJson()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var onnxPath = Path.Combine(tempRoot, "doclayout_yolo_doclaynet_dynamic.onnx");
            var namesPath = Path.Combine(tempRoot, "doclayout_yolo_doclaynet_dynamic.names.json");

            await File.WriteAllBytesAsync(onnxPath, BuildDynamicOnnxModelWithoutEmbeddedClasses());
            var namesMap = new Dictionary<string, string>();
            for (int i = 0; i < DocLayNetClasses.Length; i++)
                namesMap[i.ToString()] = DocLayNetClasses[i];
            await File.WriteAllTextAsync(namesPath, JsonSerializer.Serialize(namesMap));

            var engine = new OnnxProtobufEngine();
            var inspected = await engine.InspectAndValidateModelAsync(onnxPath);

            Assert.True(inspected.IsSuccess, inspected.Error?.Description);
            Assert.Equal(1024, inspected.Value.InputWidth);
            Assert.Equal(1024, inspected.Value.InputHeight);
            Assert.Equal(0, inspected.Value.InputWidth % 32);
            Assert.Equal(0, inspected.Value.InputHeight % 32);
            Assert.Equal(DocLayNetClasses.Length, inspected.Value.SupportedClasses.Count);
            Assert.Contains("Section-header", inspected.Value.SupportedClasses);
            Assert.Contains("Picture", inspected.Value.SupportedClasses);
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task ResetModelHandler_AlwaysResetsToBuiltInGeometric_AndPreventsAutoPromotionOnSubsequentIngest()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            byte[] ortPkg = BuildZipArchive(
                ("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")),
                ("runtimes/win-x64/native/onnxruntime_providers_shared.dll", BuildFakePeBytes("ORT_SHARED")));
            byte[] dmlPkg = BuildZipArchive(
                ("bin/x64-win/DirectML.dll", BuildFakePeBytes("DIRECTML_BIN")));
            byte[] modelBytes = TestOnnxModelBuilder.BuildSyntheticOnnxModel(1024, 1024, 17);

            using var handler = new MockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-dml.nupkg"] = ortPkg,
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/dml-redist.nupkg"] = dmlPkg,
                ["https://test.local/doclayout.onnx"] = modelBytes
            });

            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                VerifyNativeLoadOnInstall = false,
                DirectMlRuntimePackageUrl = "https://test.local/ort-dml.nupkg",
                DirectMlRedistPackageUrl = "https://test.local/dml-redist.nupkg",
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                PretrainedModelDownloadUrl = "https://test.local/doclayout.onnx",
                ExpectedDirectMlRuntimeSha256 = Sha256Hex(ortPkg),
                ExpectedDirectMlRedistSha256 = Sha256Hex(dmlPkg),
                ExpectedCpuRuntimeSha256 = Sha256Hex(ortPkg),
                ExpectedPretrainedModelSha256 = Sha256Hex(modelBytes),
                HttpMessageHandlerOverride = handler
            };

            var onnxEngine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var rtManager = new OnnxRuntimeManager(opts, onnxEngine, sessionHost);
            var appSettings = new SqliteAppSettingsStore(
                new MeloberryStorageOptions { AppDataDirectory = opts.AppDataDirectory },
                [new PdfAppSettingsSchemaContributor()]);
            var settingsRepo = new SqliteModelSettingsRepository(appSettings, onnxEngine);
            var workingDir = new WorkingDirectoryProvider();

            var installHandler = new InstallRuntimeHandler(rtManager, settingsRepo, onnxEngine, workingDir);
            var installRes = await installHandler.HandleAsync(new InstallRuntimeCommand("directml", IncludeModel: true));
            Assert.True(installRes.IsSuccess, installRes.Error?.Description);
            Assert.True(File.Exists(opts.PretrainedModelPath));

            // Reset must always switch to Built-in Geometric even though DocStructBench is installed.
            var resetHandler = new ResetModelHandler(settingsRepo, rtManager, workingDir);
            var resetRes = await resetHandler.HandleAsync(new ResetModelCommand());
            Assert.True(resetRes.IsSuccess, resetRes.Error?.Description);
            Assert.True(resetRes.Value.IsBuiltIn);
            Assert.Equal(OnnxModelProfile.BuiltInModelName, resetRes.Value.ModelName);

            // Subsequent PDF ingest must NOT silently promote Built-in Geometric back to DocStructBench.
            var pdfPath = Path.Combine(tempRoot, "sample.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildMinimalSinglePagePdfBytes());

            var renderer = new PdfiumPageRenderer();
            var pdfEngine = new HybridOnnxPdfIngestionEngine(onnxEngine, renderer, sessionHost, rtManager);
            var settingsDb = new PdfSettingsDatabase(opts);
            var wsRepo = new SqliteDocumentWorkspaceRepository(settingsDb, workingDir);
            var cacheStore = new DocumentCacheStore(opts, settingsDb, new FileSystemQaOverlayStore());
            var ingestHandler = new IngestPdfHandler(
                new MonotonicTimestampIdGenerator(),
                workingDir,
                new PdfWorkspaceFileSystem(),
                settingsRepo,
                onnxEngine,
                pdfEngine,
                wsRepo,
                rtManager,
                cacheStore);

            var ingestRes = await ingestHandler.HandleAsync(new IngestPdfCommand(
                TargetPath: pdfPath,
                Offline: false,
                RetainDatabase: true));

            Assert.True(ingestRes.IsSuccess, ingestRes.Error?.Description);
            Assert.Equal(OnnxModelProfile.BuiltInModelName, ingestRes.Value.ModelName);

            var activeAfter = await settingsRepo.GetActiveModelProfileAsync();
            Assert.True(activeAfter.IsBuiltIn);
            Assert.Equal(OnnxModelProfile.BuiltInModelName, activeAfter.ModelName);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task IngestPdfHandler_DoesNotServeStaleCachedDocument_WhenActiveModelChanges()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                AutoInstallRuntime = false
            };

            var onnxEngine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var rtManager = new OnnxRuntimeManager(opts, onnxEngine, sessionHost);
            var appSettings = new SqliteAppSettingsStore(
                new MeloberryStorageOptions { AppDataDirectory = opts.AppDataDirectory },
                [new PdfAppSettingsSchemaContributor()]);
            var settingsRepo = new SqliteModelSettingsRepository(appSettings, onnxEngine);
            var workingDir = new WorkingDirectoryProvider();
            var renderer = new PdfiumPageRenderer();
            var pdfEngine = new HybridOnnxPdfIngestionEngine(onnxEngine, renderer, sessionHost, rtManager);
            var settingsDb = new PdfSettingsDatabase(opts);
            var wsRepo = new SqliteDocumentWorkspaceRepository(settingsDb, workingDir);
            var cacheStore = new DocumentCacheStore(opts, settingsDb, new FileSystemQaOverlayStore());

            var ingestHandler = new IngestPdfHandler(
                new MonotonicTimestampIdGenerator(),
                workingDir,
                new PdfWorkspaceFileSystem(),
                settingsRepo,
                onnxEngine,
                pdfEngine,
                wsRepo,
                rtManager,
                cacheStore);

            var pdfPath = Path.Combine(tempRoot, "cache_switch.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildMinimalSinglePagePdfBytes());

            // 1. Ingest with Built-in Geometric.
            var first = await ingestHandler.HandleAsync(new IngestPdfCommand(pdfPath, Offline: true, RetainDatabase: true));
            Assert.True(first.IsSuccess, first.Error?.Description);
            Assert.Equal(OnnxModelProfile.BuiltInModelName, first.Value.ModelName);

            // 2. Switch active model to a custom ONNX file.
            var customModelPath = Path.Combine(tempRoot, "custom_alt_layout.onnx");
            await File.WriteAllBytesAsync(customModelPath, TestOnnxModelBuilder.BuildSyntheticOnnxModel(1024, 1024, 17));
            var setModel = new SetModelHandler(settingsRepo, onnxEngine, rtManager, workingDir);
            var setRes = await setModel.HandleAsync(new SetModelCommand(customModelPath));
            Assert.True(setRes.IsSuccess, setRes.Error?.Description);

            // 3. Re-ingesting without Refresh must NOT serve stale boxes cached under heuristic-fallback.
            var second = await ingestHandler.HandleAsync(new IngestPdfCommand(pdfPath, Refresh: false, Offline: true, RetainDatabase: true));
            Assert.True(second.IsSuccess, second.Error?.Description);
            Assert.False(second.Value.ReopenedExisting);
            Assert.Equal("custom_alt_layout.onnx", second.Value.ModelName);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task IngestPdfWithCacheHandler_DoesNotReuseVaultCacheKey_WhenCachedDocumentModelDiffersFromActiveModel()
    {
        using var fixture = new WorkspaceTestFixture("mby_vault_model_cache");
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(
            configure: o => o.AppDataDirectory = fixture.AppDataDir,
            configurePdf: p => p.AutoInstallRuntime = false);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var pdfPath = Path.Combine(fixture.WorkDir, "vault_sample.pdf");
        await File.WriteAllBytesAsync(pdfPath, BuildMinimalSinglePagePdfBytes());

        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();
        var upRes = await vault.IngestFileAsync(pdfPath, sessionId: null, role: "source", isStandalone: true);
        Assert.True(upRes.IsSuccess, upRes.Error?.Description);
        var vaultPdfPath = upRes.Value.VaultFilePath;

        var ingestWithCache = scope.ServiceProvider.GetRequiredService<IngestPdfWithCacheHandler>();
        var first = await ingestWithCache.HandleAsync(new IngestPdfWithCacheCommand(vaultPdfPath, fixture.WorkDir, Offline: true));
        Assert.True(first.IsSuccess, first.Error?.Description);
        Assert.Equal(OnnxModelProfile.BuiltInModelName, first.Value.Summary.ModelName);

        // Switch active model to custom ONNX file.
        var customModelPath = Path.Combine(fixture.TempRoot, "custom_vault_model.onnx");
        await File.WriteAllBytesAsync(customModelPath, TestOnnxModelBuilder.BuildSyntheticOnnxModel(1024, 1024, 17));
        var setModel = scope.ServiceProvider.GetRequiredService<SetModelHandler>();
        var setRes = await setModel.HandleAsync(new SetModelCommand(customModelPath));
        Assert.True(setRes.IsSuccess, setRes.Error?.Description);

        // Ingesting again without refresh must detect the model mismatch and NOT reuse the stale Vault PdfCacheKey.
        var second = await ingestWithCache.HandleAsync(new IngestPdfWithCacheCommand(vaultPdfPath, fixture.WorkDir, Refresh: false, Offline: true));
        Assert.True(second.IsSuccess, second.Error?.Description);
        Assert.False(second.Value.ReusedFromVaultCache);
        Assert.Equal("custom_vault_model.onnx", second.Value.Summary.ModelName);
    }

    [Fact]
    public async Task BatchApplyPdfItemsHandler_AppliesFormulaAndEquationItems_WithoutInvalidTopicError()
    {
        using var fixture = new WorkspaceTestFixture("mby_batch_equation");
        var fakePort = new StubBatchPdfPort();

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(
            configure: o => o.AppDataDirectory = fixture.AppDataDir,
            configurePdf: p => p.AutoInstallRuntime = false);
        services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var sessionRes = await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Physics Equations",
            Subject: "Physics",
            Topic: "Relativity"));
        Assert.True(sessionRes.IsSuccess, sessionRes.Error?.Description);
        var wsDir = sessionRes.Value.StorageDirectory;

        var batchHandler = scope.ServiceProvider.GetRequiredService<BatchApplyPdfItemsHandler>();
        var batchRes = await batchHandler.HandleAsync(new BatchApplyPdfItemsCommand(
            WorkspaceDirectory: wsDir,
            Items:
            [
                new BatchPdfQueueItem(
                    FigureId: "Doc_eq#f1",
                    SpecTopic: "equation",
                    EquationLatex: "E = mc^2",
                    PreferEquationImage: false),
                new BatchPdfQueueItem(
                    FigureId: "Doc_eq#f2",
                    SpecTopic: "formula",
                    EquationLatex: null,
                    PreferEquationImage: true)
            ],
            Format: "png",
            Dpi: 220));

        Assert.True(batchRes.IsSuccess, batchRes.Error?.Description);
        Assert.Equal(2, batchRes.Value.AddedCount);
        Assert.Equal("text", batchRes.Value.Applied[0].SpecTopic);
        Assert.Equal("image", batchRes.Value.Applied[1].SpecTopic);
    }

    private sealed class StubBatchPdfPort : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                false, "none", "managed-fallback", null, string.Empty, "heuristic-fallback", string.Empty, false, string.Empty, 0)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, bool refresh = false, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                "Doc_eq", "Eq", workspaceDirectory, pdfPath, 1, 2, "heuristic-fallback", 0.35, "managed-fallback", [])));

        public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            var outDir = string.IsNullOrWhiteSpace(request.OutputDirectory) ? Path.GetTempPath() : request.OutputDirectory!;
            Directory.CreateDirectory(outDir);
            var imgPath = Path.Combine(outDir, $"{request.Target.Replace('#', '_')}.png");
            await TestAssets.WritePngAsync(imgPath);
            return Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(
            [
                new PdfExtractedFigureDto(
                    FigureId: request.Target,
                    PageNumber: 1,
                    ImagePath: imgPath,
                    PixelWidth: 320,
                    PixelHeight: 200,
                    Caption: "Mass-energy equivalence",
                    Label: "Eq. 1",
                    FigureNumber: "1",
                    Masks: [],
                    Category: "formula")
            ]);
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([]));
    }

    private sealed class MockDownloadHandler(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (responses.TryGetValue(url, out var payload))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static byte[] BuildDynamicOnnxModelWithoutEmbeddedClasses()
    {
        var convNode = EncodeNodeProto("conv_layout", "Conv", ["images", "conv_w"], ["conv_out"]);
        var sigNode = EncodeNodeProto("sigmoid_score", "Sigmoid", ["conv_out"], ["detections"]);
        float[] weights =
        [
            1.45f, 0.25f, 0.25f, 0.25f, 1.30f, 0.30f, -0.35f, 0.20f, 0.45f,
            0.25f, 1.45f, 0.25f, 0.30f, 1.30f, 0.25f, 0.15f, -0.35f, 0.35f,
            0.25f, 0.25f, 1.45f, 0.25f, 0.30f, 1.30f, 0.30f, 0.25f, -0.35f
        ];
        var weightTensor = EncodeFloatTensorProto("conv_w", [3, 3, 1, 3], weights);

        using var graphMs = new MemoryStream();
        WriteLengthField(graphMs, 1, convNode);
        WriteLengthField(graphMs, 1, sigNode);
        WriteStringField(graphMs, 2, "dynamic_doclayout");
        WriteLengthField(graphMs, 5, weightTensor);
        WriteLengthField(graphMs, 11, EncodeDynamicValueInfoProto("images", 1, [(1, null), (3, null), (null, "height"), (null, "width")]));
        WriteLengthField(graphMs, 12, EncodeDynamicValueInfoProto("detections", 1, [(1, null), (null, "num_dets"), (6, null)]));

        using var opsetMs = new MemoryStream();
        WriteStringField(opsetMs, 1, "");
        WriteVarintField(opsetMs, 2, 17);

        using var modelMs = new MemoryStream();
        WriteVarintField(modelMs, 1, 9);
        WriteStringField(modelMs, 2, "meloberry-test");
        WriteLengthField(modelMs, 7, graphMs.ToArray());
        WriteLengthField(modelMs, 8, opsetMs.ToArray());
        return modelMs.ToArray();
    }

    private static byte[] EncodeNodeProto(string name, string opType, string[] inputs, string[] outputs)
    {
        using var ms = new MemoryStream();
        foreach (var inp in inputs) WriteStringField(ms, 1, inp);
        foreach (var outp in outputs) WriteStringField(ms, 2, outp);
        WriteStringField(ms, 3, name);
        WriteStringField(ms, 4, opType);
        return ms.ToArray();
    }

    private static byte[] EncodeFloatTensorProto(string name, long[] dims, float[] values)
    {
        using var ms = new MemoryStream();
        foreach (var d in dims) WriteVarintField(ms, 1, (ulong)d);
        WriteVarintField(ms, 2, 1);
        WriteStringField(ms, 8, name);
        var raw = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
        WriteLengthField(ms, 9, raw);
        return ms.ToArray();
    }

    private static byte[] EncodeDynamicValueInfoProto(string name, int elemType, (long? DimValue, string? DimParam)[] dims)
    {
        using var shapeMs = new MemoryStream();
        foreach (var (dimValue, dimParam) in dims)
        {
            using var dimMs = new MemoryStream();
            if (dimValue.HasValue)
                WriteVarintField(dimMs, 1, (ulong)dimValue.Value);
            else if (!string.IsNullOrWhiteSpace(dimParam))
                WriteStringField(dimMs, 2, dimParam);
            WriteLengthField(shapeMs, 1, dimMs.ToArray());
        }
        using var tensorTypeMs = new MemoryStream();
        WriteVarintField(tensorTypeMs, 1, (ulong)elemType);
        WriteLengthField(tensorTypeMs, 2, shapeMs.ToArray());
        using var typeMs = new MemoryStream();
        WriteLengthField(typeMs, 1, tensorTypeMs.ToArray());
        using var viMs = new MemoryStream();
        WriteStringField(viMs, 1, name);
        WriteLengthField(viMs, 2, typeMs.ToArray());
        return viMs.ToArray();
    }

    private static void WriteVarintField(Stream s, int fn, ulong v) { WriteVarint(s, (ulong)((fn << 3) | 0)); WriteVarint(s, v); }
    private static void WriteStringField(Stream s, int fn, string v) => WriteLengthField(s, fn, Encoding.UTF8.GetBytes(v));
    private static void WriteLengthField(Stream s, int fn, byte[] payload)
    {
        WriteVarint(s, (ulong)((fn << 3) | 2));
        WriteVarint(s, (ulong)payload.Length);
        s.Write(payload, 0, payload.Length);
    }

    private static void WriteVarint(Stream s, ulong value)
    {
        while (value >= 0x80) { s.WriteByte((byte)((value & 0x7F) | 0x80)); value >>= 7; }
        s.WriteByte((byte)value);
    }

    private static byte[] BuildMinimalSinglePagePdfBytes()
    {
        byte[] content = Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 720 Td (Sample PDF Page) Tj ET\n");
        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {content.Length} >>\nstream\n");
        pdf.Write(content, 0, content.Length);
        W("\nendstream\nendobj\n");
        Obj(5); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static byte[] BuildZipArchive(params (string EntryPath, byte[] Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                var entry = zip.CreateEntry(path);
                using var s = entry.Open();
                s.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }

    private static byte[] BuildFakePeBytes(string tag)
    {
        byte[] tagBytes = Encoding.ASCII.GetBytes(tag);
        var buf = new byte[64 + tagBytes.Length];
        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        Buffer.BlockCopy(tagBytes, 0, buf, 64, tagBytes.Length);
        return buf;
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "mby_wb_catalog_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}
