using Meloberry.Application.Layouts;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Layouts;

namespace Meloberry.Cli.Commands;

public sealed class LayoutCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "no-wait" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["get"] = new(
                "layout get [target]",
                "Lists non-default layout overrides (bare) or full bounds/values for a specific target (or all with --verbose).",
                Examples: ["mby layout get --json", "mby layout get mcq --json"]),
            ["set"] = new(
                "layout set <target> <property> <value>",
                "Updates a global, base, or per-spec layout property with bounds enforcement.",
                Examples: ["mby layout set article blockSpacingPx 24 --json"]),
            ["reset"] = new(
                "layout reset [target] [property...]",
                "Resets one or all layout profiles (or specific properties) back to defaults.",
                Examples: ["mby layout reset mcq optionColumns --json", "mby layout reset --json"]),
            ["edit"] = new(
                "layout edit [target] [--no-wait]",
                "Launches the local browser GUI Layout Editor.",
                OptionsHelp: ["--no-wait  Exit immediately after printing the local GUI editor URL."],
                Examples: ["mby layout edit fill-blank --no-wait --json"])
        };

    public LayoutCliCommand()
        : base(new CommandDescriptor(
            Verb: "layout",
            Usage: "layout <get [target] | set <target> <prop> <val> | reset [target] [prop...] | edit [target] [--no-wait]>",
            Description: "Reads layout bounds, updates or resets 'global', base ('article', 'mcq', 'flashcard'), or per-spec (19 content specs) profile properties, or launches the local GUI layout editor.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            Prerequisites: "Layout profiles persist in <app-data>/app_settings.db. Deck-global settings ('themeMode', 'slideTransitionMs') live on the 'global' target. Tier-1 base profiles ('article', 'mcq', 'flashcard') provide defaults inherited by Tier-2 per-spec profiles ('text'..'case').",
            OptionsHelp:
            [
                "--no-wait   Exit immediately after printing the local GUI editor URL (used with 'layout edit')."
            ],
            Examples:
            [
                "mby layout get mcq --json",
                "mby layout set article blockSpacingPx 24 --json",
                "mby layout reset mcq optionColumns --json",
                "mby layout edit fill-blank --no-wait --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        GetLayoutBoundsHandler boundsHandler,
        SetLayoutPropertyHandler setHandler,
        ResetLayoutProfileHandler resetHandler,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout <get|set|reset|edit> ...", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (!string.Equals(sub, "edit", StringComparison.Ordinal) && context.HasFlag("no-wait"))
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.UnsupportedOption",
                    $"Option '--no-wait' is not supported by 'layout {sub}'. Use '--no-wait' only with 'layout edit'.",
                    context.GlobalOptions.Json);

            if (sub == "get")
            {
                if (context.PositionalArgs.Count > 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout get [<target>]", context.GlobalOptions.Json);

                var targetType = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : null;
                var boundsRes = await boundsHandler.HandleAsync(new GetLayoutBoundsQuery(targetType), context.CancellationToken);
                if (!boundsRes.IsSuccess)
                    return boundsRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var allProps = boundsRes.Value.Properties;
                if (targetType is null && !context.GlobalOptions.Verbose)
                {
                    var overrides = allProps
                        .Where(p => !string.Equals(p.CurrentValue, p.DefaultValue, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    var summaryText = overrides.Count == 0
                        ? $"All {LayoutBoundsCatalog.AllValidTargets.Count} layout targets are at default values. Pass '<target>' (e.g. 'mby layout get mcq') or '--verbose' to list all defaults."
                        : string.Join(
                            Environment.NewLine,
                            overrides.Select(p =>
                                $"{p.TargetType,-9} | {p.Property,-20} | current={p.CurrentValue,-10} | bounds=[{p.AllowedBounds}] (default={p.DefaultValue})"));
                    object compactPayload = context.GlobalOptions.Quiet
                        ? new
                        {
                            mode = "overrides",
                            overrideCount = overrides.Count,
                            totalTargets = LayoutBoundsCatalog.AllValidTargets.Count
                        }
                        : new
                        {
                            mode = "overrides",
                            overrideCount = overrides.Count,
                            totalTargets = LayoutBoundsCatalog.AllValidTargets.Count,
                            hint = "Pass '<target>' (e.g. 'mby layout get mcq --json') or '--verbose' for all defaults.",
                            properties = overrides
                        };
                    CliCommandHelpers.WriteOutput(context, compactPayload, summaryText);
                    return ExitCodes.Success;
                }

                CliCommandHelpers.WriteOutput(
                    context,
                    boundsRes.Value,
                    string.Join(
                        Environment.NewLine,
                        allProps.Select(p =>
                            $"{p.TargetType,-9} | {p.Property,-20} | current={p.CurrentValue,-10} | bounds=[{p.AllowedBounds}] (default={p.DefaultValue})")));
                return ExitCodes.Success;
            }

            if (sub == "set")
            {
                if (context.PositionalArgs.Count != 4)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout set <target> <property> <value>", context.GlobalOptions.Json);

                return await CliCommandHelpers.FinishAsync(
                    context,
                    setHandler.HandleAsync(new SetLayoutPropertyCommand(context.PositionalArgs[1], context.PositionalArgs[2], context.PositionalArgs[3]), context.CancellationToken),
                    v => $"Updated {v.TargetIdOrType}.{v.Property} = {v.NormalizedValue}");
            }

            if (sub == "reset")
            {
                if (context.PositionalArgs.Count == 1)
                {
                    var targets = LayoutBoundsCatalog.AllValidTargets;
                    var resetTargets = new List<string>(targets.Count);
                    foreach (var target in targets)
                    {
                        var res = await resetHandler.HandleAsync(new ResetLayoutProfileCommand(target), context.CancellationToken);
                        if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                        resetTargets.Add(res.Value.TargetType);
                    }
                    CliCommandHelpers.WriteOutput(
                        context,
                        new { reset = true, targets = resetTargets, keys = (IReadOnlyList<string>?)null },
                        $"Reset all layout profiles ({string.Join(", ", resetTargets)}) to defaults.");
                    return ExitCodes.Success;
                }

                var resetTarget = context.PositionalArgs[1];
                IReadOnlyList<string>? resetKeys = context.PositionalArgs.Count > 2
                    ? context.PositionalArgs.Skip(2).ToList()
                    : null;
                var singleRes = await resetHandler.HandleAsync(new ResetLayoutProfileCommand(resetTarget, resetKeys), context.CancellationToken);
                if (!singleRes.IsSuccess) return singleRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var summary = resetKeys is { Count: > 0 }
                    ? $"Reset {singleRes.Value.TargetType} properties ({string.Join(", ", resetKeys)}) to defaults."
                    : $"Reset {singleRes.Value.TargetType} layout profile to defaults.";
                CliCommandHelpers.WriteOutput(
                    context,
                    new { reset = true, targets = new[] { singleRes.Value.TargetType }, keys = resetKeys },
                    summary);
                return ExitCodes.Success;
            }

            if (sub == "edit")
            {
                if (context.PositionalArgs.Count > 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: layout edit [target] [--no-wait]", context.GlobalOptions.Json);

                var targetType = context.PositionalArgs.Count == 2 ? context.PositionalArgs[1] : "text";
                return await previewHost.ServeLayoutEditorAsync(targetType, context.Console, context.HasFlag("no-wait"), context.GlobalOptions.Json, silent: context.GlobalOptions.Quiet, context.CancellationToken);
            }

            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown layout subcommand '{sub}'. Use 'get', 'set', 'reset', or 'edit'.", context.GlobalOptions.Json);
        }
    }
}
