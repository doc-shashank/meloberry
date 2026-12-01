using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.Gui.Hosting;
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
        public bool IsMaximized { get; private set; }
        public string? NextOpenFile { get; set; }
        public string? NextSaveFile { get; set; }
        public string? NextFolder { get; set; }
        public List<string> OpenedPaths { get; } = [];

        public void Minimize() => MinimizeCount++;
        public bool ToggleMaximize() => IsMaximized = !IsMaximized;
        public void Close() => CloseCount++;
        public void BeginDragMove() => DragCount++;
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

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                "Doc_stub", "Stub PDF", workspaceDirectory, pdfPath, 1, 0, "builtin", confidenceOverride ?? 0.35, "managed-fallback", [])));

        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Success([]));

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([]));
    }

    private sealed class StubDetailedPdfPort(string outputDir) : IPdfFigureExtractionPort
    {
        public PdfExtractRequest? LastExtractRequest { get; private set; }
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                true, "directml", "directml", "2.4.0", outputDir, "pretrained", Path.Combine(outputDir, "model.onnx"), true, Path.Combine(outputDir, "model.onnx"), 2048)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default)
        {
            onProgress?.Invoke($"Installing {provider}...");
            return GetRuntimeStatusAsync(ct);
        }

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, CancellationToken ct = default) =>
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

        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, CancellationToken ct = default)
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

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, CancellationToken ct = default) =>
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
            opts.AutoInstallMelomgRuntime = false;
        });
        services.AddSingleton<IWebMessageTransport>(transport);
        services.AddSingleton<IShellWindowBridge>(window);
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
    public async Task WorkspaceAndBuildControllers_RoundTripApplyListCheckAndBuildWithLiveEvent()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_ws");
        var (provider, router, transport, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var emptyList = await CallRpcAsync(router, "workspace.list", new { includeAll = true });
            Assert.True(emptyList.GetProperty("ok").GetBoolean());
            Assert.Equal(0, emptyList.GetProperty("data").GetArrayLength());

            var spec = new
            {
                kind = "session",
                name = "GUI Cardiac Physiology",
                components = new object[]
                {
                    new
                    {
                        kind = "article",
                        title = "Frank-Starling Law",
                        blocks = new object[]
                        {
                            new { kind = "text", text = "Increased venous return stretches ventricular myocytes and increases stroke volume." }
                        }
                    }
                }
            };

            var applyResp = await CallRpcAsync(router, "workspace.apply", new { spec });
            Assert.True(applyResp.GetProperty("ok").GetBoolean(), applyResp.GetRawText());
            var sessionId = applyResp.GetProperty("data").GetProperty("targetId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(sessionId));

            var listResp = await CallRpcAsync(router, "workspace.list", new { includeAll = true });
            Assert.True(listResp.GetProperty("ok").GetBoolean());
            Assert.Equal(1, listResp.GetProperty("data").GetArrayLength());

            var checkResp = await CallRpcAsync(router, "workspace.check", new { address = sessionId });
            Assert.True(checkResp.GetProperty("ok").GetBoolean());
            Assert.True(checkResp.GetProperty("data").GetProperty("isClean").GetBoolean());

            var webOutDir = fixture.SubDir("web_out");
            var buildResp = await CallRpcAsync(router, "build.webapp", new { address = sessionId, outputDirectory = webOutDir });
            Assert.True(buildResp.GetProperty("ok").GetBoolean(), buildResp.GetRawText());
            Assert.True(File.Exists(Path.Combine(webOutDir, "index.html")));

            Assert.Contains(transport.PostedEvents, e => e.EventName == "workspace.webappBuilt");
        }
    }

    [Fact]
    public async Task DraftLayoutAndPresetControllers_RoundTripHeadlessly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_draft");
        var (provider, router, transport, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var draftGet = await CallRpcAsync(router, "draft.get");
            Assert.True(draftGet.GetProperty("ok").GetBoolean(), draftGet.GetRawText());

            var mutate = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "patch-meta",
                title = "Neuroanatomy Rapid Review"
            });
            Assert.True(mutate.GetProperty("ok").GetBoolean(), mutate.GetRawText());
            Assert.Contains(transport.PostedEvents, e => e.EventName == "workspace.draftUpdated");

            var readiness = await CallRpcAsync(router, "draft.readiness");
            Assert.True(readiness.GetProperty("ok").GetBoolean(), readiness.GetRawText());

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
        }
    }

    [Fact]
    public async Task DraftRpcController_RejectsUnrecognizedEnumTokensWithValidationError()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_draft_enum_err");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var invalidWorkflow = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "patch-meta",
                workflowMode = "AgentAssisted"
            });
            Assert.False(invalidWorkflow.GetProperty("ok").GetBoolean());
            Assert.Equal("Draft.InvalidEnumValue", invalidWorkflow.GetProperty("error").GetProperty("code").GetString());

            var invalidContainer = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "patch-meta",
                container = "UnknownContainer"
            });
            Assert.False(invalidContainer.GetProperty("ok").GetBoolean());
            Assert.Equal("Draft.InvalidEnumValue", invalidContainer.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task MelomgController_RuntimeStatusAndStreamingProgressEventsWorkHeadlessly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_melomg");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var realStatus = await CallRpcAsync(router, "melomg.runtime.status");
            Assert.True(realStatus.GetProperty("ok").GetBoolean(), realStatus.GetRawText());
            var data = realStatus.GetProperty("data");
            bool available = data.GetProperty("available").GetBoolean();
            var status = data.GetProperty("status");
            Assert.False(string.IsNullOrWhiteSpace(status.GetProperty("activeInferenceEngine").GetString()));
            if (!available)
            {
                Assert.Equal("melomg-cli-missing", status.GetProperty("activeInferenceEngine").GetString());
                Assert.False(status.GetProperty("isInstalled").GetBoolean());
            }
        }

        using var fixture2 = new WorkspaceTestFixture("mby_gui_melomg_stream");
        var (provider2, router2, transport2, _) = CreateGuiHost(fixture2, services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, StubStreamingPdfPort>());
        });
        await using (provider2)
        {
            var install = await CallRpcAsync(router2, "melomg.runtime.install", new { provider = "cpu", includeModel = true });
            Assert.True(install.GetProperty("ok").GetBoolean(), install.GetRawText());
            Assert.True(install.GetProperty("data").GetProperty("isInstalled").GetBoolean());
            Assert.Equal(2, transport2.PostedEvents.Count(e => e.EventName == "melomg.progress"));
        }
    }

    [Fact]
    public async Task ExtendedWorkspaceAndVerifyControllers_RoundTripCloneScaffoldBatchSpecPrimeAndVerify()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_extended");
        var (provider, router, _, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            Assert.Contains("workspace.clone", router.RegisteredMethods);
            Assert.Contains("workspace.scaffold", router.RegisteredMethods);
            Assert.Contains("workspace.batch", router.RegisteredMethods);
            Assert.Contains("spec.get", router.RegisteredMethods);
            Assert.Contains("prime.generate", router.RegisteredMethods);
            Assert.Contains("analyze.verify", router.RegisteredMethods);

            var specResp = await CallRpcAsync(router, "spec.get", new { topics = new[] { "mcq" }, includeTemplates = true });
            Assert.True(specResp.GetProperty("ok").GetBoolean(), specResp.GetRawText());
            Assert.True(specResp.GetProperty("data").GetProperty("schemas").GetArrayLength() >= 1);

            var primeResp = await CallRpcAsync(router, "prime.generate", new { format = "card" });
            Assert.True(primeResp.GetProperty("ok").GetBoolean(), primeResp.GetRawText());
            Assert.Equal("0.1.0", primeResp.GetProperty("data").GetProperty("version").GetString());

            var spec = new
            {
                kind = "session",
                name = "Extended RPC Session",
                components = new object[]
                {
                    new
                    {
                        kind = "article",
                        title = "Source Article",
                        blocks = new object[]
                        {
                            new { kind = "text", text = "Initial study content." }
                        }
                    }
                }
            };
            var applyResp = await CallRpcAsync(router, "workspace.apply", new { spec });
            Assert.True(applyResp.GetProperty("ok").GetBoolean(), applyResp.GetRawText());
            var sessionId = applyResp.GetProperty("data").GetProperty("targetId").GetString()!;

            var cloneResp = await CallRpcAsync(router, "workspace.clone", new { address = $"{sessionId}#c1", targetContainerAddress = sessionId });
            Assert.True(cloneResp.GetProperty("ok").GetBoolean(), cloneResp.GetRawText());

            var batchOps = new object[]
            {
                new { op = "patch", addr = sessionId, set = new[] { "name=Patched Via Batch" } }
            };
            var batchResp = await CallRpcAsync(router, "workspace.batch", new { operations = batchOps });
            Assert.True(batchResp.GetProperty("ok").GetBoolean(), batchResp.GetRawText());

            var scaffoldBlueprint = new
            {
                title = "Scaffolded Study",
                container = "session",
                components = new object[]
                {
                    new
                    {
                        kind = "article",
                        title = "Overview",
                        selections = new object[]
                        {
                            new { topic = "text", quantity = 1 }
                        }
                    }
                }
            };
            var scaffoldDir = fixture.SubDir("scaffold_out");
            var scaffoldResp = await CallRpcAsync(router, "workspace.scaffold", new
            {
                blueprint = scaffoldBlueprint,
                format = "md",
                outputPath = scaffoldDir,
                allowPlaceholders = true
            });
            Assert.True(scaffoldResp.GetProperty("ok").GetBoolean(), scaffoldResp.GetRawText());

            var webOutDir = fixture.SubDir("verify_web_out");
            var buildResp = await CallRpcAsync(router, "build.webapp", new { address = sessionId, outputDirectory = webOutDir });
            Assert.True(buildResp.GetProperty("ok").GetBoolean(), buildResp.GetRawText());

            var verifyResp = await CallRpcAsync(router, "analyze.verify", new { webDirectory = webOutDir, staticOnly = true });
            Assert.True(verifyResp.GetProperty("ok").GetBoolean(), verifyResp.GetRawText());
            Assert.True(verifyResp.GetProperty("data").GetProperty("passed").GetBoolean());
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

            var folder = await CallRpcAsync(router, "shell.dialog.openFolder", new { title = "Pick" });
            Assert.Equal(window.NextFolder, folder.GetProperty("data").GetProperty("path").GetString());

            var setDir = await CallRpcAsync(router, "workspace.directory.set", new { directory = window.NextFolder });
            Assert.True(setDir.GetProperty("ok").GetBoolean());

            var unknown = await CallRpcAsync(router, "nonexistent.method");
            Assert.False(unknown.GetProperty("ok").GetBoolean());
            Assert.Equal("Rpc.MethodNotFound", unknown.GetProperty("error").GetProperty("code").GetString());

            // Verify inbound transport event pushes serialized response back to transport
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            transport.SimulateInbound("""{"id":"ping-1","method":"workspace.directory.get"}""");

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
    public async Task WorkflowRpcController_ActivateOpenPackageForEditAndViewerLifecycleWorkHeadlessly()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_phase3_wf");
        var (provider, router, transport, _) = CreateGuiHost(fixture);
        await using (provider)
        {
            var projectDir = fixture.SubDir("cardio_project");
            var activateResp = await CallRpcAsync(router, "workflow.activate", new
            {
                workspacePath = projectDir,
                container = "session",
                title = "Cardio Deck",
                description = "Phase 3 GUI test"
            });

            Assert.True(activateResp.GetProperty("ok").GetBoolean(), activateResp.GetRawText());
            var actData = activateResp.GetProperty("data");
            Assert.True(actData.GetProperty("liveSyncActive").GetBoolean());
            Assert.True(File.Exists(actData.GetProperty("agentsMdPath").GetString()!));
            Assert.True(File.Exists(actData.GetProperty("controlBatPath").GetString()!));

            var watcher = provider.GetRequiredService<IWorkspaceSignalWatcher>();
            Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDir)), watcher.WatchedDirectory);

            // Add a text spec and fill it so we can export both WebApp and .mbypkg
            var compId = actData.GetProperty("draft").GetProperty("components")[0].GetProperty("id").GetString()!;
            var addSpecResp = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "add-spec",
                workspacePath = projectDir,
                componentId = compId,
                topic = "text"
            });
            Assert.True(addSpecResp.GetProperty("ok").GetBoolean(), addSpecResp.GetRawText());
            var specId = addSpecResp.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setContentResp = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "set-content",
                workspacePath = projectDir,
                componentId = compId,
                specId,
                contentMode = "rawText",
                rawText = "Preload stretches myocardial fibers and increases stroke volume."
            });
            Assert.True(setContentResp.GetProperty("ok").GetBoolean(), setContentResp.GetRawText());

            var pkgPath = Path.Combine(fixture.WorkDir, "cardio.mbypkg");
            var webDir = fixture.SubDir("cardio_web");
            var finalizeResp = await CallRpcAsync(router, "draft.finalize", new
            {
                workspacePath = projectDir,
                exportTarget = "both",
                outputDirectory = webDir,
                packageOutputPath = pkgPath,
                includeAllThemes = true,
                allowPlaceholders = true
            });
            Assert.True(finalizeResp.GetProperty("ok").GetBoolean(), finalizeResp.GetRawText());
            Assert.True(File.Exists(pkgPath));
            Assert.True(File.Exists(Path.Combine(webDir, "index.html")));

            // Reject non-.mbypkg in workflow.openPackageForEdit
            var invalidPkgResp = await CallRpcAsync(router, "workflow.openPackageForEdit", new
            {
                packagePath = Path.Combine(webDir, "index.html")
            });
            Assert.False(invalidPkgResp.GetProperty("ok").GetBoolean());
            Assert.Equal("Package.InvalidExtension", invalidPkgResp.GetProperty("error").GetProperty("code").GetString());

            // Open valid .mbypkg for editing
            var editWorkDir = fixture.SubDir("cardio_edit");
            var openEditResp = await CallRpcAsync(router, "workflow.openPackageForEdit", new
            {
                packagePath = pkgPath,
                workingDirectory = editWorkDir,
                activateAgentBridge = true
            });
            Assert.True(openEditResp.GetProperty("ok").GetBoolean(), openEditResp.GetRawText());
            var editData = openEditResp.GetProperty("data");
            Assert.True(editData.GetProperty("liveSyncActive").GetBoolean());
            Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(editWorkDir)), watcher.WatchedDirectory);
            Assert.True(editData.GetProperty("draft").GetProperty("components").GetArrayLength() >= 1);

            // Viewer open WebApp folder
            var viewWebResp = await CallRpcAsync(router, "viewer.open", new { targetPath = webDir });
            Assert.True(viewWebResp.GetProperty("ok").GetBoolean(), viewWebResp.GetRawText());
            Assert.StartsWith("http://", viewWebResp.GetProperty("data").GetProperty("url").GetString()!, StringComparison.OrdinalIgnoreCase);

            // Viewer switch to .mbypkg (ephemeral temp folder)
            var viewPkgResp = await CallRpcAsync(router, "viewer.open", new { targetPath = pkgPath });
            Assert.True(viewPkgResp.GetProperty("ok").GetBoolean(), viewPkgResp.GetRawText());
            var pkgViewData = viewPkgResp.GetProperty("data");
            Assert.True(pkgViewData.GetProperty("isEphemeral").GetBoolean());
            var servedRoot = pkgViewData.GetProperty("servedRootPath").GetString()!;
            Assert.True(Directory.Exists(servedRoot));

            var statusResp = await CallRpcAsync(router, "viewer.status");
            Assert.True(statusResp.GetProperty("ok").GetBoolean());
            Assert.True(statusResp.GetProperty("data").GetProperty("active").GetBoolean());

            // Viewer close cleans up ephemeral temp directory
            var closeResp = await CallRpcAsync(router, "viewer.close");
            Assert.True(closeResp.GetProperty("ok").GetBoolean());
            Assert.True(closeResp.GetProperty("data").GetProperty("closed").GetBoolean());
            Assert.False(Directory.Exists(servedRoot));

            watcher.Stop();
        }
    }

    [Fact]
    public async Task WorkspaceEventBridge_ForwardsBusEventsToTransportWithSnapshotAndWithoutGuiDuplicates()
    {
        using var fixture = new WorkspaceTestFixture("mby_gui_phase3_events");
        var assetPreview = new MockAssetPreviewHost();
        var (provider, router, transport, window) = CreateGuiHost(fixture, services =>
        {
            services.AddSingleton<IAssetPreviewHost>(assetPreview);
        });

        await using (provider)
        {
            Assert.True(router.IsEventBridgeAttached);

            // GUI draft mutation should emit exactly ONE workspace.draftUpdated event
            while (transport.PostedEvents.TryDequeue(out _)) { }
            var mutate = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "patch-meta",
                title = "Single Event Check"
            });
            Assert.True(mutate.GetProperty("ok").GetBoolean(), mutate.GetRawText());
            Assert.Equal(1, transport.PostedEvents.Count(e => e.EventName == "workspace.draftUpdated"));

            // External bus event (as produced by FileSystemWorkspaceSignalWatcher) should forward refreshed draft snapshot
            while (transport.PostedEvents.TryDequeue(out _)) { }
            var eventBus = provider.GetRequiredService<IWorkspaceEventBus>();
            eventBus.PublishDraftUpdated(new DraftUpdatedEvent(
                WorkspacePath: fixture.WorkDir,
                Op: "add-comp",
                Summary: "External CLI added Article 2.",
                TargetComponentId: "c2",
                TargetSpecId: null,
                Source: "cli",
                SignalPath: Path.Combine(fixture.WorkDir, ".mby-signal.txt")));

            var forwarded = transport.PostedEvents.Where(e => e.EventName == "workspace.draftUpdated").ToList();
            Assert.Single(forwarded);
            var payloadJson = JsonSerializer.Serialize(forwarded[0].Payload, RpcJson.Options);
            using var doc = JsonDocument.Parse(payloadJson);
            Assert.Equal("cli", doc.RootElement.GetProperty("source").GetString());
            Assert.Equal("Single Event Check", doc.RootElement.GetProperty("draft").GetProperty("title").GetString());

            // External WebAppBuilt event should forward cleanly
            eventBus.PublishWebAppBuilt(new WebAppBuiltEvent("Ses_1", fixture.WorkDir, fixture.WorkDir, "External Build", Source: "cli"));
            Assert.Contains(transport.PostedEvents, e => e.EventName == "workspace.webappBuilt");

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
    public async Task Phase4_ActivateWorkspace_ExternalBatCliMutation_LiveSync_ReorderAndFinalize()
    {
        var cliExe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "Meloberry.Cli", "debug_win-x64", "mby.exe"));
        if (!File.Exists(cliExe))
        {
            cliExe = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "artifacts", "bin", "Meloberry.Cli", "debug_win-x64", "mby.exe"));
        }
        Assert.True(File.Exists(cliExe), $"Expected CLI executable at '{cliExe}'.");

        using var fixture = new WorkspaceTestFixture("mby_gui_phase4_e2e");
        var (provider, router, transport, _) = CreateGuiHost(fixture);
        provider.GetRequiredService<Meloberry.Infrastructure.MeloberryStorageOptions>().CliExecutablePath = cliExe;

        await using (provider)
        {
            var projectDir = fixture.SubDir("phase4_project");
            var activateResp = await CallRpcAsync(router, "workflow.activate", new
            {
                workspacePath = projectDir,
                container = "session",
                title = "Phase 4 E2E",
                description = "End-to-end live sync test"
            });
            Assert.True(activateResp.GetProperty("ok").GetBoolean(), activateResp.GetRawText());
            var controlBat = activateResp.GetProperty("data").GetProperty("controlBatPath").GetString()!;
            Assert.True(File.Exists(controlBat));

            // Clear any boot/activate events
            while (transport.PostedEvents.TryDequeue(out _)) { }

            // Invoke exported mby-pc.bat externally to add an Article component
            var addCompExit = await RunCmdAsync(projectDir, "mby-pc.bat draft comp add article --title \"Agent Article\" --json");
            Assert.True(addCompExit.ExitCode == 0, $"mby-pc.bat failed ({addCompExit.ExitCode}): {addCompExit.StdOut}\n{addCompExit.StdErr}");

            // Wait for FileSystemWorkspaceSignalWatcher -> IWorkspaceEventBus -> transport
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && !transport.PostedEvents.Any(e => e.EventName == "workspace.draftUpdated"))
            {
                await Task.Delay(50);
            }

            var updatedEvents = transport.PostedEvents.Where(e => e.EventName == "workspace.draftUpdated").ToList();
            Assert.NotEmpty(updatedEvents);

            // Get latest draft and find the newly added Article component
            var draftResp = await CallRpcAsync(router, "draft.get", new { workspacePath = projectDir });
            Assert.True(draftResp.GetProperty("ok").GetBoolean(), draftResp.GetRawText());
            var components = draftResp.GetProperty("data").GetProperty("draft").GetProperty("components");
            var agentComp = components.EnumerateArray().FirstOrDefault(c => c.GetProperty("title").GetString() == "Agent Article");
            Assert.NotEqual(JsonValueKind.Undefined, agentComp.ValueKind);
            var agentCompId = agentComp.GetProperty("id").GetString()!;

            // Invoke mby-pc.bat externally to add a spec with content
            var addSpecExit = await RunCmdAsync(projectDir, $"mby-pc.bat draft spec add {agentCompId} text --raw \"Live agent note.\" --json");
            Assert.True(addSpecExit.ExitCode == 0, $"mby-pc.bat spec add failed ({addSpecExit.ExitCode}): {addSpecExit.StdOut}\n{addSpecExit.StdErr}");

            // Reorder components (move Agent Article to index 0)
            var moveCompResp = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "move-comp",
                workspacePath = projectDir,
                componentId = agentCompId,
                targetIndex = 0
            });
            Assert.True(moveCompResp.GetProperty("ok").GetBoolean(), moveCompResp.GetRawText());
            Assert.Equal(agentCompId, moveCompResp.GetProperty("data").GetProperty("draft").GetProperty("components")[0].GetProperty("id").GetString());

            // Finalize to both WebApp and .mbypkg
            var webOut = fixture.SubDir("phase4_web");
            var pkgOut = Path.Combine(fixture.WorkDir, "phase4.mbypkg");
            var finalizeResp = await CallRpcAsync(router, "draft.finalize", new
            {
                workspacePath = projectDir,
                exportTarget = "both",
                outputDirectory = webOut,
                packageOutputPath = pkgOut,
                includeAllThemes = true,
                allowPlaceholders = true
            });
            Assert.True(finalizeResp.GetProperty("ok").GetBoolean(), finalizeResp.GetRawText());
            Assert.True(File.Exists(Path.Combine(webOut, "index.html")));
            Assert.True(File.Exists(pkgOut));

            provider.GetRequiredService<IWorkspaceSignalWatcher>().Stop();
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
            var assetsDir = Path.Combine(projectDir, "assets");
            Directory.CreateDirectory(assetsDir);
            var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            await File.WriteAllBytesAsync(Path.Combine(assetsDir, "diagram.png"), pngBytes);

            var actResp = await CallRpcAsync(router, "workflow.activate", new
            {
                workspacePath = projectDir,
                container = "session",
                title = "Phase 5 RoundTrip"
            });
            Assert.True(actResp.GetProperty("ok").GetBoolean(), actResp.GetRawText());
            var comp1Id = actResp.GetProperty("data").GetProperty("draft").GetProperty("components")[0].GetProperty("id").GetString()!;

            var addImgSpec = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "add-spec",
                workspacePath = projectDir,
                componentId = comp1Id,
                topic = "image"
            });
            Assert.True(addImgSpec.GetProperty("ok").GetBoolean(), addImgSpec.GetRawText());
            var imgSpecId = addImgSpec.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setImg = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "set-content",
                workspacePath = projectDir,
                componentId = comp1Id,
                specId = imgSpecId,
                contentMode = "imageFile",
                imagePath = "assets/diagram.png",
                caption = "Cardiac Diagram",
                altText = "Cardiac Diagram"
            });
            Assert.True(setImg.GetProperty("ok").GetBoolean(), setImg.GetRawText());

            var addComp2 = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "add-comp",
                workspacePath = projectDir,
                componentKind = "article",
                title = "Article Two"
            });
            Assert.True(addComp2.GetProperty("ok").GetBoolean(), addComp2.GetRawText());
            var comp2Id = addComp2.GetProperty("data").GetProperty("targetComponentId").GetString()!;

            var addTextSpec = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "add-spec",
                workspacePath = projectDir,
                componentId = comp2Id,
                topic = "text"
            });
            Assert.True(addTextSpec.GetProperty("ok").GetBoolean(), addTextSpec.GetRawText());
            var textSpecId = addTextSpec.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setText = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "set-content",
                workspacePath = projectDir,
                componentId = comp2Id,
                specId = textSpecId,
                contentMode = "rawText",
                rawText = "Second article body."
            });
            Assert.True(setText.GetProperty("ok").GetBoolean(), setText.GetRawText());

            var originalPkg = Path.Combine(fixture.WorkDir, "original.mbypkg");
            var fin1 = await CallRpcAsync(router, "draft.finalize", new
            {
                workspacePath = projectDir,
                exportTarget = "mbypkg",
                packageOutputPath = originalPkg,
                allowPlaceholders = true
            });
            Assert.True(fin1.GetProperty("ok").GetBoolean(), fin1.GetRawText());
            var originalBytes = await File.ReadAllBytesAsync(originalPkg);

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
            Assert.True(editData.GetProperty("copiedAssetCount").GetInt32() >= 1);

            var editComps = editData.GetProperty("draft").GetProperty("components");
            Assert.Equal(3, editComps.GetArrayLength());
            var projectedImgSpec = editComps[0].GetProperty("orderedItems").EnumerateArray()
                .First(s => s.GetProperty("topic").GetString() == "image");
            var projectedImgRel = projectedImgSpec.GetProperty("content").GetProperty("imagePath").GetString()!;
            Assert.StartsWith("assets/diagram", projectedImgRel, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(editDir, projectedImgRel.Replace('/', Path.DirectorySeparatorChar))));
            var editComp2Id = editComps.EnumerateArray()
                .First(c => c.GetProperty("title").GetString() == "Article Two")
                .GetProperty("id").GetString()!;

            // Move Article Two to index 0 and add a callout spec
            var moveResp = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "move-comp",
                workspacePath = editDir,
                componentId = editComp2Id,
                targetIndex = 0
            });
            Assert.True(moveResp.GetProperty("ok").GetBoolean(), moveResp.GetRawText());

            var addCallout = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "add-spec",
                workspacePath = editDir,
                componentId = editComp2Id,
                topic = "callout"
            });
            Assert.True(addCallout.GetProperty("ok").GetBoolean(), addCallout.GetRawText());
            var calloutId = addCallout.GetProperty("data").GetProperty("targetSpecId").GetString()!;

            var setCallout = await CallRpcAsync(router, "draft.mutate", new
            {
                op = "set-content",
                workspacePath = editDir,
                componentId = editComp2Id,
                specId = calloutId,
                contentMode = "rawText",
                rawText = "Important clinical pearl."
            });
            Assert.True(setCallout.GetProperty("ok").GetBoolean(), setCallout.GetRawText());

            var editedPkg = Path.Combine(fixture.WorkDir, "edited.mbypkg");
            var fin2 = await CallRpcAsync(router, "draft.finalize", new
            {
                workspacePath = editDir,
                exportTarget = "mbypkg",
                packageOutputPath = editedPkg,
                allowPlaceholders = true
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
            var verifyComps = reopen.GetProperty("data").GetProperty("draft").GetProperty("components");
            Assert.Equal(3, verifyComps.GetArrayLength());
            Assert.Equal("Article Two", verifyComps[0].GetProperty("title").GetString());
            Assert.Contains(
                verifyComps[0].GetProperty("orderedItems").EnumerateArray(),
                s => s.GetProperty("topic").GetString() == "callout" &&
                     (s.GetProperty("content").GetProperty("rawText").GetString() ?? "").Contains("Important clinical pearl.", StringComparison.Ordinal));
            var verifyImgSpec = verifyComps[1].GetProperty("orderedItems").EnumerateArray()
                .First(s => s.GetProperty("topic").GetString() == "image");
            var verifyImgRel = verifyImgSpec.GetProperty("content").GetProperty("imagePath").GetString()!;
            Assert.StartsWith("assets/diagram", verifyImgRel, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(verifyDir, verifyImgRel.Replace('/', Path.DirectorySeparatorChar))));

            provider.GetRequiredService<IWorkspaceSignalWatcher>().Stop();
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
            await CallRpcAsync(router, "workflow.activate", new { workspacePath = p1Dir, container = "standaloneArticle", title = "Pkg One" });
            var pkg1 = Path.Combine(fixture.WorkDir, "pkg1.mbypkg");
            var fin1 = await CallRpcAsync(router, "draft.finalize", new { workspacePath = p1Dir, exportTarget = "mbypkg", packageOutputPath = pkg1, allowPlaceholders = true });
            Assert.True(fin1.GetProperty("ok").GetBoolean(), fin1.GetRawText());

            var p2Dir = fixture.SubDir("p6_src2");
            await CallRpcAsync(router, "workflow.activate", new { workspacePath = p2Dir, container = "standaloneArticle", title = "Pkg Two" });
            var pkg2 = Path.Combine(fixture.WorkDir, "pkg2.mbypkg");
            var fin2 = await CallRpcAsync(router, "draft.finalize", new { workspacePath = p2Dir, exportTarget = "mbypkg", packageOutputPath = pkg2, allowPlaceholders = true });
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

            provider.GetRequiredService<IWorkspaceSignalWatcher>().Stop();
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

            var ingest = await CallRpcAsync(router, "melomg.pdf.ingest", new { pdfPath = pdfFile, confidenceOverride = 0.4 });
            Assert.True(ingest.GetProperty("ok").GetBoolean(), ingest.GetRawText());
            Assert.Equal(2, ingest.GetProperty("data").GetProperty("figures").GetArrayLength());
            Assert.Equal("fig_unnumbered", ingest.GetProperty("data").GetProperty("figures")[1].GetProperty("figureId").GetString());
            Assert.Contains(transport.PostedEvents, e => e.EventName == "melomg.progress");

            var extract = await CallRpcAsync(router, "melomg.pdf.extract", new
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

            var imagePath = extract.GetProperty("data")[0].GetProperty("imagePath").GetString()!;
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

            var autoMask = await CallRpcAsync(router, "melomg.figure.automask", new { figureId = "fig_1" });
            Assert.True(autoMask.GetProperty("ok").GetBoolean(), autoMask.GetRawText());
            Assert.Equal(1, autoMask.GetProperty("data").GetArrayLength());
        }

        // Verify graceful PdfExtraction.Unavailable when MELOMG is missing
        using var fixtureNull = new WorkspaceTestFixture("mby_gui_phase7_unavailable");
        var (providerNull, routerNull, _, _) = CreateGuiHost(fixtureNull, services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, NullPdfFigureExtractionPort>());
        });
        await using (providerNull)
        {
            var ingestErr = await CallRpcAsync(routerNull, "melomg.pdf.ingest", new { pdfPath = "sample.pdf" });
            Assert.False(ingestErr.GetProperty("ok").GetBoolean());
            Assert.Equal("PdfExtraction.Unavailable", ingestErr.GetProperty("error").GetProperty("code").GetString());

            var extractErr = await CallRpcAsync(routerNull, "melomg.pdf.extract", new { target = "Doc_1" });
            Assert.False(extractErr.GetProperty("ok").GetBoolean());
            Assert.Equal("PdfExtraction.Unavailable", extractErr.GetProperty("error").GetProperty("code").GetString());

            var maskErr = await CallRpcAsync(routerNull, "melomg.figure.automask", new { figureId = "fig_1" });
            Assert.False(maskErr.GetProperty("ok").GetBoolean());
            Assert.Equal("PdfExtraction.Unavailable", maskErr.GetProperty("error").GetProperty("code").GetString());
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCmdAsync(string workingDir, string command)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c {command}")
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
}
