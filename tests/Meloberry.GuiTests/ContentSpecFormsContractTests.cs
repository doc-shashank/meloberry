using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class ContentSpecFormsContractTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_gui_spec_forms");

    public void Dispose() => _fx.Dispose();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Meloberry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Meloberry.sln from test base directory.");
    }

    private static string ReadGuiJs(string relativePath)
    {
        var full = Path.Combine(FindRepoRoot(), "src", "apps", "Meloberry.Gui", "WebAssets", "js", relativePath);
        Assert.True(File.Exists(full), $"Missing GUI JS file: {full}");
        return File.ReadAllText(full);
    }

    private sealed class CapturingTransport : IWebMessageTransport
    {
        public event Action<string>? MessageReceived;
        public void PostMessage(string json) { }
        public void PostEvent(string eventName, object? payload) { }
        public void Raise(string json) => MessageReceived?.Invoke(json);
    }

    private sealed class NullShellBridge : IShellWindowBridge
    {
        public bool IsMaximized => false;
        public void Minimize() { }
        public bool ToggleMaximize() => false;
        public void Close() { }
        public void BeginDragMove() { }
        public void SetTheme(string theme) { }
        public string? ShowOpenFileDialog(string? title, string? filter, string? initialDirectory) => null;
        public string? ShowSaveFileDialog(string? title, string? filter, string? defaultFileName, string? initialDirectory) => null;
        public string? ShowFolderDialog(string? title) => null;
        public bool OpenInExplorer(string path) => false;
        public bool OpenFile(string path) => false;
    }

    private static (ServiceProvider Provider, RpcRouter Router) CreateHost(WorkspaceTestFixture fx)
    {
        var services = new ServiceCollection();
        services.AddMeloberryGui(opt =>
        {
            opt.AppDataDirectory = fx.AppDataDir;
            opt.InitialWorkspaceDirectory = fx.WorkDir;
        });
        services.AddSingleton<IWebMessageTransport>(new CapturingTransport());
        services.AddSingleton<IShellWindowBridge>(new NullShellBridge());
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        return (provider, provider.GetRequiredService<RpcRouter>());
    }

    private static async Task<JsonElement> CallRpcAsync(RpcRouter router, string method, object? parameters = null)
    {
        var reqJson = JsonSerializer.Serialize(new { id = Guid.NewGuid().ToString("N"), method, @params = parameters }, RpcJson.Options);
        var resp = await router.DispatchAsync(reqJson);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(resp, RpcJson.Options));
        return doc.RootElement.Clone();
    }

    [Fact]
    public void PdfSpecPresets_Relabel_DisablesBakedObfuscation()
    {
        var presetsJs = ReadGuiJs(Path.Combine("domains", "pdf-workbench", "spec-presets.js"));
        var relabelMatch = Regex.Match(presetsJs, @"relabel\s*:\s*\{(?<body>[\s\S]*?)\}", RegexOptions.Multiline);
        Assert.True(relabelMatch.Success, "SPEC_PRESETS.relabel block not found.");
        Assert.Contains("obfuscateLabels: false", relabelMatch.Groups["body"].Value);
        Assert.DoesNotContain("obfuscateLabels: true", relabelMatch.Groups["body"].Value);
    }

    [Fact]
    public void BlockForms_FixesLinkHint_AndSupportsDiagramExploreMasksPathExclusively()
    {
        var blockFormsJs = ReadGuiJs(Path.Combine("domains", "authoring", "forms", "block-forms.js"));

        Assert.DoesNotContain("[[term|id]]", blockFormsJs);
        Assert.Contains("mby://card/", blockFormsJs);

        Assert.Contains("sf-de-masks", blockFormsJs);
        Assert.Contains("useMasksSidecar", blockFormsJs);
    }

    [Fact]
    public void SimpleQuizForms_SupportsAllFieldsForMcqFillBlankAssertionReasonAndNumeric()
    {
        var simpleJs = ReadGuiJs(Path.Combine("domains", "authoring", "forms", "simple-quiz-forms.js"));

        // MCQ: maxOptions and explicit isMultiCorrect
        Assert.Contains("maxOptions", simpleJs);
        Assert.Contains("sf-mcq-multi", simpleJs);
        Assert.Contains("sf-mcq-max", simpleJs);

        // Fill-blank: placeholder
        Assert.Contains("sf-fb-placeholder", simpleJs);

        // Assertion-reason: explicit scheme selector instead of hardcoded 4opt fallback
        Assert.Contains("sf-ar-scheme", simpleJs);
        Assert.DoesNotContain("scheme: answer === \"both-false\" ? \"5opt\" : \"4opt\"", simpleJs);

        // Numeric: renders imagePath and placeholder inputs
        Assert.Contains("sf-num-img", simpleJs);
        Assert.Contains("sf-num-placeholder", simpleJs);
    }

    [Fact]
    public void InteractiveQuizForms_FixesDiffAlignmentsAndPlaceholder_RelabelMasksAndInclude_AndRemovesDeadCase()
    {
        var interactiveJs = ReadGuiJs(Path.Combine("domains", "authoring", "forms", "interactive-quiz-forms.js"));

        // Diff: editable per-column alignments + placeholder (no hardcoded left)
        Assert.DoesNotContain("alignments: headers.map(() => \"left\")", interactiveJs);
        Assert.Contains("data-dif-align", interactiveJs);
        Assert.Contains("sf-dif-placeholder", interactiveJs);

        // Relabel: masksPath + include support
        Assert.Contains("sf-rel-masks", interactiveJs);
        Assert.Contains("sf-rel-include", interactiveJs);
        Assert.Contains("useMasksSidecar", interactiveJs);

        // Dead case quiz-spec form removed
        Assert.DoesNotContain("CASE_SUB_TOPICS", interactiveJs);
        Assert.DoesNotContain("if (t === \"case\")", interactiveJs);
    }

    [Fact]
    public void FormsIndexAndSpecModal_PreserveSourceCitation_GuardFlashcardImage_AndCleanBodyFile()
    {
        var formsIndexJs = ReadGuiJs(Path.Combine("domains", "authoring", "forms", "index.js"));
        var specModalJs = ReadGuiJs(Path.Combine("domains", "authoring", "spec-modal.js"));

        // sourceCitation preservation across guided form edits
        Assert.Contains("sourceCitation", formsIndexJs + "\n" + specModalJs);

        // Dead parseSubForm/renderSubForm plumbing removed
        Assert.DoesNotContain("parseSubForm", formsIndexJs);

        // Flashcard excluded from top-level imagePath pane binding
        Assert.Contains("topicLower !== \"flashcard\"", specModalJs);

        // Image preview synced for all top-level image specs, not just topic === "image"
        Assert.DoesNotContain("if (topicLower === \"image\") {", specModalJs);

        // bodyFile sanitization strips conflicting inline keys before saving
        Assert.Contains("stripBodyFileConflictingKeys", specModalJs);
    }

    [Fact]
    public async Task GuiRpcValidate_AcceptsAllFixedSpecPayloadsIncludingSourceCitation()
    {
        var assetsDir = Path.Combine(_fx.WorkDir, "assets");
        var contentDir = Path.Combine(_fx.WorkDir, "content");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(contentDir);
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "fig.png"));
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "fig.meta.json"), """
            {
              "pixelWidth": 1000,
              "pixelHeight": 500,
              "appliedMasks": [
                { "text": "Glomerulus", "pixelX": 100, "pixelY": 50, "pixelWidth": 200, "pixelHeight": 100 }
              ]
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(contentDir, "card.md"), "Hover body from file.");

        using var host = CreateHost(_fx).Provider;
        var router = host.GetRequiredService<RpcRouter>();

        var citation = new { pageNumber = 4, documentId = "doc_1", sourceTitle = "Robbins" };

        var cases = new (string Topic, object? Data, string? BodyFile)[]
        {
            ("diagram-explore", new { imagePath = "assets/fig.png", masksPath = "assets/fig.meta.json", hotspots = new[] { new { label = "Glomerulus", note = "Filtration tuft." } }, sourceCitation = citation }, null),
            ("relabel", new { imagePath = "assets/fig.png", mode = "bank", style = "blur", masksPath = "assets/fig.meta.json", include = new[] { "Glomerulus" }, sourceCitation = citation }, null),
            ("assertion-reason", new { assertion = "A", reason = "R", answer = "both-explain", scheme = "5opt", sourceCitation = citation }, null),
            ("numeric", new { prompt = "GFR?", answer = 120, tolerance = 5, toleranceMode = "percent", unit = "mL/min", placeholder = "Enter number", imagePath = "assets/fig.png", sourceCitation = citation }, null),
            ("fill-blank", new { text = "Ion is {{Na+}}.", fuzzy = true, caseSensitive = false, placeholder = "Type ion...", sourceCitation = citation }, null),
            ("diff", new { mode = "fill", headers = new[] { "Feature", "A", "B" }, alignments = new[] { "left", "center", "right" }, rows = new[] { new[] { "Onset", "{{Acute}}", "{{Chronic}}" } }, placeholder = "Fill...", sourceCitation = citation }, null),
            ("mcq", new { imagePath = "assets/fig.png", maxOptions = 5, isMultiCorrect = false, options = new[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } }, sourceCitation = citation }, null),
            ("flashcard", new { front = new { text = "Front", imagePath = "assets/fig.png", position = "belowImage" }, back = new { text = "Back" }, sourceCitation = citation }, null),
            ("link", new { id = "card_1", title = "Card 1", sourceCitation = citation }, "content/card.md")
        };

        foreach (var (topic, data, bodyFile) in cases)
        {
            var res = await CallRpcAsync(router, "session.spec.validate", new
            {
                topic,
                data,
                bodyFile,
                workspacePath = _fx.WorkDir
            });
            Assert.True(res.GetProperty("ok").GetBoolean(), $"RPC call failed for {topic}: {res}");
            var result = res.GetProperty("data");
            Assert.True(result.GetProperty("valid").GetBoolean(), $"Spec '{topic}' failed validation: {result}");
        }
    }
}
