using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Analytics;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.GuiTests;

public sealed partial class SessionTaxonomyAndCascadeTests
{
    [GeneratedRegex(@"data-icon=""ui/([a-z0-9\-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex DataIconUiRegex();

    private sealed class CapturingTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived;
        public List<string> Outbound { get; } = [];
        public void PostMessage(string json) => Outbound.Add(json);
        public void PostEvent(string eventName, object? payload) { }
        public void SimulateInbound(string json) => MessageReceived?.Invoke(json);
    }

    private sealed class StubShellBridge : IShellWindowBridge
    {
        public bool IsMaximized => false;
        public List<string> OpenedPaths { get; } = [];
        public List<string> OpenedFiles { get; } = [];
        public void Minimize() { }
        public bool ToggleMaximize() => false;
        public void Close() { }
        public void BeginDragMove() { }
        public void SetTheme(string theme) { }
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => null;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => null;
        public string? ShowFolderDialog(string? title) => null;
        public bool OpenInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) return false;
            OpenedPaths.Add(path);
            return true;
        }
        public bool OpenFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) return false;
            OpenedFiles.Add(path);
            return true;
        }
    }

    private static (ServiceProvider Provider, RpcRouter Router, StubShellBridge Shell) CreateHost(WorkspaceTestFixture fixture)
    {
        var transport = new CapturingTransport();
        var shell = new StubShellBridge();
        var services = new ServiceCollection();
        services.AddMeloberryGui(opt =>
        {
            opt.AppDataDirectory = fixture.AppDataDir;
            opt.InitialWorkspaceDirectory = fixture.WorkDir;
        });
        services.AddSingleton<IWebMessageTransport>(transport);
        services.AddSingleton<IShellWindowBridge>(shell);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        return (provider, provider.GetRequiredService<RpcRouter>(), shell);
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
    public void AllGuiWebAssetUiIcons_ResolveToSvgFilesOnDisk()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoRoot = null;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Meloberry.sln")))
            {
                repoRoot = dir.FullName;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(repoRoot);

        var webAssetsDir = Path.Combine(repoRoot!, "src", "apps", "Meloberry.Gui", "WebAssets");
        var iconsDir = Path.Combine(webAssetsDir, "icons", "ui");
        Assert.True(Directory.Exists(iconsDir), $"Missing icons directory: {iconsDir}");

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceFiles = Directory.EnumerateFiles(webAssetsDir, "*.html", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(webAssetsDir, "*.js", SearchOption.AllDirectories));

        foreach (var file in sourceFiles)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in DataIconUiRegex().Matches(text))
            {
                referenced.Add(m.Groups[1].Value);
            }
        }

        Assert.Contains("create", referenced);
        Assert.Contains("image", referenced);
        Assert.Contains("layout-editor", referenced);
        Assert.Contains("viewer", referenced);
        Assert.Contains("package-edit", referenced);

        var missing = referenced
            .Where(name => !File.Exists(Path.Combine(iconsDir, $"{name}.svg")))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.True(missing.Count == 0, $"Missing UI SVG icon files: {string.Join(", ", missing)}");
    }

    [Fact]
    public async Task Phase1_TaxonomyLifecycle_AutoReady_StandaloneVault_ShellOpenFile_AndAnalyticsCascade_WorkEndToEnd()
    {
        using var fixture = new WorkspaceTestFixture("mby_phase1_redesign_e2e");
        var (provider, router, shell) = CreateHost(fixture);

        await using (provider)
        {
            // 1. Create session with canonical Subject + Topic
            var create1 = await CallRpcAsync(router, "session.create", new
            {
                title = "Cardiac Output",
                subject = "Cardiology",
                topic = "Hemodynamics"
            });
            Assert.True(create1.GetProperty("ok").GetBoolean(), create1.GetRawText());
            var sid1 = create1.GetProperty("data").GetProperty("sessionId").GetString()!;
            var wsDir1 = create1.GetProperty("data").GetProperty("storageDirectory").GetString()!;

            // Verify taxonomy.list shows Cardiology -> Hemodynamics as Active
            var tax1 = await CallRpcAsync(router, "taxonomy.list", new { status = "all" });
            Assert.True(tax1.GetProperty("ok").GetBoolean(), tax1.GetRawText());
            Assert.Equal(1, tax1.GetProperty("data").GetProperty("subjectCount").GetInt32());
            Assert.Equal("Active", tax1.GetProperty("data").GetProperty("subjects")[0].GetProperty("status").GetString());

            // 2. Auto-Save: add valid content and call session.study WITHOUT external export
            var addComp = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid1,
                op = "add-comp",
                componentKind = "quiz",
                title = "Hemodynamics Quiz"
            });
            Assert.True(addComp.GetProperty("ok").GetBoolean(), addComp.GetRawText());
            var compId = addComp.GetProperty("data").GetProperty("session").GetProperty("components")[0].GetProperty("id").GetString()!;

            var addSpec = await CallRpcAsync(router, "session.mutate", new
            {
                sessionId = sid1,
                op = "add-spec",
                componentId = compId,
                topic = "mcq",
                contentMode = "data",
                data = new
                {
                    text = "Cardiac output equals heart rate multiplied by?",
                    isMultiCorrect = false,
                    options = new object[]
                    {
                        new { text = "Stroke volume", isCorrect = true },
                        new { text = "Blood pressure", isCorrect = false }
                    }
                }
            });
            Assert.True(addSpec.GetProperty("ok").GetBoolean(), addSpec.GetRawText());
            Assert.True(addSpec.GetProperty("data").GetProperty("readiness").GetProperty("isReady").GetBoolean());

            var editorGet = await CallRpcAsync(router, "session.editor.get", new { sessionId = sid1 });
            Assert.True(editorGet.GetProperty("ok").GetBoolean(), editorGet.GetRawText());
            Assert.True(editorGet.GetProperty("data").GetProperty("readiness").GetProperty("isReady").GetBoolean());

            var studyRes = await CallRpcAsync(router, "session.study", new { sessionId = sid1 });
            Assert.True(studyRes.GetProperty("ok").GetBoolean(), studyRes.GetRawText());
            Assert.False(string.IsNullOrWhiteSpace(studyRes.GetProperty("data").GetProperty("url").GetString()));
            Assert.Equal(0, studyRes.GetProperty("data").GetProperty("skippedItems").GetArrayLength());

            // 3. Standalone Media Library upload is protected from Clean Up Orphans + shell.openFile works
            var standaloneImg = Path.Combine(fixture.SubDir("standalone_in"), "ecg_wave.png");
            await TestAssets.WritePngAsync(standaloneImg);
            var uploadStandalone = await CallRpcAsync(router, "media.library.upload", new { filePath = standaloneImg });
            Assert.True(uploadStandalone.GetProperty("ok").GetBoolean(), uploadStandalone.GetRawText());
            Assert.Equal(1, uploadStandalone.GetProperty("data").GetProperty("uploadedCount").GetInt32());

            var libBefore = await CallRpcAsync(router, "media.library.get", new { includeThumbnails = false });
            Assert.True(libBefore.GetProperty("ok").GetBoolean(), libBefore.GetRawText());
            Assert.Equal(1, libBefore.GetProperty("data").GetProperty("uniqueAssetCount").GetInt32());
            Assert.Equal(0, libBefore.GetProperty("data").GetProperty("orphanAssetCount").GetInt32());
            Assert.True(libBefore.GetProperty("data").GetProperty("assets")[0].GetProperty("isStandalone").GetBoolean());
            var vaultFile = libBefore.GetProperty("data").GetProperty("assets")[0].GetProperty("vaultFilePath").GetString()!;

            var cleanupRes = await CallRpcAsync(router, "media.vault.cleanup");
            Assert.True(cleanupRes.GetProperty("ok").GetBoolean(), cleanupRes.GetRawText());
            Assert.Equal(0, cleanupRes.GetProperty("data").GetProperty("removedAssetCount").GetInt32());

            var openFileRes = await CallRpcAsync(router, "shell.openFile", new { path = vaultFile });
            Assert.True(openFileRes.GetProperty("ok").GetBoolean(), openFileRes.GetRawText());
            Assert.Contains(vaultFile, shell.OpenedFiles);

            // 4. Analytics Subject -> Topic -> Session cascade & Subject Mastery rollup
            using (var scope = provider.CreateScope())
            {
                var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
                var nowUtc = DateTimeOffset.UtcNow.ToString("O");
                var report = new SessionAnalysisReport(
                    SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
                    WorkspaceId: sid1,
                    Title: "Cardiac Output",
                    StartedAtUtc: nowUtc,
                    CompletedAtUtc: nowUtc,
                    TotalDurationMs: 12000,
                    Summary: new SessionAnalysisSummary(1, 1, 1, 1, 100.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
                    Slides:
                    [
                        new SlideAnalysisEntry(0, "q_1", "mcq", 12000, 1, CheckAttempts: 1, FirstTryCorrect: true, IsCorrect: true, ComponentId: compId, TopicTitle: "Hemodynamics Quiz")
                    ],
                    WeakItemIds: [],
                    Subject: "Cardiology",
                    Topic: "Hemodynamics");
                var rec = await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report));
                Assert.True(rec.IsSuccess, rec.Error?.Description);
            }

            var dashRes = await CallRpcAsync(router, "analytics.dashboard", new { subject = "Cardiology", topic = "Hemodynamics" });
            Assert.True(dashRes.GetProperty("ok").GetBoolean(), dashRes.GetRawText());
            Assert.Equal(1, dashRes.GetProperty("data").GetProperty("kpis").GetProperty("totalTrackedCards").GetInt32());
            var subjMastery = dashRes.GetProperty("data").GetProperty("subjectMastery");
            Assert.Equal(1, subjMastery.GetArrayLength());
            Assert.Equal("Cardiology", subjMastery[0].GetProperty("subject").GetString());
            Assert.Equal("Hemodynamics", subjMastery[0].GetProperty("topics")[0].GetProperty("topic").GetString());

            // 5. Deleting last session preserves Subject & Topic as Orphaned, and reusing reactivates them
            var delRes = await CallRpcAsync(router, "session.delete", new { sessionId = sid1 });
            Assert.True(delRes.GetProperty("ok").GetBoolean(), delRes.GetRawText());

            var taxOrphan = await CallRpcAsync(router, "taxonomy.list", new { status = "orphaned" });
            Assert.True(taxOrphan.GetProperty("ok").GetBoolean(), taxOrphan.GetRawText());
            Assert.Equal(1, taxOrphan.GetProperty("data").GetProperty("subjectCount").GetInt32());
            Assert.Equal("Orphaned", taxOrphan.GetProperty("data").GetProperty("subjects")[0].GetProperty("status").GetString());

            // Reuse orphaned Cardiology / Hemodynamics with different casing -> canonical match + Reactivated
            var create2 = await CallRpcAsync(router, "session.create", new
            {
                title = "Cardiac Cycle",
                subject = "cardiology",
                topic = "hemodynamics"
            });
            Assert.True(create2.GetProperty("ok").GetBoolean(), create2.GetRawText());
            Assert.Equal("Cardiology", create2.GetProperty("data").GetProperty("editor").GetProperty("subject").GetString());
            Assert.Equal("Hemodynamics", create2.GetProperty("data").GetProperty("editor").GetProperty("topic").GetString());

            var taxReactivated = await CallRpcAsync(router, "taxonomy.list", new { status = "active" });
            Assert.Equal(1, taxReactivated.GetProperty("data").GetProperty("subjectCount").GetInt32());
        }
    }
}
