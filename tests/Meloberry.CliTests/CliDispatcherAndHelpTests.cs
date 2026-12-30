using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Commands;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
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

    [Fact]
    public async Task VersionJson_CapabilitiesMatchLiveRegisteredCliCommandsOnly()
    {
        var console = new TestConsole();
        var exit = await CliApplicationRunner.ExecuteAsync(["--version", "--json"], console, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, exit);

        using var doc = JsonDocument.Parse(console.StandardOutput);
        var caps = doc.RootElement
            .GetProperty("data")
            .GetProperty("capabilities")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToArray();

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var expected = sp.GetServices<CliCommand>()
            .SelectMany(cmd => cmd.Descriptor.Subcommands is { Count: > 0 } subs
                ? subs.Keys.Select(s => $"{cmd.Descriptor.Verb}.{s.Replace(' ', '.')}")
                : [cmd.Descriptor.Verb])
            .OrderBy(c => c, StringComparer.Ordinal)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, caps);
        Assert.Contains("session.save", caps);
        Assert.Contains("pdf.runtime.status", caps);
        Assert.Contains("pkg.open-for-edit", caps);
        Assert.DoesNotContain("spec.icons", caps);
        Assert.DoesNotContain("batch.atomic", caps);
        Assert.DoesNotContain("layout.get", caps);
        Assert.DoesNotContain("media.upload", caps);
        Assert.DoesNotContain("pdf.index", caps);
    }
}

