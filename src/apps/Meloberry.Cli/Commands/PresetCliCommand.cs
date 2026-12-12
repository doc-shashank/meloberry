using System.Text;
using Meloberry.Application.Drafting;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Drafting.Presets;

namespace Meloberry.Cli.Commands;

public sealed class PresetCliCommand : CliCommand
{
    private const string UsageText = "preset <list|apply|export|import|save|rm> [args...] [--workspace dir] [-o file]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "save", "signal", "no-signal"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "comp", "name", "desc", "input", "out", "source", "signal-dir"
    };

    public PresetCliCommand()
        : base(new CommandDescriptor(
            Verb: "preset",
            Usage: UsageText,
            Description: "Lists, applies, exports, imports, saves, and deletes reusable workflow and component '.mbypreset' blueprints.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Subcommands: 'list', 'apply <id|file> [--workspace dir] [--comp id]', 'export -o <file> [--workspace dir [--comp id] | --input <file|->] [--name n] [--desc d] [--save]', 'import <file>', 'save <file|->', 'rm <id>'.",
            OptionsHelp:
            [
                "--workspace <dir>           Target workspace directory (defaults to CWD).",
                "--comp <compId>             Component ID when exporting or applying a component-scoped preset.",
                "--name / --desc <text>      Override preset name or description during 'preset export'.",
                "--input <file|->            In-memory MbyPresetFile or WorkflowPreset JSON input for 'preset export'.",
                "-o, --out <file>            Destination '.mbypreset' file path for 'preset export'.",
                "--save                      Also save exported workflow preset into the app-data preset library.",
                "--signal / --signal-dir <d> Emit atomic draft_updated signal after 'preset apply'.",
                "--no-signal                 Suppress automatic draft_updated signal emission.",
                "--source <label>            Optional producer source tag for draft_updated signals."
            ],
            Examples:
            [
                "mby preset list --json",
                "mby preset apply session-visual-clinical --workspace ./my_ws --signal --json",
                "mby preset export --workspace ./my_ws -o ./my_study.mbypreset --save --json",
                "mby preset export --workspace ./my_ws --comp a1 -o ./article_card.mbypreset --json",
                "mby preset import ./my_study.mbypreset --json",
                "mby preset rm custom-my-study --json"
            ]))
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
                    return await CliCommandHelpers.FinishAsync(
                        context,
                        listHandler.HandleAsync(context.CancellationToken),
                        FormatList);

                case "save":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset save <file|->", context.GlobalOptions.Json);

                    var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
                    if (errExit is not null) return errExit.Value;

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        saveHandler.HandleAsync(new SavePresetCommand(filePath, inlineJson), context.CancellationToken),
                        p => $"Saved preset '{p.Name}' ({p.Id})");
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
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset import <file.mbypreset>", context.GlobalOptions.Json);

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        importHandler.HandleAsync(new ImportPresetCommand(context.PositionalArgs[1]), context.CancellationToken),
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
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby preset apply <presetId|file.mbypreset> [--workspace dir] [--comp compId] [--signal]", context.GlobalOptions.Json);

                    var signalDir = context.GetOptionValue("signal-dir");
                    bool emitSignal = context.HasFlag("signal") || !string.IsNullOrWhiteSpace(signalDir);

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        applyHandler.HandleAsync(
                            new ApplyPresetCommand(
                                PresetIdOrFilePath: context.PositionalArgs[1],
                                WorkspacePath: context.GetOptionValue("workspace"),
                                TargetComponentId: context.GetOptionValue("comp"),
                                EmitSignal: emitSignal,
                                SignalDirectory: signalDir,
                                Source: context.GetOptionValue("source"),
                                SuppressSignal: context.HasFlag("no-signal")),
                            context.CancellationToken),
                        r => $"Applied {r.Scope} preset '{r.PresetName}' to {r.WorkspacePath}");
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown preset subcommand '{sub}'. Use 'list', 'apply', 'export', 'import', 'save', or 'rm'.",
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
    }
}
