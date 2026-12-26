using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed partial class CliAgentsContractTests : IDisposable
{
    private static readonly HashSet<string> GlobalFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "quiet", "verbose", "help", "version"
    };

    private static readonly HashSet<string> GlobalValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "app-data", "out"
    };

    [GeneratedRegex(@"`([^`\r\n]+)`", RegexOptions.Compiled)]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"```(?:bash|sh|shell|powershell|ps1)?\s*\r?\n([\s\S]*?)```", RegexOptions.Compiled)]
    private static partial Regex CodeBlockRegex();

    private readonly WorkspaceTestFixture _fx = new("mby_cli_agents_contract");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void EmittedAgentCliExamples_AreAcceptedByCommandDispatcherDescriptors()
    {
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        var commands = sp.GetServices<CliCommand>()
            .ToDictionary(c => c.Descriptor.Verb, StringComparer.OrdinalIgnoreCase);

        var sources = CollectEmittedAgentDocuments();
        var extracted = new List<(string Source, string CommandLine)>();

        foreach (var (sourceName, content) in sources)
        {
            foreach (var cmdLine in ExtractMbyCommands(content))
                extracted.Add((sourceName, cmdLine));
        }

        Assert.True(extracted.Count >= 15, $"Expected at least 15 emitted mby commands across agent docs/prompts, found {extracted.Count}.");
        Assert.Contains(extracted, x => x.CommandLine.Contains("draft finalize", StringComparison.OrdinalIgnoreCase) &&
                                        x.CommandLine.Contains("--export-target", StringComparison.OrdinalIgnoreCase) &&
                                        x.CommandLine.Contains("--package-out", StringComparison.OrdinalIgnoreCase) &&
                                        x.CommandLine.Contains("--include-layout", StringComparison.OrdinalIgnoreCase));

        var violations = new List<string>();
        foreach (var (sourceName, commandLine) in extracted)
        {
            ValidateCommandLine(sourceName, commandLine, commands, violations);
        }

        Assert.True(violations.Count == 0,
            "Agent-emitted CLI examples drifted from registered CommandDispatcher descriptors:\n" +
            string.Join('\n', violations));
    }

    [Fact]
    public async Task DraftFinalize_ExportTargetMbypkgAndBoth_WithPackageOutAndIncludeLayout_WorkEndToEnd()
    {
        var ws = _fx.SubDir("finalize_pkg_ws");
        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(contentDir);
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(contentDir, "intro.md"), "## Cardiac Output\n\n$CO = HR \\times SV$.");

        var jsonPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(jsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Hemodynamics Package Test",
              "components": [
                {
                  "kind": "article",
                  "id": "art_hemo",
                  "title": "Hemodynamics",
                  "specs": [
                    { "id": "s_intro", "topic": "text", "bodyFile": "content/intro.md" }
                  ]
                },
                {
                  "kind": "quiz",
                  "id": "quiz_hemo",
                  "title": "Quiz",
                  "specs": [
                    {
                      "id": "q_sv",
                      "topic": "mcq",
                      "data": {
                        "text": "Stroke volume increases with:",
                        "options": [
                          { "text": "Increased preload", "isCorrect": true },
                          { "text": "Decreased contractility", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var syncC = new TestConsole();
        var syncExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "sync", jsonPath, "--workspace", ws, "--json"],
            syncC, _fx.AppDataDir);
        Assert.True(syncExit == ExitCodes.Success, $"sync failed: {syncC.StandardOutput}\n{syncC.StandardError}");

        // 1. --export-target mbypkg --package-out <path> --include-layout
        var pkgPath = Path.Combine(_fx.TempRoot, "exports", "hemo_custom.mbypkg");
        var pkgC = new TestConsole();
        var pkgExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "finalize", "--workspace", ws, "--export-target", "mbypkg", "--package-out", pkgPath, "--include-layout", "--json"],
            pkgC, _fx.AppDataDir);
        Assert.True(pkgExit == ExitCodes.Success, $"finalize mbypkg failed ({pkgExit}): {pkgC.StandardOutput}\n{pkgC.StandardError}");
        Assert.True(File.Exists(pkgPath), $"Expected exported package at '{pkgPath}'.");

        using (var doc = JsonDocument.Parse(pkgC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(Path.GetFullPath(pkgPath), data.GetProperty("packagePath").GetString());
        }

        // 2. --export-target webApp -o <webDir> --all-themes --include-layout --theme paper --verify --static-only
        var webOut = Path.Combine(_fx.TempRoot, "exports", "hemo_web");
        var webC = new TestConsole();
        var webExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "finalize", "--workspace", ws, "--export-target", "webApp", "-o", webOut, "--all-themes", "--include-layout", "--theme", "paper", "--verify", "--static-only", "--json"],
            webC, _fx.AppDataDir);
        Assert.True(webExit == ExitCodes.Success, $"finalize webApp failed ({webExit}): {webC.StandardOutput}\n{webC.StandardError}");
        Assert.True(File.Exists(Path.Combine(webOut, "index.html")));
        Assert.Contains("data-theme=\"paper\"", await File.ReadAllTextAsync(Path.Combine(webOut, "index.html")));

        // 2b. --export-target localOnly compiles in-place without writing external artifacts
        var localC = new TestConsole();
        var localExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "finalize", "--workspace", ws, "--export-target", "localOnly", "--json"],
            localC, _fx.AppDataDir);
        Assert.True(localExit == ExitCodes.Success, $"finalize localOnly failed ({localExit}): {localC.StandardOutput}\n{localC.StandardError}");

        // 3. Invalid --export-target returns ValidationError
        var badC = new TestConsole();
        var badExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "finalize", "--workspace", ws, "--export-target", "not-a-target", "--json"],
            badC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, badExit);
    }

    private static List<(string Source, string Content)> CollectEmittedAgentDocuments()
    {
        var docs = new List<(string Source, string Content)>();

        var liveSection = ActivateWorkspaceHandler.BuildLiveCliWorkflowSection(pdfRuntimeReady: false);
        var pkgSection = ActivateWorkspaceHandler.BuildEditingExistingPackageSection("C:/exports/demo.mbypkg");

        var agentsMd = AgentsMdRenderer.Render(new AgentsMdRenderInput(
            ExecutableName: "mby",
            Version: "0.4.0",
            WorkspacePath: ".",
            ExtraSections: [liveSection, pkgSection]), ContentSpecRegistry.Default);
        docs.Add(("AgentsMdRenderer+ActivateWorkspace", agentsMd));

        foreach (var (relPath, text) in WorkspaceDocsRenderer.RenderAll(ContentSpecRegistry.Default))
        {
            if (relPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                docs.Add(($"WorkspaceDocsRenderer:{relPath}", text));
        }

        var draftSnapshot = new WorkspaceDraftSnapshot(
            Title: "Contract Test Module",
            WorkflowMode: DraftWorkflowMode.LiveAgent,
            WorkingDirectory: ".",
            UsePdfExtraction: true,
            AllowPlaceholdersOnFinalize: true);
        var readiness = new DraftReadinessReport(
            IsReady: false,
            TotalSpecs: 1,
            FilledSpecs: 0,
            MissingSpecs: 1,
            Components: []);

        foreach (var mode in new[] { DraftWorkflowMode.Direct, DraftWorkflowMode.LiveAgent })
        {
            var rendered = PromptRenderer.Render(new PromptRenderInput(
                Draft: draftSnapshot,
                Readiness: readiness,
                ModeOverride: mode,
                PdfGuidanceEnabled: true,
                PdfRuntimeReady: false));
            docs.Add(($"PromptRenderer:{mode}", rendered.Markdown));
        }

        var repoRoot = TryFindRepoRoot();
        if (repoRoot is not null)
        {
            var organizeSharedPath = Path.Combine(repoRoot, "src", "apps", "Meloberry.Gui", "WebAssets", "js", "views", "organize-shared.js");
            if (File.Exists(organizeSharedPath))
            {
                var jsText = File.ReadAllText(organizeSharedPath);
                // Replace JS template interpolation with concrete path so tokenizer checks real flags
                jsText = jsText.Replace("${sourcePkgPath}", "C:/exports/demo.mbypkg", StringComparison.Ordinal);
                docs.Add(("Gui:organize-shared.js", jsText));
            }

            foreach (var docRel in new[] { "README.md", "docs/cli/README.md", "docs/cli/COMMANDS.md", "docs/cli/AI_AGENT_PLAYBOOK.md" })
            {
                var docPath = Path.Combine(repoRoot, docRel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(docPath))
                    docs.Add(($"Doc:{docRel}", File.ReadAllText(docPath)));
            }
        }

        return docs;
    }

    private static IEnumerable<string> ExtractMbyCommands(string markdownOrJs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var returnList = new List<string>();

        void TryAddCandidate(string raw)
        {
            var cleaned = raw.Trim();
            // Handle arrow-chained examples like `mby check ... -> mby draft finalize ...`
            foreach (var part in cleaned.Split(["->", "→"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var line = part.Trim().Trim('`', ';');
                if (line.StartsWith("mby ", StringComparison.Ordinal))
                {
                    if (seen.Add(line))
                        returnList.Add(line);
                }
            }
        }

        foreach (Match m in CodeBlockRegex().Matches(markdownOrJs))
        {
            foreach (var rawLine in m.Groups[1].Value.Split('\n'))
            {
                var trimmed = rawLine.Trim();
                if (trimmed.StartsWith('#')) continue;
                TryAddCandidate(trimmed);
            }
        }

        foreach (Match m in InlineCodeRegex().Matches(markdownOrJs))
        {
            TryAddCandidate(m.Groups[1].Value);
        }

        return returnList;
    }

    private static void ValidateCommandLine(
        string sourceName,
        string commandLine,
        IReadOnlyDictionary<string, CliCommand> commands,
        List<string> violations)
    {
        var tokens = TokenizeShellCommand(commandLine);
        if (tokens.Count < 2 || !string.Equals(tokens[0], "mby", StringComparison.Ordinal))
            return;

        // Expand optional bracketed flag placeholders like "[--for relabel|diagram-explore]" or "[--dry-run]"
        var expanded = ExpandOptionalBracketGroups(tokens.Skip(1));
        if (expanded.Count == 0)
            return;

        var verb = expanded[0];
        if (verb.StartsWith('<') && verb.EndsWith('>'))
            return;

        if (string.Equals(verb, "help", StringComparison.OrdinalIgnoreCase))
        {
            if (expanded.Count >= 2 &&
                !expanded[1].StartsWith('-') &&
                !(expanded[1].StartsWith('<') && expanded[1].EndsWith('>')) &&
                !commands.ContainsKey(expanded[1]))
            {
                violations.Add($"[{sourceName}] Unknown CLI verb '{expanded[1]}' in help example: {commandLine}");
            }
            return;
        }

        if (!commands.TryGetValue(verb, out var cliCommand))
        {
            violations.Add($"[{sourceName}] Unknown CLI verb '{verb}' in: {commandLine}");
            return;
        }

        var allowedFlags = cliCommand.Descriptor.AllowedFlagOptions ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedValues = cliCommand.Descriptor.AllowedValueOptions ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < expanded.Count; i++)
        {
            var tok = expanded[i];
            if (tok == "--") break;
            if (tok is "-v" or "-h") continue;

            if (tok == "-o")
            {
                if (!allowedValues.Contains("out") && !GlobalValueOptions.Contains("out"))
                {
                    violations.Add($"[{sourceName}] Option '-o' not allowed for '{verb}' in: {commandLine}");
                }
                if (i + 1 >= expanded.Count)
                {
                    violations.Add($"[{sourceName}] Option '-o' missing value in: {commandLine}");
                }
                else
                {
                    i++;
                }
                continue;
            }

            if (tok.StartsWith("--", StringComparison.Ordinal))
            {
                var rawOpt = tok[2..];
                var eqIdx = rawOpt.IndexOf('=');
                var optName = (eqIdx >= 0 ? rawOpt[..eqIdx] : rawOpt).TrimEnd(']', ')', ',', '.');

                bool isFlag = GlobalFlags.Contains(optName) || allowedFlags.Contains(optName);
                bool isValue = GlobalValueOptions.Contains(optName) || allowedValues.Contains(optName);

                if (!isFlag && !isValue)
                {
                    violations.Add($"[{sourceName}] Option '--{optName}' is NOT accepted by verb '{verb}' in: {commandLine}");
                    continue;
                }

                if (eqIdx >= 0 && isFlag && !isValue)
                {
                    violations.Add($"[{sourceName}] Flag '--{optName}' does not accept '=value' in: {commandLine}");
                    continue;
                }

                if (eqIdx < 0 && isValue)
                {
                    if (i + 1 >= expanded.Count)
                        violations.Add($"[{sourceName}] Value option '--{optName}' is missing its value in: {commandLine}");
                    else
                        i++;
                }
            }
            else if (tok.Length > 1 && tok[0] == '-' && !tok.StartsWith("-.", StringComparison.Ordinal))
            {
                violations.Add($"[{sourceName}] Unknown short option '{tok}' for '{verb}' in: {commandLine}");
            }
        }
    }

    private static List<string> ExpandOptionalBracketGroups(IEnumerable<string> tokens)
    {
        var result = new List<string>();
        foreach (var raw in tokens)
        {
            var tok = raw.Trim();
            if (tok.Length == 0) continue;
            // Strip surrounding optional doc brackets like "[--for" / "relabel|diagram-explore]" or "[--dry-run]"
            if (tok.StartsWith("[--", StringComparison.Ordinal))
                tok = tok[1..];
            if (tok.EndsWith(']') && !tok.StartsWith('['))
                tok = tok[..^1];
            // Skip pure meta-placeholders like "[opts]", "[selectors...]", "[args...]"
            if (tok.StartsWith('[') && tok.EndsWith(']'))
                continue;
            // Handle pipe-separated flag choices like "--signal|--no-signal" by taking the first flag
            if (tok.StartsWith("--", StringComparison.Ordinal) && tok.Contains("|--", StringComparison.Ordinal))
                tok = tok.Split('|')[0];
            result.Add(tok);
        }
        return result;
    }

    private static List<string> TokenizeShellCommand(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';

        foreach (var ch in input)
        {
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else current.Append(ch);
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    private static string? TryFindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Meloberry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
