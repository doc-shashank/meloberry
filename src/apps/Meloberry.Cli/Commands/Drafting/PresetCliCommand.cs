using System.Text;
using Meloberry.Application.Drafting;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Drafting.Presets;

namespace Meloberry.Cli.Commands;

public sealed class PresetCliCommand : CliCommand
{
    private const string UsageText = "preset <list|show|apply|export|import|rm> [args...] [--workspace dir] [-o file]";
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "save"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "comp", "name", "desc", "input", "out", "file"
    };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new("preset list", "Lists built-in and custom workflow presets (compact metadata unless --verbose).", null, ["mby preset list --json"], EmptySet, EmptySet),
            ["show"] = new("preset show <presetId>", "Prints the full component/spec blueprint for a single preset.", null, ["mby preset show session-standard-study --json"], EmptySet, EmptySet),
            ["apply"] = new(
                "preset apply (<presetId> | --file <file.mbypreset>) [--workspace dir] [--comp compId]",
                "Applies a library preset or .mbypreset file to a workspace draft or component.",
                ["--workspace <dir>       Target workspace directory.", "--comp <compId>         Apply a component-scoped preset to a specific component.", "--file <file.mbypreset> Apply a .mbypreset file directly."],
                ["mby preset apply session-standard-study --workspace ./my_ws --json"],
                EmptySet,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "comp", "file" }),
            ["export"] = new(
                "preset export -o <file.mbypreset> [--workspace dir [--comp id] | --input <file|->] [--name n] [--desc d] [--save]",
                "Exports a workspace/component draft or JSON input to a portable .mbypreset file.",
                ["-o, --out <file>    Destination .mbypreset path (required).", "--workspace <dir>   Source workspace directory.", "--comp <compId>     Export a single component preset.", "--input <file|->    In-memory preset JSON file or stdin.", "--name / --desc     Override preset name or description.", "--save              Also save into the app-data preset library."],
                ["mby preset export --workspace ./my_ws -o ./my_study.mbypreset --save --json"],
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "save" },
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "out", "workspace", "comp", "input", "name", "desc" }),
            ["import"] = new(
                "preset import <file|->",
                "Imports a .mbypreset file or WorkflowPreset JSON (file or '-' stdin) into the app-data preset library.",
                null,
                ["mby preset import ./my_study.mbypreset --json", "mby preset import - --json"],
                EmptySet,
                EmptySet),
            ["rm"] = new("preset rm <presetId>", "Deletes a custom preset from the app-data library.", null, ["mby preset rm custom-my-study --json"], EmptySet, EmptySet)
        };

    public PresetCliCommand()
        : base(new CommandDescriptor(
            Verb: "preset",
            Usage: UsageText,
            Description: "Lists, inspects, applies, exports, imports, and deletes reusable workflow and component '.mbypreset' blueprints.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Subcommands: 'list', 'show <id>', 'apply (<id> | --file <file.mbypreset>) [--workspace dir] [--comp id]', 'export -o <file> [--workspace dir [--comp id] | --input <file|->] [--name n] [--desc d] [--save]', 'import <file|->', 'rm <id>'.",
            Examples:
            [
                "mby preset list --json",
                "mby preset apply session-visual-clinical --workspace ./my_ws --json",
                "mby preset apply --file ./my_study.mbypreset --workspace ./my_ws --json",
                "mby preset export --workspace ./my_ws -o ./my_study.mbypreset --save --json",
                "mby preset import ./my_study.mbypreset --json",
                "mby preset import - --json",
                "mby preset rm custom-my-study --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ListPresetsHandler listHandler,
        SavePresetHandler saveHandler,
        DeletePresetHandler deleteHandler,
        ImportPresetHandler importHandler,
        ExportPresetHandler exportHandler,
        ApplyPresetHandler applyHandler) : ICommandHandler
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

                case "rm":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset rm <presetId>", context.GlobalOptions.Json);

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        deleteHandler.HandleAsync(new DeletePresetCommand(context.PositionalArgs[1]), context.CancellationToken),
                        r => $"Deleted preset '{r.PresetId}'.");
                }

                case "import":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset import <file|->", context.GlobalOptions.Json);

                    var rawArg = context.PositionalArgs[1].Trim();
                    if (string.Equals(rawArg, "-", StringComparison.Ordinal))
                    {
                        var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, rawArg);
                        if (errExit is not null) return errExit.Value;

                        return await CliCommandHelpers.FinishAsync(
                            context,
                            saveHandler.HandleAsync(new SavePresetCommand(filePath, inlineJson), context.CancellationToken),
                            p => $"Imported preset '{p.Name}' ({p.Id})");
                    }

                    bool isPresetEnvelope = rawArg.EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase);
                    if (!isPresetEnvelope && File.Exists(Path.GetFullPath(rawArg)))
                    {
                        try
                        {
                            var text = await File.ReadAllTextAsync(Path.GetFullPath(rawArg), context.CancellationToken);
                            using var doc = System.Text.Json.JsonDocument.Parse(text.TrimStart('\uFEFF'));
                            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                                (doc.RootElement.TryGetProperty("workflowPreset", out _) ||
                                 doc.RootElement.TryGetProperty("formatVersion", out _)))
                            {
                                isPresetEnvelope = true;
                            }
                        }
                        catch { }
                    }

                    if (isPresetEnvelope)
                    {
                        return await CliCommandHelpers.FinishAsync(
                            context,
                            importHandler.HandleAsync(new ImportPresetCommand(rawArg), context.CancellationToken),
                            p => $"Imported preset '{p.Name}' ({p.Id})");
                    }

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        saveHandler.HandleAsync(new SavePresetCommand(rawArg, null), context.CancellationToken),
                        p => $"Imported preset '{p.Name}' ({p.Id})");
                }

                case "export":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset export -o <file.mbypreset> [--workspace dir [--comp id] | --input <file|->] [--save]", context.GlobalOptions.Json);

                    var outPath = context.GetOptionValue("out");
                    if (string.IsNullOrWhiteSpace(outPath))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset export -o <file.mbypreset> [--workspace dir [--comp id] | --input <file|->] [--save]", context.GlobalOptions.Json);

                    string? inputFilePath = null;
                    string? inlineJson = null;
                    var rawInput = context.GetOptionValue("input");
                    if (!string.IsNullOrWhiteSpace(rawInput))
                    {
                        var (fp, ij, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, rawInput);
                        if (errExit is not null) return errExit.Value;
                        inputFilePath = fp;
                        inlineJson = ij;
                    }

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        exportHandler.HandleAsync(
                            new ExportPresetCommand(
                                OutputFilePath: outPath,
                                WorkspacePath: context.GetOptionValue("workspace"),
                                ComponentId: context.GetOptionValue("comp"),
                                InputFilePath: inputFilePath,
                                InlineJson: inlineJson,
                                Name: context.GetOptionValue("name"),
                                Description: context.GetOptionValue("desc"),
                                SaveToLibrary: context.HasFlag("save")),
                            context.CancellationToken),
                        r => $"Exported {r.Scope} preset '{r.Name}' -> {r.SavedPath}");
                }

                case "apply":
                {
                    var filePath = context.GetOptionValue("file");
                    bool hasFile = !string.IsNullOrWhiteSpace(filePath);
                    string? presetId = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null;
                    if ((hasFile && context.PositionalArgs.Count != 1) || (!hasFile && context.PositionalArgs.Count != 2))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset apply (<presetId> | --file <file.mbypreset>) [--workspace dir] [--comp compId]", context.GlobalOptions.Json);

                    var applyRes = await applyHandler.HandleAsync(
                        new ApplyPresetCommand(
                            PresetId: presetId,
                            FilePath: filePath,
                            WorkspacePath: context.GetOptionValue("workspace"),
                            TargetComponentId: context.GetOptionValue("comp")),
                        context.CancellationToken);
                    if (!applyRes.IsSuccess)
                        return applyRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var r = applyRes.Value;
                    object payload = context.GlobalOptions.Verbose
                        ? r
                        : new
                        {
                            workspacePath = r.WorkspacePath,
                            presetName = r.PresetName,
                            scope = r.Scope,
                            componentCount = r.Draft.Components?.Count ?? 0,
                            specCount = r.Draft.Components?.Sum(c => c.OrderedItems?.Count ?? 0) ?? 0
                        };
                    CliCommandHelpers.WriteOutput(context, payload, $"Applied {r.Scope} preset '{r.PresetName}' to {r.WorkspacePath}");
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown preset subcommand '{sub}'. Use 'list', 'show', 'apply', 'export', 'import', or 'rm'.",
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
