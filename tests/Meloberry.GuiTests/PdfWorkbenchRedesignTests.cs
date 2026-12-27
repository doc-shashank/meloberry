using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Hosting;
using Meloberry.Infrastructure.Pdf;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class PdfWorkbenchRedesignTests
{
    private sealed class CapturingTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived;
        public ConcurrentQueue<(string EventName, object? Payload)> PostedEvents { get; } = new();
        public void PostMessage(string json) { }
        public void PostEvent(string eventName, object? payload) => PostedEvents.Enqueue((eventName, payload));
        public void SimulateInbound(string json) => MessageReceived?.Invoke(json);
    }

    private sealed class StubShellBridge : IShellWindowBridge
    {
        public bool IsMaximized => false;
        public string? NextFolder { get; set; }
        public void Minimize() { }
        public bool ToggleMaximize() => false;
        public void Close() { }
        public void BeginDragMove() { }
        public void SetTheme(string theme) { }
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => null;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => null;
        public string? ShowFolderDialog(string? title) => NextFolder;
        public bool OpenInExplorer(string path) => true;
        public bool OpenFile(string path) => true;
    }

    private sealed class DynamicMapHttpHandler(Func<string, byte[]?> resolver) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            var bytes = resolver(url);
            if (bytes is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            var content = new ByteArrayContent(bytes);
            content.Headers.ContentLength = bytes.LongLength;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class CapturingStandalonePdfPort : IPdfFigureExtractionPort
    {
        public List<PdfExtractRequest> ExtractRequests { get; } = [];
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                true, "cpu", "onnxruntime-cpu", "1.20.1", string.Empty, "heuristic-fallback", string.Empty, false, string.Empty, 0)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, bool refresh = false, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                "Doc_wb", "Workbench PDF", workspaceDirectory, pdfPath, 1, 2, "heuristic-fallback", 0.35, "managed-fallback", [])));

        public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            ExtractRequests.Add(request);
            var outDir = string.IsNullOrWhiteSpace(request.OutputDirectory) ? Path.GetTempPath() : request.OutputDirectory!;
            Directory.CreateDirectory(outDir);
            var imgPath = Path.Combine(outDir, $"fig_{ExtractRequests.Count}.png");
            await TestAssets.WritePngAsync(imgPath);
            return Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(
            [
                new PdfExtractedFigureDto(
                    FigureId: request.Target,
                    PageNumber: 1,
                    ImagePath: imgPath,
                    PixelWidth: 320,
                    PixelHeight: 200,
                    Caption: "Captured Figure",
                    Label: "Fig. 1.1",
                    FigureNumber: "1.1",
                    Masks: [new NormalizedMaskBoxDto(0, 0.1, 0.2, 0.3, 0.1, "Aorta", "solid")],
                    Category: "figure")
            ]);
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([]));
    }

    private static (ServiceProvider Provider, RpcRouter Router, CapturingTransport Transport, StubShellBridge Shell) CreateHost(
        WorkspaceTestFixture fixture,
        Action<IServiceCollection>? overrides = null)
    {
        var transport = new CapturingTransport();
        var shell = new StubShellBridge();
        var services = new ServiceCollection();
        services.AddMeloberryGui(opts =>
        {
            opts.AppDataDirectory = fixture.AppDataDir;
            opts.InitialWorkspaceDirectory = fixture.WorkDir;
        });
        services.AddSingleton<IWebMessageTransport>(transport);
        services.AddSingleton<IShellWindowBridge>(shell);
        overrides?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        return (provider, provider.GetRequiredService<RpcRouter>(), transport, shell);
    }

    private static async Task<JsonElement> CallRpcAsync(RpcRouter router, string method, object? parameters = null)
    {
        var reqJson = JsonSerializer.Serialize(new { id = Guid.NewGuid().ToString("N"), method, @params = parameters }, RpcJson.Options);
        var resp = await router.DispatchAsync(reqJson);
        var serialized = JsonSerializer.Serialize(resp, RpcJson.Options);
        using var doc = JsonDocument.Parse(serialized);
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task PdfModelCatalogRpc_ListsCuratedModelsAndBuiltInGeometricWithActiveSelection()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_model_catalog");
        var (provider, router, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var res = await CallRpcAsync(router, "pdf.model.catalog");
            Assert.True(res.GetProperty("ok").GetBoolean(), res.GetRawText());

            var data = res.GetProperty("data");
            var models = data.GetProperty("models").EnumerateArray().ToList();
            var ids = models.Select(m => m.GetProperty("id").GetString()).ToList();

            Assert.Contains("doclayout-yolo-docstructbench", ids);
            Assert.Contains("doclayout-yolo-doclaynet", ids);
            Assert.Contains("doclayout-yolo-dynamic", ids);
            Assert.Contains("builtin-geometric", ids);

            var builtIn = models.Single(m => m.GetProperty("id").GetString() == "builtin-geometric");
            Assert.True(builtIn.GetProperty("isBuiltInFallback").GetBoolean());
            Assert.True(builtIn.GetProperty("isInstalled").GetBoolean());

            var docLayNet = models.Single(m => m.GetProperty("id").GetString() == "doclayout-yolo-doclaynet");
            var artifacts = docLayNet.GetProperty("artifacts").EnumerateArray().ToList();
            Assert.True(artifacts.Count >= 2, "DocLayNet curated entry must define multi-file sidecar bundle artifacts (.onnx + .onnx.data/.names.json).");
            Assert.Contains(artifacts, a => (a.GetProperty("fileName").GetString() ?? "").EndsWith(".onnx", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(artifacts, a => (a.GetProperty("fileName").GetString() ?? "").EndsWith(".names.json", StringComparison.OrdinalIgnoreCase));

            Assert.True(data.TryGetProperty("activeModel", out _));
        }
    }

    [Fact]
    public async Task PdfModelSelectCatalogRpc_DownloadsMultiFileSidecarBundle_VerifiesSha256_StreamsProgress_AndRollsBackOnMismatch()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_model_bundle_download");
        byte[] validOnnxBytes = BuildSyntheticOnnxBytes();
        byte[] externalWeights = Encoding.UTF8.GetBytes("SYNTHETIC_EXTERNAL_WEIGHTS_BLOB");
        byte[] namesJson = Encoding.UTF8.GetBytes("""{"0":"Caption","1":"Picture","2":"Table","3":"Formula"}""");

        using var httpHandler = new DynamicMapHttpHandler(url =>
        {
            if (url.EndsWith(".onnx.data", StringComparison.OrdinalIgnoreCase)) return externalWeights;
            if (url.EndsWith(".names.json", StringComparison.OrdinalIgnoreCase)) return namesJson;
            if (url.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)) return validOnnxBytes;
            return null;
        });

        // 1. Strict pinned SHA-256 mismatch must fail and leave zero partial/orphaned files on disk.
        var (providerStrict, routerStrict, _, _) = CreateHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton(new PdfInfrastructureOptions
            {
                AppDataDirectory = fixture.AppDataDir,
                VerifyNativeLoadOnInstall = false,
                RequirePinnedSha256 = true,
                HttpMessageHandlerOverride = httpHandler
            }));
        });

        await using (providerStrict)
        {
            var badSelect = await CallRpcAsync(routerStrict, "pdf.model.selectCatalog", new { catalogModelId = "doclayout-yolo-doclaynet" });
            Assert.False(badSelect.GetProperty("ok").GetBoolean(), "Mismatched SHA-256 bundle download must fail.");

            var modelsDir = Path.Combine(fixture.AppDataDir, "onnx", "models");
            if (Directory.Exists(modelsDir))
            {
                Assert.Empty(Directory.GetFiles(modelsDir, "*", SearchOption.AllDirectories));
            }
        }

        // 2. When SHA-256 verification succeeds (unpinned test mode with synthetic bundle), all sidecar files download atomically, progress streams, and model activates.
        var (providerOk, routerOk, transportOk, _) = CreateHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton(new PdfInfrastructureOptions
            {
                AppDataDirectory = fixture.AppDataDir,
                VerifyNativeLoadOnInstall = false,
                RequirePinnedSha256 = false,
                HttpMessageHandlerOverride = httpHandler
            }));
        });

        await using (providerOk)
        {
            var okSelect = await CallRpcAsync(routerOk, "pdf.model.selectCatalog", new { catalogModelId = "doclayout-yolo-doclaynet" });
            Assert.True(okSelect.GetProperty("ok").GetBoolean(), okSelect.GetRawText());
            var modelData = okSelect.GetProperty("data");
            Assert.Equal("doclayout-yolo-doclaynet", modelData.GetProperty("catalogModelId").GetString());
            Assert.False(modelData.GetProperty("isBuiltIn").GetBoolean());
            Assert.Contains(transportOk.PostedEvents, e => e.EventName == "pdf.progress");

            // Selecting built-in geometric switches immediately without network.
            var geoSelect = await CallRpcAsync(routerOk, "pdf.model.selectCatalog", new { catalogModelId = "builtin-geometric" });
            Assert.True(geoSelect.GetProperty("ok").GetBoolean(), geoSelect.GetRawText());
            Assert.True(geoSelect.GetProperty("data").GetProperty("isBuiltIn").GetBoolean());
            Assert.Equal("builtin-geometric", geoSelect.GetProperty("data").GetProperty("catalogModelId").GetString());
        }
    }

    [Fact]
    public async Task PdfModelResetRpc_AlwaysResetsToBuiltInGeometric_AndReturnsCatalogModelId()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_model_reset");
        var (provider, router, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var res = await CallRpcAsync(router, "pdf.model.reset", new { });
            Assert.True(res.GetProperty("ok").GetBoolean(), res.GetRawText());
            var data = res.GetProperty("data");
            Assert.True(data.GetProperty("isBuiltIn").GetBoolean());
            Assert.Equal("heuristic-fallback", data.GetProperty("modelName").GetString());
            Assert.Equal("builtin-geometric", data.GetProperty("catalogModelId").GetString());
        }
    }

    [Fact]
    public async Task PdfBatchApplyRpc_ForwardsFullExtractionOptions_AndEquationTopic_ForStandaloneSendToSession()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_batch_standalone_send");
        var fakePort = new CapturingStandalonePdfPort();
        var (provider, router, _, _) = CreateHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });

        await using (provider)
        {
            var createRes = await CallRpcAsync(router, "session.create", new
            {
                title = "Standalone Target Session",
                subject = "Physics",
                topic = "Mechanics"
            });
            Assert.True(createRes.GetProperty("ok").GetBoolean(), createRes.GetRawText());
            var wsDir = createRes.GetProperty("data").GetProperty("storageDirectory").GetString()!;

            var batchRes = await CallRpcAsync(router, "pdf.workbench.batchApplyToSpec", new
            {
                workspacePath = wsDir,
                format = "jpg",
                dpi = 300,
                obfuscateLabels = true,
                emitCoords = true,
                includeCaption = true,
                tightLabelMasks = true,
                maskStyle = "blur",
                maskColorHex = "#223344",
                splitPanels = true,
                preserveVectors = true,
                tableFormat = "both",
                items = new object[]
                {
                    new { figureId = "Doc_wb#f1", specTopic = "image" },
                    new { figureId = "Doc_wb#f2", specTopic = "equation", equationLatex = "F = ma", preferEquationImage = false }
                }
            });

            Assert.True(batchRes.GetProperty("ok").GetBoolean(), batchRes.GetRawText());
            Assert.Equal(2, batchRes.GetProperty("data").GetProperty("addedCount").GetInt32());
            Assert.Equal(2, fakePort.ExtractRequests.Count);

            var imgReq = fakePort.ExtractRequests[0];
            Assert.Equal("jpg", imgReq.Format);
            Assert.Equal(300, imgReq.Dpi);
            Assert.True(imgReq.ObfuscateAllLabels);
            Assert.True(imgReq.EmitCoords);
            Assert.True(imgReq.IncludeCaption);
            Assert.True(imgReq.TightLabelMasks);
            Assert.Equal("blur", imgReq.ObfuscateStyle);
            Assert.Equal("#223344", imgReq.ObfuscateColorHex);
            Assert.True(imgReq.SplitPanels);
            Assert.True(imgReq.PreserveVectors);
            Assert.Equal("both", imgReq.TableFormat);
        }
    }

    [Fact]
    public void GuiWebAssets_VerifyDirectLandingEntry_ModelSelector_OpenFolderExport_AndDeclutteredWorkbench()
    {
        var repoRoot = FindRepoRoot();
        var webAssets = Path.Combine(repoRoot, "src", "apps", "Meloberry.Gui", "WebAssets");

        var homeJs = File.ReadAllText(Path.Combine(webAssets, "js", "domains", "home-library", "home-view.js"));
        var mainJs = File.ReadAllText(Path.Combine(webAssets, "js", "main.js"));
        var wbJs = File.ReadAllText(Path.Combine(webAssets, "js", "domains", "pdf-workbench", "workbench-controller.js"));
        var settingsJs = File.ReadAllText(Path.Combine(webAssets, "js", "domains", "shell", "settings-modal.js"));
        var liveEventsJs = File.ReadAllText(Path.Combine(webAssets, "js", "domains", "shell", "live-events.js"));
        var wbCss = File.ReadAllText(Path.Combine(webAssets, "styles", "pdf-workbench.css"));

        // 1. Direct PDF Workbench action card on Landing Page.
        Assert.Contains("homeActPdfWorkbench", homeJs);
        Assert.Contains("ui/pdf-file", homeJs);
        Assert.Contains("pdf-workbench", mainJs);

        // 2. Curated Model Selector dropdown in both Workbench and Settings (replacing old read-only path box).
        Assert.Contains("pdf.model.catalog", wbJs);
        Assert.Contains("pdf.model.selectCatalog", wbJs);
        Assert.Contains("pdf.model.catalog", settingsJs);
        Assert.Contains("pdf.model.selectCatalog", settingsJs);
        Assert.DoesNotContain("id=\"spdfModelPath\"", settingsJs);

        // 3. Shared progress broadcasting so Settings receives model download progress.
        Assert.Contains("pdf-progress", liveEventsJs);

        // 4. Standalone Export Asset uses shell.dialog.openFolder and Send to Session uses session.list / session.create.
        Assert.Contains("shell.dialog.openFolder", wbJs);
        Assert.Contains("session.list", wbJs);
        Assert.Contains("session.create", wbJs);

        // 5. Decluttered layout: no stacked sourcebar, collapsible panels, mutually exclusive popovers, non-blocking re-index prompt, floating zoom bar.
        Assert.DoesNotContain("pdf-wb-sourcebar", wbJs);
        Assert.Contains("leftRailCollapsed", wbJs);
        Assert.Contains("rightInspectorCollapsed", wbJs);
        Assert.Contains("activePopover", wbJs);
        Assert.Contains("Re-index", wbJs);
        Assert.Contains("pdf-wb-zoom-float", wbCss);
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
        throw new InvalidOperationException("Could not locate Meloberry.sln.");
    }

    private static byte[] BuildSyntheticOnnxBytes()
    {
        using var graphMs = new MemoryStream();
        WriteStringField(graphMs, 2, "test_doclaynet");
        WriteLengthField(graphMs, 11, EncodeValueInfo("images", [1, 3, 1024, 1024]));
        WriteLengthField(graphMs, 12, EncodeValueInfo("detections", [1, 64, 6]));

        using var opsetMs = new MemoryStream();
        WriteStringField(opsetMs, 1, "");
        WriteVarintField(opsetMs, 2, 17);

        using var modelMs = new MemoryStream();
        WriteVarintField(modelMs, 1, 9);
        WriteStringField(modelMs, 2, "meloberry-gui-test");
        WriteLengthField(modelMs, 7, graphMs.ToArray());
        WriteLengthField(modelMs, 8, opsetMs.ToArray());
        return modelMs.ToArray();
    }

    private static byte[] EncodeValueInfo(string name, long[] dims)
    {
        using var shapeMs = new MemoryStream();
        foreach (var d in dims)
        {
            using var dm = new MemoryStream();
            WriteVarintField(dm, 1, (ulong)d);
            WriteLengthField(shapeMs, 1, dm.ToArray());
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
}
