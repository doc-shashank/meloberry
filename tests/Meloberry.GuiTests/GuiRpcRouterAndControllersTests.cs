using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Gui.Hosting;
using Meloberry.Gui.Windowing;
using Meloberry.Infrastructure.AgentBridge;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.WebApp;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class GuiRpcRouterAndControllersTests
{
    private sealed class MockWebMessageTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived;
        public ConcurrentQueue<string> PostedMessages { get; } = new();
        public ConcurrentQueue<(string EventName, object? Payload)> PostedEvents { get; } = new();

        public void PostMessage(string json) => PostedMessages.Enqueue(json);

        public void PostEvent(string eventName, object? payload) => PostedEvents.Enqueue((eventName, payload));

        public void SimulateInbound(string json) => MessageReceived?.Invoke(json);
    }

    private sealed class MockShellWindowBridge : IShellWindowBridge
    {
        public int MinimizeCount { get; private set; }
        public int CloseCount { get; private set; }
        public int DragCount { get; private set; }
        public string? LastTheme { get; private set; }
        public bool IsMaximized { get; private set; }
        public string? NextOpenFile { get; set; }
        public string? NextSaveFile { get; set; }
        public string? NextFolder { get; set; }
        public List<string> OpenedPaths { get; } = [];
        public List<string> OpenedFiles { get; } = [];

        public void Minimize() => MinimizeCount++;
        public bool ToggleMaximize() => IsMaximized = !IsMaximized;
        public void Close() => CloseCount++;
        public void BeginDragMove() => DragCount++;
        public void SetTheme(string theme) => LastTheme = theme;
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => NextOpenFile;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => NextSaveFile;
        public string? ShowFolderDialog(string? title) => NextFolder;
        public bool OpenInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                return false;
            OpenedPaths.Add(path);
            return true;
        }

        public bool OpenFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                return false;
            OpenedFiles.Add(path);
            return true;
        }
    }

    private sealed class MockAssetPreviewHost : IAssetPreviewHost
    {
        public string? MappedDirectory { get; private set; }

        public string? MapAssetDirectory(string directoryPath)
        {
            if (!Directory.Exists(directoryPath)) return null;
            MappedDirectory = Path.GetFullPath(directoryPath);
            return "https://assets.meloberry.local/";
        }

        public string? BuildAssetUrl(string filePath)
        {
            if (!File.Exists(filePath)) return null;
            return $"https://assets.meloberry.local/{Uri.EscapeDataString(Path.GetFileName(filePath))}";
        }
    }

    private sealed class StubStreamingPdfPort : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                false, "none", "managed-fallback", null, "C:\\temp\\runtime", "builtin", "C:\\temp\\builtin.onnx", false, "C:\\temp\\pretrained.onnx", 0)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default)
        {
            onProgress?.Invoke($"Downloading {provider} runtime...");
            onProgress?.Invoke("Verifying SHA-256...");
            return Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                true, provider, provider, "1.20.1", "C:\\temp\\runtime", "pretrained", "C:\\temp\\pretrained.onnx", includeModel, "C:\\temp\\pretrained.onnx", 1024)));
        }

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, bool refresh = false, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                "Doc_stub", "Stub PDF", workspaceDirectory, pdfPath, 1, 0, "builtin", confidenceOverride ?? 0.35, "managed-fallback", [])));

        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Success([]));

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([]));
    }

    private sealed class StubDetailedPdfPort(string outputDir) : IPdfFigureExtractionPort
    {
        public PdfExtractRequest? LastExtractRequest { get; private set; }
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                true, "directml", "directml", "2.4.1", outputDir, "pretrained", Path.Combine(outputDir, "model.onnx"), true, Path.Combine(outputDir, "model.onnx"), 2048)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default)
        {
            onProgress?.Invoke($"Installing {provider}...");
            return GetRuntimeStatusAsync(ct);
        }

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, bool refresh = false, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                DocumentId: "Doc_detailed",
                Title: Path.GetFileNameWithoutExtension(pdfPath),
                WorkspaceDirectory: workspaceDirectory,
                StoredPdfPath: pdfPath,
                PageCount: 10,
                FigureCount: 2,
                ModelName: "pretrained",
                ConfidenceThreshold: confidenceOverride ?? 0.35,
                InferenceEngine: "directml",
                Figures:
                [
                    new PdfDocumentFigureOutlineDto(0, "fig_1", "Figure 12.4", 3, "diagram", "Figure 12.4", "Cardiac cycle pressure curves"),
                    new PdfDocumentFigureOutlineDto(1, "fig_unnumbered", null, 5, "chart", "fig_unnumbered", "Ventricular volume loop")
                ])));

        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            LastExtractRequest = request;
            var targetDir = string.IsNullOrWhiteSpace(request.OutputDirectory) ? outputDir : request.OutputDirectory!;
            Directory.CreateDirectory(targetDir);
            var imgPath = Path.Combine(targetDir, "figure_12_4.png");
            File.WriteAllBytes(imgPath, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
            return Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(
            [
                new PdfExtractedFigureDto(
                    FigureId: "fig_1",
                    PageNumber: 3,
                    ImagePath: imgPath,
                    PixelWidth: 1,
                    PixelHeight: 1,
                    Caption: "Cardiac cycle pressure curves",
                    Label: "Figure 12.4",
                    FigureNumber: "Figure 12.4",
                    Masks: [])
            ]));
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success(
            [
                new NormalizedMaskBoxDto(0, 0.1, 0.2, 0.3, 0.15, "Aorta", "solid")
            ]));
    }

    private static (ServiceProvider Provider, RpcRouter Router, MockWebMessageTransport Transport, MockShellWindowBridge Window) CreateGuiHost(
        WorkspaceTestFixture fixture,
        Action<IServiceCollection>? overrides = null)
    {
        var transport = new MockWebMessageTransport();
        var window = new MockShellWindowBridge();

        var services = new ServiceCollection();
        services.AddMeloberryGui(opts =>
        {
            opts.AppDataDirectory = fixture.AppDataDir;
            opts.InitialWorkspaceDirectory = fixture.WorkDir;
        });
        services.AddSingleton<IWebMessageTransport>(transport);
        services.AddSingleton<IShellWindowBridge>(window);
        services.Replace(ServiceDescriptor.Singleton<ICliExecutableResolver>(new FakeCliExecutableResolver("mby.exe")));
        overrides?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var router = provider.GetRequiredService<RpcRouter>();
        return (provider, router, transport, window);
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
    public async Task ActiveWorkspaceControllers_RoundTripListDiscoverSpecAndPrime()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_ws");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var emptyList = await CallRpcAsync(router, "workspace.list", new { includeAll = true });
            Assert.True(emptyList.GetProperty("ok").GetBoolean());
            Assert.Equal(0, emptyList.GetProperty("data").GetArrayLength());

            var discoverResp = await CallRpcAsync(router, "workspace.discoverWebApps", new { directory = fixture.WorkDir });
            Assert.True(discoverResp.GetProperty("ok").GetBoolean(), discoverResp.GetRawText());

            Assert.Contains("spec.get", router.RegisteredMethods);
            Assert.Contains("prime.generate", router.RegisteredMethods);
            Assert.DoesNotContain("build.webapp", router.RegisteredMethods);
            Assert.DoesNotContain("workspace.clone", router.RegisteredMethods);

            var specResp = await CallRpcAsync(router, "spec.get", new { topics = new[] { "mcq" }, includeTemplates = true });
            Assert.True(specResp.GetProperty("ok").GetBoolean(), specResp.GetRawText());
            Assert.True(specResp.GetProperty("data").GetProperty("schemas").GetArrayLength() >= 1);

            var created = await CallRpcAsync(router, "session.create", new { title = "Canvas & Prime", subject = "General", topic = "Basics" });
            Assert.True(created.GetProperty("ok").GetBoolean(), created.GetRawText());
            var sid = created.GetProperty("data").GetProperty("sessionId").GetString()!;

            var canvasResp = await CallRpcAsync(router, "session.canvas.html", new { sessionId = sid, appTheme = "paper" });
            Assert.True(canvasResp.GetProperty("ok").GetBoolean(), canvasResp.GetRawText());
            Assert.Contains("data-app-theme=\"paper\"", canvasResp.GetProperty("data").GetProperty("html").GetString());

            var primeResp = await CallRpcAsync(router, "prime.generate", new { format = "prompt", sessionId = sid });
            Assert.True(primeResp.GetProperty("ok").GetBoolean(), primeResp.GetRawText());
            Assert.Matches(@"^\d+\.\d+\.\d+", primeResp.GetProperty("data").GetProperty("version").GetString() ?? "");
        }
    }

    [Fact]
    public async Task AuthoringLayoutAndPresetControllers_RoundTripHeadlessly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_authoring");
        var (provider, router, transport, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var created = await CallRpcAsync(router, "session.create", new { title = "Initial", subject = "Neuro", topic = "Review" });
            Assert.True(created.GetProperty("ok").GetBoolean(), created.GetRawText());
            var sid = created.GetProperty("data").GetProperty("sessionId").GetString()!;

            var editorGet = await CallRpcAsync(router, "session.editor.get", new { sessionId = sid });
            Assert.True(editorGet.GetProperty("ok").GetBoolean(), editorGet.GetRawText());
            Assert.True(editorGet.GetProperty("data").TryGetProperty("readiness", out _));

            var mutate = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid,
                op = "patch-meta",
                title = "Neuroanatomy Rapid Review"
            });
            Assert.True(mutate.GetProperty("ok").GetBoolean(), mutate.GetRawText());
            Assert.Equal("Neuroanatomy Rapid Review", mutate.GetProperty("data").GetProperty("session").GetProperty("title").GetString());

            var presets = await CallRpcAsync(router, "preset.list");
            Assert.True(presets.GetProperty("ok").GetBoolean());
            Assert.True(presets.GetProperty("data").GetProperty("presets").GetArrayLength() > 0);

            var layoutGet = await CallRpcAsync(router, "layout.get", new { targetType = "article" });
            Assert.True(layoutGet.GetProperty("ok").GetBoolean());

            var layoutSet = await CallRpcAsync(router, "layout.set", new
            {
                targetType = "article",
                property = "bodyFontSizePx",
                value = "18"
            });
            Assert.True(layoutSet.GetProperty("ok").GetBoolean(), layoutSet.GetRawText());
            Assert.Equal("18", layoutSet.GetProperty("data").GetProperty("normalizedValue").GetString());

            var layoutReset = await CallRpcAsync(router, "layout.reset", new { targetType = "article" });
            Assert.True(layoutReset.GetProperty("ok").GetBoolean(), layoutReset.GetRawText());

            // 19-spec layout RPCs + direct-core bridge HTML & save
            var specLayoutSet = await CallRpcAsync(router, "layout.set", new
            {
                targetType = "diagram-explore",
                property = "hotspotPinSizePx",
                value = "34"
            });
            Assert.True(specLayoutSet.GetProperty("ok").GetBoolean(), specLayoutSet.GetRawText());
            Assert.Equal("34", specLayoutSet.GetProperty("data").GetProperty("normalizedValue").GetString());

            var editorHtml = await CallRpcAsync(router, "layout.editor.html", new { targetComponent = "classify" });
            Assert.True(editorHtml.GetProperty("ok").GetBoolean(), editorHtml.GetRawText());
            Assert.Equal("classify", editorHtml.GetProperty("data").GetProperty("initialComponent").GetString());
            Assert.Contains("TRANSPORT_MODE = \"bridge\"", editorHtml.GetProperty("data").GetProperty("html").GetString());

            var layoutGetAll = await CallRpcAsync(router, "layout.get", new { });
            Assert.True(layoutGetAll.GetProperty("ok").GetBoolean(), layoutGetAll.GetRawText());
            Assert.Contains(layoutGetAll.GetProperty("data").GetProperty("properties").EnumerateArray(),
                p => p.GetProperty("targetType").GetString() == "diagram-explore");

            var layoutSave = await CallRpcAsync(router, "layout.save", new
            {
                profiles = new Dictionary<string, Dictionary<string, string>>
                {
                    ["diagram-explore"] = new Dictionary<string, string> { ["hotspotPinSizePx"] = "36" }
                }
            });
            Assert.True(layoutSave.GetProperty("ok").GetBoolean(), layoutSave.GetRawText());
            Assert.True(layoutSave.GetProperty("data").GetProperty("saved").GetBoolean());
        }
    }

    [Fact]
    public async Task AuthoringRpcController_RejectsUnrecognizedEnumTokensWithValidationError()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_authoring_enum_err");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var created = await CallRpcAsync(router, "session.create", new { title = "Enum Test", subject = "General", topic = "Enums" });
            Assert.True(created.GetProperty("ok").GetBoolean(), created.GetRawText());
            var sid = created.GetProperty("data").GetProperty("sessionId").GetString()!;

            var invalidWorkflow = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid,
                op = "patch-meta",
                workflowMode = "AgentAssisted"
            });
            Assert.False(invalidWorkflow.GetProperty("ok").GetBoolean());
            Assert.Equal("Session.InvalidEnumValue", invalidWorkflow.GetProperty("error").GetProperty("code").GetString());

            var removedClassic = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid,
                op = "patch-meta",
                workflowMode = "classicPrompt"
            });
            Assert.False(removedClassic.GetProperty("ok").GetBoolean());
            Assert.Equal("Session.InvalidEnumValue", removedClassic.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task PdfController_RuntimeStatusAndStreamingProgressEventsWorkHeadlessly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_pdf");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var realStatus = await CallRpcAsync(router, "pdf.runtime.status");
            Assert.True(realStatus.GetProperty("ok").GetBoolean(), realStatus.GetRawText());
            var data = realStatus.GetProperty("data");
            Assert.True(data.GetProperty("available").GetBoolean());
            var status = data.GetProperty("status");
            Assert.False(string.IsNullOrWhiteSpace(status.GetProperty("activeInferenceEngine").GetString()));
        }

        using var fixture2 = new WorkspaceTestFixture("mby_gui_pdf_stream");
        var (provider2, router2, transport2, _) = CreateGuiHost(fixture2, services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, StubStreamingPdfPort>());
        });
        await using (provider2)
        {
            var install = await CallRpcAsync(router2, "pdf.runtime.install", new { provider = "cpu", includeModel = true });
            Assert.True(install.GetProperty("ok").GetBoolean(), install.GetRawText());
            Assert.True(install.GetProperty("data").GetProperty("isInstalled").GetBoolean());
            Assert.Equal(2, transport2.PostedEvents.Count(e => e.EventName == "pdf.progress"));
        }
    }

    [Fact]
    public async Task ShellControllerAndTransportDispatch_HandleWindowCommandsDialogsAndUnknownMethods()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_shell");
        var (provider, router, transport, window) = CreateGuiHost(fixture);
        await using (provider)
        {
            window.NextFolder = fixture.SubDir("picked_folder");

            var info = await CallRpcAsync(router, "shell.host.info");
            Assert.True(info.GetProperty("ok").GetBoolean());
            Assert.Equal(fixture.WorkDir, info.GetProperty("data").GetProperty("activeWorkspaceDirectory").GetString());

            var min = await CallRpcAsync(router, "shell.window.minimize");
            Assert.True(min.GetProperty("ok").GetBoolean());
            Assert.Equal(1, window.MinimizeCount);

            var max = await CallRpcAsync(router, "shell.window.maximize");
            Assert.True(max.GetProperty("data").GetProperty("maximized").GetBoolean());

            var setTheme = await CallRpcAsync(router, "shell.window.setTheme", new { theme = "paper" });
            Assert.True(setTheme.GetProperty("ok").GetBoolean());
            Assert.Equal("paper", window.LastTheme);

            var folder = await CallRpcAsync(router, "shell.dialog.openFolder", new { title = "Pick" });
            Assert.Equal(window.NextFolder, folder.GetProperty("data").GetProperty("path").GetString());

            var setDir = await CallRpcAsync(router, "workspace.directory.set", new { directory = window.NextFolder });
            Assert.True(setDir.GetProperty("ok").GetBoolean());

            var unknown = await CallRpcAsync(router, "nonexistent.method");
            Assert.False(unknown.GetProperty("ok").GetBoolean());
            Assert.Equal("Rpc.MethodNotFound", unknown.GetProperty("error").GetProperty("code").GetString());

            // Verify inbound transport event pushes serialized response back to transport
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            transport.SimulateInbound("""{"id":"ping-1","method":"shell.host.info"}""");

            var deadline = DateTime.UtcNow.AddSeconds(5);
            string? posted = null;
            while (DateTime.UtcNow < deadline && !transport.PostedMessages.TryDequeue(out posted))
                await Task.Delay(20);

            Assert.NotNull(posted);
            Assert.Contains("\"ping-1\"", posted, StringComparison.Ordinal);
            Assert.Contains("\"ok\":true", posted, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ShellOpenPath_And_AssetsMap_WorkHeadlessly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_phase3_shell");
        var assetPreview = new MockAssetPreviewHost();
        var (provider, router, _, window) = CreateGuiHost(fixture, services =>
        {
            services.AddSingleton<IAssetPreviewHost>(assetPreview);
        });

        await using (provider)
        {
            var created = await CallRpcAsync(router, "session.create", new { title = "Shell Test", subject = "General", topic = "Shell" });
            Assert.True(created.GetProperty("ok").GetBoolean(), created.GetRawText());
            var sid = created.GetProperty("data").GetProperty("sessionId").GetString()!;

            var mutate = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid,
                op = "patch-meta",
                title = "Single Event Check"
            });
            Assert.True(mutate.GetProperty("ok").GetBoolean(), mutate.GetRawText());

            // shell.openPath & shell.assets.map
            var sampleImg = Path.Combine(fixture.WorkDir, "figure1.png");
            await File.WriteAllBytesAsync(sampleImg, [0x89, 0x50, 0x4E, 0x47]);

            var openOk = await CallRpcAsync(router, "shell.openPath", new { path = sampleImg });
            Assert.True(openOk.GetProperty("ok").GetBoolean(), openOk.GetRawText());
            Assert.Contains(sampleImg, window.OpenedPaths);

            var openMissing = await CallRpcAsync(router, "shell.openPath", new { path = Path.Combine(fixture.WorkDir, "missing.png") });
            Assert.False(openMissing.GetProperty("ok").GetBoolean());
            Assert.Equal("Shell.PathNotFound", openMissing.GetProperty("error").GetProperty("code").GetString());

            var mapResp = await CallRpcAsync(router, "shell.assets.map", new
            {
                directoryPath = fixture.WorkDir,
                filePaths = new[] { sampleImg }
            });
            Assert.True(mapResp.GetProperty("ok").GetBoolean(), mapResp.GetRawText());
            Assert.Equal("https://assets.meloberry.local/", mapResp.GetProperty("data").GetProperty("baseUrl").GetString());
            Assert.Equal(
                "https://assets.meloberry.local/figure1.png",
                mapResp.GetProperty("data").GetProperty("files").GetProperty(sampleImg).GetString());
        }
    }

    [Fact]
    public async Task Phase4_ActivateWorkspace_ExternalCliSave_ReorderAndExport()
    {
        var configDir = Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var cliExe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "Meloberry.Cli", configDir, "mby.exe"));
        if (!File.Exists(cliExe))
        {
            cliExe = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "artifacts", "bin", "Meloberry.Cli", configDir, "mby.exe"));
        }
        Assert.True(File.Exists(cliExe), $"Expected CLI executable at '{cliExe}'.");

        using var fixture = new WorkspaceTestFixture("mby_gui_phase4_e2e");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        provider.GetRequiredService<Meloberry.Infrastructure.AgentBridge.AgentBridgeOptions>().CliExecutablePath = cliExe;

        await using (provider)
        {
            var projectDir = fixture.SubDir("phase4_project");
            var activateResp = await CallRpcAsync(router, "workflow.activate", new
            {
                workspacePath = projectDir,
                title = "Phase 4 E2E",
                description = "End-to-end CLI & GUI workflow test",
                ensureDefaultComponent = true
            });
            Assert.True(activateResp.GetProperty("ok").GetBoolean(), activateResp.GetRawText());
            Assert.True(File.Exists(Path.Combine(projectDir, "AGENTS.md")));
            var sessionId = activateResp.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;

            // Invoke standalone CLI externally to save canonical session.json directly into the managed session
            var irPath = Path.Combine(projectDir, "session.json");
            await File.WriteAllTextAsync(irPath, """
                {
                  "schemaVersion": "0.0",
                  "title": "Phase 4 E2E",
                  "components": [
                    { "id": "art_first", "kind": "article", "title": "First Article", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Intro note." } }] },
                    { "id": "art_agent", "kind": "article", "title": "Agent Article", "specs": [{ "id": "t2", "topic": "text", "data": { "text": "Live agent note." } }] }
                  ]
                }
                """);
            var saveExit = await RunExeAsync(projectDir, cliExe, $"--app-data \"{fixture.AppDataDir}\" session save \"{irPath}\" --session {sessionId} --json");
            Assert.True(saveExit.ExitCode == 0, $"CLI session save failed ({saveExit.ExitCode}): {saveExit.StdOut}\n{saveExit.StdErr}");

            // Get latest session editor snapshot and find the Agent Article component
            var editorResp = await CallRpcAsync(router, "session.editor.get", new { sessionId });
            Assert.True(editorResp.GetProperty("ok").GetBoolean(), editorResp.GetRawText());
            var components = editorResp.GetProperty("data").GetProperty("session").GetProperty("components");
            var agentComp = components.EnumerateArray().FirstOrDefault(c => c.GetProperty("title").GetString() == "Agent Article");
            Assert.NotEqual(JsonValueKind.Undefined, agentComp.ValueKind);
            var agentCompId = agentComp.GetProperty("id").GetString()!;

            // Reorder components (move Agent Article to index 0)
            var moveCompResp = await CallRpcAsync(router, "session.mutate", new
            {
                op = "move-comp",
                sessionId,
                componentId = agentCompId,
                targetIndex = 0
            });
            Assert.True(moveCompResp.GetProperty("ok").GetBoolean(), moveCompResp.GetRawText());
            Assert.Equal(agentCompId, moveCompResp.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString());

            // Export to WebApp and .mbypkg separately
            var webOut = fixture.SubDir("phase4_web");
            var pkgOut = Path.Combine(fixture.WorkDir, "phase4.mbypkg");
            var exportWebResp = await CallRpcAsync(router, "session.export", new
            {
                sessionId,
                exportTarget = "webApp",
                outputDirectory = webOut,
                includeAllThemes = true
            });
            Assert.True(exportWebResp.GetProperty("ok").GetBoolean(), exportWebResp.GetRawText());
            Assert.True(File.Exists(Path.Combine(webOut, "index.html")));

            var exportPkgResp = await CallRpcAsync(router, "session.export", new
            {
                sessionId,
                exportTarget = "mbypkg",
                packageOutputPath = pkgOut
            });
            Assert.True(exportPkgResp.GetProperty("ok").GetBoolean(), exportPkgResp.GetRawText());
            Assert.True(File.Exists(pkgOut));
        }
    }

    [Fact]
    public async Task Phase5_EditExisting_RoundTrip_PreservesOrderNewSpecsAndImages()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_phase5_roundtrip");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var projectDir = fixture.SubDir("p5_create");
            var actResp = await CallRpcAsync(router, "workflow.activate", new
            {
                workspacePath = projectDir,
                title = "Phase 5 RoundTrip",
                ensureDefaultComponent = true
            });
            Assert.True(actResp.GetProperty("ok").GetBoolean(), actResp.GetRawText());
            var sid1 = actResp.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;
            var storage1 = actResp.GetProperty("data").GetProperty("session").GetProperty("workingDirectory").GetString()!;
            var assetsDir = Path.Combine(storage1, "assets");
            Directory.CreateDirectory(assetsDir);
            var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            await File.WriteAllBytesAsync(Path.Combine(assetsDir, "diagram.png"), pngBytes);

            var comp1Id = actResp.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString()!;

            var addImgSpec = await CallRpcAsync(router, "session.mutate", new
            {
                op = "add-spec",
                sessionId = sid1,
                componentId = comp1Id,
                topic = "image"
            });
            Assert.True(addImgSpec.GetProperty("ok").GetBoolean(), addImgSpec.GetRawText());
            var imgSpecId = addImgSpec.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setImg = await CallRpcAsync(router, "session.mutate", new
            {
                op = "set-content",
                sessionId = sid1,
                componentId = comp1Id,
                specId = imgSpecId,
                contentMode = "data",
                data = new { imagePath = "assets/diagram.png", caption = "Cardiac Diagram", alt = "Cardiac Diagram" }
            });
            Assert.True(setImg.GetProperty("ok").GetBoolean(), setImg.GetRawText());

            var addComp2 = await CallRpcAsync(router, "session.mutate", new
            {
                op = "add-comp",
                sessionId = sid1,
                componentKind = "article",
                title = "Article Two"
            });
            Assert.True(addComp2.GetProperty("ok").GetBoolean(), addComp2.GetRawText());
            var comp2Id = addComp2.GetProperty("data").GetProperty("targetComponentId").GetString()!;

            var addTextSpec = await CallRpcAsync(router, "session.mutate", new
            {
                op = "add-spec",
                sessionId = sid1,
                componentId = comp2Id,
                topic = "text"
            });
            Assert.True(addTextSpec.GetProperty("ok").GetBoolean(), addTextSpec.GetRawText());
            var textSpecId = addTextSpec.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setText = await CallRpcAsync(router, "session.mutate", new
            {
                op = "set-content",
                sessionId = sid1,
                componentId = comp2Id,
                specId = textSpecId,
                contentMode = "data",
                data = new { text = "Second article body." }
            });
            Assert.True(setText.GetProperty("ok").GetBoolean(), setText.GetRawText());

            var originalPkg = Path.Combine(fixture.WorkDir, "original.mbypkg");
            var fin1 = await CallRpcAsync(router, "session.export", new
            {
                sessionId = sid1,
                exportTarget = "mbypkg",
                packageOutputPath = originalPkg,
                skipInvalid = true
            });
            Assert.True(fin1.GetProperty("ok").GetBoolean(), fin1.GetRawText());
            var originalBytes = await File.ReadAllBytesAsync(originalPkg);

            // Reject non-.mbypkg in workflow.openPackageForEdit
            var invalidPkgResp = await CallRpcAsync(router, "workflow.openPackageForEdit", new
            {
                packagePath = Path.Combine(assetsDir, "diagram.png")
            });
            Assert.False(invalidPkgResp.GetProperty("ok").GetBoolean());
            Assert.Equal("Package.InvalidExtension", invalidPkgResp.GetProperty("error").GetProperty("code").GetString());

            // Reopen into edit working directory
            var editDir = fixture.SubDir("p5_edit");
            var openEdit = await CallRpcAsync(router, "workflow.openPackageForEdit", new
            {
                packagePath = originalPkg,
                workingDirectory = editDir,
                activateAgentBridge = true
            });
            Assert.True(openEdit.GetProperty("ok").GetBoolean(), openEdit.GetRawText());
            var editData = openEdit.GetProperty("data");
            var editSessionId = editData.GetProperty("importedWorkspaceId").GetString()!;
            Assert.True(editData.GetProperty("copiedAssetCount").GetInt32() >= 1);
            Assert.True(File.Exists(Path.Combine(editDir, "session.json")));
            var agentsMdText = await File.ReadAllTextAsync(Path.Combine(editDir, "AGENTS.md"));
            Assert.Contains("Editing Existing `.mbypkg` Package", agentsMdText);
            Assert.Contains(originalPkg, agentsMdText);
            Assert.Contains("mby pkg export", agentsMdText);

            var editComps = editData.GetProperty("session").GetProperty("components");
            Assert.Equal(2, editComps.GetArrayLength());
            var projectedImgSpec = editComps[0].GetProperty("orderedItems").EnumerateArray()
                .First(s => s.GetProperty("topic").GetString() == "image");
            var projectedImgRel = projectedImgSpec.GetProperty("content").GetProperty("data").GetProperty("imagePath").GetString()!;
            Assert.StartsWith("assets/diagram", projectedImgRel, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(editDir, projectedImgRel.Replace('/', Path.DirectorySeparatorChar))));
            var editComp2Id = editComps.EnumerateArray()
                .First(c => c.GetProperty("title").GetString() == "Article Two")
                .GetProperty("id").GetString()!;

            // Move Article Two to index 0 and add a callout spec
            var moveResp = await CallRpcAsync(router, "session.mutate", new
            {
                op = "move-comp",
                sessionId = editSessionId,
                componentId = editComp2Id,
                targetIndex = 0
            });
            Assert.True(moveResp.GetProperty("ok").GetBoolean(), moveResp.GetRawText());

            var addCallout = await CallRpcAsync(router, "session.mutate", new
            {
                op = "add-spec",
                sessionId = editSessionId,
                componentId = editComp2Id,
                topic = "callout"
            });
            Assert.True(addCallout.GetProperty("ok").GetBoolean(), addCallout.GetRawText());
            var calloutId = addCallout.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setCallout = await CallRpcAsync(router, "session.mutate", new
            {
                op = "set-content",
                sessionId = editSessionId,
                componentId = editComp2Id,
                specId = calloutId,
                contentMode = "data",
                data = new { tone = "pearl", text = "Important clinical pearl." }
            });
            Assert.True(setCallout.GetProperty("ok").GetBoolean(), setCallout.GetRawText());

            var editedPkg = Path.Combine(fixture.WorkDir, "edited.mbypkg");
            var fin2 = await CallRpcAsync(router, "session.export", new
            {
                sessionId = editSessionId,
                exportTarget = "mbypkg",
                packageOutputPath = editedPkg,
                skipInvalid = true
            });
            Assert.True(fin2.GetProperty("ok").GetBoolean(), fin2.GetRawText());
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPkg));

            // Verify edited package round-trips order, new spec, and image asset
            var verifyDir = fixture.SubDir("p5_verify");
            var reopen = await CallRpcAsync(router, "workflow.openPackageForEdit", new
            {
                packagePath = editedPkg,
                workingDirectory = verifyDir,
                activateAgentBridge = false
            });
            Assert.True(reopen.GetProperty("ok").GetBoolean(), reopen.GetRawText());
            var verifyComps = reopen.GetProperty("data").GetProperty("session").GetProperty("components");
            Assert.Equal(2, verifyComps.GetArrayLength());
            Assert.Equal("Article Two", verifyComps[0].GetProperty("title").GetString());
            Assert.Contains(
                verifyComps[0].GetProperty("orderedItems").EnumerateArray(),
                s => s.GetProperty("topic").GetString() == "callout" &&
                     (s.GetProperty("content").GetProperty("data").GetProperty("text").GetString() ?? "").Contains("Important clinical pearl.", StringComparison.Ordinal));
            var verifyImgSpec = verifyComps[1].GetProperty("orderedItems").EnumerateArray()
                .First(s => s.GetProperty("topic").GetString() == "image");
            var verifyImgRel = verifyImgSpec.GetProperty("content").GetProperty("data").GetProperty("imagePath").GetString()!;
            Assert.StartsWith("assets/diagram", verifyImgRel, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(verifyDir, verifyImgRel.Replace('/', Path.DirectorySeparatorChar))));
        }
    }

    [Fact]
    public async Task Phase6_Viewer_HandlesWebAppMbypkgInvalidTargetsAndTempCleanup()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_phase6_viewer");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var emptyDir = fixture.SubDir("empty_web");
            var noIndex = await CallRpcAsync(router, "viewer.open", new { targetPath = emptyDir });
            Assert.False(noIndex.GetProperty("ok").GetBoolean());
            Assert.Equal("Viewer.IndexNotFound", noIndex.GetProperty("error").GetProperty("code").GetString());

            var badFile = Path.Combine(fixture.WorkDir, "notes.txt");
            await File.WriteAllTextAsync(badFile, "not a package");
            var unsupported = await CallRpcAsync(router, "viewer.open", new { targetPath = badFile });
            Assert.False(unsupported.GetProperty("ok").GetBoolean());
            Assert.Equal("Viewer.UnsupportedTarget", unsupported.GetProperty("error").GetProperty("code").GetString());

            var missing = await CallRpcAsync(router, "viewer.open", new { targetPath = Path.Combine(fixture.WorkDir, "missing.mbypkg") });
            Assert.False(missing.GetProperty("ok").GetBoolean());
            Assert.Equal("Viewer.TargetNotFound", missing.GetProperty("error").GetProperty("code").GetString());

            // Create two valid .mbypkg files to verify temp cleanup on switch and close
            var p1Dir = fixture.SubDir("p6_src1");
            var act1 = await CallRpcAsync(router, "workflow.activate", new { workspacePath = p1Dir, title = "Pkg One", ensureDefaultComponent = true });
            var s1Id = act1.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;
            var c1Id = act1.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString()!;
            await CallRpcAsync(router, "session.mutate", new { sessionId = s1Id, op = "add-spec", componentId = c1Id, topic = "text", contentMode = "data", data = new { text = "Pkg One content." } });
            var pkg1 = Path.Combine(fixture.WorkDir, "pkg1.mbypkg");
            var fin1 = await CallRpcAsync(router, "session.export", new { sessionId = s1Id, exportTarget = "mbypkg", packageOutputPath = pkg1 });
            Assert.True(fin1.GetProperty("ok").GetBoolean(), fin1.GetRawText());

            var p2Dir = fixture.SubDir("p6_src2");
            var act2 = await CallRpcAsync(router, "workflow.activate", new { workspacePath = p2Dir, title = "Pkg Two", ensureDefaultComponent = true });
            var s2Id = act2.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;
            var c2Id = act2.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString()!;
            await CallRpcAsync(router, "session.mutate", new { sessionId = s2Id, op = "add-spec", componentId = c2Id, topic = "text", contentMode = "data", data = new { text = "Pkg Two content." } });
            var pkg2 = Path.Combine(fixture.WorkDir, "pkg2.mbypkg");
            var fin2 = await CallRpcAsync(router, "session.export", new { sessionId = s2Id, exportTarget = "mbypkg", packageOutputPath = pkg2 });
            Assert.True(fin2.GetProperty("ok").GetBoolean(), fin2.GetRawText());

            var open1 = await CallRpcAsync(router, "viewer.open", new { targetPath = pkg1 });
            Assert.True(open1.GetProperty("ok").GetBoolean(), open1.GetRawText());
            var root1 = open1.GetProperty("data").GetProperty("servedRootPath").GetString()!;
            Assert.True(Directory.Exists(root1));

            var open2 = await CallRpcAsync(router, "viewer.open", new { targetPath = pkg2 });
            Assert.True(open2.GetProperty("ok").GetBoolean(), open2.GetRawText());
            var root2 = open2.GetProperty("data").GetProperty("servedRootPath").GetString()!;
            Assert.False(Directory.Exists(root1));
            Assert.True(Directory.Exists(root2));

            var close = await CallRpcAsync(router, "viewer.close");
            Assert.True(close.GetProperty("ok").GetBoolean());
            Assert.False(Directory.Exists(root2));
        }
    }

    [Fact]
    public async Task Phase7_ImageExtractor_IngestExtractAutoMaskAssetBridgeAndUnavailableHandling()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_phase7_extractor");
        var extractOut = fixture.SubDir("extracted_figs");
        var stubPort = new StubDetailedPdfPort(extractOut);
        var assetPreview = new MockAssetPreviewHost();

        var (provider, router, transport, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort>(_ => stubPort));
            services.AddSingleton<IAssetPreviewHost>(assetPreview);
        });

        await using (provider)
        {
            var pdfFile = Path.Combine(fixture.WorkDir, "cardiology.pdf");
            await File.WriteAllTextAsync(pdfFile, "%PDF-1.4 stub");

            var ingest = await CallRpcAsync(router, "pdf.doc.ingest", new { pdfPath = pdfFile, confidenceOverride = 0.4 });
            Assert.True(ingest.GetProperty("ok").GetBoolean(), ingest.GetRawText());
            Assert.Equal(2, ingest.GetProperty("data").GetProperty("figures").GetArrayLength());
            Assert.Equal("fig_unnumbered", ingest.GetProperty("data").GetProperty("figures")[1].GetProperty("figureId").GetString());
            Assert.Contains(transport.PostedEvents, e => e.EventName == "pdf.progress");

            var extract = await CallRpcAsync(router, "pdf.figure.extract", new
            {
                target = "Doc_detailed",
                selectors = new[] { "Figure 12.4" },
                outputDirectory = extractOut,
                format = "png",
                dpi = 220,
                includeCaption = true,
                obfuscateAllLabels = true,
                obfuscateStyle = "blur"
            });
            Assert.True(extract.GetProperty("ok").GetBoolean(), extract.GetRawText());
            Assert.NotNull(stubPort.LastExtractRequest);
            Assert.Equal(["Figure 12.4"], stubPort.LastExtractRequest!.Selectors);
            Assert.True(stubPort.LastExtractRequest.ObfuscateAllLabels);
            Assert.Equal("blur", stubPort.LastExtractRequest.ObfuscateStyle);

            var imagePath = extract.GetProperty("data").GetProperty("rawFigures")[0].GetProperty("imagePath").GetString()!;
            Assert.True(File.Exists(imagePath));

            var mapResp = await CallRpcAsync(router, "shell.assets.map", new
            {
                directoryPath = extractOut,
                filePaths = new[] { imagePath }
            });
            Assert.True(mapResp.GetProperty("ok").GetBoolean(), mapResp.GetRawText());
            Assert.StartsWith("https://assets.meloberry.local/", mapResp.GetProperty("data").GetProperty("files").GetProperty(imagePath).GetString()!, StringComparison.Ordinal);

            var wsDir = fixture.SubDir("p7_workspace");
            var addAsset = await CallRpcAsync(router, "workspace.assets.add", new
            {
                sourceFilePath = imagePath,
                targetDirectory = wsDir,
                kind = "image"
            });
            Assert.True(addAsset.GetProperty("ok").GetBoolean(), addAsset.GetRawText());
            var relAssetPath = addAsset.GetProperty("data").GetProperty("relativeAssetPath").GetString()!;
            Assert.StartsWith("assets/figure_12_4", relAssetPath, StringComparison.Ordinal);
            Assert.EndsWith(".png", relAssetPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(wsDir, relAssetPath.Replace('/', Path.DirectorySeparatorChar))));
        }

        // Verify graceful PdfExtraction.Unavailable when IPdfFigureExtractionPort is replaced with NullPdfFigureExtractionPort
        using var fixtureNull = new WorkspaceTestFixture("mby_gui_phase7_unavailable");
        var (providerNull, routerNull, _, _) = CreateGuiHost(fixtureNull, services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, NullPdfFigureExtractionPort>());
        });
        await using (providerNull)
        {
            var ingestErr = await CallRpcAsync(routerNull, "pdf.doc.ingest", new { pdfPath = "sample.pdf" });
            Assert.False(ingestErr.GetProperty("ok").GetBoolean());
            Assert.Equal("PdfExtraction.Unavailable", ingestErr.GetProperty("error").GetProperty("code").GetString());

            var extractErr = await CallRpcAsync(routerNull, "pdf.figure.extract", new { target = "Doc_1" });
            Assert.False(extractErr.GetProperty("ok").GetBoolean());
            Assert.Equal("PdfExtraction.Unavailable", extractErr.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task WorkspaceDirectorySet_RetargetsActiveDirectory()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_dir_retarget");
        var altDir = fixture.SubDir("alt_workspace");
        var (provider, router, _, _) = CreateGuiHost(fixture);

        await using (provider)
        {
            var resp = await CallRpcAsync(router, "workspace.directory.set", new { directory = altDir });
            Assert.True(resp.GetProperty("ok").GetBoolean(), resp.GetRawText());

            var data = resp.GetProperty("data");
            Assert.Equal(Path.GetFullPath(altDir), data.GetProperty("directory").GetString());
        }
    }

    [Fact]
    public async Task ViewerSessionManager_SyncShutdownUnderDeadSyncContext_DoesNotDeadlock()
    {
        var viewerManager = new ViewerSessionManager();
        var viewerHandle = new AsyncDelayLocalWebServerHandle(2);
        await viewerManager.SetActiveAsync(
            viewerHandle,
            new ViewerSessionInfo(viewerHandle.BaseUrl, "Test", ViewerTargetKind.WebAppDirectory, ".", ".", false));

        var shutdownTask = Task.Run(() =>
        {
            var prevCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DeadSynchronizationContext());
            try
            {
                viewerManager.CloseAsync().GetAwaiter().GetResult();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevCtx);
            }
        });

        var completed = await Task.WhenAny(shutdownTask, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(shutdownTask, completed);
        await shutdownTask;
        Assert.True(viewerHandle.Disposed);
    }

    [Fact]
    public void Win32SynchronizationContext_SendWhenClosedOrZeroHwnd_ThrowsInsteadOfHanging()
    {
        var zeroCtx = new Win32SynchronizationContext(0);
        Assert.Throws<InvalidOperationException>(() => zeroCtx.Send(_ => { }, null));

        var closedCtx = new Win32SynchronizationContext(new nint(1));
        closedCtx.MarkClosed();
        Assert.Throws<InvalidOperationException>(() => closedCtx.Send(_ => { }, null));
    }

    [Fact]
    public void Win32SynchronizationContext_DrainPending_SwallowsCallbackExceptionAndContinuesDraining()
    {
        var ctx = new Win32SynchronizationContext(new nint(1));
        int secondCallbackCalls = 0;

        ctx.Post(_ => throw new InvalidOperationException("Simulated UI callback crash"), null);
        ctx.Post(_ => secondCallbackCalls++, null);

        ctx.DrainPending();
        Assert.Equal(1, secondCallbackCalls);
    }

    [Fact]
    public void Win32Window_ResolveSaveDialogDefaultExtension_ResolvesFromDefaultFileNameOrFilter()
    {
        Assert.Equal("mbypkg", Win32Window.ResolveSaveDialogDefaultExtension("study.mbypkg", "Meloberry Package (*.mbypkg)|*.mbypkg"));
        Assert.Equal("mbypkg", Win32Window.ResolveSaveDialogDefaultExtension("study", "Meloberry Package (*.mbypkg)|*.mbypkg"));
        Assert.Equal("md", Win32Window.ResolveSaveDialogDefaultExtension(null, "Markdown (*.md)|*.md|All Files (*.*)|*.*"));
        Assert.Null(Win32Window.ResolveSaveDialogDefaultExtension("notes", "All Files (*.*)|*.*"));
    }

    [Fact]
    public void WebViewHost_AssetMappingAndMultiDirectoryPreviewUrls_AreIsolatedAndUnclobbered()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_asset_urls");
        var dirA = fixture.SubDir("dir_a");
        var dirB = fixture.SubDir("dir_b");
        var fileA = Path.Combine(dirA, "fig.png");
        var fileB = Path.Combine(dirB, "fig.png");
        File.WriteAllBytes(fileA, [1, 2, 3]);
        File.WriteAllBytes(fileB, [4, 5, 6]);

        using var host = new WebViewHost(new StubStoragePathProvider(fixture.AppDataDir));
        // Before WebView2 initialization, MapAssetDirectory must not report mapped or cache a root.
        Assert.Null(host.MapAssetDirectory(dirA));

        var urlA = host.BuildAssetUrl(fileA);
        var urlB = host.BuildAssetUrl(fileB);
        Assert.NotNull(urlA);
        Assert.NotNull(urlB);
        Assert.StartsWith("https://assets.meloberry.local/__mby_file__/", urlA!, StringComparison.Ordinal);
        Assert.StartsWith("https://assets.meloberry.local/__mby_file__/", urlB!, StringComparison.Ordinal);
        Assert.NotEqual(urlA, urlB);

        // Overwriting the file in-place must produce a new cache-busting preview URL.
        File.WriteAllBytes(fileA, [1, 2, 3, 4, 5, 6, 7]);
        var urlAUpdated = host.BuildAssetUrl(fileA);
        Assert.NotNull(urlAUpdated);
        Assert.NotEqual(urlA, urlAUpdated);
    }

    [Fact]
    public async Task WorkspaceAgentsRead_ReturnsDiskContractWithSection5_AndFallbackAlsoIncludesSection5()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_agents_read");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var wsDir = fixture.SubDir("ws_agents");

            // Before activation, fallback still includes Section 5 CLI & PDF Extraction Workflow.
            var preRead = await CallRpcAsync(router, "workspace.agents.read", new { workspacePath = wsDir, container = "session" });
            Assert.True(preRead.GetProperty("ok").GetBoolean(), preRead.GetRawText());
            Assert.False(preRead.GetProperty("data").GetProperty("exists").GetBoolean());
            Assert.Contains("CLI & PDF Extraction Workflow", preRead.GetProperty("data").GetProperty("content").GetString()!);

            // After activation, reads the actual AGENTS.md from disk (including Section 5).
            var activate = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, container = "session" });
            Assert.True(activate.GetProperty("ok").GetBoolean(), activate.GetRawText());

            var diskRead = await CallRpcAsync(router, "workspace.agents.read", new { workspacePath = wsDir });
            Assert.True(diskRead.GetProperty("ok").GetBoolean(), diskRead.GetRawText());
            Assert.True(diskRead.GetProperty("data").GetProperty("exists").GetBoolean());
            var diskContent = diskRead.GetProperty("data").GetProperty("content").GetString()!;
            Assert.Contains("## 5. CLI & PDF Extraction Workflow", diskContent);
            Assert.Equal(await File.ReadAllTextAsync(Path.Combine(wsDir, "AGENTS.md")), diskContent);
        }
    }

    [Fact]
    public async Task RpcRouter_InboundSerializationFailure_PostsErrorFallbackEnvelope()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_rpc_fallback");
        var (provider, router, transport, _) = CreateGuiHost(fixture, services =>
        {
            services.AddScoped<UnserializableRpcController>();
            services.AddSingleton(new RpcControllerRegistration(typeof(UnserializableRpcController), ["test.unserializable"]));
        });

        await using (provider)
        {
            transport.SimulateInbound(JsonSerializer.Serialize(new { id = "req-42", method = "test.unserializable" }, RpcJson.Options));

            var deadline = DateTime.UtcNow.AddSeconds(3);
            string? rawReply = null;
            while (DateTime.UtcNow < deadline && !transport.PostedMessages.TryDequeue(out rawReply))
            {
                await Task.Delay(20);
            }

            Assert.NotNull(rawReply);
            using var doc = JsonDocument.Parse(rawReply!);
            Assert.Equal("req-42", doc.RootElement.GetProperty("id").GetString());
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("Rpc.SerializationError", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
    }

    private sealed class DeadSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // Simulates a destroyed Win32 message loop that never pumps posted continuations.
        }
    }

    private sealed class AsyncDelayLocalWebServerHandle(int id) : ILocalWebServerHandle
    {
        public Uri BaseUrl { get; } = new($"http://127.0.0.1:{5100 + id}/");
        public string RootPath => ".";
        public Task Completion => Task.CompletedTask;
        public bool Disposed { get; private set; }
        public async ValueTask DisposeAsync()
        {
            await Task.Delay(15).ConfigureAwait(false);
            Disposed = true;
        }
    }

    private sealed class StubStoragePathProvider(string appDataDir) : IStoragePathProvider
    {
        public string AppDataDirectory => appDataDir;
        public string WorkspacesDirectory => Path.Combine(appDataDir, "workspaces");
        public string LayoutsDirectory => Path.Combine(appDataDir, "layouts");
        public string PresetsDirectory => Path.Combine(appDataDir, "presets");
        public string GetWorkspaceStorageDirectory(string workspaceId) => Path.Combine(WorkspacesDirectory, workspaceId);
    }

    private sealed class UnserializableRpcController : IRpcController
    {
        private sealed class CyclicNode
        {
            public CyclicNode? Self { get; set; }
        }

        public Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
        {
            var node = new CyclicNode();
            node.Self = node;
            return Task.FromResult(Result<object?>.Success((object?)node));
        }
    }

    private sealed class FakeLocalWebServerHandle(int id) : ILocalWebServerHandle
    {
        public Uri BaseUrl { get; } = new($"http://127.0.0.1:{5000 + id}/");
        public string RootPath => ".";
        public Task Completion => Task.CompletedTask;
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunExeAsync(string workingDir, string exePath, string arguments)
    {
        var psi = new ProcessStartInfo(exePath, arguments)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    [Fact]
    public async Task ToolchainGating_ManualModeSkipsAgentsMd_AndMissingCliRejectsAgenticMode()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_toolchain_gating");
        var (provider, router, transport, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<ICliExecutableResolver>(new FakeCliExecutableResolver(null)));
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(new NullPdfFigureExtractionPort()));
        });

        await using (provider)
        {
            // 1. shell.toolchain.status reports cliInstalled=false and native pdfEngineAvailable=true
            var tcRes = await CallRpcAsync(router, "shell.toolchain.status");
            Assert.True(tcRes.GetProperty("ok").GetBoolean(), tcRes.GetRawText());
            Assert.False(tcRes.GetProperty("data").GetProperty("cliInstalled").GetBoolean());
            Assert.True(tcRes.GetProperty("data").GetProperty("pdfEngineAvailable").GetBoolean());
            Assert.False(tcRes.GetProperty("data").GetProperty("pdfRuntimeReady").GetBoolean());

            // 2. Agentic activation and package-edit bridge fail with Toolchain.CliRequired when CLI is missing
            var wsDir = fixture.SubDir("ws_manual");
            var failRes = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, container = "session", agenticMode = true });
            Assert.False(failRes.GetProperty("ok").GetBoolean());
            Assert.Equal("Toolchain.CliRequired", failRes.GetProperty("error").GetProperty("code").GetString());

            var editFailRes = await CallRpcAsync(router, "workflow.openPackageForEdit", new { packagePath = "dummy.mbypkg", activateAgentBridge = true });
            Assert.False(editFailRes.GetProperty("ok").GetBoolean());
            Assert.Equal("Toolchain.CliRequired", editFailRes.GetProperty("error").GetProperty("code").GetString());

            // 3. Manual mode succeeds and skips writing AGENTS.md
            var okRes = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, container = "session", agenticMode = false });
            Assert.True(okRes.GetProperty("ok").GetBoolean(), okRes.GetRawText());
            Assert.False(File.Exists(Path.Combine(wsDir, "AGENTS.md")));
        }

        // 5. When CLI is installed and ONNX runtime is not yet downloaded, AGENTS.md still includes native mby pdf guidance + install hint
        var (providerNoRuntime, routerNoRuntime, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<ICliExecutableResolver>(new FakeCliExecutableResolver("mby.exe")));
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(new NullPdfFigureExtractionPort()));
        });
        await using (providerNoRuntime)
        {
            var wsNoRuntime = fixture.SubDir("ws_no_runtime");
            var actRes = await CallRpcAsync(routerNoRuntime, "workflow.activate", new { workspacePath = wsNoRuntime, container = "session", agenticMode = true });
            Assert.True(actRes.GetProperty("ok").GetBoolean(), actRes.GetRawText());
            var agentsText = await File.ReadAllTextAsync(Path.Combine(wsNoRuntime, "AGENTS.md"));
            Assert.Contains("Native PDF Unpack, Text, Figure & Render Engine (`mby pdf`)", agentsText);
            Assert.Contains("mby pdf runtime install", agentsText);
        }
    }

    [Fact]
    public async Task WorkspaceDiscoverPdfs_ScansTopLevelAndShallowSubdirs_IgnoresHiddenAndBuildDirs()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_discover_pdfs");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var emptyDir = fixture.SubDir("empty_ws");
            var emptyRes = await CallRpcAsync(router, "workspace.discoverPdfs", new { directory = emptyDir });
            Assert.True(emptyRes.GetProperty("ok").GetBoolean(), emptyRes.GetRawText());
            Assert.Equal(0, emptyRes.GetProperty("data").GetArrayLength());

            var scanDir = fixture.SubDir("scan_ws");
            var docsDir = Path.Combine(scanDir, "docs");
            var hiddenDir = Path.Combine(scanDir, ".meloberry");
            var binDir = Path.Combine(scanDir, "bin");
            Directory.CreateDirectory(docsDir);
            Directory.CreateDirectory(hiddenDir);
            Directory.CreateDirectory(binDir);

            await File.WriteAllBytesAsync(Path.Combine(scanDir, "zeta.pdf"), "%PDF-1.4\n"u8.ToArray());
            await File.WriteAllBytesAsync(Path.Combine(docsDir, "alpha.pdf"), "%PDF-1.4\n"u8.ToArray());
            await File.WriteAllBytesAsync(Path.Combine(scanDir, "notes.txt"), "ignore"u8.ToArray());
            await File.WriteAllBytesAsync(Path.Combine(hiddenDir, "hidden.pdf"), "%PDF-1.4\n"u8.ToArray());
            await File.WriteAllBytesAsync(Path.Combine(binDir, "ignored.pdf"), "%PDF-1.4\n"u8.ToArray());

            var scanRes = await CallRpcAsync(router, "workspace.discoverPdfs", new { directory = scanDir });
            Assert.True(scanRes.GetProperty("ok").GetBoolean(), scanRes.GetRawText());

            var items = scanRes.GetProperty("data").EnumerateArray().ToList();
            Assert.Equal(2, items.Count);
            Assert.Equal("zeta.pdf", items[0].GetProperty("relativePath").GetString());
            Assert.Equal("docs/alpha.pdf", items[1].GetProperty("relativePath").GetString());
        }
    }

    [Fact]
    public async Task PdfRpcController_CacheStatusClear_And_ExtractDefaults()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_pdf_hygiene");
        var wsDir = fixture.SubDir("ws_hygiene");
        var fakePort = new FakePdfExtractionPort(wsDir);
        var (provider, router, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });

        await using (provider)
        {
            var actRes = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, container = "session", agenticMode = false });
            Assert.True(actRes.GetProperty("ok").GetBoolean(), actRes.GetRawText());

            var statusRes = await CallRpcAsync(router, "pdf.cache.status");
            Assert.True(statusRes.GetProperty("ok").GetBoolean(), statusRes.GetRawText());
            Assert.Equal(2, statusRes.GetProperty("data").GetProperty("cachedDocumentCount").GetInt32());

            var clearRes = await CallRpcAsync(router, "pdf.cache.clear");
            Assert.True(clearRes.GetProperty("ok").GetBoolean(), clearRes.GetRawText());
            Assert.Equal(2, clearRes.GetProperty("data").GetProperty("removedDocuments").GetInt32());

            var extractRes = await CallRpcAsync(router, "pdf.figure.extract", new
            {
                target = Path.Combine(wsDir, "book.pdf"),
                selectors = new[] { "2.1" },
                includeMetadata = false
            });
            Assert.True(extractRes.GetProperty("ok").GetBoolean(), extractRes.GetRawText());
            Assert.NotNull(fakePort.LastExtractRequest);
            Assert.False(fakePort.LastExtractRequest!.IncludeMetadata);
            Assert.True(fakePort.LastExtractRequest.RetainDatabase);
        }
    }

    private sealed class FakeCliExecutableResolver(string? cliPath) : ICliExecutableResolver
    {
        public string? ResolveCliExecutablePath() => cliPath;
    }

    private sealed class FakePdfExtractionPort(string workspaceRoot) : IPdfFigureExtractionPort
    {
        public PdfExtractRequest? LastExtractRequest { get; private set; }
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(true, "cpu", "onnxruntime-cpu", "1.20.1", workspaceRoot, "doclayout", null, true, "", 1024)));

        public bool LastInstallForce { get; private set; }
        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            EnsureRuntimeAsync(provider, includeModel, force: false, onProgress, ct);
        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, bool force, Action<string>? onProgress, CancellationToken ct = default)
        {
            LastInstallForce = force;
            return GetRuntimeStatusAsync(ct);
        }

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, bool refresh = false, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto("Doc_1", "Book", workspaceRoot, pdfPath, 1, 1, "heuristic-fallback", 0.35, "managed-fallback", [])));

        public string? NextCaption { get; set; }
        public IReadOnlyList<NormalizedMaskBoxDto>? NextMasks { get; set; }
        public string? NextMarkdownPath { get; set; }

        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress = null, CancellationToken ct = default)
        {
            LastExtractRequest = request;
            IReadOnlyList<PdfExtractedFigureDto> list =
            [
                new PdfExtractedFigureDto(
                    "Fig_1",
                    2,
                    Path.Combine(workspaceRoot, "assets", "fig_2.1.png"),
                    400,
                    300,
                    NextCaption,
                    "Fig. 2.1",
                    "2.1",
                    NextMasks ?? [],
                    OutputMarkdownPath: NextMarkdownPath)
            ];
            return Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(list));
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success(Array.Empty<NormalizedMaskBoxDto>()));

        public Task<Result<PdfCacheStatusDto>> GetCacheStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfCacheStatusDto>.Success(new PdfCacheStatusDto(2, 1, 0, 4096, Path.Combine(workspaceRoot, "cache"))));

        public Task<Result<PdfCacheClearResultDto>> ClearCacheAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfCacheClearResultDto>.Success(new PdfCacheClearResultDto(2, 1, 0, 4096, Path.Combine(workspaceRoot, "cache"))));
    }

    [Fact]
    public void ParseArgs_ValidatesCdpPortBounds()
    {
        Assert.Equal(9222, GuiApplicationHost.TryParseCdpPort(["--cdp-port", "9222"]));
        Assert.Equal(9333, GuiApplicationHost.TryParseCdpPort(["--cdp-port=9333"]));
        Assert.Null(GuiApplicationHost.TryParseCdpPort(["--cdp-port", "0"]));
        Assert.Null(GuiApplicationHost.TryParseCdpPort(["--cdp-port", "70000"]));
        Assert.Null(GuiApplicationHost.TryParseCdpPort(["--cdp-port", "notanumber"]));
        Assert.Null(GuiApplicationHost.TryParseCdpPort([]));

        // Plan 2: Profile-isolated Win32 window class names
        var clsDefault = GuiApplicationHost.BuildWindowClassName(null);
        var clsA = GuiApplicationHost.BuildWindowClassName(@"C:\temp\profileA");
        var clsB = GuiApplicationHost.BuildWindowClassName(@"C:\temp\profileB");
        Assert.NotEqual(clsDefault, clsA);
        Assert.NotEqual(clsA, clsB);
        Assert.Equal(clsA, GuiApplicationHost.BuildWindowClassName(@"C:\temp\profileA\"));
    }

    [Fact]
    public async Task WorkflowActivate_WithPresetId_PrePopulatesDraftAndEmitsDocsAndSdk()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_preset_activate");
        var wsDir = Path.Combine(fixture.WorkDir, "gui_preset_activate_ws");
        var (provider, router, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<ICliExecutableResolver>(new FakeCliExecutableResolver(@"C:\fake\mby.exe")));
        });

        await using (provider)
        {
            var actRes = await CallRpcAsync(router, "workflow.activate", new
            {
                workspacePath = wsDir,
                container = "session",
                title = "Neuroanatomy",
                agenticMode = true,
                presetId = "session-standard-study"
            });

            Assert.True(actRes.GetProperty("ok").GetBoolean(), actRes.GetRawText());
            var data = actRes.GetProperty("data");
            Assert.Equal("Neuroanatomy", data.GetProperty("session").GetProperty("title").GetString());
            Assert.Equal(2, data.GetProperty("session").GetProperty("components").GetArrayLength());
            Assert.True(data.GetProperty("exportedDocPaths").GetArrayLength() >= 5);
            Assert.True(File.Exists(Path.Combine(wsDir, "AGENTS.md")));
            Assert.True(File.Exists(Path.Combine(wsDir, "mby_builder.py")));
            Assert.True(File.Exists(Path.Combine(wsDir, "docs", "INDEX.md")));
            Assert.True(File.Exists(Path.Combine(wsDir, "docs", "python-sdk.md")));
        }
    }

    [Fact]
    public async Task PdfSettings_ConfigModelAndWorkbenchApplyToSpec_RoundTripAcrossPresets()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_pdf_workbench");
        var wsDir = fixture.SubDir("ws_workbench");
        var fakePort = new FakePdfExtractionPort(wsDir);
        var (provider, router, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });

        await using (provider)
        {
            // 1. Native Settings Modal RPCs: pdf.config.get/update/reset & pdf.model.info
            var cfgGet = await CallRpcAsync(router, "pdf.config.get");
            Assert.True(cfgGet.GetProperty("ok").GetBoolean(), cfgGet.GetRawText());
            var cfgUpd = await CallRpcAsync(router, "pdf.config.update", new { dpi = 240, maskStyle = "blur", preserveVectors = true });
            Assert.True(cfgUpd.GetProperty("ok").GetBoolean(), cfgUpd.GetRawText());
            Assert.Equal(240, cfgUpd.GetProperty("data").GetProperty("dpi").GetInt32());
            Assert.Equal("blur", cfgUpd.GetProperty("data").GetProperty("maskStyle").GetString());
            Assert.True(cfgUpd.GetProperty("data").GetProperty("preserveVectors").GetBoolean());

            var cfgReset = await CallRpcAsync(router, "pdf.config.reset");
            Assert.True(cfgReset.GetProperty("ok").GetBoolean(), cfgReset.GetRawText());

            var modelInfo = await CallRpcAsync(router, "pdf.model.info");
            Assert.True(modelInfo.GetProperty("ok").GetBoolean(), modelInfo.GetRawText());

            // 2. pdf.workbench.applyToSpec across relabel, diagram-explore, image, and table presets
            var figAssetPath = Path.Combine(wsDir, "assets", "fig_2.1.png");
            Directory.CreateDirectory(Path.GetDirectoryName(figAssetPath)!);
            await File.WriteAllBytesAsync(figAssetPath, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
            fakePort.NextCaption = "Figure 2.1: Cardiac Chambers";
            fakePort.NextMasks = [new NormalizedMaskBoxDto(0, 0.12, 0.25, 0.18, 0.08, "Aorta", "solid")];

            var actRes = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, title = "Anatomy", agenticMode = false });
            Assert.True(actRes.GetProperty("ok").GetBoolean(), actRes.GetRawText());
            var sid = actRes.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;

            var addQuiz = await CallRpcAsync(router, "session.mutate", new { sessionId = sid, op = "add-comp", componentKind = "quiz", title = "Q1" });
            var quizId = addQuiz.GetProperty("data").GetProperty("targetComponentId").GetString()!;
            var addRelabel = await CallRpcAsync(router, "session.mutate", new { sessionId = sid, op = "add-spec", componentId = quizId, topic = "relabel" });
            var relabelSpecId = addRelabel.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var applyRelabel = await CallRpcAsync(router, "pdf.workbench.applyToSpec", new
            {
                workspacePath = wsDir,
                figureId = "Doc_1#f1",
                specTopic = "relabel",
                componentId = quizId,
                specId = relabelSpecId,
                labelOverrides = new Dictionary<string, string> { ["0"] = "Left Ventricle" }
            });
            Assert.True(applyRelabel.GetProperty("ok").GetBoolean(), applyRelabel.GetRawText());
            Assert.False(fakePort.LastExtractRequest!.ObfuscateAllLabels);
            Assert.True(fakePort.LastExtractRequest.DetectLabelsMetadataOnly);
            var relabelData = applyRelabel.GetProperty("data").GetProperty("specData");
            Assert.StartsWith("assets/", relabelData.GetProperty("imagePath").GetString()!, StringComparison.Ordinal);
            Assert.Equal("Left Ventricle", relabelData.GetProperty("boxes")[0].GetProperty("label").GetString());

            var applyExplore = await CallRpcAsync(router, "pdf.workbench.applyToSpec", new
            {
                workspacePath = wsDir,
                figureId = "Doc_1#f1",
                specTopic = "diagram-explore"
            });
            Assert.True(applyExplore.GetProperty("ok").GetBoolean(), applyExplore.GetRawText());
            Assert.False(fakePort.LastExtractRequest!.ObfuscateAllLabels);
            Assert.True(fakePort.LastExtractRequest.DetectLabelsMetadataOnly);
            Assert.Equal(1, applyExplore.GetProperty("data").GetProperty("specData").GetProperty("hotspots").GetArrayLength());

            var applyImage = await CallRpcAsync(router, "pdf.workbench.applyToSpec", new
            {
                workspacePath = wsDir,
                figureId = "Doc_1#f1",
                specTopic = "image"
            });
            Assert.True(applyImage.GetProperty("ok").GetBoolean(), applyImage.GetRawText());
            Assert.False(fakePort.LastExtractRequest!.IncludeCaption);
            Assert.Equal("Figure 2.1: Cardiac Chambers", applyImage.GetProperty("data").GetProperty("specData").GetProperty("caption").GetString());

            // Table preset parses GFM markdown directly into title/headers/rows
            var mdFile = Path.Combine(wsDir, "table.md");
            await File.WriteAllTextAsync(mdFile, "| Vessel | Pressure |\n| --- | --- |\n| Aorta | 120 mmHg |\n| Vena Cava | 5 mmHg |\n");
            fakePort.NextCaption = "Table 1: Pressures";
            fakePort.NextMarkdownPath = mdFile;

            var applyTable = await CallRpcAsync(router, "pdf.workbench.applyToSpec", new
            {
                workspacePath = wsDir,
                figureId = "Doc_1#f1",
                specTopic = "table"
            });
            Assert.True(applyTable.GetProperty("ok").GetBoolean(), applyTable.GetRawText());
            var tableData = applyTable.GetProperty("data").GetProperty("specData");
            Assert.Equal("Table 1: Pressures", tableData.GetProperty("title").GetString());
            Assert.Equal(2, tableData.GetProperty("headers").GetArrayLength());
            Assert.Equal(2, tableData.GetProperty("rows").GetArrayLength());

            // Table preset returns a clear validation error when no GFM table markdown can be parsed
            fakePort.NextMarkdownPath = null;
            var applyBadTable = await CallRpcAsync(router, "pdf.workbench.applyToSpec", new
            {
                workspacePath = wsDir,
                figureId = "Doc_1#f1",
                specTopic = "table"
            });
            Assert.False(applyBadTable.GetProperty("ok").GetBoolean());
            Assert.Equal("Pdf.TableParseFailed", applyBadTable.GetProperty("error").GetProperty("code").GetString());

            // pdf.runtime.install forwards force: true
            var forceInstall = await CallRpcAsync(router, "pdf.runtime.install", new { provider = "cpu", includeModel = true, force = true });
            Assert.True(forceInstall.GetProperty("ok").GetBoolean(), forceInstall.GetRawText());
            Assert.True(fakePort.LastInstallForce);
        }
    }

    [Fact]
    public async Task PdfExtract_ForwardsIgnoreSavedMasks_AndResolvesSourcePdfDirWhenNoWorkspace()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_extract_standalone");
        var pdfDir = fixture.SubDir("standalone_pdfs");
        var pdfPath = Path.Combine(pdfDir, "anatomy.pdf");
        await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n"u8.ToArray());

        var fakePort = new FakePdfExtractionPort(pdfDir);
        var (provider, _, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });

        await using (provider)
        {
            using var scope = provider.CreateScope();
            var missingWs = Path.Combine(fixture.WorkDir, "no_such_ws");
            var extractHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.ExtractPdfFiguresHandler>();
            var res = await extractHandler.HandleAsync(new Meloberry.Application.Media.ExtractPdfFiguresCommand(
                WorkspaceDirectory: missingWs,
                PdfPath: "Doc_2026_cached",
                Selectors: ["all"],
                OutputSubdirectory: null,
                IgnoreSavedMasks: true,
                SourcePdfPath: pdfPath));

            Assert.True(res.IsSuccess, res.Error?.Description);
            Assert.NotNull(fakePort.LastExtractRequest);
            Assert.True(fakePort.LastExtractRequest!.IgnoreSavedMasks);
            Assert.Equal(Path.Combine(pdfDir, "anatomy_figures"), fakePort.LastExtractRequest.OutputDirectory);
        }
    }

    [Fact]
    public async Task SessionCanvasHtml_Renders19SpecModels_ResolvesWorkspaceImages_AndHandlesSyntaxErrors()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_canvas_19spec");
        var wsDir = fixture.SubDir("ws_canvas");

        var mockAssets = new MockAssetPreviewHost();
        var (provider, router, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IAssetPreviewHost>(mockAssets));
            services.Replace(ServiceDescriptor.Singleton<IAssetUrlResolver>(new DelegateAssetUrlResolver(p => mockAssets.BuildAssetUrl(p))));
        });

        await using (provider)
        {
            var actRes = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, title = "Cardio", agenticMode = false });
            Assert.True(actRes.GetProperty("ok").GetBoolean(), actRes.GetRawText());
            var sid = actRes.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;
            var storageDir = actRes.GetProperty("data").GetProperty("session").GetProperty("workingDirectory").GetString()!;
            var assetsDir = Path.Combine(storageDir, "assets");
            var notesDir = Path.Combine(storageDir, "notes");
            Directory.CreateDirectory(assetsDir);
            Directory.CreateDirectory(notesDir);

            var imgPath = Path.Combine(assetsDir, "heart.png");
            await File.WriteAllBytesAsync(imgPath, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
            await File.WriteAllTextAsync(Path.Combine(notesDir, "pearl.md"), "Linked clinical note.");

            var addArt = await CallRpcAsync(router, "session.mutate", new { sessionId = sid, op = "add-comp", componentKind = "article", title = "Heart" });
            var artId = addArt.GetProperty("data").GetProperty("targetComponentId").GetString()!;

            var addCallout = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid,
                op = "add-spec",
                componentId = artId,
                topic = "callout",
                contentMode = "bodyFile",
                bodyFile = "notes/pearl.md",
                data = new { tone = "clinical", title = "Clinical Note" }
            });
            Assert.True(addCallout.GetProperty("ok").GetBoolean(), addCallout.GetRawText());

            var addImg = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid,
                op = "add-spec",
                componentId = artId,
                topic = "image",
                contentMode = "data",
                data = new { imagePath = "assets/heart.png", caption = "Figure 1" }
            });
            Assert.True(addImg.GetProperty("ok").GetBoolean(), addImg.GetRawText());

            var canvasRes = await CallRpcAsync(router, "session.canvas.html", new { sessionId = sid, componentId = artId, appTheme = "dark" });
            Assert.True(canvasRes.GetProperty("ok").GetBoolean(), canvasRes.GetRawText());
            var html = canvasRes.GetProperty("data").GetProperty("html").GetString()!;

            Assert.Contains("Linked clinical note.", html);
            Assert.Contains("heart.png", html);
            Assert.Matches(@"\w+\.blocks(?:\[['""]callout['""]\]|\.callout)\s*=", html);
            Assert.Contains("#canvasStage[data-theme=\"dark\"]", html);
        }
    }

    [Fact]
    public async Task ReviewRpc_StatusAndOpenDeck_BuildAndServeCrossWorkspaceDeck()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_review_rpc");
        var (provider, router, _, _) = CreateGuiHost(fixture);

        await using (provider)
        {
            var initialStatus = await CallRpcAsync(router, "review.status", new { limit = 30 });
            Assert.True(initialStatus.GetProperty("ok").GetBoolean(), initialStatus.GetRawText());
            Assert.Equal(0, initialStatus.GetProperty("data").GetProperty("dueCount").GetInt32());

            using var scope = provider.CreateScope();
            var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
            var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
            var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

            var applied = await apply.HandleAsync(new ApplySpecCommand(
                null,
                """{"schemaVersion":"0.0","title":"GUI Review Quiz","components":[{"id":"quiz_1","kind":"quiz","title":"GUI Review Quiz","specs":[{"id":"mcq_1","topic":"mcq","data":{"text":"2+2?","options":[{"text":"4","isCorrect":true},{"text":"5","isCorrect":false}]}}]}]}""",
                WorkingDirectory: fixture.SubDir("ws_gui_rev")));
            Assert.True(applied.IsSuccess, applied.Error?.Description);

            var session = (await repo.FindSessionAsync(applied.Value.TargetId))!.Session;
            var qId = session.Components[0].Quiz!.Questions[0].Id;

            var completedAt = DateTimeOffset.UtcNow.AddDays(-2);
            var report = new SessionAnalysisReport(
                "1.0", session.Id, "GUI Review Quiz",
                completedAt.AddMinutes(-1).ToString("O"), completedAt.ToString("O"), 60_000,
                new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
                [new SlideAnalysisEntry(1, qId, "mcq", 10_000, 1, 1, [2], [1], false, false, null, null)],
                [qId]);
            var recRes = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report));
            Assert.True(recRes.IsSuccess, recRes.Error?.Description);

            var dueStatus = await CallRpcAsync(router, "review.status", new { limit = 30 });
            Assert.True(dueStatus.GetProperty("ok").GetBoolean(), dueStatus.GetRawText());
            Assert.Equal(1, dueStatus.GetProperty("data").GetProperty("dueCount").GetInt32());

            var openRes = await CallRpcAsync(router, "review.openDeck", new { limit = 30 });
            Assert.True(openRes.GetProperty("ok").GetBoolean(), openRes.GetRawText());
            var openData = openRes.GetProperty("data");
            Assert.Equal(1, openData.GetProperty("includedCount").GetInt32());
            Assert.StartsWith("http://", openData.GetProperty("url").GetString(), StringComparison.OrdinalIgnoreCase);

            var closeRes = await CallRpcAsync(router, "viewer.close");
            Assert.True(closeRes.GetProperty("ok").GetBoolean(), closeRes.GetRawText());

            // Analytics RPCs: dashboard, insights, examTarget set/delete, leechThreshold, ingestReport, ingestFolder & review.openCramDeck
            var examSetRes = await CallRpcAsync(router, "analytics.examTarget.set", new
            {
                workspaceId = session.Id,
                examName = "Math Quiz Exam",
                targetDateUtc = DateTimeOffset.UtcNow.AddDays(10).ToString("O"),
                dailyCap = 25
            });
            Assert.True(examSetRes.GetProperty("ok").GetBoolean(), examSetRes.GetRawText());

            var dashRes = await CallRpcAsync(router, "analytics.dashboard", new { workspaceId = session.Id, windowDays = 30 });
            Assert.True(dashRes.GetProperty("ok").GetBoolean(), dashRes.GetRawText());
            var dashData = dashRes.GetProperty("data");
            Assert.Equal(1, dashData.GetProperty("kpis").GetProperty("totalTrackedCards").GetInt32());
            Assert.Equal(14, dashData.GetProperty("forecast14Days").GetArrayLength());
            Assert.Equal(1, dashData.GetProperty("examTargets").GetArrayLength());

            var insRes = await CallRpcAsync(router, "analytics.insights", new { workspaceId = session.Id, top = 10 });
            Assert.True(insRes.GetProperty("ok").GetBoolean(), insRes.GetRawText());
            Assert.Contains("2+2?", insRes.GetProperty("data").GetProperty("items")[0].GetProperty("promptExcerpt").GetString());

            var threshRes = await CallRpcAsync(router, "analytics.leechThreshold.set", new { leechThreshold = 1 });
            Assert.True(threshRes.GetProperty("ok").GetBoolean(), threshRes.GetRawText());
            Assert.Equal(1, threshRes.GetProperty("data").GetProperty("activeLeechCount").GetInt32());

            var cramOpenRes = await CallRpcAsync(router, "review.openCramDeck", new { workspaceId = session.Id, limit = 10, leechesOnly = true });
            Assert.True(cramOpenRes.GetProperty("ok").GetBoolean(), cramOpenRes.GetRawText());
            Assert.Equal("cram", cramOpenRes.GetProperty("data").GetProperty("sessionMode").GetString());
            Assert.True((await CallRpcAsync(router, "viewer.close")).GetProperty("ok").GetBoolean());

            // Offline folder import deduplicates already-ingested reports and imports new ones
            var importDir = fixture.SubDir("offline_imports");
            var newCompleted = DateTimeOffset.UtcNow.AddHours(-1);
            var report2 = report with { CompletedAtUtc = newCompleted.ToString("O"), StartedAtUtc = newCompleted.AddMinutes(-1).ToString("O") };
            var jsonOpts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            await File.WriteAllTextAsync(Path.Combine(importDir, "run1.analysis.json"), JsonSerializer.Serialize(report, jsonOpts));
            await File.WriteAllTextAsync(Path.Combine(importDir, "run2.analysis.json"), JsonSerializer.Serialize(report2, jsonOpts));

            var folderRes = await CallRpcAsync(router, "analytics.ingestFolder", new { folderPath = importDir });
            Assert.True(folderRes.GetProperty("ok").GetBoolean(), folderRes.GetRawText());
            var folderData = folderRes.GetProperty("data");
            Assert.Equal(2, folderData.GetProperty("scannedFiles").GetInt32());
            Assert.Equal(1, folderData.GetProperty("importedCount").GetInt32());
            Assert.Equal(1, folderData.GetProperty("duplicateCount").GetInt32());
            Assert.Equal(0, folderData.GetProperty("failedCount").GetInt32());
            Assert.Equal(1, folderData.GetProperty("totalCardsUpdated").GetInt32());

            var examDelRes = await CallRpcAsync(router, "analytics.examTarget.delete", new { workspaceId = session.Id });
            Assert.True(examDelRes.GetProperty("ok").GetBoolean(), examDelRes.GetRawText());
            Assert.True(examDelRes.GetProperty("data").GetProperty("deleted").GetBoolean());
        }
    }

    [Fact]
    public async Task PackageRpc_InspectImportConflictAndCourseExport_WorkEndToEnd()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_pkg_rpc");
        var (provider, router, _, _) = CreateGuiHost(fixture);

        await using (provider)
        {
            using var scope = provider.CreateScope();
            var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
            var ws = fixture.SubDir("ws_pkg");
            var a1 = (await apply.HandleAsync(new ApplySpecCommand(
                null,
                """{"schemaVersion":"0.0","title":"RPC Session 1","components":[{"id":"art_1","kind":"article","title":"Note","specs":[{"id":"t1","topic":"text","data":{"text":"Alpha"}}]}]}""",
                WorkingDirectory: ws))).Value;
            var a2 = (await apply.HandleAsync(new ApplySpecCommand(
                null,
                """{"schemaVersion":"0.0","title":"RPC Session 2","components":[{"id":"art_2","kind":"article","title":"Note 2","specs":[{"id":"t2","topic":"text","data":{"text":"Beta"}}]}]}""",
                WorkingDirectory: ws))).Value;

            var pkgOut = Path.Combine(fixture.TempRoot, "rpc_course.mbypkg");
            var expRes = await CallRpcAsync(router, "pkg.exportCourse", new
            {
                sessionIds = new[] { a1.TargetId, a2.TargetId },
                title = "Studio Course",
                outputPath = pkgOut
            });
            Assert.True(expRes.GetProperty("ok").GetBoolean(), expRes.GetRawText());

            var inspRes = await CallRpcAsync(router, "pkg.inspect", new { packagePath = pkgOut });
            Assert.True(inspRes.GetProperty("ok").GetBoolean(), inspRes.GetRawText());
            var inspData = inspRes.GetProperty("data");
            Assert.Equal("course", inspData.GetProperty("kind").GetString());
            Assert.True(inspData.GetProperty("integrityVerified").GetBoolean());
            Assert.Equal(2, inspData.GetProperty("conflictingSessionIds").GetArrayLength());

            var copyRes = await CallRpcAsync(router, "pkg.import", new { packagePath = pkgOut, conflictPolicy = "copy" });
            Assert.True(copyRes.GetProperty("ok").GetBoolean(), copyRes.GetRawText());
            Assert.Equal(2, copyRes.GetProperty("data").GetProperty("sessions").GetArrayLength());
        }
    }

    [Fact]
    public async Task MediaRpc_LibraryThumbnailOptimizeAndUnusedAssetHygiene_WorkEndToEnd()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_media_rpc");
        var mockAssets = new MockAssetPreviewHost();
        var (provider, router, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IAssetPreviewHost>(mockAssets));
        });

        await using (provider)
        {
            var createRes = await CallRpcAsync(router, "session.create", new { title = "Media Studio Session", subject = "Biology", topic = "Cells", ensureDefaultComponent = true });
            Assert.True(createRes.GetProperty("ok").GetBoolean(), createRes.GetRawText());
            var sessionId = createRes.GetProperty("data").GetProperty("sessionId").GetString()!;
            var storageDir = createRes.GetProperty("data").GetProperty("storageDirectory").GetString()!;

            var imgPath = Path.Combine(fixture.SubDir("rpc_media_in"), "cell.png");
            await TestAssets.WritePngAsync(imgPath);

            var upRes = await CallRpcAsync(router, "session.upload", new { sessionId, sourceFilePath = imgPath, role = "asset" });
            Assert.True(upRes.GetProperty("ok").GetBoolean(), upRes.GetRawText());
            var sha = upRes.GetProperty("data").GetProperty("sha256").GetString()!;

            // 1. Media library overview returns asset + thumbnail URL
            var libRes = await CallRpcAsync(router, "media.library.get", new { includeThumbnails = true, thumbnailSizePx = 160 });
            Assert.True(libRes.GetProperty("ok").GetBoolean(), libRes.GetRawText());
            var libData = libRes.GetProperty("data");
            Assert.Equal(1, libData.GetProperty("uniqueAssetCount").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(libData.GetProperty("assets")[0].GetProperty("thumbnailUrl").GetString()));

            // 2. Explicit thumbnail RPC returns cached dimensions
            var thumbRes = await CallRpcAsync(router, "media.asset.thumbnail", new { sha256 = sha, maxSizePx = 160 });
            Assert.True(thumbRes.GetProperty("ok").GetBoolean(), thumbRes.GetRawText());
            Assert.Equal(160, thumbRes.GetProperty("data").GetProperty("width").GetInt32());

            // 3. Optimize Vault image down to max 256px
            var optRes = await CallRpcAsync(router, "media.asset.optimize", new { sha256 = sha, maxDimensionPx = 256 });
            Assert.True(optRes.GetProperty("ok").GetBoolean(), optRes.GetRawText());
            Assert.True(optRes.GetProperty("data").GetProperty("modified").GetBoolean());
            Assert.Equal(256, optRes.GetProperty("data").GetProperty("optimizedWidth").GetInt32());

            // 4. Scan and prune unused assets in the session
            var scanRes = await CallRpcAsync(router, "media.session.assets.scan", new { sessionId });
            Assert.True(scanRes.GetProperty("ok").GetBoolean(), scanRes.GetRawText());
            Assert.Equal(1, scanRes.GetProperty("data").GetProperty("unusedAssetCount").GetInt32());

            var pruneRes = await CallRpcAsync(router, "media.session.assets.prune", new { sessionId, pruneVaultOrphans = true });
            Assert.True(pruneRes.GetProperty("ok").GetBoolean(), pruneRes.GetRawText());
            Assert.Equal(1, pruneRes.GetProperty("data").GetProperty("removedFileCount").GetInt32());
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(storageDir, "assets")));
        }
    }

    [Fact]
    public async Task PdfRpcController_NewParityMethods_OutlineOcrEquationCitationAndBatch_RouteCleanly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_pdf_parity");
        var wsDir = fixture.SubDir("ws_parity");
        var fakePort = new FakePdfExtractionPort(wsDir);
        var (provider, router, _, _) = CreateGuiHost(fixture, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePort));
        });

        await using (provider)
        {
            // Verify all new parity methods are registered in SupportedMethods
            Assert.Contains("pdf.doc.outline", PdfRpcController.SupportedMethods);
            Assert.Contains("pdf.figure.ocr", PdfRpcController.SupportedMethods);
            Assert.Contains("pdf.equation.extract", PdfRpcController.SupportedMethods);
            Assert.Contains("pdf.workbench.batchApplyToSpec", PdfRpcController.SupportedMethods);
            Assert.Contains("pdf.workbench.unpackToSession", PdfRpcController.SupportedMethods);
            Assert.Contains("pdf.citation.open", PdfRpcController.SupportedMethods);

            var actRes = await CallRpcAsync(router, "workflow.activate", new { workspacePath = wsDir, title = "PDF Parity", agenticMode = false, ensureDefaultComponent = true });
            Assert.True(actRes.GetProperty("ok").GetBoolean(), actRes.GetRawText());
            var sid = actRes.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetString()!;

            // 1. pdf.citation.open validates pageNumber and resolves fallback sourcePath cleanly
            var badCite = await CallRpcAsync(router, "pdf.citation.open", new { pageNumber = 0 });
            Assert.False(badCite.GetProperty("ok").GetBoolean());

            var citeRes = await CallRpcAsync(router, "pdf.citation.open", new
            {
                pageNumber = 7,
                sourcePath = Path.Combine(wsDir, "cardiology.pdf"),
                region = new[] { 0.1, 0.2, 0.4, 0.3 }
            });
            Assert.True(citeRes.GetProperty("ok").GetBoolean(), citeRes.GetRawText());
            Assert.Equal(7, citeRes.GetProperty("data").GetProperty("pageNumber").GetInt32());
            Assert.Equal("cardiology", citeRes.GetProperty("data").GetProperty("sourceTitle").GetString());

            // 2. Missing-param validation on outline, ocr, equation, unpack
            var missingOutline = await CallRpcAsync(router, "pdf.doc.outline", new { });
            Assert.False(missingOutline.GetProperty("ok").GetBoolean());
            var missingOcr = await CallRpcAsync(router, "pdf.figure.ocr", new { });
            Assert.False(missingOcr.GetProperty("ok").GetBoolean());
            var missingEq = await CallRpcAsync(router, "pdf.equation.extract", new { });
            Assert.False(missingEq.GetProperty("ok").GetBoolean());
            var missingUnpack = await CallRpcAsync(router, "pdf.workbench.unpackToSession", new { });
            Assert.False(missingUnpack.GetProperty("ok").GetBoolean());

            // 3. Atomic batch apply queues multiple items into the active session
            await TestAssets.WritePngAsync(Path.Combine(wsDir, "assets", "fig_2.1.png"));
            var batchRes = await CallRpcAsync(router, "pdf.workbench.batchApplyToSpec", new
            {
                sessionId = sid,
                workspacePath = wsDir,
                items = new object[]
                {
                    new { figureId = "Fig_1", specTopic = "image" },
                    new { figureId = "Fig_2", specTopic = "text", equationLatex = "\\frac{a}{b}" }
                }
            });
            Assert.True(batchRes.GetProperty("ok").GetBoolean(), batchRes.GetRawText());
            Assert.Equal(2, batchRes.GetProperty("data").GetProperty("addedCount").GetInt32());
            Assert.Equal(2, batchRes.GetProperty("data").GetProperty("applied").GetArrayLength());
        }
    }

    [Fact]
    public async Task GuiOverhaul_SessionStudyInitialUploadsPresetImportExportAndReviewParity_WorkEndToEnd()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_overhaul_parity");
        var (provider, router, _, _) = CreateGuiHost(fixture);

        await using (provider)
        {
            // 1. ShellRpcController removed dead shell.file.download and exposes defaultExportDirectory
            Assert.DoesNotContain("shell.file.download", ShellRpcController.SupportedMethods);
            var deadDownload = await CallRpcAsync(router, "shell.file.download", new { sourceFilePath = "a.png" });
            Assert.False(deadDownload.GetProperty("ok").GetBoolean());
            Assert.Equal("Rpc.MethodNotFound", deadDownload.GetProperty("error").GetProperty("code").GetString());

            var hostInfo = await CallRpcAsync(router, "shell.host.info");
            Assert.True(hostInfo.GetProperty("ok").GetBoolean(), hostInfo.GetRawText());
            Assert.False(string.IsNullOrWhiteSpace(hostInfo.GetProperty("data").GetProperty("defaultExportDirectory").GetString()));

            // 2. session.create with initialUploads ingests into Vault
            var srcImg = Path.Combine(fixture.SubDir("incoming"), "anatomy.png");
            await TestAssets.WritePngAsync(srcImg);
            var created = await CallRpcAsync(router, "session.create", new
            {
                title = "Cardiology Review",
                subject = "Cardiology",
                topic = "Valves",
                description = "Managed study session",
                initialUploads = new[] { srcImg }
            });
            Assert.True(created.GetProperty("ok").GetBoolean(), created.GetRawText());
            var sessionId = created.GetProperty("data").GetProperty("sessionId").GetString()!;
            var storageDir = created.GetProperty("data").GetProperty("storageDirectory").GetString()!;
            Assert.Equal(1, created.GetProperty("data").GetProperty("uploads").GetArrayLength());

            // 3. session.study returns Session.NoRenderableContent on an empty session
            var emptyStudy = await CallRpcAsync(router, "session.study", new { sessionId });
            Assert.False(emptyStudy.GetProperty("ok").GetBoolean());
            Assert.Equal("Session.NoRenderableContent", emptyStudy.GetProperty("error").GetProperty("code").GetString());

            // Add a valid quiz question + 1 incomplete pending question -> session.study succeeds partially with skippedItems!
            var addComp = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId,
                op = "add-comp",
                componentKind = "quiz",
                title = "Core Quiz"
            });
            Assert.True(addComp.GetProperty("ok").GetBoolean(), addComp.GetRawText());
            var compId = addComp.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString()!;

            var addSpec = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId,
                op = "add-spec",
                componentId = compId,
                topic = "mcq",
                contentMode = "data",
                data = new
                {
                    text = "Which valve separates the left atrium and left ventricle?",
                    isMultiCorrect = false,
                    options = new object[]
                    {
                        new { text = "Mitral valve", isCorrect = true },
                        new { text = "Tricuspid valve", isCorrect = false }
                    }
                }
            });
            Assert.True(addSpec.GetProperty("ok").GetBoolean(), addSpec.GetRawText());

            var addPending = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId,
                op = "add-spec",
                componentId = compId,
                topic = "mcq"
            });
            Assert.True(addPending.GetProperty("ok").GetBoolean(), addPending.GetRawText());
            var pendingSpecId = addPending.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            // Partial Study Reader works immediately and reports skippedItems[1]
            var partialStudy = await CallRpcAsync(router, "session.study", new { sessionId });
            Assert.True(partialStudy.GetProperty("ok").GetBoolean(), partialStudy.GetRawText());
            Assert.StartsWith("http://127.0.0.1:", partialStudy.GetProperty("data").GetProperty("url").GetString());
            Assert.Equal(1, partialStudy.GetProperty("data").GetProperty("skippedItems").GetArrayLength());
            Assert.True((await CallRpcAsync(router, "viewer.close")).GetProperty("ok").GetBoolean());

            // Remove pending spec so session is 100% ready
            var rmPending = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId,
                op = "rm-spec",
                componentId = compId,
                specId = pendingSpecId
            });
            Assert.True(rmPending.GetProperty("ok").GetBoolean(), rmPending.GetRawText());

            var editorCheck = await CallRpcAsync(router, "session.editor.get", new { sessionId });
            Assert.True(editorCheck.GetProperty("ok").GetBoolean(), editorCheck.GetRawText());
            Assert.True(editorCheck.GetProperty("data").GetProperty("readiness").GetProperty("isReady").GetBoolean());

            // 4. preset.export and preset.import round-trip
            var exportDir = fixture.SubDir("exports");
            var presetFile = Path.Combine(exportDir, "cardio.mbypreset");
            var exportedPreset = await CallRpcAsync(router, "preset.export", new
            {
                outputFilePath = presetFile,
                sessionId,
                name = "Cardio Quiz Template"
            });
            Assert.True(exportedPreset.GetProperty("ok").GetBoolean(), exportedPreset.GetRawText());
            Assert.True(File.Exists(presetFile));

            var importedPreset = await CallRpcAsync(router, "preset.import", new { filePath = presetFile });
            Assert.True(importedPreset.GetProperty("ok").GetBoolean(), importedPreset.GetRawText());
            Assert.Equal("Cardio Quiz Template", importedPreset.GetProperty("data").GetProperty("name").GetString());

            // 5. Export into defaultExportDirectory and open via session.study
            var expRes = await CallRpcAsync(router, "session.export", new
            {
                sessionId,
                exportTarget = "mbypkg",
                defaultExportDirectory = exportDir
            });
            Assert.True(expRes.GetProperty("ok").GetBoolean(), expRes.GetRawText());
            var pkgOut = expRes.GetProperty("data").GetProperty("packagePath").GetString()!;
            Assert.StartsWith(exportDir, pkgOut, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(pkgOut));

            var studyRes = await CallRpcAsync(router, "session.study", new { sessionId });
            Assert.True(studyRes.GetProperty("ok").GetBoolean(), studyRes.GetRawText());
            Assert.StartsWith("http://127.0.0.1:", studyRes.GetProperty("data").GetProperty("url").GetString());
            Assert.Equal(0, studyRes.GetProperty("data").GetProperty("skippedItems").GetArrayLength());
            Assert.True((await CallRpcAsync(router, "viewer.close")).GetProperty("ok").GetBoolean());

            // 6. review.reconcile works cleanly across workspaces and review.exportDeck exports a due .mbypkg
            var recRes = await CallRpcAsync(router, "review.reconcile", new { });
            Assert.True(recRes.GetProperty("ok").GetBoolean(), recRes.GetRawText());
            Assert.True(recRes.GetProperty("data").GetProperty("scannedWorkspaces").GetInt32() >= 1);

            // Seed a due review item via analytics.ingestReport so review.exportDeck has due cards
            using var scope = provider.CreateScope();
            var wsRepo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
            var resolved = await wsRepo.FindSessionAsync(sessionId);
            Assert.NotNull(resolved);
            var qId = resolved!.Session.Components[0].Quiz!.Questions[0].Id;
            var completedAt = DateTimeOffset.UtcNow.AddDays(-2);
            var seedReport = new SessionAnalysisReport(
                "1.0",
                sessionId,
                "Cardiology Review",
                completedAt.AddMinutes(-1).ToString("O"),
                completedAt.ToString("O"),
                12_000,
                new SessionAnalysisSummary(1, 1, 0, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
                [new SlideAnalysisEntry(1, qId, "mcq", 8_000, 1, 1, [2], [1], false, false, null, null)],
                [qId]);
            var jsonOpts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            var ingestRes = await CallRpcAsync(router, "analytics.ingestReport", new
            {
                inlineJson = JsonSerializer.Serialize(seedReport, jsonOpts),
                sourceOrigin = "unit-test"
            });
            Assert.True(ingestRes.GetProperty("ok").GetBoolean(), ingestRes.GetRawText());

            var reviewPkgPath = Path.Combine(exportDir, "due-review.mbypkg");
            var exportDeckRes = await CallRpcAsync(router, "review.exportDeck", new
            {
                outputPath = reviewPkgPath,
                targetPlatform = "android",
                limit = 20
            });
            Assert.True(exportDeckRes.GetProperty("ok").GetBoolean(), exportDeckRes.GetRawText());
            Assert.True(File.Exists(reviewPkgPath));
            Assert.Equal(1, exportDeckRes.GetProperty("data").GetProperty("includedCount").GetInt32());
        }
    }

    [Fact]
    public async Task ShellNoticesGet_ReturnsBundledOpenSourceLibrariesAndFullNoticeText()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_oss_notice");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var res = await CallRpcAsync(router, "shell.notices.get");
            Assert.True(res.GetProperty("ok").GetBoolean(), res.GetRawText());

            var data = res.GetProperty("data");
            var libraries = data.GetProperty("libraries").EnumerateArray().ToList();
            Assert.True(libraries.Count >= 9, $"Expected at least 9 open-source libraries, found {libraries.Count}.");

            var names = libraries.Select(l => l.GetProperty("name").GetString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("SkiaSharp", names);
            Assert.Contains("MiniSearch", names);
            Assert.Contains("KaTeX", names);
            Assert.Contains("Markdig", names);
            Assert.Contains("Microsoft.Data.Sqlite", names);
            Assert.Contains("PDFiumCore", names);
            Assert.Contains("Microsoft.ML.OnnxRuntime.Managed", names);
            Assert.Contains("Microsoft.Web.WebView2", names);

            foreach (var lib in libraries)
            {
                Assert.False(string.IsNullOrWhiteSpace(lib.GetProperty("version").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(lib.GetProperty("license").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(lib.GetProperty("purpose").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(lib.GetProperty("url").GetString()));
            }

            var noticeText = data.GetProperty("noticeText").GetString();
            Assert.False(string.IsNullOrWhiteSpace(noticeText));
            Assert.Contains("SkiaSharp", noticeText!, StringComparison.Ordinal);
            Assert.Contains("MiniSearch", noticeText!, StringComparison.Ordinal);
            Assert.Contains("MIT License", noticeText!, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task PresetApply_RequiresForceWhenAuthoredContentExists_AndPresetSaveRejectsInvalidSpecScope()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_preset_guard");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var created = await CallRpcAsync(router, "session.create", new
            {
                title = "Preset Guard Session",
                subject = "Cardiology",
                topic = "ECG"
            });
            Assert.True(created.GetProperty("ok").GetBoolean(), created.GetRawText());
            var sessionId = created.GetProperty("data").GetProperty("sessionId").GetString()!;

            // 1. Applying preset to an empty session succeeds without force
            var applyEmpty = await CallRpcAsync(router, "preset.apply", new
            {
                presetId = "session-standard-study",
                sessionId
            });
            Assert.True(applyEmpty.GetProperty("ok").GetBoolean(), applyEmpty.GetRawText());
            var compId = applyEmpty.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString()!;

            // 2. Author real content in the session
            var addText = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId,
                op = "add-spec",
                componentId = compId,
                topic = "text",
                contentMode = "data",
                data = new { text = "Authored ECG interpretation notes." }
            });
            Assert.True(addText.GetProperty("ok").GetBoolean(), addText.GetRawText());

            // 3. preset.apply without force MUST return Preset.OverwriteRequiresForce
            var blocked = await CallRpcAsync(router, "preset.apply", new
            {
                presetId = "session-rapid-revision",
                sessionId
            });
            Assert.False(blocked.GetProperty("ok").GetBoolean(), blocked.GetRawText());
            Assert.Equal("Preset.OverwriteRequiresForce", blocked.GetProperty("error").GetProperty("code").GetString());

            // 4. preset.apply with force:true succeeds
            var forced = await CallRpcAsync(router, "preset.apply", new
            {
                presetId = "session-rapid-revision",
                sessionId,
                force = true
            });
            Assert.True(forced.GetProperty("ok").GetBoolean(), forced.GetRawText());

            // 5. preset.save rejects invalid scope (mcq inside article)
            var badSave = await CallRpcAsync(router, "preset.save", new
            {
                preset = new
                {
                    formatVersion = 0,
                    scope = "workflow",
                    name = "Invalid GUI Preset",
                    workflowPreset = new
                    {
                        id = "custom-gui-bad",
                        name = "Invalid GUI Preset",
                        description = "Invalid scope",
                        components = new[]
                        {
                            new
                            {
                                id = "art_1",
                                kind = "article",
                                title = "Article",
                                orderedItems = new[]
                                {
                                    new { id = "bad_1", topic = "mcq", instanceNumber = 1, subtype = "single" }
                                }
                            }
                        }
                    }
                }
            });
            Assert.False(badSave.GetProperty("ok").GetBoolean(), badSave.GetRawText());
        }
    }

    private sealed class DelegateAssetUrlResolver(Func<string, string?> resolver) : IAssetUrlResolver
    {
        public string? ResolveAssetUrl(string fullFilePath) => resolver(fullFilePath);
    }
}
