using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Commands;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

public sealed class CliArchitectureSimplificationContractTests : IDisposable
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
