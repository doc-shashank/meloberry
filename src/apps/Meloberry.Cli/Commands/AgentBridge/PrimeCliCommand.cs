using Meloberry.Application.AgentBridge;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class PrimeCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "plain-text"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "format", "workspace", "out", "mode", "blueprint", "role"
    };

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: "prime [--workspace dir] [--format docs|prompt] [--mode direct|liveAgent] [--blueprint file|-] [--role text] [--plain-text] [-o file]",
            Description: "Exports full specification docs + mby_builder.py + AGENTS.md to the active workspace (or prints a compact prompt).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Exports docs/SDK + AGENTS.md in 'docs' mode; 'prompt' reads from --blueprint <file|-> or --workspace draft.",
            OptionsHelp:
            [
                "--format <mode>           Output format: 'docs' (default) or 'prompt'.",
                "--mode <workflowMode>     Prompt mode override for --format prompt: 'direct' or 'liveAgent'.",
                "--blueprint <file|->      Draft blueprint JSON file or '-' (stdin) for --format prompt.",
                "--workspace <dir>         Optional workspace path recorded in AGENTS.md or loaded for --format prompt.",
                "--role <persona>          Optional educator persona for --format prompt (defaults to subject-neutral educator).",
                "--plain-text              Output plain text (stripped Markdown) in text mode, -o output, and compact JSON for --format prompt.",
                "-o, --out <file>          Optional output file path for generated AGENTS.md or prompt."
            ],
            Examples:
            [
                "mby prime",
                "mby prime --json",
                "mby prime --workspace ./my_ws --json",
                "mby prime --format prompt --workspace ./my_ws --mode liveAgent --json",
                "mby prime --format prompt --blueprint - --plain-text"
            ]))
    {
    }

    public sealed class Handler(
        ExportWorkspaceDocsHandler exportDocsHandler,
        BuildAgentPromptHandler buildPromptHandler,
        IEnumerable<CliCommand> registeredCommands) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unexpected positional argument '{context.PositionalArgs[0]}' for 'prime'.", context.GlobalOptions.Json, hint: "Use '--format docs|prompt'");

            var commandVerbs = registeredCommands.Select(c => c.Descriptor.Verb).ToArray();
            var format = (context.GetOptionValue("format") ?? "docs").Trim().ToLowerInvariant();
            bool plainText = context.HasFlag("plain-text");

            if (format is "" or "docs")
            {
                var res = await exportDocsHandler.HandleAsync(
                    new ExportWorkspaceDocsCommand(
                        WorkspacePath: context.GetOptionValue("workspace"),
                        OutputFilePath: context.GetOptionValue("out")),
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

            if (format is "prompt")
            {
                var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
                if (errExit is not null) return errExit.Value;

                var res = await buildPromptHandler.HandleAsync(
                    new BuildAgentPromptQuery(
                        WorkspacePath: context.GetOptionValue("workspace"),
                        OutputFilePath: context.GetOptionValue("out"),
                        BlueprintFilePath: blueprintFile,
                        InlineBlueprintJson: inlineBlueprint,
                        Mode: context.GetOptionValue("mode"),
                        PlainText: plainText,
                        EducatorRole: context.GetOptionValue("role")),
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
                "Prime.InvalidFormat",
                $"Invalid --format '{context.GetOptionValue("format")}'. Use 'docs' or 'prompt'.",
                context.GlobalOptions.Json,
                hint: "Use '--format docs|prompt'");
        }
    }
}