public sealed class CliDescriptorContractTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_arch_contract");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void CommandDescriptors_SubcommandExclusionsRequirementsAndAllowEmpty_ReferenceDeclaredOptions()
    {
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var commands = sp.GetServices<CliCommand>().ToList();
        Assert.NotEmpty(commands);

        var violations = new List<string>();
        foreach (var cmd in commands)
        {
            var desc = cmd.Descriptor;
            ValidateScopeOptions(desc.Verb, desc.AllowedFlagOptions, desc.AllowedValueOptions,
                desc.AllowEmptyValueOptions, desc.MutuallyExclusiveOptions, desc.RequiredWithOptions, violations);

            if (desc.Subcommands is null)
                continue;

            foreach (var (subName, sub) in desc.Subcommands)
            {
                var effFlags = sub.AllowedFlagOptions ?? desc.AllowedFlagOptions;
                var effValues = sub.AllowedValueOptions ?? desc.AllowedValueOptions;
                ValidateScopeOptions($"{desc.Verb} {subName}", effFlags, effValues,
                    sub.AllowEmptyValueOptions, sub.MutuallyExclusiveOptions, sub.RequiredWithOptions, violations);

                // Ensure every subcommand option is reachable on the parent descriptor (except prime top-level docs shortcut).
                if (!string.Equals(desc.Verb, "prime", StringComparison.OrdinalIgnoreCase))
                {
                    if (sub.AllowedFlagOptions is not null && desc.AllowedFlagOptions is not null)
                    {
                        foreach (var f in sub.AllowedFlagOptions)
                            if (!desc.AllowedFlagOptions.Contains(f))
                                violations.Add($"[{desc.Verb} {subName}] Flag '--{f}' missing from parent CommandDescriptor.AllowedFlagOptions.");
                    }
                    if (sub.AllowedValueOptions is not null && desc.AllowedValueOptions is not null)
                    {
                        foreach (var v in sub.AllowedValueOptions)
                            if (!desc.AllowedValueOptions.Contains(v))
                                violations.Add($"[{desc.Verb} {subName}] Value option '--{v}' missing from parent CommandDescriptor.AllowedValueOptions.");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, "Descriptor contract violations:\n" + string.Join("\n", violations));
    }

    [Theory]
    [InlineData("pkg", "export", "Session_dummy", "--platform", "", "--json")]
    [InlineData("session", "update", "Session_dummy", "--title", "", "--json")]
    [InlineData("pdf", "extract", "Doc_dummy", "--format", "", "--json")]
    [InlineData("session", "list", "--limit", "", "--json")]
    public async Task CommandDispatcher_CentrallyRejectsEmptyValueOptions_AcrossCommands(params string[] args)
    {
        var console = new TestConsole();
        var fullArgs = args.Concat(["--app-data", _fx.AppDataDir]).ToArray();
        var exitCode = await CliApplicationRunner.ExecuteAsync(fullArgs, console);

        Assert.Equal(ExitCodes.ValidationError, exitCode);
        Assert.Contains("Cli.InvalidArgs", console.StandardError);
    }

    [Fact]
    public async Task SpecReview_SchemaFieldsAndExample_RoundTripWithSessionAnalysisReport()
    {
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var getSchema = sp.GetRequiredService<GetSchemaHandler>();

        var res = await getSchema.HandleAsync(new GetSchemaQuery(["review"]));
        Assert.True(res.IsSuccess, res.Error?.Description);
        var topic = Assert.Single(res.Value.Schemas);

        var modelProps = typeof(SessionAnalysisReport)
            .GetProperties()
            .Select(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..])
            .ToHashSet(StringComparer.Ordinal);

        foreach (var field in topic.Fields)
        {
            Assert.Contains(field.Name, modelProps);
        }

        Assert.NotNull(topic.Example);
        var exampleJson = JsonSerializer.Serialize(topic.Example, MeloberryJsonOptions.StrictCamelCase);
        var parsed = JsonSerializer.Deserialize<SessionAnalysisReport>(exampleJson, MeloberryJsonOptions.StrictCamelCase);
        Assert.NotNull(parsed);
        Assert.Equal("1.0", parsed!.SchemaVersion);
        Assert.NotEmpty(parsed.Slides);
        Assert.NotNull(parsed.Slides[0].SubItemResults);
        Assert.NotEmpty(parsed.Slides[0].SubItemResults!);
    }

    [Fact]
    public async Task SpecPkg_DocumentedSubcommandsAndFlags_MatchLivePkgCliCommandDescriptor()
    {
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var getSchema = sp.GetRequiredService<GetSchemaHandler>();
        var pkgCmd = sp.GetServices<CliCommand>().Single(c => string.Equals(c.Descriptor.Verb, "pkg", StringComparison.OrdinalIgnoreCase));

        var res = await getSchema.HandleAsync(new GetSchemaQuery(["pkg"]));
        Assert.True(res.IsSuccess, res.Error?.Description);
        var topic = Assert.Single(res.Value.Schemas);

        Assert.NotNull(pkgCmd.Descriptor.Subcommands);
        foreach (var subName in pkgCmd.Descriptor.Subcommands!.Keys)
        {
            Assert.Contains($"pkg {subName}", topic.CompactSignature, StringComparison.OrdinalIgnoreCase);
        }

        var allLiveOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (pkgCmd.Descriptor.AllowedFlagOptions is not null) allLiveOptions.UnionWith(pkgCmd.Descriptor.AllowedFlagOptions);
        if (pkgCmd.Descriptor.AllowedValueOptions is not null) allLiveOptions.UnionWith(pkgCmd.Descriptor.AllowedValueOptions);

        foreach (var field in topic.Fields)
        {
            foreach (var part in field.Name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!part.StartsWith("--", StringComparison.Ordinal))
                    continue;
                var optName = part[2..];
                Assert.Contains(optName, allLiveOptions);
            }
        }
    }

    [Fact]
    public void Streamlined9VerbSurface_RegistersAgenticAuthoringReviewAndPresetDescriptors()
    {
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var commands = sp.GetServices<CliCommand>()
            .ToDictionary(c => c.Descriptor.Verb, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(9, commands.Count);
        foreach (var removed in new[] { "draft", "taxonomy", "layout", "analyze", "media", "verify", "help", "version" })
            Assert.DoesNotContain(removed, commands.Keys);

        var sessionSubs = commands["session"].Descriptor.Subcommands!;
        foreach (var expected in new[] { "list", "create", "info", "update", "save", "export-ir", "checkout", "taxonomy" })
            Assert.Contains(expected, sessionSubs.Keys);
        foreach (var removedSub in new[] { "rm", "census", "preset", "preset list", "preset show", "rename", "pull", "taxonomy list", "taxonomy prune-orphans" })
            Assert.DoesNotContain(removedSub, sessionSubs.Keys);
        Assert.DoesNotContain("metadata-only", sessionSubs["checkout"].AllowedFlagOptions!);

        var presetSubs = commands["preset"].Descriptor.Subcommands!;
        foreach (var expected in new[] { "list", "show", "apply", "import", "export", "rm" })
            Assert.Contains(expected, presetSubs.Keys);
        Assert.DoesNotContain("save", presetSubs.Keys);
        Assert.Contains("force", presetSubs["apply"].AllowedFlagOptions!);

        var pdfSubs = commands["pdf"].Descriptor.Subcommands!;
        foreach (var expected in new[] { "runtime", "runtime status", "runtime install", "unpack", "outline", "text", "extract", "render" })
            Assert.Contains(expected, pdfSubs.Keys);
        foreach (var removedPdf in new[] { "index", "ls", "get", "ocr", "latex", "masks", "masks auto", "masks list", "masks add", "masks rm", "masks clear" })
            Assert.DoesNotContain(removedPdf, pdfSubs.Keys);

        var pkgSubs = commands["pkg"].Descriptor.Subcommands!;
        Assert.Equal(["export", "open-for-edit"], pkgSubs.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray());

        Assert.Contains("skip-invalid", commands["build"].Descriptor.AllowedFlagOptions!);
        Assert.DoesNotContain("sync-draft", commands["build"].Descriptor.AllowedFlagOptions!);
        Assert.DoesNotContain("preview", commands["build"].Descriptor.AllowedFlagOptions!);
        Assert.DoesNotContain("no-wait", commands["build"].Descriptor.AllowedFlagOptions!);
        Assert.Contains("skip-invalid", pkgSubs["export"].AllowedFlagOptions!);

        var reviewSubs = commands["review"].Descriptor.Subcommands!;
        foreach (var expected in new[] { "ingest", "insights", "dashboard", "build", "export" })
            Assert.Contains(expected, reviewSubs.Keys);
        foreach (var removedReview in new[] { "report", "status", "exams", "reconcile", "config", "exam" })
            Assert.DoesNotContain(removedReview, reviewSubs.Keys);
        Assert.DoesNotContain("preview", reviewSubs["build"].AllowedFlagOptions!);
    }

    private static void ValidateScopeOptions(
        string scopeName,
        IReadOnlySet<string>? allowedFlags,
        IReadOnlySet<string>? allowedValues,
        IReadOnlySet<string>? allowEmptyValues,
        IReadOnlyList<OptionExclusion>? exclusions,
        IReadOnlyList<OptionRequirement>? requirements,
        List<string> violations)
    {
        bool IsKnown(string opt) =>
            (allowedFlags is not null && allowedFlags.Contains(opt)) ||
            (allowedValues is not null && allowedValues.Contains(opt));

        if (allowEmptyValues is not null && allowedValues is not null)
        {
            foreach (var opt in allowEmptyValues)
                if (!allowedValues.Contains(opt))
                    violations.Add($"[{scopeName}] AllowEmptyValueOptions contains undeclared value option '--{opt}'.");
        }

        if (exclusions is not null)
        {
            foreach (var ex in exclusions)
            {
                if (!IsKnown(ex.OptionA))
                    violations.Add($"[{scopeName}] Exclusion references undeclared option '--{ex.OptionA}'.");
                if (!IsKnown(ex.OptionB))
                    violations.Add($"[{scopeName}] Exclusion references undeclared option '--{ex.OptionB}'.");
            }
        }

        if (requirements is not null)
        {
            foreach (var req in requirements)
            {
                if (!IsKnown(req.Option))
                    violations.Add($"[{scopeName}] Requirement references undeclared option '--{req.Option}'.");
                if (!IsKnown(req.RequiresOption))
                    violations.Add($"[{scopeName}] Requirement on '--{req.Option}' references undeclared dependency '--{req.RequiresOption}'.");
            }
        }
    }
}

[Collection("CwdTests")]
public sealed class CliDispatcherValidationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_phase1_2");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase1_AppDataEmptyAndDualEnvConflict_FailValidation()
    {
        // VER-07: --app-data "" / --app-data-temp "" must fail rc=2 without touching LocalAppData
        foreach (var argv in new[]
        {
            new[] { "--app-data", "", "--version", "--json" },
            new[] { "--app-data", "   ", "--version", "--json" },
            new[] { "--app-data=", "--version", "--json" },
            new[] { "--app-data-temp", "", "--version", "--json" }
        })
        {
            var c = new TestConsole();
            var exit = await CliApplicationRunner.ExecuteAsync(argv, c);
            Assert.Equal(ExitCodes.ValidationError, exit);
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }

        // VER-62 (env): MBY_APP_DATA + MBY_APP_DATA_TEMP set simultaneously fails rc=2 when no CLI override is given
        var prevFull = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        var prevTemp = Environment.GetEnvironmentVariable("MBY_APP_DATA_TEMP");
        try
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", _fx.SubDir("env_full"));
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", _fx.SubDir("env_temp"));

            var cConflict = new TestConsole();
            var exitConflict = await CliApplicationRunner.ExecuteAsync(["--version", "--json"], cConflict);
            Assert.Equal(ExitCodes.ValidationError, exitConflict);
            Assert.Contains("Cli.InvalidArgs", cConflict.StandardError);

            // Explicit CLI override still resolves the dual-env conflict cleanly
            var cOverride = new TestConsole();
            var exitOverride = await CliApplicationRunner.ExecuteAsync(["--app-data", _fx.AppDataDir, "--version", "--json"], cOverride);
            Assert.Equal(ExitCodes.Success, exitOverride);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", prevFull);
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", prevTemp);
        }
    }

    [Fact]
    public async Task Phase1_SessionCheckout_And_PathTypeGuards_ReturnValidationError()
    {
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Security", "--topic", "Path Guards", "--title", "Phase1 CLI Test", "--json"], createC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        // VER-04: session checkout into managed sessions dir -> rc=2 Session.ProtectedStorage
        var protectedTarget = Path.Combine(_fx.AppDataDir, "sessions", "checkout_inside_protected");
        var coProtectedC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sessionId, "-o", protectedTarget, "--json"], coProtectedC, _fx.AppDataDir));
        Assert.Contains("Session.ProtectedStorage", coProtectedC.StandardError);

        // VER-40: session checkout into existing regular file -> rc=2 Session.InvalidDirectory
        var regularFile = Path.Combine(_fx.SubDir("file_targets"), "existing.txt");
        await File.WriteAllTextAsync(regularFile, "not a directory");

        var checkoutFileC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sessionId, "-o", regularFile, "--json"], checkoutFileC, _fx.AppDataDir));
        Assert.Contains("Session.InvalidDirectory", checkoutFileC.StandardError);

        // VER-30: session save <dir> -> rc=2 (directory rejected as file path)
        var existingDir = _fx.SubDir("dir_as_session_json");
        var saveDirC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", existingDir, "--json"], saveDirC, _fx.AppDataDir));
        Assert.Contains("Json.Invalid", saveDirC.StandardError);

        // VER-80: InspectPackageHandler (Studio) rejects 0-byte archive -> Validation Package.Invalid
        var emptyPkg = Path.Combine(_fx.SubDir("bad_pkgs"), "empty.mbypkg");
        await File.WriteAllBytesAsync(emptyPkg, []);
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var inspectHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Packaging.InspectPackageHandler>();
        var inspectBadRes = await inspectHandler.HandleAsync(new Meloberry.Application.Packaging.InspectPackageQuery(emptyPkg));
        Assert.False(inspectBadRes.IsSuccess);
        Assert.Contains("Package.Invalid", inspectBadRes.Error!.Code);
    }

    [Fact]
    public async Task Phase2_GlobalFlagEquals_QuietVerboseMutex_VersionAndHelpParity()
    {
        // VER-58: global flags with '=' return Cli.ParseError (not Cli.UnsupportedOption)
        foreach (var argv in new[]
        {
            new[] { "--version", "--json=true" },
            new[] { "--version", "--quiet=1", "--json" },
            new[] { "--version", "--verbose=true", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.ParseError", c.StandardError);
        }

        // VER-62: --quiet and --verbose are mutually exclusive globally
        var qvC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["spec", "--quiet", "--verbose", "--json"], qvC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", qvC.StandardError);

        // VER-60: -v / --version conflicts with -h / --help and rejects extra positionals consistently
        var vhC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["-v", "-h", "--json"], vhC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", vhC.StandardError);

        var helpVerC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["--help", "--version", "--json"], helpVerC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", helpVerC.StandardError);

        var verExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["--version", "extra", "--json"], verExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", verExtraC.StandardError);

        var shortVerExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["-v", "extra", "--json"], shortVerExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", shortVerExtraC.StandardError);

        // VER-59: --help rejects extra args and <cmd> <unknownSubcmd> --help returns Cli.UnknownCommand
        var helpExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["session", "list", "extra_arg", "--help", "--json"], helpExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", helpExtraC.StandardError);

        var unknownSubHelpC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["session", "unknown", "--help", "--json"], unknownSubHelpC, _fx.AppDataDir));
        Assert.Contains("Cli.UnknownCommand", unknownSubHelpC.StandardError);

        var presetUnknownHelpC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["preset", "bogus", "--help", "--json"], presetUnknownHelpC, _fx.AppDataDir));
        Assert.Contains("Cli.UnknownCommand", presetUnknownHelpC.StandardError);
    }

    [Fact]
    public async Task Phase2_LegacyAliasesRemoved_PerActionOptionScoping_PositionalArity_And_EmptyNumericOptions()
    {
        // VER-38, VER-82, VER-86: removed legacy aliases & GUI-only subcommands are rejected
        foreach (var argv in new[]
        {
            new[] { "session", "delete", "Session_000", "--json" },
            new[] { "session", "rename", "Session_000", "--title", "X", "--json" },
            new[] { "session", "pull", "Session_000", "-o", _fx.SubDir("p"), "--json" },
            new[] { "session", "rm", "Session_000", "--json" },
            new[] { "session", "census", "Session_000", "--json" },
            new[] { "session", "preset", "list", "--json" },
            new[] { "review", "exam", "ls", "--json" },
            new[] { "review", "exam", "delete", "Session_000", "--json" },
            new[] { "review", "exams", "--json" },
            new[] { "review", "status", "--json" },
            new[] { "pdf", "list", "--json" },
            new[] { "pdf", "delete", "Doc_000", "--json" },
            new[] { "pdf", "lint", "Doc_000", "--json" },
            new[] { "pdf", "masks", "list", "Fig_000", "--json" },
            new[] { "pdf", "index", "sample.pdf", "--json" },
            new[] { "pdf", "ocr", "Fig_000", "--json" },
            new[] { "pdf", "latex", "Fig_000", "--json" },
            new[] { "pdf", "config", "get", "--json" },
            new[] { "pdf", "model", "info", "--json" },
            new[] { "pdf", "cache", "status", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-76, VER-86: per-action SubcommandDocs reject cross-subcommand options with Cli.UnsupportedOption
        foreach (var argv in new[]
        {
            new[] { "session", "list", "--title", "ignored", "--json" },
            new[] { "session", "update", "Session_000", "--all", "--json" },
            new[] { "preset", "list", "--force", "--json" },
            new[] { "pdf", "runtime", "status", "--provider", "cpu", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.UnsupportedOption", c.StandardError);
        }

        // VER-47, VER-75, VER-82, VER-86: strict positional arity checks
        foreach (var argv in new[]
        {
            new[] { "prime", "extra_arg", "--json" },
            new[] { "session", "taxonomy", "extra_arg", "--json" },
            new[] { "preset", "list", "extra_arg", "--json" },
            new[] { "pdf", "render", "Doc_000", "extra_arg", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }

        // Empty-string numeric options fail validation
        foreach (var argv in new[]
        {
            new[] { "session", "list", "--limit", "", "--json" },
            new[] { "review", "dashboard", "--days", "", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }
    }

    [Fact]
    public async Task SpecWorkflowTopics_DocumentedSubcommandsAndFlags_MatchLiveCliDescriptors()
    {
        // Verify 'mby spec review' and 'mby spec preset' document every live subcommand of 'mby review' and 'mby preset'
        foreach (var verb in new[] { "review", "preset" })
        {
            var helpC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync([verb, "--help", "--json"], helpC, _fx.AppDataDir));
            using var helpDoc = JsonDocument.Parse(helpC.StandardOutput);
            var liveSubcommands = helpDoc.RootElement
                .GetProperty("data")
                .GetProperty("subcommands")
                .EnumerateArray()
                .Select(s => s.GetProperty("name").GetString()!)
                .ToList();
            Assert.NotEmpty(liveSubcommands);

            var specC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", verb, "--json"], specC, _fx.AppDataDir));
            using var specDoc = JsonDocument.Parse(specC.StandardOutput);
            var schemaText = specDoc.RootElement.GetProperty("data").GetProperty("schemas")[0].GetRawText();

            foreach (var sub in liveSubcommands)
            {
                Assert.Contains(sub, schemaText, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Verify 'mby spec build' documents key live build flags from 'mby build --help --json'
        var buildHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["build", "--help", "--json"], buildHelpC, _fx.AppDataDir));
        using var buildHelpDoc = JsonDocument.Parse(buildHelpC.StandardOutput);
        var buildFlags = buildHelpDoc.RootElement
            .GetProperty("data")
            .GetProperty("options")
            .EnumerateArray()
            .Select(o => o.GetProperty("flag").GetString()!)
            .ToList();

        var buildSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "build", "--json"], buildSpecC, _fx.AppDataDir));
        var buildSpecText = buildSpecC.StandardOutput;
        foreach (var flag in new[] { "--verify", "--static-only", "--theme", "--session", "--skip-invalid" })
        {
            Assert.Contains(buildFlags, f => f.Contains(flag, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(flag, buildSpecText, StringComparison.OrdinalIgnoreCase);
        }
    }
}
