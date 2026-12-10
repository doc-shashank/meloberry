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
    [InlineData("preset")]
    [InlineData("pdf")]
    [InlineData("draft")]
    [InlineData("check")]
    [InlineData("build")]
    [InlineData("pkg")]
    [InlineData("layout")]
    [InlineData("analyze")]
    [InlineData("review")]
    [InlineData("version")]
    public async Task Retained12Verbs_RenderSubcommandHelp_InTextAndJson(string verb)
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

    [Theory]
    [InlineData("apply")]
    [InlineData("patch")]
    [InlineData("clone")]
    [InlineData("rm")]
    [InlineData("batch")]
    [InlineData("get")]
    [InlineData("ls")]
    [InlineData("asset")]
    [InlineData("scaffold")]
    public async Task RemovedLegacyVerbs_ReturnUnknownCommandError(string verb)
    {
        var c = new TestConsole();
        var exit = await CliApplicationRunner.ExecuteAsync([verb, "--json"], c, _fx.AppDataDir);
        Assert.NotEqual(ExitCodes.Success, exit);
        var rawErr = string.IsNullOrWhiteSpace(c.StandardError) ? c.StandardOutput : c.StandardError;
        using var doc = JsonDocument.Parse(rawErr);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Cli.UnknownCommand", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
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
            Assert.Equal(12, data.GetProperty("commands").GetArrayLength());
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
        Assert.Contains("[mcq] (quiz-only)", specC.StandardOutput);
        Assert.Contains("./docs/python-sdk.md", specC.StandardOutput);
    }

    [Fact]
    public async Task Version_And_PdfEmitRelabelYamlHelp_Work()
    {
        var verC = new TestConsole();
        var verExit = await CliApplicationRunner.ExecuteAsync(["version", "--json"], verC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, verExit);
        using var doc = JsonDocument.Parse(verC.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());

        var pdfC = new TestConsole();
        var pdfExit = await CliApplicationRunner.ExecuteAsync(["pdf", "--help"], pdfC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, pdfExit);
        Assert.Contains("--emit-boxes-yaml", pdfC.StandardOutput);
        Assert.DoesNotContain("--emit-relabel-yaml", pdfC.StandardOutput);
        Assert.Contains("--for", pdfC.StandardOutput);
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
                Assert.Contains("Cmds (12):", c.StandardOutput);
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
}
