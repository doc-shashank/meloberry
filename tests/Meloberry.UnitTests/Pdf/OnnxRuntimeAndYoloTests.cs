using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Pdf;
using Meloberry.Application;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf.Analysis;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class OnnxRuntimeAndYoloTests
{
    [Fact]
    public async Task RuntimeManager_InstallsDirectMlAndModel_PromotesProfile_And_UninstallsCleanly()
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
            var appSettings = new SqliteAppSettingsStore(new MeloberryStorageOptions { AppDataDirectory = opts.AppDataDirectory }, [new PdfAppSettingsSchemaContributor()]);
            var settingsRepo = new SqliteModelSettingsRepository(appSettings, onnxEngine);
            var workingDir = new WorkingDirectoryProvider();

            var initial = await rtManager.GetStatusAsync();
            Assert.False(initial.IsInstalled);
            Assert.Equal("managed-fallback", initial.ActiveInferenceEngine);

            var installHandler = new InstallRuntimeHandler(rtManager, settingsRepo, onnxEngine, workingDir);
            var progress = new List<string>();
            var installRes = await installHandler.HandleAsync(new InstallRuntimeCommand("directml", IncludeModel: true), progress.Add);

            Assert.True(installRes.IsSuccess, installRes.Error?.Description);
            var status = installRes.Value;
            Assert.True(status.IsInstalled);
            Assert.Equal("directml", status.InstalledProvider);
            Assert.Equal("onnxruntime-directml", status.ActiveInferenceEngine);
            Assert.True(status.PretrainedModelInstalled);
            Assert.True(File.Exists(Path.Combine(status.RuntimeDirectory, "onnxruntime.dll")));
            Assert.True(File.Exists(Path.Combine(status.RuntimeDirectory, "DirectML.dll")));
            Assert.True(File.Exists(opts.OnnxRuntimeManifestPath));
            Assert.True(File.Exists(opts.PretrainedModelPath));
            Assert.Contains(status.Files, f => f.FileName == "onnxruntime.dll" && f.Sha256.Length == 64);

            // Built-in profile should have been automatically promoted to the downloaded DocLayout-YOLO model
            var activeProfile = await settingsRepo.GetActiveModelProfileAsync();
            Assert.False(activeProfile.IsBuiltIn);
            Assert.Equal(Path.GetFullPath(opts.PretrainedModelPath), Path.GetFullPath(activeProfile.ModelPath));

            // KeepModel=true removes runtime binaries while preserving downloaded model
            var uninstallHandler = new UninstallRuntimeHandler(rtManager, settingsRepo, workingDir);
            var keepRes = await uninstallHandler.HandleAsync(new UninstallRuntimeCommand(KeepModel: true));
            Assert.True(keepRes.IsSuccess);
            Assert.True(keepRes.Value.RemovedRuntime);
            Assert.False(keepRes.Value.RemovedPretrainedModel);
            Assert.False(Directory.Exists(opts.OnnxRuntimeRootDirectory));
            Assert.True(File.Exists(opts.PretrainedModelPath));

            // Re-install CPU runtime with --skip-model, then full uninstall removes model and resets active profile
            var cpuRes = await installHandler.HandleAsync(new InstallRuntimeCommand("cpu", IncludeModel: false));
            Assert.True(cpuRes.IsSuccess);
            Assert.Equal("cpu", cpuRes.Value.InstalledProvider);
            Assert.Equal("onnxruntime-cpu", cpuRes.Value.ActiveInferenceEngine);
            Assert.False(File.Exists(Path.Combine(cpuRes.Value.RuntimeDirectory, "DirectML.dll")));

            var fullUninstall = await uninstallHandler.HandleAsync(new UninstallRuntimeCommand(KeepModel: false));
            Assert.True(fullUninstall.IsSuccess);
            Assert.True(fullUninstall.Value.RemovedRuntime);
            Assert.True(fullUninstall.Value.RemovedPretrainedModel);
            Assert.True(fullUninstall.Value.ResetModelToFallback);
            Assert.False(Directory.Exists(opts.OnnxRuntimeBaseDirectory));
            Assert.False(File.Exists(opts.PretrainedModelPath));

            var revertedProfile = await settingsRepo.GetActiveModelProfileAsync();
            Assert.True(revertedProfile.IsBuiltIn);
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task RuntimeManager_RejectsInvalidProvider_And_FallsBackGracefullyWhenOffline()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            using var failingHandler = new MockDownloadHandler(_ => throw new HttpRequestException("Simulated offline network."));
            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                VerifyNativeLoadOnInstall = false,
                AutoInstallRuntime = true,
                DirectMlRuntimePackageUrl = "https://offline.local/ort.nupkg",
                HttpMessageHandlerOverride = failingHandler
            };

            var onnxEngine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var rtManager = new OnnxRuntimeManager(opts, onnxEngine, sessionHost);
            var appSettings = new SqliteAppSettingsStore(new MeloberryStorageOptions { AppDataDirectory = opts.AppDataDirectory }, [new PdfAppSettingsSchemaContributor()]);
            var settingsRepo = new SqliteModelSettingsRepository(appSettings, onnxEngine);
            var workingDir = new WorkingDirectoryProvider();

            // Auto-install attempt on network failure degrades gracefully to managed-fallback without throwing
            var ensureStatus = await rtManager.EnsureReadyForInferenceAsync(allowAutoInstall: true);
            Assert.False(ensureStatus.IsInstalled);
            Assert.Equal("managed-fallback", ensureStatus.ActiveInferenceEngine);
            Assert.Contains("offline", ensureStatus.DiagnosticMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            // Invalid provider returns validation error cleanly
            var installHandler = new InstallRuntimeHandler(rtManager, settingsRepo, onnxEngine, workingDir);
            var badRes = await installHandler.HandleAsync(new InstallRuntimeCommand("vulkan"));
            Assert.False(badRes.IsSuccess);
            Assert.Equal("Runtime.InvalidProvider", badRes.Error!.Code);
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public void NativeOnnxRuntimeSessionHost_LetterboxAndDecodeYolo_HandlesYoloV10AndYoloV8()
    {
        // 1. Portrait RGB image 400x600 -> letterboxed into 1024x1024 (scale = 1024/600, padX = (1024 - 683)/2 = 170.5)
        var rgb = new byte[400 * 600 * 3];
        Array.Fill(rgb, (byte)200);
        var (tensor, scale, padX, padY) = NativeOnnxRuntimeSessionHost.LetterboxRgbToNchwFloat(rgb, 400, 600, 1024, 1024);

        Assert.Equal(3 * 1024 * 1024, tensor.Length);
        Assert.Equal(1024f / 600f, scale, 3);
        Assert.True(padX > 165f && padX < 175f);
        Assert.Equal(0f, tensor[0] - (114f / 255f), 2); // top-left margin padded with 114/255

        // 2. YOLOv10 [1, 7, 6] output with DocStructBench classes (no allowlist):
        //    row 0: figure (cls 3, score 0.91) -> kept as Figure
        //    row 1: plain text (cls 1, score 0.95) -> textRegions
        //    row 2: figure_caption (cls 4, score 0.88) -> CaptionNormalizedBoxes
        //    row 3: table (cls 5, score 0.84) -> kept as Table
        //    row 4: table_caption (cls 6, score 0.89) -> CaptionNormalizedBoxes
        //    row 5: isolate_formula (cls 8, score 0.92) -> kept as Formula
        //    row 6: formula_caption (cls 9, score 0.87) -> CaptionNormalizedBoxes
        float x1 = padX + 50f * scale;
        float x2 = padX + 350f * scale;
        var v10Out = new float[]
        {
            x1, 80f  * scale, x2, 240f * scale, 0.91f, 3f,
            x1, 15f  * scale, x2, 65f  * scale, 0.95f, 1f,
            x1, 245f * scale, x2, 280f * scale, 0.88f, 4f,
            x1, 310f * scale, x2, 460f * scale, 0.84f, 5f,
            x1, 285f * scale, x2, 305f * scale, 0.89f, 6f,
            x1, 480f * scale, x2, 550f * scale, 0.92f, 8f,
            x1, 555f * scale, x2, 585f * scale, 0.87f, 9f
        };

        var decodedV10 = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
            v10Out,
            [1, 7, 6],
            1024,
            1024,
            scale,
            padX,
            padY,
            400,
            600,
            confidenceThreshold: 0.35,
            iouThreshold: 0.45);

        Assert.Equal(3, decodedV10.Figures.Count);
        Assert.Contains(decodedV10.Figures, f => f.Category == FigureCategory.Figure && Math.Abs(f.Confidence - 0.91) < 0.02);
        Assert.Contains(decodedV10.Figures, f => f.Category == FigureCategory.Table && Math.Abs(f.Confidence - 0.84) < 0.02);
        Assert.Contains(decodedV10.Figures, f => f.Category == FigureCategory.Formula && Math.Abs(f.Confidence - 0.92) < 0.02);
        var figBox = decodedV10.Figures.First(f => f.Category == FigureCategory.Figure);
        Assert.InRange(figBox.NormalizedBox.X, 0.11, 0.14);
        Assert.InRange(figBox.NormalizedBox.Width, 0.72, 0.77);
        Assert.Equal(3, decodedV10.CaptionNormalizedBoxes.Count);

        // Custom model class ("callout_box") maps to Region instead of being dropped
        var boxDecoded = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
            [512f, 512f, 200f, 150f, 0.9f, 0.9f],
            [1, 1, 6],
            1024, 1024, 1f, 0f, 0f, 1024, 1024,
            0.35, 0.45,
            customClasses: ["callout_box"]);
        Assert.Single(boxDecoded.Figures);
        Assert.Equal(FigureCategory.Region, boxDecoded.Figures[0].Category);

        // 3. YOLOv8 transposed [1, 4 + 2, 2] where anchor 0 & anchor 1 heavily overlap (conf 0.89 vs 0.62) -> NMS keeps 1
        var v8Out = new float[6 * 2];
        // cx, cy, w, h for anchor 0 & anchor 1
        v8Out[0] = 512f; v8Out[1] = 515f;
        v8Out[2] = 512f; v8Out[3] = 512f;
        v8Out[4] = 300f; v8Out[5] = 295f;
        v8Out[6] = 250f; v8Out[7] = 248f;
        // class 0 = "figure", class 1 = "chart"
        v8Out[8] = 0.89f; v8Out[9] = 0.62f;
        v8Out[10] = 0.05f; v8Out[11] = 0.10f;

        var decodedV8 = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
            v8Out,
            [1, 6, 2],
            1024,
            1024,
            1f,
            0f,
            0f,
            1024,
            1024,
            confidenceThreshold: 0.35,
            iouThreshold: 0.45,
            customClasses: ["figure", "chart"]);

        Assert.Single(decodedV8.Figures);
        Assert.Equal(0.89, decodedV8.Figures[0].Confidence, 2);
    }

    [Fact]
    public async Task BugFixes_CrossProcessIds_RuntimeIntegrityAndRollback_RepoGuards_YoloBounds_And_PdfRotationAndOctal_Work()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            // TLG-001: Cross-instance persisted .melomg_id_clock prevents ID collisions
            var appData = Path.Combine(tempRoot, "appdata");
            var storageOpts = new MeloberryStorageOptions { AppDataDirectory = appData };
            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = appData,
                VerifyNativeLoadOnInstall = false,
                DirectMlRuntimePackageUrl = "https://test.local/ort-dml.nupkg",
                DirectMlRedistPackageUrl = "https://test.local/dml-redist.nupkg",
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                PretrainedModelDownloadUrl = "https://test.local/broken.onnx"
            };
            var g1 = new MonotonicTimestampIdGenerator(storageOpts);
            var g2 = new MonotonicTimestampIdGenerator(storageOpts);
            var generated = Enumerable.Range(0, 8)
                .Select(i => (i % 2 == 0 ? g1 : g2).NewFigureId())
                .ToList();
            Assert.Equal(generated.Count, generated.Distinct(StringComparer.Ordinal).Count());
            Assert.True(File.Exists(Path.Combine(appData, ".mby_id_clock")));

            // TLG-006: Install failure on model download rolls back partial runtime so status stays uninstalled;
            // and tampering a DLL flags status as corrupt via SHA-256 + length verification
            byte[] ortPkg = BuildZipArchive(("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")));
            byte[] dmlPkg = BuildZipArchive(("bin/x64-win/DirectML.dll", BuildFakePeBytes("DIRECTML_BIN")));
            byte[] goodModel = TestOnnxModelBuilder.BuildSyntheticOnnxModel(1024, 1024, 17);

            opts.ExpectedDirectMlRuntimeSha256 = Sha256Hex(ortPkg);
            opts.ExpectedCpuRuntimeSha256 = Sha256Hex(ortPkg);
            opts.ExpectedDirectMlRedistSha256 = Sha256Hex(dmlPkg);
            opts.ExpectedPretrainedModelSha256 = Sha256Hex(goodModel);

            opts.HttpMessageHandlerOverride = new MockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-dml.nupkg"] = ortPkg,
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/dml-redist.nupkg"] = dmlPkg
            });
            var onnxEngine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var rtFail = new OnnxRuntimeManager(opts, onnxEngine, sessionHost);
            var failInstall = await rtFail.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true));
            Assert.False(failInstall.IsSuccess);
            Assert.False((await rtFail.GetStatusAsync()).IsInstalled);
            Assert.False(File.Exists(opts.OnnxRuntimeManifestPath));

            opts.PretrainedModelDownloadUrl = "https://test.local/doclayout.onnx";
            opts.HttpMessageHandlerOverride = new MockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/doclayout.onnx"] = goodModel
            });
            var okInstall = await rtFail.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true));
            Assert.True(okInstall.IsSuccess);
            var installedDll = Path.Combine(okInstall.Value.RuntimeDirectory, "onnxruntime.dll");
            await File.WriteAllBytesAsync(installedDll, [0x4D, 0x5A, 0xFF]); // tampered bytes
            var corruptStatus = await rtFail.GetStatusAsync();
            Assert.False(corruptStatus.IsInstalled);
            Assert.Equal("corrupt", corruptStatus.InstalledProvider);

            // TLG-008: 1-class YOLOv5 [1, N, 6] + truncated YOLOv5/v8 buffers never throw IndexOutOfRangeException
            float[] yv5SingleClass = [512f, 512f, 200f, 150f, 0.9f, 0.9f];
            var yv5Decoded = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
                yv5SingleClass, [1, 1, 6], 1024, 1024, 1f, 0f, 0f, 1024, 1024, 0.35, 0.45, customClasses: ["figure"]);
            Assert.Single(yv5Decoded.Figures);
            var truncatedDecoded = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
                [1f, 2f, 3f], [1, 12, 100], 1024, 1024, 1f, 0f, 0f, 1024, 1024, 0.35, 0.45);
            Assert.Empty(truncatedDecoded.Figures);

            // TLG-009, TLG-012, TLG-013: Short expectedSha256 + inherited /Rotate 90 on parent /Pages + octal string escape
            var renderer = new PdfiumPageRenderer();
            var engine = new HybridOnnxPdfIngestionEngine(onnxEngine, renderer, sessionHost, rtFail);
            var testPdfPath = Path.Combine(tempRoot, "rotated_octal.pdf");
            await File.WriteAllBytesAsync(testPdfPath, BuildRotatedOctalPdfBytes());
            var verifyShort = await engine.VerifyPdfIntegrityAsync(testPdfPath, "abc");
            Assert.False(verifyShort.IsSuccess);
            Assert.Equal("Pdf.InvalidFormat", verifyShort.Error!.Code);

            var builtInProfile = await onnxEngine.GetBuiltInDefaultProfileAsync();
            var analyzeRes = await engine.AnalyzePdfAsync(testPdfPath, builtInProfile);
            Assert.True(analyzeRes.IsSuccess, analyzeRes.Error?.Description);
            Assert.Equal(792, analyzeRes.Value.Pages[0].WidthPts);
            Assert.Equal(612, analyzeRes.Value.Pages[0].HeightPts);
            Assert.Equal(90, analyzeRes.Value.Pages[0].RotationDegrees);

            // TLG-002: Directory prefix filter rejects sibling dir (`proj` vs `proj2`) and tolerates corrupt Doc_*.db
            var projDir = Path.Combine(tempRoot, "proj");
            var proj2Dir = Path.Combine(tempRoot, "proj2");
            var doc2StorageDir = Path.Combine(proj2Dir, "Doc_rot_test");
            Directory.CreateDirectory(projDir);
            Directory.CreateDirectory(doc2StorageDir);
            var docObj = PdfDocument.Create(
                "Doc_rot_test",
                analyzeRes.Value.SuggestedTitle,
                testPdfPath,
                testPdfPath,
                analyzeRes.Value.Sha256Hash,
                doc2StorageDir,
                analyzeRes.Value.ModelUsed.ModelName,
                analyzeRes.Value.EffectiveConfidenceThreshold,
                DateTimeOffset.UtcNow,
                analyzeRes.Value.Pages).Value;
            var settingsDb = new PdfSettingsDatabase(opts);
            var repo = new SqliteDocumentWorkspaceRepository(settingsDb, new WorkingDirectoryProvider());
            await repo.SaveDocumentAsync(docObj);
            await File.WriteAllTextAsync(Path.Combine(projDir, "Doc_corrupt.db"), "not-a-sqlite-db");
            var scanned = await repo.FindDocumentInDirectoryAsync(projDir);
            Assert.Null(scanned);
            var listedProj = await repo.ListDocumentsAsync(projDir);
            Assert.Empty(listedProj);
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    private static byte[] BuildRotatedOctalPdfBytes()
    {
        string content = "q 180 0 0 120 80 300 cm /Im1 Do Q\nBT /F1 11 Tf 82 280 Td (Figure\\0401:\\040Rotated) Tj ET\n";
        byte[] contentBytes = Encoding.Latin1.GetBytes(content);
        byte[] rgb = new byte[8 * 8 * 3];
        using var zMs = new MemoryStream();
        using (var z = new ZLibStream(zMs, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(rgb, 0, rgb.Length);
        byte[] imgBytes = zMs.ToArray();

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] /Rotate 90 >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 4 0 R >> /Font << /F1 6 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        Obj(4); W($"<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {imgBytes.Length} >>\nstream\n");
        pdf.Write(imgBytes, 0, imgBytes.Length);
        W("\nendstream\nendobj\n");
        Obj(5); W($"<< /Length {contentBytes.Length} >>\nstream\n");
        pdf.Write(contentBytes, 0, contentBytes.Length);
        W("\nendstream\nendobj\n");
        Obj(6); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    [Fact]
    public async Task RuntimeManager_RejectsTraversalInPendingCleanup_And_CorruptManifestPaths()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var appData = Path.Combine(tempRoot, "appdata");
            var victimFile = Path.Combine(tempRoot, "outside_victim.txt");
            await File.WriteAllTextAsync(victimFile, "do not delete");

            var opts = new PdfInfrastructureOptions { AppDataDirectory = appData, VerifyNativeLoadOnInstall = false };
            Directory.CreateDirectory(appData);
            await File.WriteAllTextAsync(Path.Combine(appData, ".pending_cleanup"), victimFile + Environment.NewLine);

            Directory.CreateDirectory(opts.OnnxRuntimeRootDirectory);
            await File.WriteAllTextAsync(
                opts.OnnxRuntimeManifestPath,
                """{"provider":"cpu","version":"../../escape","files":[{"fileName":"../evil.dll","sizeBytes":10,"sha256":"00"}]}""");

            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var rtManager = new OnnxRuntimeManager(opts, new OnnxProtobufEngine(), sessionHost);

            var status = await rtManager.GetStatusAsync();
            Assert.True(File.Exists(victimFile));
            Assert.False(status.IsInstalled);
            Assert.Equal("corrupt", status.InstalledProvider);
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    private sealed class MockDownloadHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public MockDownloadHandler(IReadOnlyDictionary<string, byte[]> payloads)
        {
            _responder = req =>
            {
                string uri = req.RequestUri?.ToString() ?? string.Empty;
                if (payloads.TryGetValue(uri, out var data))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            };
        }

        public MockDownloadHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }

    [Fact]
    public async Task Phase1_Bug1_Bug2_Bug3_Bug27_RegressionsPass()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            // Bug 1: Out-of-range YOLO classId is dropped instead of falling back to "figure",
            // and ONNX models without embedded class metadata keep EmbeddedClasses == null.
            var unknownClsDecoded = NativeOnnxRuntimeSessionHost.DecodeYoloOutput(
                [100f, 100f, 400f, 400f, 0.95f, 99f, 100f, 100f, 400f, 400f, 0.95f, -1f],
                [1, 2, 6],
                1024, 1024, 1f, 0f, 0f, 1024, 1024, 0.35, 0.45);
            Assert.Empty(unknownClsDecoded.Figures);
            Assert.Empty(unknownClsDecoded.CaptionNormalizedBoxes);

            // Bug 2: Default storage options pin SHA-256 digests and RequirePinnedSha256 = true;
            // refusing unconfigured digests and mismatched downloads.
            var defaultOpts = new PdfInfrastructureOptions();
            Assert.True(defaultOpts.RequirePinnedSha256);
            Assert.Equal(64, defaultOpts.ExpectedDirectMlRuntimeSha256?.Length);
            Assert.Equal(64, defaultOpts.ExpectedDirectMlRedistSha256?.Length);
            Assert.Equal(64, defaultOpts.ExpectedCpuRuntimeSha256?.Length);
            Assert.Equal("fece9af02f618b603ff7921ccec6861d13e7e1f9830e091dfb7e8ad9311e5b21", defaultOpts.ExpectedPretrainedModelSha256);
            Assert.DoesNotContain("/resolve/main/", defaultOpts.PretrainedModelDownloadUrl, StringComparison.OrdinalIgnoreCase);

            byte[] ortPkg = BuildZipArchive(("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")));
            var unpinnedOpts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata_unpinned"),
                VerifyNativeLoadOnInstall = false,
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                ExpectedCpuRuntimeSha256 = null,
                RequirePinnedSha256 = true,
                HttpMessageHandlerOverride = new MockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["https://test.local/ort-cpu.nupkg"] = ortPkg
                })
            };
            var onnxEngine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var rtManager = new OnnxRuntimeManager(unpinnedOpts, onnxEngine, sessionHost);
            var unpinnedRes = await rtManager.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: false));
            Assert.False(unpinnedRes.IsSuccess);
            Assert.Contains("not configured", unpinnedRes.Error!.Description, StringComparison.OrdinalIgnoreCase);

            unpinnedOpts.ExpectedCpuRuntimeSha256 = new string('0', 64);
            var mismatchRes = await rtManager.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: false));
            Assert.False(mismatchRes.IsSuccess);
            Assert.Contains("SHA-256 verification failed", mismatchRes.Error!.Description, StringComparison.OrdinalIgnoreCase);

            // Bug 3: DeleteDocumentAsync never deletes user PDFs or unrelated files in project_* / Doc_* folders.
            var projDir = Path.Combine(tempRoot, "project_safe_rm");
            Directory.CreateDirectory(projDir);
            var userPdf = Path.Combine(projDir, "source_book.pdf");
            var userNotes = Path.Combine(projDir, "user_notes.txt");
            await File.WriteAllBytesAsync(userPdf, BuildRotatedOctalPdfBytes());
            await File.WriteAllTextAsync(userNotes, "keep me");

            var settingsDb = new PdfSettingsDatabase(unpinnedOpts);
            var repo = new SqliteDocumentWorkspaceRepository(settingsDb, new WorkingDirectoryProvider());
            var doc = PdfDocument.Create(
                "Doc_safe_rm", "Safe RM", userPdf, userPdf,
                Sha256Hex(await File.ReadAllBytesAsync(userPdf)),
                projDir, "model.onnx", 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Project).Value;
            await repo.CreateDocumentAsync(doc);
            await File.WriteAllBytesAsync(Path.Combine(projDir, "figures", "fig_001.png"), [1, 2, 3]);
            await File.WriteAllTextAsync(Path.Combine(projDir, "figures", "custom_user_file.txt"), "keep me too");

            await repo.DeleteDocumentAsync(doc.Id);

            Assert.False(File.Exists(Path.Combine(projDir, "Doc_safe_rm.db")));
            Assert.False(File.Exists(Path.Combine(projDir, "figures", "fig_001.png")));
            Assert.True(File.Exists(userPdf));
            Assert.True(File.Exists(userNotes));
            Assert.True(File.Exists(Path.Combine(projDir, "figures", "custom_user_file.txt")));

            // Bug 27: Form XObject with /ProcSet [/PDF /Text /ImageB /ImageC] is parsed as Form, not misclassified as raster /Image.
            var formPdfPath = Path.Combine(tempRoot, "form_procset_imageb.pdf");
            await File.WriteAllBytesAsync(formPdfPath, BuildFormXObjectWithImageProcSetPdfBytes());
            var renderer = new PdfiumPageRenderer();
            var engine = new HybridOnnxPdfIngestionEngine(onnxEngine, renderer, sessionHost, rtManager);
            var builtInProfile = await onnxEngine.GetBuiltInDefaultProfileAsync();
            var formAnalysis = await engine.AnalyzePdfAsync(formPdfPath, builtInProfile);
            Assert.True(formAnalysis.IsSuccess, formAnalysis.Error?.Description);
            Assert.Contains(formAnalysis.Value.Candidates, c =>
                string.Equals(c.FigureNumber, "7.1", StringComparison.OrdinalIgnoreCase) &&
                (c.Caption?.Contains("Nested form caption", StringComparison.OrdinalIgnoreCase) ?? false));
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    private static byte[] BuildFormXObjectWithImageProcSetPdfBytes()
    {
        byte[] pageContent = Encoding.Latin1.GetBytes("q 1 0 0 1 0 0 cm /Fm1 Do Q\n");
        byte[] formContent = Encoding.Latin1.GetBytes(
            "q 240 0 0 160 80 420 cm /Im1 Do Q\nBT /F1 11 Tf 80 395 Td (Fig. 7.1 Nested form caption) Tj ET\n");
        byte[] rgb = new byte[8 * 8 * 3];
        using var zMs = new MemoryStream();
        using (var z = new ZLibStream(zMs, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(rgb, 0, rgb.Length);
        byte[] imgBytes = zMs.ToArray();

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Fm1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        Obj(4); W($"<< /Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /ProcSet [/PDF /Text /ImageB /ImageC /ImageI] /XObject << /Im1 6 0 R >> /Font << /F1 7 0 R >> >> /Length {formContent.Length} >>\nstream\n");
        pdf.Write(formContent, 0, formContent.Length);
        W("\nendstream\nendobj\n");
        Obj(5); W($"<< /Length {pageContent.Length} >>\nstream\n");
        pdf.Write(pageContent, 0, pageContent.Length);
        W("\nendstream\nendobj\n");
        Obj(6); W($"<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {imgBytes.Length} >>\nstream\n");
        pdf.Write(imgBytes, 0, imgBytes.Length);
        W("\nendstream\nendobj\n");
        Obj(7); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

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

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "melomg_rttest_" + Guid.NewGuid().ToString("N"));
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

public sealed class PdfPipelineHardeningTests
{
    [Fact]
    public async Task Bugs1_37_39_OnnxProtobufMetadataEmbeddedClassesPriorityAndDynamicInputSize()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var opts = new MeloberryStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var engine = new OnnxProtobufEngine();

            // Bug 1 + Bug 39: dynamic dims (0/symbolic) & no metadata_props -> EmbeddedClasses == null, imgsz1024 inferred
            var dynPath = Path.Combine(tempRoot, "custom_doclayout_imgsz1024.onnx");
            await File.WriteAllBytesAsync(dynPath, BuildMinimalOnnxModel(inputW: 0, inputH: 0, metadataProps: []));
            var dynRes = await engine.InspectAndValidateModelAsync(dynPath);
            Assert.True(dynRes.IsSuccess, dynRes.Error?.Description);
            Assert.Null(dynRes.Value.EmbeddedClasses);
            Assert.Equal(["figure", "diagram", "chart"], dynRes.Value.SupportedClasses);
            Assert.Equal(1024, dynRes.Value.InputWidth);
            Assert.Equal(1024, dynRes.Value.InputHeight);

            // Bug 37: melomg_classes takes priority over names even when names appears AFTER melomg_classes
            var prioPath = Path.Combine(tempRoot, "prio.onnx");
            await File.WriteAllBytesAsync(prioPath, BuildMinimalOnnxModel(640, 640, [
                ("melomg_classes", "diagram,chart"),
                ("names", "{0: 'title', 1: 'figure'}")
            ]));
            var prioRes = await engine.InspectAndValidateModelAsync(prioPath);
            Assert.True(prioRes.IsSuccess, prioRes.Error?.Description);
            Assert.Equal(["diagram", "chart"], prioRes.Value.EmbeddedClasses);
            Assert.Equal(["diagram", "chart"], prioRes.Value.SupportedClasses);
        }
        finally { TryDelete(tempRoot); }
    }

    [Fact]
    public void Bugs4_11_22_NativeSessionHost_ParsePythonDictClassNamesAndSafeDisposal()
    {
        // Bug 22: JSON-quoted keys and sparse indices preserve exact index positions
        var parsed = NativeOnnxRuntimeSessionHost.ParsePythonDictClassNames("""{"0": "title", "3": "figure", "5": "figure_caption"}""");
        Assert.NotNull(parsed);
        Assert.Equal(6, parsed!.Count);
        Assert.Equal("title", parsed[0]);
        Assert.Equal(string.Empty, parsed[1]);
        Assert.Equal(string.Empty, parsed[2]);
        Assert.Equal("figure", parsed[3]);
        Assert.Equal(string.Empty, parsed[4]);
        Assert.Equal("figure_caption", parsed[5]);

        // Bug 4 + Bug 11: Concurrent/repeated Dispose & Reset handles without throwing or deadlocking
        using var host = new NativeOnnxRuntimeSessionHost();
        host.UnloadAllForUninstall();
        host.Dispose();
        host.Dispose();
    }

    [Fact]
    public async Task Bugs6_8_9_17_38_44_RefreshSnapshot_RehydrateRenumber_ClearedNum_WalAndLintBounds()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var appData = Path.Combine(tempRoot, "appdata");
            var workDir = Path.Combine(tempRoot, "work");
            Directory.CreateDirectory(workDir);

            var pdfPath = Path.Combine(tempRoot, "chapter.pdf");
            await File.WriteAllBytesAsync(pdfPath, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            await using var sp = BuildProvider(appData);
            using var scope = sp.CreateScope();

            var ingest = scope.ServiceProvider.GetRequiredService<IngestPdfHandler>();
            var patch = scope.ServiceProvider.GetRequiredService<PatchTargetHandler>();
            var repo = scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>();
            var lint = scope.ServiceProvider.GetRequiredService<LintDocumentHandler>();

            var ingRes = await ingest.HandleAsync(new IngestPdfCommand(pdfPath, workDir, RetainDatabase: true, Offline: true));
            Assert.True(ingRes.IsSuccess);
            string docId = ingRes.Value.Id;
            string dbPath = ingRes.Value.DatabasePath!;

            // Bug 17: SQLite workspace DB and settings DB use WAL journal mode
            await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode;";
                Assert.Equal("wal", (await cmd.ExecuteScalarAsync())?.ToString()?.ToLowerInvariant());
            }

            // Bug 9: Clearing FigureNumber via patch num="" persists across SQLite reload
            var firstFig = ingRes.Value.Figures!.First(f => !string.IsNullOrWhiteSpace(f.Num));
            var clearRes = await patch.HandleAsync(new PatchTargetCommand(firstFig.Id, FigureNumber: ""));
            Assert.True(clearRes.IsSuccess);
            Assert.Null(clearRes.Value.FigureNumber);

            var reloadedAfterClear = await repo.FindDocumentAsync(docId);
            Assert.NotNull(reloadedAfterClear);
            var reloadedFig = reloadedAfterClear!.Document.FindFigure(firstFig.Id);
            Assert.NotNull(reloadedFig);
            Assert.Null(reloadedFig!.FigureNumber);
            Assert.Null(reloadedFig.NormalizedNumber);

            // Compacting SortIndex 1..N when database rows have gapped SortIndex values
            await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE DocumentFigures SET SortIndex = SortIndex + 10;";
                await cmd.ExecuteNonQueryAsync();
            }

            var rehydrated = await repo.FindDocumentAsync(docId);
            Assert.NotNull(rehydrated);
            Assert.Equal(
                Enumerable.Range(1, rehydrated!.Document.Figures.Count).ToArray(),
                rehydrated.Document.Figures.Select(f => f.Index).ToArray());

            // Bug 6: Modifying source PDF and running ingest --refresh updates Sha256Hash so check passes
            await File.AppendAllTextAsync(pdfPath, "\n% bug6-refresh-comment");
            var refreshRes = await ingest.HandleAsync(new IngestPdfCommand(docId, Refresh: true, Offline: true));
            Assert.True(refreshRes.IsSuccess);
            Assert.NotEqual(ingRes.Value.Sha256Hash, refreshRes.Value.Sha256Hash);

            var cleanLint = await lint.HandleAsync(new LintDocumentQuery(docId, Quiet: false, Verbose: true));
            Assert.True(cleanLint.IsSuccess);
            Assert.True(cleanLint.Value.IsClean);
            Assert.True(cleanLint.Value.SourcePdfVerified);
            Assert.Equal(refreshRes.Value.FigureCount, cleanLint.Value.CheckedFigureCount);

            // Bug 38 + Bug 44: Out-of-bounds caption box and mask are flagged as Lint.OutOfPageBounds; LintSeverity serializes lowercase
            var docForBounds = (await repo.FindDocumentAsync(docId))!.Document;
            var figId = docForBounds.Figures[0].Id;
            await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE DocumentFigures SET CaptionBboxX = 550, CaptionBboxY = 10, CaptionBboxW = 200, CaptionBboxH = 30 WHERE Id = $id;
                    INSERT INTO DocumentFigureMasks (FigureId, MaskIndex, BboxX, BboxY, BboxW, BboxH, LabelText, Style, ColorHex)
                    VALUES ($id, 1, 580, 750, 100, 100, 'OOBMask', 'solid', '#000000');
                    """;
                cmd.Parameters.AddWithValue("$id", figId);
                await cmd.ExecuteNonQueryAsync();
            }

            var oobLint = await lint.HandleAsync(new LintDocumentQuery(docId, Quiet: true));
            Assert.True(oobLint.IsSuccess);
            Assert.False(oobLint.Value.IsClean);
            Assert.Contains(oobLint.Value.Issues, i => i.Code == "Lint.OutOfPageBounds" && i.Message.Contains("Caption box"));
            Assert.Contains(oobLint.Value.Issues, i => i.Code == "Lint.OutOfPageBounds" && i.Message.Contains("Mask #1"));
            Assert.All(oobLint.Value.Issues, i => Assert.Equal(LintSeverity.Error, i.Severity)); // Quiet omits warnings

            string severityJson = JsonSerializer.Serialize(oobLint.Value.Issues[0]);
            Assert.Contains("\"Severity\":\"error\"", severityJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":1", severityJson, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public void Bugs7_14_24_25_34_38_DomainAndAddressingHardening()
    {
        // Bug 14: LooksLikeEntityIdAddress never treats .pdf paths or directory paths as entity IDs
        Assert.False(AddressResolver.LooksLikeEntityIdAddress("Doc_sample_ch2.pdf"));
        Assert.False(AddressResolver.LooksLikeEntityIdAddress("dir/Doc_123"));
        Assert.False(AddressResolver.LooksLikeEntityIdAddress(@"C:\work\Doc_123"));
        Assert.True(AddressResolver.LooksLikeEntityIdAddress("Doc_20261124_100000_001"));
        Assert.True(AddressResolver.LooksLikeEntityIdAddress("Doc_20261124_100000_001#2.1"));
        Assert.True(AddressResolver.LooksLikeEntityIdAddress("Fig_20261124_100000_002"));

        // Bug 24: Rounding-after-validation and finite checks
        Assert.False(BoundingBox.Create(-0.001, 10, 50, 50).IsSuccess);
        Assert.False(BoundingBox.Create(10, 10, 0.001, 50).IsSuccess);
        Assert.False(BoundingBox.Create(double.NaN, 10, 50, 50).IsSuccess);
        Assert.False(BoundingBox.Create(10, 10, double.PositiveInfinity, 50).IsSuccess);
        Assert.True(BoundingBox.Create(0, 0, 0.01, 0.01).IsSuccess);

        Assert.False(PdfPageInfo.Create(1, double.NaN, 792).IsSuccess);
        Assert.False(PdfPageInfo.Create(1, 0.001, 792).IsSuccess);

        // Bug 34: #Fig. 2.1 normalizes to 2.1
        Assert.Equal("2.1", FigureNumberNormalizer.NormalizeLookupNumber("#Fig. 2.1"));

        // Bug 25: Roman numeral lookup does not falsely expand; S-1 classifies as prefixed; SetFigureNumber("---") returns InvalidFigureNumber
        var doc = PdfDocument.Create(
            "Doc_vocab", "Vocab", "a.pdf", "a.pdf", new string('a', 64), "C:\\tmp", "m.onnx", 0.35, DateTimeOffset.UtcNow,
            [PdfPageInfo.Create(1, 612, 792).Value]).Value;
        var box = BoundingBox.Create(20, 20, 100, 100).Value;
        Assert.True(doc.AddFigure("Fig_1", 1, FigureCategory.Figure, box, 0.9, "Plate II Alpha", "Plate II", DetectionSource.Hybrid, vocabPrefix: "Plate", figureNumber: "II").IsSuccess);
        Assert.True(doc.AddFigure("Fig_2", 1, FigureCategory.Figure, box, 0.9, "Plate IV Beta", "Plate IV", DetectionSource.Hybrid, vocabPrefix: "Plate", figureNumber: "IV").IsSuccess);
        var (romanMatches, isSub) = doc.FindFiguresByNumber("I");
        Assert.Empty(romanMatches);
        Assert.False(isSub);

        var prefVocab = DocumentVocabulary.BuildFromEntries([("Fig.", "s-1"), ("Fig.", "s-2")]);
        Assert.Equal("prefixed", prefVocab.NumberingStyle);

        var badNum = doc.Figures[0].SetFigureNumber("---");
        Assert.False(badNum.IsSuccess);
        Assert.Equal("Figure.InvalidFigureNumber", badNum.Error!.Code);

        // Bug 7: n:2 never falls back to 1-based index even if document has 2+ figures
        var docNum = PdfDocument.Create(
            "Doc_num", "Num", "a.pdf", "a.pdf", new string('b', 64), "C:\\tmp", "m.onnx", 0.35, DateTimeOffset.UtcNow,
            [PdfPageInfo.Create(1, 612, 792).Value]).Value;
        Assert.True(docNum.AddFigure("Fig_A", 1, FigureCategory.Figure, box, 0.9, "Fig. 2.1 A", "Fig. 2.1", DetectionSource.Hybrid, vocabPrefix: "Fig.", figureNumber: "2.1").IsSuccess);
        Assert.True(docNum.AddFigure("Fig_B", 1, FigureCategory.Figure, box, 0.9, "Fig. 2.2 B", "Fig. 2.2", DetectionSource.Hybrid, vocabPrefix: "Fig.", figureNumber: "2.2").IsSuccess);
        Assert.False(AddressResolver.ResolveSelectors(docNum, ["n:2"]).IsSuccess);
        Assert.False(AddressResolver.ResolveSelectors(docNum, ["2"]).IsSuccess);

        // Bug 38: 3-level hierarchical figure numbers (1.2.1 -> 1.2.3 detects gap 1.2.2)
        Assert.True(FigureSequenceAnalyzer.TryParseSeriesOrdinal("1.2.3", out var seriesKey, out int ordinal));
        Assert.Equal("1.2.", seriesKey);
        Assert.Equal(3, ordinal);

        var doc3 = PdfDocument.Create(
            "Doc_hier3", "Hier3", "a.pdf", "a.pdf", new string('c', 64), "C:\\tmp", "m.onnx", 0.35, DateTimeOffset.UtcNow,
            [PdfPageInfo.Create(1, 612, 792).Value]).Value;
        Assert.True(doc3.AddFigure("Fig_1", 1, FigureCategory.Figure, box, 0.9, "Fig. 1.2.1 First", "Fig. 1.2.1", DetectionSource.Hybrid, vocabPrefix: "Fig.", figureNumber: "1.2.1").IsSuccess);
        Assert.True(doc3.AddFigure("Fig_2", 1, FigureCategory.Figure, box, 0.9, "Fig. 1.2.3 Third", "Fig. 1.2.3", DetectionSource.Hybrid, vocabPrefix: "Fig.", figureNumber: "1.2.3").IsSuccess);
        var hierReport = FigureSequenceAnalyzer.Analyze(doc3);
        Assert.Contains(hierReport.Anomalies, a => a.Code == "Anomaly.SequenceGap" && a.ExpectedNumber == "1.2.2");
    }

    [Fact]
    public async Task Bug15_MonotonicTimestampIdGenerator_CrossProcessMutexMonotonicity()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var opts = new MeloberryStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var g1 = new MonotonicTimestampIdGenerator(opts);
            var g2 = new MonotonicTimestampIdGenerator(opts);

            var tasks = Enumerable.Range(0, 20)
                .Select(i => Task.Run(() => (i % 2 == 0 ? g1 : g2).NewFigureId()))
                .ToArray();
            var ids = await Task.WhenAll(tasks);

            Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        }
        finally { TryDelete(tempRoot); }
    }

    [Fact]
    public async Task Bugs12_13_29_30_31_32_33_41_PdfParserHardening()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var opts = new MeloberryStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var onnx = new OnnxProtobufEngine();
            var engine = new HybridOnnxPdfIngestionEngine(onnx, new PdfiumPageRenderer());
            var profile = await onnx.GetBuiltInDefaultProfileAsync();

            // Bugs 12, 29, 30 (outline hijack), 31 (empty Form Do), 32 (indirect /Contents array), 33 (multiline bfrange + surrogate), 41:
            var complexPdfPath = Path.Combine(tempRoot, "complex_parser.pdf");
            await File.WriteAllBytesAsync(complexPdfPath, BuildComplexParserPdfBytes());

            var res = await engine.AnalyzePdfAsync(complexPdfPath, profile);
            Assert.True(res.IsSuccess, res.Error?.Description);
            Assert.Equal("True (Info) Title", res.Value.SuggestedTitle);

            // Only 1 real figure (empty Form XObject must NOT emit a phantom image placement), and Fig. 2.5 caption recovered after inline image BI..ID..EI
            var fig = Assert.Single(res.Value.Candidates, c => c.FigureNumber == "2.5");
            Assert.Contains("After inline image", fig.Caption ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            // Bug 13: Incremental /ObjStm update supersedes earlier object definition
            var incPdfPath = Path.Combine(tempRoot, "incremental_objstm.pdf");
            await File.WriteAllBytesAsync(incPdfPath, BuildIncrementalObjStmPdfBytes());
            var incRes = await engine.AnalyzePdfAsync(incPdfPath, profile);
            Assert.True(incRes.IsSuccess, incRes.Error?.Description);
            Assert.Equal("Updated Title From Later ObjStm", incRes.Value.SuggestedTitle);
        }
        finally { TryDelete(tempRoot); }
    }

    [Fact]
    public void Bugs40_42_CaptionLineLimitColumnIsolationAndTwoColumnReadingOrder()
    {
        // Bug 40: 8-line left-column caption is NOT truncated at 5 lines and does NOT absorb right-column prose
        var spans = new List<ParsedTextSpan>();
        double y = 300;
        for (int line = 0; line < 8; line++)
        {
            string text = line == 0
                ? "Fig. 2.2 Long textbook caption line 1"
                : $"Continuation line {line + 1} describing cellular morphology.";
            spans.Add(new ParsedTextSpan(40, y, 220, 9.0, text, 10.5));
            // Adjacent right-column body prose on every line
            spans.Add(new ParsedTextSpan(320, y, 240, 9.0, $"Right column prose {line + 1} that must not bleed.", 10.5));
            y += 11.5;
        }

        var anchors = CaptionAnchorMatcher.ExtractPageCaptionAnchors(spans, 612, 792);
        var cap = Assert.Single(anchors);
        Assert.Contains("Continuation line 8", cap.Text);
        Assert.DoesNotContain("Right column prose", cap.Text);

        // Bug 42: Two-column page reading order puts left-column before right-column and orders series ascending
        var c231 = new DetectedFigureCandidate(29, FigureCategory.Figure, new BoundingBox(320, 60, 220, 140), 0.9, "Fig. 2.31 Right top", "Fig. 2.31", DetectionSource.Hybrid, null, "Fig.", "2.31");
        var c230 = new DetectedFigureCandidate(29, FigureCategory.Figure, new BoundingBox(40, 120, 220, 140), 0.9, "Fig. 2.30 Left lower", "Fig. 2.30", DetectionSource.Hybrid, null, "Fig.", "2.30");
        var ordered = PageFigureDetector.AbsorbContainedSubFigures([c231, c230], pageWidthPts: 612);
        Assert.Equal(["2.30", "2.31"], ordered.Select(c => c.FigureNumber ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task Bugs16_21_35_36_43_ResilientScanProjectConflictStandardCleanupSingleFiltersAndOfflinePrecision()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var appData = Path.Combine(tempRoot, "appdata");
            var workDir = Path.Combine(tempRoot, "work");
            var projDir = Path.Combine(tempRoot, "proj_one");
            Directory.CreateDirectory(workDir);
            Directory.CreateDirectory(projDir);

            var pdf1 = Path.Combine(tempRoot, "one.pdf");
            var pdf2 = Path.Combine(tempRoot, "two.pdf");
            await File.WriteAllBytesAsync(pdf1, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());
            await File.WriteAllBytesAsync(pdf2, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            await using var sp = BuildProvider(appData);
            using var scope = sp.CreateScope();

            var ingest = scope.ServiceProvider.GetRequiredService<IngestPdfHandler>();
            var get = scope.ServiceProvider.GetRequiredService<GetTargetHandler>();

            // Bug 21: Second --project ingest into same project directory fails with Project.AlreadyExists
            var p1 = await ingest.HandleAsync(new IngestPdfCommand(pdf1, projDir, ProjectMode: true, Offline: true));
            Assert.True(p1.IsSuccess);
            var p2 = await ingest.HandleAsync(new IngestPdfCommand(pdf2, projDir, ProjectMode: true, Offline: true));
            Assert.False(p2.IsSuccess);
            Assert.Equal("Project.AlreadyExists", p2.Error!.Code);
            Assert.Single(Directory.GetFiles(projDir, "Doc_*.db"));

            // Bug 36: Single-figure get rejects --page / --category / --min-conf
            string figId = p1.Value.Figures![0].Id;
            var badSingle = await get.HandleAsync(new GetTargetQuery(figId, ViewMode.Outline, PageNumber: 1));
            Assert.False(badSingle.IsSuccess);
            Assert.Equal("Cli.InvalidArgs", badSingle.Error!.Code);

            // Bug 35: Standard ingest does not leave orphaned workspace directory on validation failure (e.g. empty/invalid confidence)
            var orphanCheckDir = Path.Combine(tempRoot, "orphan_check");
            Directory.CreateDirectory(orphanCheckDir);
            var badIng = await ingest.HandleAsync(new IngestPdfCommand(pdf2, orphanCheckDir, ConfidenceThreshold: 9.9, Offline: true));
            Assert.False(badIng.IsSuccess);
            Assert.Empty(Directory.GetDirectories(orphanCheckDir));

            // Bug 16: Listing documents in root with nested workspaces succeeds cleanly
            var listItems = await scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>()
                .ListDocumentsAsync(tempRoot);
            Assert.Contains(listItems, d => d.DocumentId == p1.Value.Id);

            // Bug 43: Offline fallback ignores pure prose pages with decorative thin boxes
            var prosePdf = Path.Combine(tempRoot, "prose_only.pdf");
            await File.WriteAllBytesAsync(prosePdf, BuildProseBoxOnlyPdfBytes());
            var proseIng = await ingest.HandleAsync(new IngestPdfCommand(prosePdf, workDir, Offline: true));
            Assert.True(proseIng.IsSuccess);
            Assert.Equal(0, proseIng.Value.FigureCount);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(tempRoot);
        }
    }

    private static byte[] BuildComplexParserPdfBytes()
    {
        // Tests Bug 12 (grandparent /Resources), Bug 29 & 41 (BI..ID..EI with '[' and '<'), Bug 30 (Outline /Title vs /Info /Title),
        // Bug 31 (empty Form XObject Do), Bug 32 (indirect /Contents array), Bug 33 (multiline beginbfrange + unpaired surrogate).
        byte[] rgb = new byte[8 * 8 * 3];
        using var zMs = new MemoryStream();
        using (var z = new ZLibStream(zMs, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(rgb, 0, rgb.Length);
        byte[] imgBytes = zMs.ToArray();

        // Stream 1: empty Form Do + real image placement + valid 1x1 inline image
        byte[] s1 = Encoding.Latin1.GetBytes(
            "q 100 0 0 100 50 50 cm /FmEmpty Do Q\n" +
            "q 240 0 0 160 80 420 cm /Im1 Do Q\n" +
            "q 10 0 0 10 10 10 cm BI /W 1 /H 1 /CS /G /BPC 8 ID X EI Q\n");
        // Stream 2: caption text encoded using ToUnicode CMap where <01>='F', <02>='i', <03>='g'
        byte[] s2 = Encoding.Latin1.GetBytes(
            "BT /F1 11 Tf 80 395 Td [<010203> (. 2.5 After inline image)] TJ ET\n");

        byte[] cmapBytes = Encoding.Latin1.GetBytes(
            "/CIDInit /ProcSet findresource begin\n" +
            "12 dict begin begincmap\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
            "1 beginbfrange\n" +
            "<01> <03> [<0046> <0069> <0067>]\n" +
            "endbfrange\n" +
            "endcmap CMapName currentdict /CMap defineresource pop end end\n");

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }

        Obj(1); W("<< /Type /Catalog /Pages 2 0 R /Outlines 11 0 R >>\nendobj\n");
        // Grandparent /Pages holds /Resources (Bug 12)
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] /Resources << /XObject << /Im1 7 0 R /FmEmpty 8 0 R >> /Font << /F1 9 0 R >> >> >>\nendobj\n");
        // Intermediate /Pages parent
        Obj(3); W("<< /Type /Pages /Parent 2 0 R /Kids [4 0 R] /Count 1 >>\nendobj\n");
        // Page points to indirect /Contents array object 5 (Bug 32)
        Obj(4); W("<< /Type /Page /Parent 3 0 R /Contents 5 0 R >>\nendobj\n");
        Obj(5); W("[6 0 R 12 0 R]\nendobj\n");
        Obj(6); W($"<< /Length {s1.Length} >>\nstream\n"); pdf.Write(s1); W("\nendstream\nendobj\n");
        Obj(7); W($"<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {imgBytes.Length} >>\nstream\n"); pdf.Write(imgBytes); W("\nendstream\nendobj\n");
        // Empty Form XObject (StreamLength == 0) (Bug 31)
        Obj(8); W("<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Length 0 >>\nstream\n\nendstream\nendobj\n");
        Obj(9); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 10 0 R >>\nendobj\n");
        Obj(10); W($"<< /Length {cmapBytes.Length} >>\nstream\n"); pdf.Write(cmapBytes); W("\nendstream\nendobj\n");
        // Outline node with decoy /Title (Bug 30)
        Obj(11); W("<< /Type /Outlines /Title (Bookmark Decoy Title) /First 11 0 R >>\nendobj\n");
        Obj(12); W($"<< /Length {s2.Length} >>\nstream\n"); pdf.Write(s2); W("\nendstream\nendobj\n");
        // Real /Info object referenced by trailer (Bug 30)
        Obj(13); W("<< /Title (True \\(Info\\) Title) >>\nendobj\n");

        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R /Info 13 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static byte[] BuildIncrementalObjStmPdfBytes()
    {
        byte[] content = Encoding.Latin1.GetBytes("BT /F1 11 Tf 80 700 Td (Hello) Tj ET\n");
        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.6\n");
        var offs = new long[6];
        offs[1] = pdf.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offs[2] = pdf.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        offs[3] = pdf.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>\nendobj\n");
        offs[4] = pdf.Position; W($"4 0 obj\n<< /Length {content.Length} >>\nstream\n"); pdf.Write(content); W("\nendstream\nendobj\n");
        offs[5] = pdf.Position; W("5 0 obj\n<< /Title (Old Title) >>\nendobj\n");
        long xref1 = pdf.Position;
        W("xref\n0 6\n0000000000 65535 f \n");
        for (int i = 1; i <= 5; i++) W($"{offs[i]:D10} 00000 n \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R /Info 5 0 R >>\nstartxref\n{xref1}\n%%EOF\n");

        // Incremental revision updating object 5 (/Info /Title)
        long newObj5Off = pdf.Position;
        W("5 0 obj\n<< /Title (Updated Title From Later ObjStm) >>\nendobj\n");
        long xref2 = pdf.Position;
        W($"xref\n5 1\n{newObj5Off:D10} 00000 n \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R /Info 5 0 R /Prev {xref1} >>\nstartxref\n{xref2}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static byte[] BuildProseBoxOnlyPdfBytes()
    {
        string content =
            "1 w 50 500 500 180 re S\n" +
            "BT /F1 11 Tf 60 650 Td (Key concepts of cellular injury and adaptive responses in pathology.) Tj ET\n" +
            "BT /F1 11 Tf 60 630 Td (Cells adapt to stress by hypertrophy, hyperplasia, atrophy, or metaplasia.) Tj ET\n" +
            "BT /F1 11 Tf 60 610 Td (Irreversible injury leads to necrosis or apoptosis depending on stimuli.) Tj ET\n" +
            "BT /F1 11 Tf 60 590 Td (Additional prose commentary without any diagram or figure content.) Tj ET\n";
        byte[] contentBytes = Encoding.Latin1.GetBytes(content);

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {contentBytes.Length} >>\nstream\n"); pdf.Write(contentBytes); W("\nendstream\nendobj\n");
        Obj(5); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static byte[] BuildMinimalOnnxModel(int inputW, int inputH, (string Key, string Value)[] metadataProps)
    {
        static void WriteVarint(Stream s, ulong v) { while (v >= 0x80) { s.WriteByte((byte)((v & 0x7F) | 0x80)); v >>= 7; } s.WriteByte((byte)v); }
        static void WriteVarintField(Stream s, int fn, ulong v) { WriteVarint(s, (ulong)((fn << 3) | 0)); WriteVarint(s, v); }
        static void WriteLengthField(Stream s, int fn, byte[] payload) { WriteVarint(s, (ulong)((fn << 3) | 2)); WriteVarint(s, (ulong)payload.Length); s.Write(payload, 0, payload.Length); }
        static void WriteStringField(Stream s, int fn, string val) => WriteLengthField(s, fn, Encoding.UTF8.GetBytes(val));

        static byte[] EncodeValueInfo(string name, long[] dims)
        {
            using var shapeMs = new MemoryStream();
            foreach (var d in dims)
            {
                using var dimMs = new MemoryStream();
                if (d > 0) WriteVarintField(dimMs, 1, (ulong)d);
                else WriteStringField(dimMs, 2, "dyn");
                WriteLengthField(shapeMs, 1, dimMs.ToArray());
            }
            using var ttMs = new MemoryStream();
            WriteVarintField(ttMs, 1, 1);
            WriteLengthField(ttMs, 2, shapeMs.ToArray());
            using var tMs = new MemoryStream();
            WriteLengthField(tMs, 1, ttMs.ToArray());
            using var viMs = new MemoryStream();
            WriteStringField(viMs, 1, name);
            WriteLengthField(viMs, 2, tMs.ToArray());
            return viMs.ToArray();
        }

        using var graphMs = new MemoryStream();
        WriteStringField(graphMs, 2, "test_graph");
        WriteLengthField(graphMs, 11, EncodeValueInfo("images", [1, 3, inputH, inputW]));
        WriteLengthField(graphMs, 12, EncodeValueInfo("output0", [1, 10, 6]));

        using var opsetMs = new MemoryStream();
        WriteStringField(opsetMs, 1, "");
        WriteVarintField(opsetMs, 2, 17);

        using var modelMs = new MemoryStream();
        WriteVarintField(modelMs, 1, 9);
        WriteStringField(modelMs, 2, "unit-test");
        WriteLengthField(modelMs, 7, graphMs.ToArray());
        WriteLengthField(modelMs, 8, opsetMs.ToArray());

        foreach (var (k, v) in metadataProps)
        {
            using var metaMs = new MemoryStream();
            WriteStringField(metaMs, 1, k);
            WriteStringField(metaMs, 2, v);
            WriteLengthField(modelMs, 14, metaMs.ToArray());
        }
        return modelMs.ToArray();
    }

    private static ServiceProvider BuildProvider(string appDataDir)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = appDataDir);
        return services.BuildServiceProvider();
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "melomg_reg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
