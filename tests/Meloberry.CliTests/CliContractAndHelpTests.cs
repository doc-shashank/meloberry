using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliContractAndHelpTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_contract");

    public void Dispose() => _fx.Dispose();

    [Theory]
    [InlineData("prime")]
    [InlineData("spec")]
    [InlineData("session")]
    [InlineData("preset")]
    [InlineData("pdf")]
    [InlineData("check")]
    [InlineData("build")]
    [InlineData("pkg")]
    [InlineData("review")]
    [InlineData("version")]
    public async Task Retained10Verbs_RenderSubcommandHelp_InTextAndJson(string verb)
    {
        var textC = new TestConsole();
        var textExit = await CliApplicationRunner.ExecuteAsync([verb, "--help"], textC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, textExit);
        Assert.Contains(verb, textC.StandardOutput, StringComparison.OrdinalIgnoreCase);

        var jsonC = new TestConsole();
        var jsonExit = await CliApplicationRunner.ExecuteAsync([verb, "--help", "--json"], jsonC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, jsonExit);
        using var doc = JsonDocument.Parse(jsonC.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(verb, doc.RootElement.GetProperty("data").GetProperty("verb").GetString());
    }

    [Fact]
    public async Task UnknownVerb_AndRemovedSurface_ReturnValidationErrors()
    {
        var c = new TestConsole();
        var exit = await CliApplicationRunner.ExecuteAsync(["nonexistent-verb", "--json"], c, _fx.AppDataDir);
        Assert.NotEqual(ExitCodes.Success, exit);
        var rawErr = string.IsNullOrWhiteSpace(c.StandardError) ? c.StandardOutput : c.StandardError;
        using var doc = JsonDocument.Parse(rawErr);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Cli.UnknownCommand", doc.RootElement.GetProperty("error").GetProperty("code").GetString());

        // Deleted verbs must return Cli.UnknownCommand
        foreach (var removedVerb in new[] { "draft", "taxonomy", "layout", "analyze", "media", "verify" })
        {
            var remC = new TestConsole();
            var remExit = await CliApplicationRunner.ExecuteAsync([removedVerb, "--json"], remC, _fx.AppDataDir);
            Assert.Equal(ExitCodes.ValidationError, remExit);
            Assert.Contains("Cli.UnknownCommand", remC.StandardError);
        }

        // Deleted subcommands and flags must fail with exit 2
        foreach (var removedArgs in new[]
        {
            new[] { "prime", "docs", "--json" },
            new[] { "prime", "prompt", "--json" },
            new[] { "spec", "--icons", "--json" },
            new[] { "session", "rm", "Session_20261201_120000_001", "--json" },
            new[] { "session", "census", "Session_20261201_120000_001", "--json" },
            new[] { "session", "preset", "list", "--json" },
            new[] { "session", "checkout", "Session_20261201_120000_001", "-o", "./out", "--metadata-only", "--json" },
            new[] { "session", "taxonomy", "list", "--json" },
            new[] { "session", "taxonomy", "prune-orphans", "--json" },
            new[] { "pdf", "index", "sample.pdf", "--json" },
            new[] { "pdf", "ls", "--json" },
            new[] { "pdf", "get", "Doc_1", "--json" },
            new[] { "pdf", "ocr", "Fig_1", "--json" },
            new[] { "pdf", "latex", "Fig_1", "--json" },
            new[] { "pdf", "masks", "list", "Fig_1", "--json" },
            new[] { "pdf", "cache", "clear", "--json" },
            new[] { "pdf", "runtime", "uninstall", "--json" },
            new[] { "pkg", "inspect", "sample.mbypkg", "--json" },
            new[] { "pkg", "import", "sample.mbypkg", "--json" },
            new[] { "build", "Session_20261201_120000_001", "--preview", "--json" },
            new[] { "review", "report", "./study_web", "--json" },
            new[] { "review", "status", "--json" },
            new[] { "review", "exams", "--json" },
            new[] { "review", "reconcile", "Session_20261201_120000_001", "--json" },
            new[] { "review", "config", "--leech-threshold", "5", "--json" },
            new[] { "review", "exam", "list", "--json" },
            new[] { "review", "build", "--preview", "--json" }
        })
        {
            var badC = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(removedArgs, badC, _fx.AppDataDir));
        }

        // Deleted spec topics return NotFound (Schema.TopicNotFound)
        foreach (var removedTopic in new[] { "layouts", "analyze", "verify" })
        {
            var topicC = new TestConsole();
            Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(["spec", removedTopic, "--json"], topicC, _fx.AppDataDir));
            Assert.Contains("Schema.TopicNotFound", topicC.StandardError);
        }

        // New spec preset topic succeeds
        var presetSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "preset", "--json"], presetSpecC, _fx.AppDataDir));
        Assert.Contains("preset", presetSpecC.StandardOutput, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Prime_ExportsDocsAndPythonSdk_And_Spec_ReturnsHighLevelSchemas()
    {
        var ws = _fx.SubDir("prime_ws");
        var primeC = new TestConsole();
        var primeExit = await CliApplicationRunner.ExecuteAsync(["prime", "--workspace", ws, "--json"], primeC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, primeExit);
        using (var doc = JsonDocument.Parse(primeC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Contains("All specification documentation is exported to active workspace.", data.GetProperty("guide").GetString());
            Assert.Equal(10, data.GetProperty("commands").GetArrayLength());
            Assert.True(data.GetProperty("exportedFiles").GetArrayLength() >= 6);
        }

        Assert.True(File.Exists(Path.Combine(ws, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(ws, "mby_builder.py")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "INDEX.md")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "python-sdk.md")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "article-blocks.md")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "quiz-questions.md")));

        var specC = new TestConsole();
        var specExit = await CliApplicationRunner.ExecuteAsync(["spec", "mcq", "--templates"], specC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, specExit);
        Assert.Contains("[mcq] (quiz / caseStudy)", specC.StandardOutput);
        Assert.Contains("./docs/python-sdk.md", specC.StandardOutput);
    }

    [Fact]
    public async Task Version_And_PdfExtractAndRenderHelp_AndPresetApplyHelp_Work()
    {
        var verC = new TestConsole();
        var verExit = await CliApplicationRunner.ExecuteAsync(["version", "--json"], verC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, verExit);
        using var doc = JsonDocument.Parse(verC.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());

        var pdfC = new TestConsole();
        var pdfExit = await CliApplicationRunner.ExecuteAsync(["pdf", "extract", "--help"], pdfC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, pdfExit);
        Assert.Contains("--emit-boxes-json", pdfC.StandardOutput);
        Assert.DoesNotContain("--emit-boxes-yaml", pdfC.StandardOutput);
        Assert.Contains("--for", pdfC.StandardOutput);

        // Subcommand-scoped --help --json returns compact trimmed 7-leaf pdf surface (retaining render)
        var pdfJsonC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "--help", "--json"], pdfJsonC, _fx.AppDataDir));
        using (var pdfDoc = JsonDocument.Parse(pdfJsonC.StandardOutput))
        {
            var data = pdfDoc.RootElement.GetProperty("data");
            Assert.Equal(6, data.GetProperty("subcommands").GetArrayLength()); // runtime, unpack, outline, text, extract, render
            Assert.False(data.TryGetProperty("options", out _), "Compact top-level --help --json should omit flat options unless --verbose.");
        }

        var renderHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "render", "--help", "--json"], renderHelpC, _fx.AppDataDir));
        using (var renderDoc = JsonDocument.Parse(renderHelpC.StandardOutput))
        {
            var data = renderDoc.RootElement.GetProperty("data");
            Assert.Equal("pdf", data.GetProperty("verb").GetString());
            Assert.Equal("render", data.GetProperty("subcommand").GetString());
        }

        var presetApplyHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "apply", "--help", "--json"], presetApplyHelpC, _fx.AppDataDir));
        Assert.Contains("--force", presetApplyHelpC.StandardOutput, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("destructive", presetApplyHelpC.StandardOutput, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BareMby_HelpFlag_AndHelpVerb_PrintCardWithoutWritingFilesToCwd()
    {
        var cleanDir = _fx.SubDir("clean_help_cwd");
        var origCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(cleanDir);
        try
        {
            foreach (var argv in new[] { Array.Empty<string>(), new[] { "--help" }, new[] { "-h" }, new[] { "help" } })
            {
                var c = new TestConsole();
                var exit = await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir);
                Assert.Equal(ExitCodes.Success, exit);
                Assert.Contains("Cmds (10):", c.StandardOutput);
                Assert.False(File.Exists(Path.Combine(cleanDir, "AGENTS.md")), $"Help invocation wrote AGENTS.md for args: {string.Join(' ', argv)}");
                Assert.False(File.Exists(Path.Combine(cleanDir, "mby_builder.py")));
                Assert.False(Directory.Exists(Path.Combine(cleanDir, "docs")));
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(origCwd);
        }
    }

    [Fact]
    public async Task SessionVerb_CreatesListsInspectsAndChecksOutManagedSessions()
    {
        var createC = new TestConsole();
        var createExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "General", "--topic", "CLI Basics", "--title", "CLI Managed Session", "--json"], createC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, createExit);

        string sessionId;
        using (var doc = JsonDocument.Parse(createC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            sessionId = doc.RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;
            Assert.StartsWith("Session_", sessionId, StringComparison.Ordinal);
        }

        var listC = new TestConsole();
        var listExit = await CliApplicationRunner.ExecuteAsync(["session", "list", "--json"], listC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, listExit);
        Assert.Contains(sessionId, listC.StandardOutput);

        var infoC = new TestConsole();
        var infoExit = await CliApplicationRunner.ExecuteAsync(["session", "info", sessionId, "--json"], infoC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, infoExit);
        Assert.Contains(sessionId, infoC.StandardOutput);

        var workbenchDir = _fx.SubDir("cli_workbench");
        var coC = new TestConsole();
        var coExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sessionId, "-o", workbenchDir, "--json"], coC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, coExit);
        Assert.True(File.Exists(Path.Combine(workbenchDir, ".meloberry-session")));
        Assert.True(File.Exists(Path.Combine(workbenchDir, "AGENTS.md")));
    }
}
