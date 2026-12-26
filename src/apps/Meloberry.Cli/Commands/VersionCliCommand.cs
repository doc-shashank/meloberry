using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class VersionCliCommand : CliCommand
{
    public VersionCliCommand()
        : base(new CommandDescriptor(
            Verb: "version",
            Usage: "version",
            Description: "Displays the Meloberry CLI version, product name, runtime details, and capabilities (in --json).",
            HandlerType: typeof(Handler),
            Prerequisites: "Stateless; also accessible via '-v' or '--version'.",
            OptionsHelp:
            [
                "(No command-specific options; supports global --json, which includes data.capabilities.)"
            ],
            Examples:
            [
                "mby version",
                "mby -v --json"
            ]))
    {
    }

    public sealed class Handler(IHostMetadataProvider metadataProvider) : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 0)
            {
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unexpected positional argument '{context.PositionalArgs[0]}' for 'version'.",
                    context.GlobalOptions.Json,
                    hint: "Usage: mby version [--json]"));
            }

            var meta = metadataProvider.GetMetadata();
            var text = $"{meta.ProductName} ({meta.ExecutableName}) v{meta.Version} | {meta.Runtime}";
            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    meta.ProductName,
                    meta.ExecutableName,
                    meta.Version,
                    meta.Runtime
                }
                : meta;
            CliCommandHelpers.WriteOutput(context, payload, text);
            return Task.FromResult(ExitCodes.Success);
        }
    }
}
