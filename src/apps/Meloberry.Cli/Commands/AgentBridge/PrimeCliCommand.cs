using Meloberry.Application.AgentBridge;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class PrimeCliCommand : CliCommand
{
    private const string UsageText = "prime [--workspace dir] [-o file] [--force]";

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: UsageText,
            Description: "Exports full specification docs, mby_builder.py, and AGENTS.md to the active workspace.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
            AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "out" },
            OptionsHelp:
            [
                "--workspace <dir>  Optional workspace path recorded in AGENTS.md.",
                "-o, --out <file>   Optional output file path for generated AGENTS.md.",
                "--force            Overwrite existing AGENTS.md or documentation files."
            ],
            Prerequisites: "Stateless; exports AGENTS.md, mby_builder.py, and ./docs/*.md into the target workspace.",
            Examples:
            [
                "mby prime",
                "mby prime --workspace ./my_ws --json",
                "mby prime --workspace ./my_ws --force --json"
            ],
            MinArgs: 0,
            MaxArgs: 0))
    {
    }

    public sealed class Handler(
        ExportWorkspaceDocsHandler exportDocsHandler,
        GetToolchainStatusHandler toolchainStatusHandler,
        IEnumerable<CliCommand> registeredCommands) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: mby {UsageText}", context.GlobalOptions.Json);

            var commandVerbs = registeredCommands.Select(c => c.Descriptor.Verb).ToArray();

            var toolchainRes = await toolchainStatusHandler.HandleAsync(context.CancellationToken);
            bool pdfRuntimeReady = toolchainRes.IsSuccess && toolchainRes.Value.PdfRuntimeReady;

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
    }
}
