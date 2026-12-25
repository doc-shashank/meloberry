using System.Globalization;
using System.Text;
using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.GuiEditor;

namespace Meloberry.Cli.Commands;

public sealed class ReviewCliCommand : CliCommand
{
    private const string UsageText =
        "review <status [--workspace id] [--kind type] [--limit 30] [--leeches-only] | insights [--workspace id|path] [--top 15] [--leeches-only] | build [--limit 30] [--workspace id] [--kind type] [--prune-orphans] [-o webDir] [--all-themes] [--preview] [--no-wait] | cram [--limit 30] [--workspace id] [--leeches-only] [--prune-orphans] [-o webDir] [--all-themes] [--theme name] [--preview] [--no-wait] | export <desktop|android> [out.mbypkg] [--limit 30] [--workspace id] [--kind type] [--prune-orphans] [--include-layout]>";

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "preview", "no-wait", "all-themes", "include-layout", "prune-orphans", "leeches-only"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "limit", "top", "workspace", "kind", "out", "theme"
    };

    public ReviewCliCommand()
        : base(new CommandDescriptor(
            Verb: "review",
            Usage: UsageText,
            Description: "Inspects due spaced-repetition cards, generates hydrated weak/leech remediation dossiers, and compiles review or non-destructive cram decks.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Populated automatically when study telemetry is ingested via 'mby analyze --ingest' or live '/api/analysis' sessions (stored in <app-data>/review_schedule.db).",
            OptionsHelp:
            [
                "--limit <n>        Maximum items to include on status/build/cram/export (default 30, range 1..500).",
                "--top <n>          Maximum weak/leech items to hydrate on 'review insights' (default 15, range 1..200).",
                "--workspace <id>   Restrict queue/deck/insights to a specific workspace ID (or workspace path for insights).",
                "--kind <type>      Restrict queue/deck to a single question kind (e.g. mcq, flashcard, case).",
                "--leeches-only     Restrict status/insights/cram to flagged leech cards (4+ lapses by default).",
                "-o, --out <dir>    Output WebApp directory for 'review build' or 'review cram'.",
                "--all-themes       Emit all 4 CSS themes (berry, light, dark, paper) on 'review build' or 'review cram'.",
                "--theme <name>     Override default theme on 'review build' or 'review cram' (berry|light|dark|paper).",
                "--include-layout   Bundle non-default layout profiles on 'review export'.",
                "--prune-orphans    Remove schedule rows whose source workspace or question no longer exists.",
                "--preview          Serve built WebApp locally after 'review build' or 'review cram'.",
                "--no-wait          Exit immediately after printing preview URL (with --preview)."
            ],
            Examples:
            [
                "mby review status --json",
                "mby review insights --workspace . --top 15 --json",
                "mby review build --limit 30 -o ./review_web --all-themes --json",
                "mby review cram --workspace Session_2026... --leeches-only -o ./cram_web --json",
                "mby review export android ./daily_review.mbypkg --limit 30 --json"
            ]))
    {
    }

    public sealed class Handler(
        GetDueReviewQueueHandler dueQueueHandler,
        BuildReviewDeckWorkflow buildReviewDeckWorkflow,
        BuildCramDeckWorkflow buildCramDeckWorkflow,
        HydrateReviewInsightsWorkflow hydrateInsightsWorkflow,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (!TryParseLimit(context, out int limit, out int? limitErr))
                return limitErr!.Value;

            var workspaceFilter = context.GetOptionValue("workspace");
            var kindFilter = context.GetOptionValue("kind");
            bool pruneOrphans = context.HasFlag("prune-orphans");
            bool leechesOnly = context.HasFlag("leeches-only");

            switch (sub)
            {
                case "status":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review status [--workspace id] [--kind type] [--limit 30] [--leeches-only]", context.GlobalOptions.Json);

                    var res = await dueQueueHandler.HandleAsync(
                        new GetDueReviewQueueQuery(limit, workspaceFilter, kindFilter, LeechesOnly: leechesOnly),
                        context.CancellationToken);

                    return res.IsSuccess
                        ? WriteStatusSuccess(context, res.Value)
                        : res.ToExitCode(context.Console, context.GlobalOptions.Json);
                }

                case "insights":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review insights [--workspace id|path] [--top 15] [--leeches-only]", context.GlobalOptions.Json);

                    if (!TryParseTop(context, out int top, out int? topErr))
                        return topErr!.Value;

                    var res = await hydrateInsightsWorkflow.HandleAsync(
                        new HydrateReviewInsightsQuery(workspaceFilter, top, leechesOnly),
                        context.CancellationToken);

                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    CliCommandHelpers.WriteOutput(context, res.Value, res.Value.RemediationPrompt);
                    return ExitCodes.Success;
                }

                case "cram":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review cram [--limit 30] [--workspace id] [--leeches-only] [--prune-orphans] [-o webDir] [--all-themes] [--theme name] [--preview] [--no-wait]", context.GlobalOptions.Json);

                    var outDir = context.GetOptionValue("out");
                    if (outDir is not null && string.IsNullOrWhiteSpace(outDir))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--out' cannot be empty or whitespace.", context.GlobalOptions.Json);

                    bool preview = context.HasFlag("preview");
                    bool noWait = context.HasFlag("no-wait");
                    bool allThemes = context.HasFlag("all-themes");
                    var themeOverride = context.GetOptionValue("theme");

                    var cramRes = await buildCramDeckWorkflow.BuildWebAppAsync(
                        new BuildCramDeckCommand(
                            Limit: limit,
                            WorkspaceId: workspaceFilter,
                            LeechesOnly: leechesOnly,
                            OutputDirectory: outDir,
                            IncludeAllThemes: allThemes,
                            ThemeOverride: themeOverride,
                            PruneOrphans: pruneOrphans),
                        context.CancellationToken);

                    if (!cramRes.IsSuccess)
                        return cramRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    if (!preview)
                    {
                        var v = cramRes.Value;
                        CliCommandHelpers.WriteOutput(
                            context,
                            v,
                            $"Built non-destructive cram deck '{v.Title}' ({v.IncludedCount} item(s) across {v.SourceWorkspaceCount} workspace(s)) at '{v.IndexHtmlPath}'.");
                        return ExitCodes.Success;
                    }

                    return await previewHost.ServeDirectoryAsync(
                        cramRes.Value.OutputDirectory,
                        context.Console,
                        noWait,
                        context.GlobalOptions.Json,
                        context.GlobalOptions.Quiet,
                        context.CancellationToken);
                }

                case "build":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review build [--limit 30] [--workspace id] [--kind type] [--prune-orphans] [-o webDir] [--all-themes] [--preview] [--no-wait]", context.GlobalOptions.Json);

                    var outDir = context.GetOptionValue("out");
                    if (outDir is not null && string.IsNullOrWhiteSpace(outDir))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--out' cannot be empty or whitespace.", context.GlobalOptions.Json);

                    bool preview = context.HasFlag("preview");
                    bool noWait = context.HasFlag("no-wait");
                    bool allThemes = context.HasFlag("all-themes");
                    var themeOverride = context.GetOptionValue("theme");

                    var buildRes = await buildReviewDeckWorkflow.BuildWebAppAsync(
                        new BuildReviewDeckCommand(
                            Limit: limit,
                            WorkspaceId: workspaceFilter,
                            QuestionKind: kindFilter,
                            OutputDirectory: outDir,
                            IncludeAllThemes: allThemes,
                            ThemeOverride: themeOverride,
                            PruneOrphans: pruneOrphans),
                        context.CancellationToken);

                    if (!buildRes.IsSuccess)
                        return buildRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                    if (!preview)
                    {
                        var v = buildRes.Value;
                        CliCommandHelpers.WriteOutput(
                            context,
                            v,
                            $"Built review deck '{v.Title}' ({v.IncludedCount} item(s) across {v.SourceWorkspaceCount} workspace(s)) at '{v.IndexHtmlPath}'.");
                        return ExitCodes.Success;
                    }

                    return await previewHost.ServeDirectoryAsync(
                        buildRes.Value.OutputDirectory,
                        context.Console,
                        noWait,
                        context.GlobalOptions.Json,
                        context.GlobalOptions.Quiet,
                        context.CancellationToken);
                }

                case "export":
                {
                    if (context.PositionalArgs.Count is < 2 or > 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review export <desktop|android> [out.mbypkg] [--limit 30] [--workspace id] [--kind type] [--prune-orphans] [--include-layout]", context.GlobalOptions.Json);

                    var platform = context.PositionalArgs[1];
                    var outPath = context.PositionalArgs.Count == 3
                        ? context.PositionalArgs[2]
                        : context.GetOptionValue("out");
                    bool includeLayout = context.HasFlag("include-layout");

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        buildReviewDeckWorkflow.ExportPackageAsync(
                            new ExportReviewDeckCommand(
                                TargetPlatform: platform,
                                OutputPath: outPath,
                                Limit: limit,
                                WorkspaceId: workspaceFilter,
                                QuestionKind: kindFilter,
                                IncludeLayout: includeLayout,
                                PruneOrphans: pruneOrphans),
                            context.CancellationToken),
                        v => $"Exported {v.TargetPlatform} review package '{v.Title}' ({v.IncludedCount} item(s)) to '{v.PackagePath}'.");
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown review subcommand '{sub}'. Use 'status', 'insights', 'build', 'cram', or 'export'.",
                        context.GlobalOptions.Json);
            }
        }

        private static bool TryParseTop(CliInvocationContext context, out int top, out int? errorExit)
        {
            top = 15;
            errorExit = null;
            var raw = context.GetOptionValue("top");
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out top) || top < 1 || top > 200)
            {
                errorExit = CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Invalid --top '{raw}'. Pass an integer between 1 and 200.",
                    context.GlobalOptions.Json);
                return false;
            }
            return true;
        }

        private static bool TryParseLimit(CliInvocationContext context, out int limit, out int? errorExit)
        {
            limit = 30;
            errorExit = null;
            var raw = context.GetOptionValue("limit");
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit < 1 || limit > 500)
            {
                errorExit = CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Invalid --limit '{raw}'. Pass an integer between 1 and 500.",
                    context.GlobalOptions.Json);
                return false;
            }
            return true;
        }

        private static int WriteStatusSuccess(CliInvocationContext context, ReviewQueueStatusResponse status)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Review Queue: {status.DueCount} due / {status.TotalTrackedCards} tracked card(s)");
            if (status.NextDueAtUtc is { } nextDue)
                sb.AppendLine($"Earliest due (UTC): {nextDue.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}");

            if (!context.GlobalOptions.Quiet && status.DueCards.Count > 0)
            {
                foreach (var c in status.DueCards)
                {
                    sb.AppendLine($"- {c.WorkspaceId} / {c.QuestionId} ({c.QuestionKind}) | reps={c.Reps}, lapses={c.Lapses}, interval={c.IntervalDays:F2}d, due={c.NextDueAtUtc:yyyy-MM-dd HH:mm}Z");
                }
            }

            object jsonPayload = context.GlobalOptions.Quiet
                ? new
                {
                    status.TotalTrackedCards,
                    status.DueCount,
                    status.NextDueAtUtc
                }
                : status;

            CliCommandHelpers.WriteOutput(context, jsonPayload, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }
    }
}
