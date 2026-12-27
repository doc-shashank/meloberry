using Meloberry.Application.AgentBridge;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class PrimeCliCommand : CliCommand
{
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["docs"] = new(
                Usage: "prime [docs] [--workspace dir] [-o file] [--force]",
                Description: "Exports full specification docs + mby_builder.py + AGENTS.md to the active workspace (default when subcommand is omitted).",
                OptionsHelp:
                [
                    "--workspace <dir>  Optional workspace path recorded in AGENTS.md.",
                    "-o, --out <file>   Optional output file path for generated AGENTS.md.",
                    "--force            Overwrite existing AGENTS.md or documentation files."
                ],
                Examples: ["mby prime", "mby prime docs --workspace ./my_ws --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "out" }),
            ["prompt"] = new(
                Usage: "prime prompt [--workspace dir] [--session id] [--mode direct|liveAgent] [--role text] [--plain-text] [-o file]",
                Description: "Renders a compact agent instruction prompt from a managed session or active workspace.",
                OptionsHelp:
                [
                    "--workspace <dir>         Workspace path loaded for prompt generation.",
                    "--session <id>            Managed session ID loaded for prompt generation.",
                    "--mode <direct|liveAgent> Workflow mode override.",
                    "--role <persona>          Optional educator persona (liveAgent mode only).",
                    "--plain-text              Output stripped plain text.",
                    "-o, --out <file>          Optional output file path."
                ],
                Examples:
                [
                    "mby prime prompt --session Session_2026... --mode liveAgent --json",
                    "mby prime prompt --workspace ./my_ws --plain-text"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "plain-text" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "session", "mode", "role", "out" })
        };

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: "prime [docs|prompt] [options]",
            Description: "Exports full specification docs + mby_builder.py + AGENTS.md ('prime docs', default) or renders a compact agent prompt ('prime prompt').",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
            AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "out" },
            Prerequisites: "Defaults to 'prime docs' when invoked bare. Use 'prime prompt' for compact session-aware prompts.",
            Examples:
            [
                "mby prime",
                "mby prime docs --workspace ./my_ws --json",
                "mby prime prompt --session Session_2026... --mode liveAgent --json",
                "mby prime prompt --workspace ./my_ws --plain-text"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ExportWorkspaceDocsHandler exportDocsHandler,
        BuildAgentPromptHandler buildPromptHandler,
        GetToolchainStatusHandler toolchainStatusHandler,
        IEnumerable<CliCommand> registeredCommands) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby prime [docs|prompt] [options]", context.GlobalOptions.Json);

            var sub = context.PositionalArgs.Count == 0
                ? "docs"
                : context.PositionalArgs[0].Trim().ToLowerInvariant();

            var commandVerbs = registeredCommands.Select(c => c.Descriptor.Verb).ToArray();
            bool plainText = context.HasFlag("plain-text");

            var toolchainRes = await toolchainStatusHandler.HandleAsync(context.CancellationToken);
            bool pdfRuntimeReady = toolchainRes.IsSuccess && toolchainRes.Value.PdfRuntimeReady;

            if (sub == "docs")
            {
                var res = await exportDocsHandler.HandleAsync(
                    new ExportWorkspaceDocsCommand(
                        WorkspacePath: context.GetTrimmedOptionValue("workspace"),
                        OutputFilePath: context.GetTrimmedOptionValue("out"),
                        PdfRuntimeReady: pdfRuntimeReady,
                        Force: context.HasFlag("force")),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var r = res.Value;
                object payload = context.GlobalOptions.Quiet
                    ? new
                    {
                        version = r.Version,
                        writtenPath = r.WrittenPath,
                        exportedFileCount = r.ExportedFiles.Count,
                        approximateTokens = r.ApproximateTokens
                    }
                    : new
                    {
                        version = r.Version,
                        guide = r.Message,
                        specTopics = r.SpecTopics,
                        commands = commandVerbs,
                        approximateTokens = r.ApproximateTokens,
                        characterCount = r.CharacterCount,
                        writtenPath = r.WrittenPath,
                        exportedFiles = r.ExportedFiles
                    };
                CliCommandHelpers.WriteOutput(context, payload, r.Message);
                return ExitCodes.Success;
            }

            if (sub == "prompt")
            {
                var res = await buildPromptHandler.HandleAsync(
                    new BuildAgentPromptQuery(
                        WorkspacePath: context.GetTrimmedOptionValue("workspace"),
                        SessionId: context.GetTrimmedOptionValue("session"),
                        OutputFilePath: context.GetTrimmedOptionValue("out"),
                        Mode: context.GetOptionValue("mode"),
                        PlainText: plainText,
                        PdfRuntimeReady: pdfRuntimeReady,
                        EducatorRole: context.GetTrimmedOptionValue("role")),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var r = res.Value;
                object payload;
                if (context.GlobalOptions.Quiet)
                {
                    payload = new
                    {
                        version = r.Version,
                        approximateTokens = r.ApproximateTokens,
                        characterCount = r.CharacterCount,
                        writtenPath = r.WrittenPath,
                        isReady = r.Readiness.IsReady
                    };
                }
                else if (context.GlobalOptions.Verbose)
                {
                    payload = new
                    {
                        version = r.Version,
                        guide = r.Markdown,
                        plainText = r.PlainText,
                        specTopics = r.SpecTopics,
                        commands = commandVerbs,
                        approximateTokens = r.ApproximateTokens,
                        characterCount = r.CharacterCount,
                        writtenPath = r.WrittenPath,
                        readiness = r.Readiness
                    };
                }
                else
                {
                    payload = new
                    {
                        version = r.Version,
                        guide = plainText ? null : r.Markdown,
                        plainText = plainText ? r.PlainText : null,
                        specTopics = r.SpecTopics,
                        commands = commandVerbs,
                        approximateTokens = r.ApproximateTokens,
                        characterCount = r.CharacterCount,
                        writtenPath = r.WrittenPath,
                        readiness = new
                        {
                            r.Readiness.IsReady,
                            r.Readiness.TotalSpecs,
                            r.Readiness.FilledSpecs,
                            r.Readiness.MissingSpecs,
                            r.Readiness.InvalidSpecs
                        }
                    };
                }

                CliCommandHelpers.WriteOutput(context, payload, plainText ? r.PlainText : r.Markdown);
                return ExitCodes.Success;
            }

            return CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Unknown prime subcommand '{sub}'. Use 'docs' or 'prompt'.",
                context.GlobalOptions.Json);
        }
    }
}
