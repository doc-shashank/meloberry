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
                Usage: "prime [docs] [--workspace dir] [-o file]",
                Description: "Exports full specification docs + mby_builder.py + AGENTS.md to the active workspace (default when subcommand is omitted).",
                OptionsHelp:
                [
                    "--workspace <dir>  Optional workspace path recorded in AGENTS.md.",
                    "-o, --out <file>   Optional output file path for generated AGENTS.md."
                ],
                Examples: ["mby prime", "mby prime docs --workspace ./my_ws --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "out" }),
            ["prompt"] = new(
                Usage: "prime prompt [--workspace dir] [--blueprint file|-] [--mode direct|liveAgent] [--role text] [--plain-text] [-o file]",
                Description: "Renders a compact agent instruction prompt from --blueprint or the active workspace draft.",
                OptionsHelp:
                [
                    "--workspace <dir>       Workspace path loaded for prompt generation.",
                    "--blueprint <file|->    Draft blueprint JSON file or '-' (stdin).",
                    "--mode <direct|liveAgent> Workflow mode override.",
                    "--role <persona>        Optional educator persona.",
                    "--plain-text            Output stripped plain text.",
                    "-o, --out <file>        Optional output file path."
                ],
                Examples:
                [
                    "mby prime prompt --workspace ./my_ws --mode liveAgent --json",
                    "mby prime prompt --blueprint - --plain-text"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "plain-text" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "blueprint", "mode", "role", "out" })
        };

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: "prime [docs|prompt] [options]",
            Description: "Exports full specification docs + mby_builder.py + AGENTS.md ('prime docs', default) or renders a compact agent prompt ('prime prompt').",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: EmptySet,
            AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "out" },
            Prerequisites: "Defaults to 'prime docs' when invoked bare. Use 'prime prompt' for compact draft-aware prompts.",
            Examples:
            [
                "mby prime",
                "mby prime docs --workspace ./my_ws --json",
                "mby prime prompt --workspace ./my_ws --mode liveAgent --json",
                "mby prime prompt --blueprint - --plain-text"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ExportWorkspaceDocsHandler exportDocsHandler,
        BuildAgentPromptHandler buildPromptHandler,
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

            if (sub == "docs")
            {
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "workspace", out var docsWs, out var docsWsErr))
                    return docsWsErr!.Value;
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "out", out var docsOut, out var docsOutErr))
                    return docsOutErr!.Value;

                var res = await exportDocsHandler.HandleAsync(
                    new ExportWorkspaceDocsCommand(
                        WorkspacePath: docsWs,
                        OutputFilePath: docsOut),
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
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "workspace", out var promptWs, out var promptWsErr))
                    return promptWsErr!.Value;
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "out", out var promptOut, out var promptOutErr))
                    return promptOutErr!.Value;
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "role", out var promptRole, out var promptRoleErr))
                    return promptRoleErr!.Value;
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "blueprint", out _, out var promptBpErr))
                    return promptBpErr!.Value;
                if (context.NamedOptions.ContainsKey("mode") && string.IsNullOrWhiteSpace(context.GetOptionValue("mode")))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--mode' cannot be empty or whitespace. Use 'direct' or 'liveAgent'.", context.GlobalOptions.Json);

                var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
                if (errExit is not null) return errExit.Value;

                var res = await buildPromptHandler.HandleAsync(
                    new BuildAgentPromptQuery(
                        WorkspacePath: promptWs,
                        OutputFilePath: promptOut,
                        BlueprintFilePath: blueprintFile,
                        InlineBlueprintJson: inlineBlueprint,
                        Mode: context.NamedOptions.ContainsKey("mode") ? context.GetOptionValue("mode") : null,
                        PlainText: plainText,
                        EducatorRole: promptRole),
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
