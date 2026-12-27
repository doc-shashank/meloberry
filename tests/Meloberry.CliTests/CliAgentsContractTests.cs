using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Workspaces;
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

        var sources = CollectEmittedAgentDocuments(sp);
        var extracted = new List<(string Source, string CommandLine)>();

        foreach (var (sourceName, content) in sources)
        {
            foreach (var cmdLine in ExtractMbyCommands(content))
                extracted.Add((sourceName, cmdLine));
        }

        Assert.True(extracted.Count >= 15, $"Expected at least 15 emitted mby commands across agent docs/prompts, found {extracted.Count}.");
        Assert.Contains(extracted, x => x.CommandLine.Contains("session save", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(extracted, x => x.CommandLine.Contains("pkg export", StringComparison.OrdinalIgnoreCase));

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
    public async Task EmittedAgentContracts_DoNotLeakInternalImplementationDetails()
    {
        var primeDocs = new List<(string Source, string Content)>();
        var liveReady = ActivateWorkspaceHandler.BuildLiveCliWorkflowSection(pdfRuntimeReady: true);
        var liveMissing = ActivateWorkspaceHandler.BuildLiveCliWorkflowSection(pdfRuntimeReady: false);
        var pkgSection = ActivateWorkspaceHandler.BuildEditingExistingPackageSection("C:/exports/demo.mbypkg");

        primeDocs.Add(("AgentsMdRenderer:ready", AgentsMdRenderer.Render(
            new AgentsMdRenderInput("mby", "0.5.4", ".", [liveReady, pkgSection]), ContentSpecRegistry.Default)));
        primeDocs.Add(("AgentsMdRenderer:missingRuntime", AgentsMdRenderer.Render(
            new AgentsMdRenderInput("mby", "0.5.4", ".", [liveMissing]), ContentSpecRegistry.Default)));

        foreach (var (relPath, text) in WorkspaceDocsRenderer.RenderAll(ContentSpecRegistry.Default))
            primeDocs.Add(($"WorkspaceDocsRenderer:{relPath}", text));

        var sessionSnapshot = new SessionEditorSnapshot(
            SessionId: "Session_20261226_120000_001",
            Title: "Contract Test Module",
            WorkflowMode: SessionWorkflowMode.LiveAgent,
            WorkingDirectory: ".",
            UsePdfExtraction: true);
        var readiness = new SessionReadinessReport(IsReady: false, TotalSpecs: 1, FilledSpecs: 0, MissingSpecs: 1, Components: []);

        foreach (var mode in new[] { SessionWorkflowMode.Direct, SessionWorkflowMode.LiveAgent })
        {
            foreach (var runtimeReady in new[] { false, true })
            {
                var rendered = PromptRenderer.Render(new PromptRenderInput(
                    Session: sessionSnapshot,
                    Readiness: readiness,
                    ModeOverride: mode,
                    PdfGuidanceEnabled: true,
                    PdfRuntimeReady: runtimeReady));
                primeDocs.Add(($"PromptRenderer:{mode}:{runtimeReady}", rendered.Markdown));
            }
        }

        string[] primeBannedTerms =
        [
            "deduplicat", "SQLite", ".db", "LocalAppData", "pdf_cache",
            "DocLayout-YOLO", "ONNX", "PDFium", "magic-byte", "postMessage",
            "LayoutBoundsCatalog", "draft sync", "/api/analysis", "refKey",
            "<figcaption>", "Media Vault", "Vault-"
        ];

        var violations = new List<string>();
        foreach (var (source, content) in primeDocs)
        {
            foreach (var term in primeBannedTerms)
            {
                if (content.Contains(term, StringComparison.OrdinalIgnoreCase))
                    violations.Add($"[{source}] leaked internal term '{term}'");
            }
        }

        string[] cliHelpBannedTerms =
        [
            "deduplicat", "LocalAppData", "DocLayout-YOLO", "ONNX", "PDFium",
            "postMessage", "LayoutBoundsCatalog", "draft sync", "/api/analysis",
            "app_settings.db", "review_schedule.db", "<SessionId>.db", "SHA-256",
            "<figcaption>"
        ];

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        foreach (var cmd in sp.GetServices<CliCommand>())
        {
            var helpC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync([cmd.Descriptor.Verb, "--help", "--verbose"], helpC, _fx.AppDataDir));
            foreach (var term in cliHelpBannedTerms)
            {
                if (helpC.StandardOutput.Contains(term, StringComparison.OrdinalIgnoreCase))
                    violations.Add($"[mby {cmd.Descriptor.Verb} --help] leaked internal term '{term}'");
            }
        }

        var specC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "--verbose"], specC, _fx.AppDataDir));
        foreach (var term in cliHelpBannedTerms)
        {
            if (specC.StandardOutput.Contains(term, StringComparison.OrdinalIgnoreCase))
                violations.Add($"[mby spec --verbose] leaked internal term '{term}'");
        }

        Assert.True(violations.Count == 0, "Internal implementation leakage detected in agent contracts:\n" + string.Join('\n', violations));
    }

    [Fact]
    public async Task StrictSessionIrJsonSchema_AndSpecMetadata_SupportCaseStudyAndAvoidDrift()
    {
        var schemaC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "--schema", "--json"], schemaC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(schemaC.StandardOutput))
        {
            var schema = doc.RootElement.GetProperty("data").GetProperty("sessionIrJsonSchema");
            var compDef = schema.GetProperty("$defs").GetProperty("component");
            var kinds = compDef.GetProperty("properties").GetProperty("kind").GetProperty("enum")
                .EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains("article", kinds);
            Assert.Contains("quiz", kinds);
            Assert.Contains("caseStudy", kinds);

            var allOf = compDef.GetProperty("allOf").EnumerateArray().ToList();
            var caseBranch = Assert.Single(allOf, b =>
                b.GetProperty("if").GetProperty("properties").GetProperty("kind").GetProperty("const").GetString() == "caseStudy");
            var caseThen = caseBranch.GetProperty("then");
            Assert.Contains("quizType", caseThen.GetProperty("not").GetProperty("required").EnumerateArray().Select(e => e.GetString()));
            var allowedCaseTopics = caseThen.GetProperty("properties").GetProperty("specs").GetProperty("items")
                .GetProperty("properties").GetProperty("topic").GetProperty("enum")
                .EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Equal(ContentSpecRegistry.Default.All.Count, allowedCaseTopics.Count);
            Assert.True(caseThen.GetProperty("properties").GetProperty("specs").TryGetProperty("contains", out _));
        }

        var quizSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "quiz", "layouts", "build", "--json"], quizSpecC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(quizSpecC.StandardOutput))
        {
            var schemas = doc.RootElement.GetProperty("data").GetProperty("schemas").EnumerateArray().ToList();
            var quizSig = schemas.Single(s => s.GetProperty("topic").GetString() == "quiz").GetProperty("compactSignature").GetString()!;
            Assert.DoesNotContain("|case|", quizSig, StringComparison.OrdinalIgnoreCase);

            var layoutsSchema = schemas.Single(s => s.GetProperty("topic").GetString() == "layouts");
            Assert.DoesNotContain("edit", layoutsSchema.GetProperty("command").GetString()!, StringComparison.OrdinalIgnoreCase);
            var targetField = layoutsSchema.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "targetType");
            Assert.Contains("case-study", targetField.GetProperty("description").GetString()!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("'quiz'", targetField.GetProperty("description").GetString()!, StringComparison.OrdinalIgnoreCase);

            var buildSchema = schemas.Single(s => s.GetProperty("topic").GetString() == "build");
            Assert.Contains(buildSchema.GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == "--attach-source");
        }

        var sdk = WorkspaceDocsRenderer.LoadPythonBuilderSdk();
        Assert.Contains("def check(", sdk, StringComparison.Ordinal);
        Assert.Contains("def save(", sdk, StringComparison.Ordinal);
        Assert.DoesNotContain("def sync(", sdk, StringComparison.Ordinal);
        Assert.DoesNotContain("draft sync", sdk, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SessionSave_BuildAndPkgExport_WithThemeVerifyAndIncludeLayout_WorkEndToEnd()
    {
        var ws = _fx.SubDir("save_pkg_ws");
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

        var saveC = new TestConsole();
        var saveExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "save", jsonPath, "--json"],
            saveC, _fx.AppDataDir);
        Assert.True(saveExit == ExitCodes.Success, $"session save failed: {saveC.StandardOutput}\n{saveC.StandardError}");
        var sessionId = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        // 1. mby pkg export <sessionId> -o <path> --include-layout
        var pkgPath = Path.Combine(_fx.TempRoot, "exports", "hemo_custom.mbypkg");
        var pkgC = new TestConsole();
        var pkgExit = await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sessionId, "-o", pkgPath, "--include-layout", "--json"],
            pkgC, _fx.AppDataDir);
        Assert.True(pkgExit == ExitCodes.Success, $"pkg export failed ({pkgExit}): {pkgC.StandardOutput}\n{pkgC.StandardError}");
        Assert.True(File.Exists(pkgPath), $"Expected exported package at '{pkgPath}'.");

        using (var doc = JsonDocument.Parse(pkgC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(Path.GetFullPath(pkgPath), data.GetProperty("packagePath").GetString());
        }

        // 2. mby build <sessionId> -o <webDir> --all-themes --theme paper --verify --static-only
        var webOut = Path.Combine(_fx.TempRoot, "exports", "hemo_web");
        var webC = new TestConsole();
        var webExit = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionId, "-o", webOut, "--all-themes", "--theme", "paper", "--verify", "--static-only", "--json"],
            webC, _fx.AppDataDir);
        Assert.True(webExit == ExitCodes.Success, $"build webApp failed ({webExit}): {webC.StandardOutput}\n{webC.StandardError}");
        Assert.True(File.Exists(Path.Combine(webOut, "index.html")));
        Assert.Contains("data-theme=\"paper\"", await File.ReadAllTextAsync(Path.Combine(webOut, "index.html")));

        // 3. Invalid --theme returns ValidationError
        var badC = new TestConsole();
        var badExit = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionId, "-o", Path.Combine(_fx.TempRoot, "exports", "bad_theme"), "--theme", "neon", "--json"],
            badC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, badExit);
    }

    private static List<(string Source, string Content)> CollectEmittedAgentDocuments(ServiceProvider sp)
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

        using (var scope = sp.CreateScope())
        {
            var schemaHandler = scope.ServiceProvider.GetRequiredService<GetSchemaHandler>();
            var schemaRes = schemaHandler.HandleAsync(new GetSchemaQuery()).GetAwaiter().GetResult();
            if (schemaRes.IsSuccess)
            {
                foreach (var topic in schemaRes.Value.Schemas)
                {
                    if (!string.IsNullOrWhiteSpace(topic.Command))
                    {
                        var cmdSnippets = topic.Command.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        foreach (var snippet in cmdSnippets)
                        {
                            if (snippet.StartsWith("mby ", StringComparison.Ordinal))
                                docs.Add(($"GetSchema:{topic.Topic}:Command", $"`{snippet}`"));
                        }
                    }
                }
            }
        }

        var sessionSnapshot = new SessionEditorSnapshot(
            SessionId: "Session_20261226_120000_001",
            Title: "Contract Test Module",
            WorkflowMode: SessionWorkflowMode.LiveAgent,
            WorkingDirectory: ".",
            UsePdfExtraction: true);
        var readiness = new SessionReadinessReport(
            IsReady: false,
            TotalSpecs: 1,
            FilledSpecs: 0,
            MissingSpecs: 1,
            Components: []);

        foreach (var mode in new[] { SessionWorkflowMode.Direct, SessionWorkflowMode.LiveAgent })
        {
            var rendered = PromptRenderer.Render(new PromptRenderInput(
                Session: sessionSnapshot,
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
