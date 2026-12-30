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
            Summary: "Export workspace agent guide, Python builder SDK, and spec docs.",
            Description: "Exports AGENTS.md, mby_builder.py, and ./docs/*.md into the target workspace.\nReturns the written file paths, exported file list, and approximate token count.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
            AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "out" },
            Options:
            [
                new("--workspace <dir>", "Target workspace directory for exported files (defaults to current directory)."),
                new("-o, --out <file>", "Custom output file path for AGENTS.md."),
                new("--force", "Overwrite existing AGENTS.md, SDK, or documentation files.")
            ],
            Examples:
            [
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
