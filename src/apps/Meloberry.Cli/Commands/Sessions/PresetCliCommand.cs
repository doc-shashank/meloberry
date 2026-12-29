using System.Text;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Cli.Commands;

public sealed class PresetCliCommand : CliCommand
{
    private const string UsageText = "preset <list|show|apply|save|export|import|rm> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ClearableDesc = new(StringComparer.OrdinalIgnoreCase) { "desc" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new(
                Usage: "preset list",
                Description: "Lists built-in and custom workflow presets (compact metadata unless --verbose).",
                Examples: ["mby preset list --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                MaxArgs: 0),
            ["show"] = new(
                Usage: "preset show <presetId>",
                Description: "Prints the full component/spec blueprint for a single preset.",
                Examples: ["mby preset show session-standard-study --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                MinArgs: 1,
                MaxArgs: 1),
            ["apply"] = new(
                Usage: "preset apply (<presetId> | --file <file.mbypreset>) [sessionId] [--comp <componentId>] [--force]",
                Description: "DESTRUCTIVE when authored content exists: replaces all components, blocks, questions, and link cards in scope with empty PendingSpecs placeholders. Overwriting authored content is blocked (exit 4) unless --force is passed and may lead to unintended outcomes.",
                OptionsHelp:
                [
                    "--file <path>      Apply a workflow or component '.mbypreset' file instead of a library preset ID.",
                    "--comp <id>        Target component ID when applying a component-scoped '.mbypreset' file.",
                    "--force            Required to overwrite existing authored content; destructive and may lead to unintended outcomes."
                ],
                Examples:
                [
                    "mby preset apply session-standard-study Session_2026... --json",
                    "mby preset apply --file ./custom.mbypreset Session_2026... --comp art_1 --force --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "file", "comp" },
                MinArgs: 0,
                MaxArgs: 2),
            ["save"] = new(
                Usage: "preset save (<file.mbypreset|-> | --from-session <sessionId>) [--name <name>] [--desc <desc>]",
                Description: "Validates and saves a custom workflow preset into the preset library from JSON/file/stdin or directly from an existing session blueprint.",
                OptionsHelp:
                [
                    "--from-session <id>  Extract a validated structural blueprint from an existing managed session (strips authored content).",
                    "--name <text>        Override preset display name (max 120 chars).",
                    "--desc <text>        Override preset description (pass empty string to clear)."
                ],
                Examples:
                [
                    "mby preset save ./blueprint.mbypreset --json",
                    "mby preset save - --json",
                    "mby preset save --from-session Session_2026... --name \"Cardiology Blueprint\" --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "from-session", "name", "desc" },
                AllowEmptyValueOptions: ClearableDesc,
                MinArgs: 0,
                MaxArgs: 1),
            ["export"] = new(
                Usage: "preset export [sessionId] -o, --out <file.mbypreset> [--comp <componentId>] [--name <name>] [--desc <desc>] [--save]",
                Description: "Validates and exports a session (or single component with --comp) as a reusable '.mbypreset' formatVersion 0 blueprint.",
                OptionsHelp:
                [
                    "-o, --out <path>  Output '.mbypreset' file path (required).",
                    "--comp <id>       Export a single component preset instead of a full workflow preset.",
                    "--name <text>     Override exported preset name.",
                    "--desc <text>     Override exported preset description.",
                    "--save            Also save exported workflow preset into the local preset library."
                ],
                Examples:
                [
                    "mby preset export Session_2026... -o ./blueprint.mbypreset --json",
                    "mby preset export Session_2026... --comp art_1 -o ./article.mbypreset --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "save" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out", "comp", "name", "desc" },
                AllowEmptyValueOptions: ClearableDesc,
                MinArgs: 0,
                MaxArgs: 1),
            ["import"] = new(
                Usage: "preset import <file.mbypreset>",
                Description: "Validates and imports a workflow '.mbypreset' file into the local preset library.",
                Examples: ["mby preset import ./blueprint.mbypreset --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                MinArgs: 1,
                MaxArgs: 1),
            ["rm"] = new(
                Usage: "preset rm <presetId>",
                Description: "Deletes a custom preset from the local preset library (built-in presets are protected).",
                Examples: ["mby preset rm custom-cardio-blueprint --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                MinArgs: 1,
                MaxArgs: 1)
        };

    public PresetCliCommand()
        : base(new CommandDescriptor(
            Verb: "preset",
            Usage: UsageText,
            Description: "Manages validated workflow and component presets (.mbypreset). WARNING: 'preset apply' replaces existing items in scope with empty PendingSpecs placeholders; overwriting authored content requires '--force' and may lead to unintended outcomes.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearableDesc,
            Prerequisites: "Inspect schema via 'mby spec preset --json'. Custom presets are stored in the managed AppData preset library; built-in presets cannot be modified or deleted.",
            OptionsHelp:
            [
                "--file <path>        '.mbypreset' file path for 'preset apply'.",
                "--comp <id>          Target component ID for component-scoped 'apply' or 'export'.",
                "--force              Allow destructive overwrite of authored content during 'preset apply' (may lead to unintended outcomes).",
                "--from-session <id>  Source managed session ID for 'preset save'.",
                "-o, --out <path>     Output '.mbypreset' path for 'preset export'.",
                "--name <text>        Preset display name override for 'save' or 'export'.",
                "--desc <text>        Preset description override for 'save' or 'export'.",
                "--save               Also save workflow preset to library during 'preset export'."
            ],
            Examples:
            [
                "mby preset list --json",
                "mby preset show session-standard-study --json",
                "mby preset save --from-session Session_2026... --name \"My Blueprint\" --json",
                "mby preset apply session-standard-study Session_2026... --json",
                "mby preset export Session_2026... -o ./blueprint.mbypreset --json",
                "mby preset import ./blueprint.mbypreset --json",
                "mby preset rm custom-my-blueprint --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ListPresetsHandler listPresetsHandler,
        SavePresetHandler savePresetHandler,
        ApplyPresetHandler applyPresetHandler,
        ExportPresetHandler exportPresetHandler,
        ImportPresetHandler importPresetHandler,
        DeletePresetHandler deletePresetHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            return sub switch
            {
                "list" => await HandleListAsync(context),
                "show" => await HandleShowAsync(context),
                "apply" => await HandleApplyAsync(context),
                "save" => await HandleSaveAsync(context),
                "export" => await HandleExportAsync(context),
                "import" => await HandleImportAsync(context),
                "rm" => await HandleRemoveAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown preset subcommand '{sub}'. Use 'list', 'show', 'apply', 'save', 'export', 'import', or 'rm'.",
                    context.GlobalOptions.Json)
            };
        }

        private async Task<int> HandleListAsync(CliInvocationContext context)
        {
            var listRes = await listPresetsHandler.HandleAsync(context.CancellationToken);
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

            CliCommandHelpers.WriteOutput(context, payload, FormatPresetList(listRes.Value));
            return ExitCodes.Success;
        }

        private async Task<int> HandleShowAsync(CliInvocationContext context)
        {
            var listRes = await listPresetsHandler.HandleAsync(context.CancellationToken);
            if (!listRes.IsSuccess)
                return listRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var targetId = context.PositionalArgs[1].Trim();
            var preset = listRes.Value.Presets.FirstOrDefault(p => string.Equals(p.Id, targetId, StringComparison.OrdinalIgnoreCase));
            if (preset is null)
                return CliResultExtensions.WriteNotFoundError(context.Console, "Preset.NotFound", $"Preset '{targetId}' was not found.", context.GlobalOptions.Json);

            CliCommandHelpers.WriteOutput(context, preset, FormatPresetShow(preset));
            return ExitCodes.Success;
        }

        private async Task<int> HandleApplyAsync(CliInvocationContext context)
        {
            var filePath = context.GetTrimmedOptionValue("file");
            string? presetId = null;
            string? sessionId = null;

            if (!string.IsNullOrWhiteSpace(filePath))
            {
                if (context.PositionalArgs.Count > 2)
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Preset.InvalidInput",
                        "Usage: mby preset apply --file <file.mbypreset> [sessionId] [--comp <componentId>] [--force]",
                        context.GlobalOptions.Json);
                }

                if (context.PositionalArgs.Count == 2)
                    sessionId = context.PositionalArgs[1].Trim();
            }
            else
            {
                if (context.PositionalArgs.Count < 2)
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Preset.InvalidInput",
                        "Specify either a <presetId> or '--file <file.mbypreset>'.",
                        context.GlobalOptions.Json);
                }

                presetId = context.PositionalArgs[1].Trim();
                if (context.PositionalArgs.Count == 3)
                    sessionId = context.PositionalArgs[2].Trim();
            }

            var res = await applyPresetHandler.HandleAsync(
                new ApplyPresetCommand(
                    PresetId: presetId,
                    FilePath: filePath,
                    SessionId: sessionId,
                    TargetComponentId: context.GetTrimmedOptionValue("comp"),
                    Force: context.HasFlag("force")),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    v.SessionId,
                    v.PresetName,
                    scope = v.Scope.ToString(),
                    componentCount = v.Session.Components?.Count ?? 0,
                    pendingSpecCount = v.Session.PendingSpecCount
                }
                : v;

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Applied {v.Scope} preset '{v.PresetName}' to {v.SessionId} ({v.Session.PendingSpecCount} pending spec(s)).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleSaveAsync(CliInvocationContext context)
        {
            var fromSession = context.GetTrimmedOptionValue("from-session");
            bool hasFileArg = context.PositionalArgs.Count == 2;

            if (!string.IsNullOrWhiteSpace(fromSession) && hasFileArg)
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Preset.InvalidInput",
                    "Specify either <file.mbypreset|-> or '--from-session <sessionId>', not both.",
                    context.GlobalOptions.Json);
            }

            string? filePath = null;
            string? inlineJson = null;
            if (hasFileArg)
            {
                var (fp, inline, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
                if (errExit is not null) return errExit.Value;
                filePath = fp;
                inlineJson = inline;
            }
            else if (string.IsNullOrWhiteSpace(fromSession))
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Preset.InvalidInput",
                    "Usage: mby preset save (<file.mbypreset|-> | --from-session <sessionId>) [--name <name>] [--desc <desc>]",
                    context.GlobalOptions.Json);
            }

            var hasDesc = context.NamedOptions.ContainsKey("desc");
            var res = await savePresetHandler.HandleAsync(
                new SavePresetCommand(
                    InputFilePath: filePath,
                    InlineJson: inlineJson,
                    FromSessionId: fromSession,
                    Name: context.GetTrimmedOptionValue("name"),
                    Description: hasDesc ? context.GetOptionValue("desc") : null),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var p = res.Value;
            CliCommandHelpers.WriteOutput(context, p, $"Saved preset '{p.Name}' ({p.Id}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleExportAsync(CliInvocationContext context)
        {
            var outPath = context.GetTrimmedOptionValue("out");
            if (string.IsNullOrWhiteSpace(outPath))
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Option '-o, --out <file.mbypreset>' is required for 'preset export'.",
                    context.GlobalOptions.Json);
            }

            var sessionId = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1].Trim() : null;
            var hasDesc = context.NamedOptions.ContainsKey("desc");

            var res = await exportPresetHandler.HandleAsync(
                new ExportPresetCommand(
                    OutputFilePath: outPath,
                    SessionId: sessionId,
                    ComponentId: context.GetTrimmedOptionValue("comp"),
                    Name: context.GetTrimmedOptionValue("name"),
                    Description: hasDesc ? context.GetOptionValue("desc") : null,
                    SaveToLibrary: context.HasFlag("save")),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(context, v, $"Exported {v.Scope} preset '{v.Name}' to '{v.SavedPath}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleImportAsync(CliInvocationContext context)
        {
            var res = await importPresetHandler.HandleAsync(
                new ImportPresetCommand(context.PositionalArgs[1].Trim()),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var p = res.Value;
            CliCommandHelpers.WriteOutput(context, p, $"Imported preset '{p.Name}' ({p.Id}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleRemoveAsync(CliInvocationContext context)
        {
            var presetId = context.PositionalArgs[1].Trim();
            var res = await deletePresetHandler.HandleAsync(new DeletePresetCommand(presetId), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var payload = new { deleted = true, presetId };
            CliCommandHelpers.WriteOutput(context, payload, $"Removed preset '{presetId}'.");
            return ExitCodes.Success;
        }

        private static string FormatPresetList(ListPresetsResponse res)
        {
            var sb = new StringBuilder();
            foreach (var p in res.Presets)
                sb.AppendLine($"{p.Id} | {(p.IsBuiltIn ? "built-in" : "custom")} | {p.Name}");
            return sb.ToString().TrimEnd();
        }

        private static string FormatPresetShow(WorkflowPreset p)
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
