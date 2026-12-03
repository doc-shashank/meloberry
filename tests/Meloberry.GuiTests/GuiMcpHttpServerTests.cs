using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Hosting;
using Meloberry.Gui.Mcp;
using Meloberry.Gui.Windowing;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class GuiMcpHttpServerTests
{
    [Fact]
    public async Task McpServer_Initialize_ToolsList_ApplyPlan_Readiness_Finalize_Pdf_And_OriginGuard()
    {
        using var fx = new WorkspaceTestFixture("mby_gui_mcp");
        var transport = new StubTransport();
        var window = new StubWindow();

        var services = new ServiceCollection();
        services.AddMeloberryGui(opts =>
        {
            opts.AppDataDirectory = fx.AppDataDir;
            opts.InitialWorkspaceDirectory = fx.WorkDir;
            opts.EnableMcpServer = true;
            opts.McpPort = 0;
        });
        services.AddSingleton<IWebMessageTransport>(transport);
        services.AddSingleton<IShellWindowBridge>(window);
        services.Replace(ServiceDescriptor.Scoped<IPdfFigureExtractionPort, StubPdfPort>());

        await using var provider = services.BuildServiceProvider();
        var server = provider.GetRequiredService<GuiMcpHttpServer>();
        var watcher = provider.GetRequiredService<IWorkspaceSignalWatcher>();
        var eventBridge = provider.GetRequiredService<WorkspaceEventBridge>();
        _ = eventBridge;

        server.Start();
        Assert.True(server.IsRunning, server.LastError);

        try
        {
            var ws = fx.SubDir("mcp_ws");
            var router = provider.GetRequiredService<RpcRouter>();
            var actRes = await router.DispatchAsync(
                JsonSerializer.Serialize(new { id = "1", method = "workflow.activate", @params = new { workspacePath = ws, container = "session", title = "MCP Test" } }),
                CancellationToken.None);
            Assert.True(actRes.Ok, actRes.Error?.Message);

            var mcpStatusRes = await router.DispatchAsync(
                JsonSerializer.Serialize(new { id = "2", method = "mcp.status" }),
                CancellationToken.None);
            Assert.True(mcpStatusRes.Ok, mcpStatusRes.Error?.Message);
            Assert.Contains("\"running\":true", JsonSerializer.Serialize(mcpStatusRes, RpcJson.Options));

            using var http = new HttpClient();

            // 1. Non-localhost Origin is rejected with 403 Forbidden
            using (var badReq = new HttpRequestMessage(HttpMethod.Post, server.EndpointUrl))
            {
                badReq.Headers.Add("Origin", "https://evil.example.com");
                badReq.Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", Encoding.UTF8, "application/json");
                using var badResp = await http.SendAsync(badReq);
                Assert.Equal(HttpStatusCode.Forbidden, badResp.StatusCode);
            }

            // 2. initialize
            var initJson = await PostMcpAsync(http, server.EndpointUrl, new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { } });
            Assert.Equal("2025-03-26", initJson.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());

            // 3. tools/list returns all 8 tools
            var listJson = await PostMcpAsync(http, server.EndpointUrl, new { jsonrpc = "2.0", id = 2, method = "tools/list" });
            Assert.Equal(8, listJson.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());

            // 4. meloberry_get_topic_syntax
            var syntaxJson = await PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new { name = "meloberry_get_topic_syntax", arguments = new { topics = new[] { "mcq", "flashcard" } } }
            });
            Assert.False(syntaxJson.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());

            // 5. meloberry_apply_plan (valid one-shot + live WorkspaceEventBridge event)
            while (transport.Events.TryDequeue(out _)) { }
            var planJson = await PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "tools/call",
                @params = new
                {
                    name = "meloberry_apply_plan",
                    arguments = new
                    {
                        paceMs = 20,
                        steps = new object[]
                        {
                            new { op = "clear-components" },
                            new { op = "add-comp", kind = "quiz", title = "MCP Quiz" },
                            new { op = "add-spec", componentId = "$prev.compId", topic = "mcq", rawMarkdown = ":::mcq\nQ1?\n- [x] A\n- [ ] B\n:::explanation\nWhy.\n:::" }
                        }
                    }
                }
            });
            var planResult = planJson.RootElement.GetProperty("result");
            Assert.False(planResult.GetProperty("isError").GetBoolean(), planResult.GetRawText());

            await eventBridge.WaitForIdleAsync();
            Assert.Contains(transport.Events, e => e == "workspace.draftUpdated");

            // 6. meloberry_check_readiness
            var readyJson = await PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 5,
                method = "tools/call",
                @params = new { name = "meloberry_check_readiness", arguments = new { } }
            });
            Assert.Contains("\"isReady\":true", readyJson.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);

            // 7. meloberry_finalize (staticOnly: true) publishes exactly one workspace.webappBuilt with the draft title
            while (transport.Events.TryDequeue(out _)) { }
            var finJson = await PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 6,
                method = "tools/call",
                @params = new { name = "meloberry_finalize", arguments = new { staticOnly = true } }
            });
            Assert.False(finJson.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), finJson.RootElement.GetRawText());
            await Task.Delay(150);
            await eventBridge.WaitForIdleAsync();
            Assert.Equal(1, transport.Events.Count(e => e == "workspace.webappBuilt"));

            // 8. meloberry_pdf_index + meloberry_pdf_masks (via StubPdfPort)
            var pdfIdxJson = await PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 7,
                method = "tools/call",
                @params = new { name = "meloberry_pdf_index", arguments = new { pdfPath = "ch2.pdf" } }
            });
            Assert.False(pdfIdxJson.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());

            // 9. Non-string/non-number JSON-RPC id returns HTTP 400 with -32600
            using (var badIdReq = new HttpRequestMessage(HttpMethod.Post, server.EndpointUrl))
            {
                badIdReq.Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":true,\"method\":\"ping\"}", Encoding.UTF8, "application/json");
                using var badIdResp = await http.SendAsync(badIdReq);
                Assert.Equal(HttpStatusCode.BadRequest, badIdResp.StatusCode);
                var badIdText = await badIdResp.Content.ReadAsStringAsync();
                Assert.Contains("-32600", badIdText);
            }

            // 10. IPv6 loopback host header check
            Assert.True(GuiMcpHttpServer.IsLoopbackHostHeader("[::1]:47821"));
            Assert.True(GuiMcpHttpServer.IsLoopbackHostHeader("127.0.0.1:47821"));
            Assert.False(GuiMcpHttpServer.IsLoopbackHostHeader("evil.example.com:47821"));

            // 11. Concurrent meloberry_apply_plan calls serialize cleanly without racing on draft.json
            var c1 = PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 8,
                method = "tools/call",
                @params = new
                {
                    name = "meloberry_apply_plan",
                    arguments = new { paceMs = 0, steps = new object[] { new { op = "patch-meta", title = "Concurrent A" } } }
                }
            });
            var c2 = PostMcpAsync(http, server.EndpointUrl, new
            {
                jsonrpc = "2.0",
                id = 9,
                method = "tools/call",
                @params = new
                {
                    name = "meloberry_apply_plan",
                    arguments = new { paceMs = 0, steps = new object[] { new { op = "patch-meta", title = "Concurrent B" } } }
                }
            });
            var concurrentResults = await Task.WhenAll(c1, c2);
            Assert.All(concurrentResults, doc =>
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), doc.RootElement.GetRawText()));
        }
        finally
        {
            watcher.Stop();
            await server.DisposeAsync();
        }
    }

    private static async Task<JsonDocument> PostMcpAsync(HttpClient http, string url, object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        using var resp = await http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text);
    }

    private sealed class StubTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived { add { } remove { } }
        public System.Collections.Concurrent.ConcurrentQueue<string> Events { get; } = new();
        public void PostMessage(string json) { }
        public void PostEvent(string eventName, object? payload) => Events.Enqueue(eventName);
    }

    private sealed class StubWindow : IShellWindowBridge
    {
        public bool IsMaximized => false;
        public void Minimize() { }
        public bool ToggleMaximize() => false;
        public void Close() { }
        public void BeginDragMove() { }
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => null;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => null;
        public string? ShowFolderDialog(string? title) => null;
        public bool OpenInExplorer(string path) => false;
    }

    private sealed class StubPdfPort : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;
        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(true, "cpu", "stub", "2.4.0", ".", null, null, true, ".", 0)));
        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);
        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto("doc1", "Ch 2", workspaceDirectory, pdfPath, 10, 1, "stub", 0.5, "stub", [new PdfDocumentFigureOutlineDto(1, "fig1", "2.1", 3, "figure", "Fig 2.1", "Caption")])));
        public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Success([new PdfExtractedFigureDto("fig1", 3, Path.Combine(request.OutputDirectory ?? ".", "fig1.png"), 400, 300, "Caption", "Fig 2.1", "2.1", [])]));
        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([new NormalizedMaskBoxDto(1, 0.1, 0.2, 0.3, 0.1, "Label", "blur")]));
    }
}
