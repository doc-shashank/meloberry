using System.Text;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Cli.Commands;

public sealed class PresetCliCommand : CliCommand
{
    private const string UsageText = "preset <list|show> [presetId]";
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new(
                Usage: "preset list",
                Description: "Lists built-in and custom workflow presets (compact metadata unless --verbose).",
                Examples: ["mby preset list --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["show"] = new(
                Usage: "preset show <presetId>",
                Description: "Prints the full component/spec blueprint for a single preset.",
                Examples: ["mby preset show session-standard-study --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet)
        };

    public PresetCliCommand()
        : base(new CommandDescriptor(
            Verb: "preset",
            Usage: UsageText,
            Description: "Inspects built-in and custom starter workflow presets (pass --preset <id> to 'mby session create').",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: EmptySet,
            AllowedValueOptions: EmptySet,
            Prerequisites: "Read-only preset inspection for CLI/agents. Manage custom presets in Meloberry Studio.",
            Examples:
            [
                "mby preset list --json",
                "mby preset show session-standard-study --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(ListPresetsHandler listHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            switch (sub)
            {
                case "list":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset list", context.GlobalOptions.Json);

                    var listRes = await listHandler.HandleAsync(context.CancellationToken);
                    if (!listRes.IsSuccess)
                        return listRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    object payload = context.GlobalOptions.Verbose
                        ? listRes.Value
                        : context.GlobalOptions.Quiet
                            ? new
                            {
                                count = listRes.Value.Presets.Count,
                                presetIds = listRes.Value.Presets.Select(p => p.Id).ToList()
                            }
                            : new
                            {
                                presets = listRes.Value.Presets.Select(p =>
                                {
                                    var comps = p.Components ?? [];
                                    var topics = comps
                                        .SelectMany(c => c.OrderedItems ?? [])
                                        .Select(i => i.Topic)
                                        .Distinct(StringComparer.OrdinalIgnoreCase)
                                        .ToList();
                                    return new
                                    {
                                        p.Id,
                                        p.Name,
                                        p.Description,
                                        p.IsBuiltIn,
                                        componentCount = comps.Count,
                                        specCount = comps.Sum(c => c.OrderedItems?.Count ?? 0),
                                        topics
                                    };
                                }).ToList()
                            };
                    CliCommandHelpers.WriteOutput(context, payload, FormatList(listRes.Value));
                    return ExitCodes.Success;
                }

                case "show":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset show <presetId>", context.GlobalOptions.Json);

                    var listRes = await listHandler.HandleAsync(context.CancellationToken);
                    if (!listRes.IsSuccess)
                        return listRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var targetId = context.PositionalArgs[1].Trim();
                    var preset = listRes.Value.Presets.FirstOrDefault(p => string.Equals(p.Id, targetId, StringComparison.OrdinalIgnoreCase));
                    if (preset is null)
                        return CliResultExtensions.WriteNotFoundError(context.Console, "Preset.NotFound", $"Preset '{targetId}' was not found.", context.GlobalOptions.Json);

                    CliCommandHelpers.WriteOutput(context, preset, FormatShow(preset));
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown preset subcommand '{sub}'. Use 'list' or 'show'.",
                        context.GlobalOptions.Json);
            }
        }

        private static string FormatList(ListPresetsResponse res)
        {
            var sb = new StringBuilder();
            foreach (var p in res.Presets)
                sb.AppendLine($"{p.Id} | {(p.IsBuiltIn ? "built-in" : "custom")} | {p.Name}");
            return sb.ToString().TrimEnd();
        }

        private static string FormatShow(WorkflowPreset p)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{p.Name} ({p.Id}) [{(p.IsBuiltIn ? "built-in" : "custom")}]");
            if (!string.IsNullOrWhiteSpace(p.Description))
                sb.AppendLine($"  {p.Description}");
            foreach (var comp in p.Components ?? [])
                sb.AppendLine($"  - {comp.Id} [{comp.Kind}] \"{comp.Title}\" ({comp.OrderedItems?.Count ?? 0} spec(s))");
            return sb.ToString().TrimEnd();
        }
    }
}
