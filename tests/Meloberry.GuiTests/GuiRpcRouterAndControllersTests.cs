using System.Collections.Concurrent;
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

        public void Minimize() => MinimizeCount++;
        public bool ToggleMaximize() => IsMaximized = !IsMaximized;
        public void Close() => CloseCount++;
        public void BeginDragMove() => DragCount++;
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => NextOpenFile;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => NextSaveFile;
        public string? ShowFolderDialog(string? title) => NextFolder;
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
}
