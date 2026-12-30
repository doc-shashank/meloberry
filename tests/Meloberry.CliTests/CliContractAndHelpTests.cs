using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task Retained9Verbs_RenderSubcommandHelp_InTextAndJson(string verb)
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

        // Deleted verbs (including removed 'help' and 'version' verbs) must return Cli.UnknownCommand
        foreach (var removedVerb in new[] { "draft", "taxonomy", "layout", "analyze", "media", "verify", "help", "version" })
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
            Assert.Equal(9, data.GetProperty("commands").GetArrayLength());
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
    public async Task VersionFlag_And_PdfExtractAndRenderHelp_AndPresetApplyHelp_Work()
    {
        var verC = new TestConsole();
        var verExit = await CliApplicationRunner.ExecuteAsync(["--version", "--json"], verC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, verExit);
        using var doc = JsonDocument.Parse(verC.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Matches(@"^\d+\.\d+\.\d+", doc.RootElement.GetProperty("data").GetProperty("version").GetString() ?? string.Empty);

        var shortVerC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["-v"], shortVerC, _fx.AppDataDir));
        Assert.Matches(@"v\d+\.\d+\.\d+", shortVerC.StandardOutput);

        var pdfC = new TestConsole();
        var pdfExit = await CliApplicationRunner.ExecuteAsync(["pdf", "extract", "--help"], pdfC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, pdfExit);
        Assert.Contains("--emit-boxes-json", pdfC.StandardOutput);
        Assert.DoesNotContain("--emit-boxes-yaml", pdfC.StandardOutput);
        Assert.Contains("--for", pdfC.StandardOutput);

        // Top-level pdf --help --json lists all 7 leaf subcommands directly for minimal-turn discovery
        var pdfJsonC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "--help", "--json"], pdfJsonC, _fx.AppDataDir));
        using (var pdfDoc = JsonDocument.Parse(pdfJsonC.StandardOutput))
        {
            var data = pdfDoc.RootElement.GetProperty("data");
            Assert.Equal(7, data.GetProperty("subcommands").GetArrayLength()); // runtime status, runtime install, unpack, outline, text, extract, render
            Assert.False(data.TryGetProperty("options", out _), "Verb-level --help --json should omit flat options.");
        }

        // Group help for 'pdf runtime --help' also works cleanly
        var pdfRuntimeC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "runtime", "--help", "--json"], pdfRuntimeC, _fx.AppDataDir));
        using (var rtDoc = JsonDocument.Parse(pdfRuntimeC.StandardOutput))
        {
            var data = rtDoc.RootElement.GetProperty("data");
            Assert.Equal("runtime", data.GetProperty("subcommand").GetString());
            Assert.Equal(2, data.GetProperty("subcommands").GetArrayLength());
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
    public async Task BareMby_AndHelpFlag_PrintProgressiveOverviewWithoutWritingFilesToCwd_AndHelpVerbIsRemoved()
    {
        var cleanDir = _fx.SubDir("clean_help_cwd");
        var origCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(cleanDir);
        try
        {
            foreach (var argv in new[] { Array.Empty<string>(), new[] { "--help" }, new[] { "-h" } })
            {
                var c = new TestConsole();
                var exit = await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir);
                Assert.Equal(ExitCodes.Success, exit);
                Assert.Contains("Commands:", c.StandardOutput);
                Assert.Contains("Run 'mby <command> --help'", c.StandardOutput);
                Assert.DoesNotContain("mby help", c.StandardOutput);
                Assert.False(File.Exists(Path.Combine(cleanDir, "AGENTS.md")), $"Help invocation wrote AGENTS.md for args: {string.Join(' ', argv)}");
                Assert.False(File.Exists(Path.Combine(cleanDir, "mby_builder.py")));
                Assert.False(Directory.Exists(Path.Combine(cleanDir, "docs")));
            }

            // Root --help --json mirrors 9-verb structure with single-line summaries and globalOptions
            var rootJsonC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["--help", "--json"], rootJsonC, _fx.AppDataDir));
            using var rootDoc = JsonDocument.Parse(rootJsonC.StandardOutput);
            var rootData = rootDoc.RootElement.GetProperty("data");
            Assert.False(string.IsNullOrWhiteSpace(rootData.GetProperty("description").GetString()));
            Assert.Equal(9, rootData.GetProperty("commands").GetArrayLength());
            Assert.True(rootData.GetProperty("globalOptions").GetArrayLength() >= 7);

            // 'mby help' and 'mby help session' are removed and return Cli.UnknownCommand
            foreach (var badHelp in new[] { new[] { "help" }, new[] { "help", "session" }, new[] { "help", "--json" } })
            {
                var badC = new TestConsole();
                Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(badHelp, badC, _fx.AppDataDir));
                Assert.Contains("Cli.UnknownCommand", badC.StandardError);
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(origCwd);
        }
    }

    [Fact]
    public async Task ProgressiveHelp_AndPrimeDocs_HaveDescriptionsForEveryFlag_AndZeroInternalMachinery()
    {
        string[] bannedTerms =
        [
            "PendingSpecs",
            ".meloberry-session",
            "headless CDP",
            "mby help",
            "SRS schedule row",
            "unindexed PDF",
            "Session IR v0.0"
        ];

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        foreach (var cmd in sp.GetRequiredService<IEnumerable<CliCommand>>())
        {
            var d = cmd.Descriptor;
            Assert.False(string.IsNullOrWhiteSpace(d.Summary), $"{d.Verb} missing Summary");
            Assert.DoesNotContain('\n', d.Summary);
            Assert.True(d.Description.Split('\n').Length <= 3, $"{d.Verb} description exceeds 3 lines");

            var verbTextC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync([d.Verb, "--help"], verbTextC, _fx.AppDataDir));
            var verbJsonC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync([d.Verb, "--help", "--json"], verbJsonC, _fx.AppDataDir));

            foreach (var banned in bannedTerms)
            {
                Assert.DoesNotContain(banned, verbTextC.StandardOutput, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(banned, verbJsonC.StandardOutput, StringComparison.OrdinalIgnoreCase);
            }

            if (d.Subcommands is { Count: > 0 })
            {
                // Multi-subcommand verbs must not dump flat Options at verb level
                Assert.DoesNotContain("\nOptions:\n", verbTextC.StandardOutput);
                foreach (var (subName, sub) in d.Subcommands)
                {
                    Assert.False(string.IsNullOrWhiteSpace(sub.Summary), $"{d.Verb} {subName} missing Summary");
                    Assert.DoesNotContain('\n', sub.Summary);
                    Assert.True(sub.Description.Split('\n').Length <= 3, $"{d.Verb} {subName} description exceeds 3 lines");

                    if (sub.Options is not null)
                    {
                        foreach (var opt in sub.Options)
                        {
                            Assert.False(string.IsNullOrWhiteSpace(opt.Flag), $"{d.Verb} {subName} has empty flag");
                            Assert.False(string.IsNullOrWhiteSpace(opt.Description), $"{d.Verb} {subName} {opt.Flag} missing description");
                        }
                    }

                    var subArgs = subName.Split(' ').Prepend(d.Verb).Append("--help").ToArray();
                    var subTextC = new TestConsole();
                    Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(subArgs, subTextC, _fx.AppDataDir));
                    foreach (var banned in bannedTerms)
                        Assert.DoesNotContain(banned, subTextC.StandardOutput, StringComparison.OrdinalIgnoreCase);
                }
            }
            else if (d.Options is not null)
            {
                foreach (var opt in d.Options)
                {
                    Assert.False(string.IsNullOrWhiteSpace(opt.Flag), $"{d.Verb} has empty flag");
                    Assert.False(string.IsNullOrWhiteSpace(opt.Description), $"{d.Verb} {opt.Flag} missing description");
                }
            }
        }

        // Verify mby prime exported docs also contain zero banned internal terms
        var ws = _fx.SubDir("prime_clean_docs");
        var primeC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["prime", "--workspace", ws, "--json"], primeC, _fx.AppDataDir));
        foreach (var relPath in new[] { "AGENTS.md", Path.Combine("docs", "INDEX.md"), Path.Combine("docs", "python-sdk.md") })
        {
            var text = await File.ReadAllTextAsync(Path.Combine(ws, relPath));
            foreach (var banned in bannedTerms)
                Assert.DoesNotContain(banned, text, StringComparison.OrdinalIgnoreCase);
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
