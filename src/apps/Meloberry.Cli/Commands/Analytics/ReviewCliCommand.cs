using System.Globalization;
using System.Text;
using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Analytics.SpacedRepetition;

namespace Meloberry.Cli.Commands;

public sealed class ReviewCliCommand : CliCommand
{
    private const string UsageText =
        "review <status|insights|dashboard|exam|reconcile|build|cram|export> [args...]";

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "preview", "no-wait", "all-themes", "include-layout", "prune-orphans", "leeches-only", "prompt"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "limit", "top", "workspace", "kind", "out", "theme", "days", "leech-threshold", "name", "date", "daily-cap"
    };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["status"] = new(
                "review status [--workspace id] [--kind type] [--limit 30] [--leeches-only]",
                "Inspects due spaced-repetition cards across workspaces.",
                OptionsHelp:
                [
                    "--workspace <id>  Restrict queue to a workspace ID.",
                    "--kind <type>     Restrict queue to one question kind.",
                    "--limit <n>       Max due cards returned (default 30, range 1..500).",
                    "--leeches-only    Show only flagged leech cards."
                ],
                Examples: ["mby review status --json", "mby review status --quiet --json"]),
            ["insights"] = new(
                "review insights [--workspace id|path] [--top 15] [--leeches-only] [--prompt]",
                "Hydrates weak/leech question diagnostics (compact structured items by default; pass --prompt to include Markdown brief in JSON).",
                OptionsHelp:
                [
                    "--workspace <id|path>  Filter to a workspace ID or workspace path.",
                    "--top <n>              Max weak/leech items to hydrate (default 15, range 1..200).",
                    "--leeches-only         Restrict to flagged leech cards.",
                    "--prompt               Include pre-rendered remediationPrompt Markdown inside --json output."
                ],
                Examples: ["mby review insights --workspace . --top 15 --json", "mby review insights --workspace . --prompt --json"]),
            ["dashboard"] = new(
                "review dashboard [--workspace id] [--days 30] [--leech-threshold 4]",
                "Returns SRS analytics KPIs, 14-day forecast, accuracy trend, topic mastery, weak cards, and exam targets.",
                OptionsHelp:
                [
                    "--workspace <id>       Filter dashboard to one workspace ID.",
                    "--days <n>             Rolling window in days (default 30, range 1..3650).",
                    "--leech-threshold <n>  Lapse threshold for leech classification (default 4, range 1..50)."
                ],
                Examples: ["mby review dashboard --json", "mby review dashboard --workspace Session_2026... --days 14 --json"]),
            ["exam"] = new(
                "review exam <list [--workspace id] | set <wsId> --name <text> --date <yyyy-MM-dd> [--daily-cap 40] | rm <wsId> | leech-threshold <n>>",
                "Manages exam countdown targets and recalculates global leech threshold.",
                OptionsHelp:
                [
                    "--workspace <id>  Filter 'exam list' to one workspace.",
                    "--name <text>     Exam display name for 'exam set'.",
                    "--date <iso>      Target exam date (YYYY-MM-DD or ISO-8601) for 'exam set'.",
                    "--daily-cap <n>   Daily review cap for 'exam set' (default 40, range 1..500)."
                ],
                Examples:
                [
                    "mby review exam list --json",
                    "mby review exam set Session_2026... --name \"Pathology Midterm\" --date 2026-05-15 --daily-cap 50 --json",
                    "mby review exam rm Session_2026... --json",
                    "mby review exam leech-threshold 5 --json"
                ]),
            ["reconcile"] = new(
                "review reconcile <wsId>",
                "Reconciles SRS card IDs against stable refKey values for a persisted study session.",
                Examples: ["mby review reconcile Session_2026... --json"]),
            ["build"] = new(
                "review build [--limit 30] [--workspace id] [--kind type] [--prune-orphans] [-o webDir] [--all-themes] [--theme name] [--preview] [--no-wait]",
                "Compiles a cross-workspace spaced-repetition review WebApp.",
                Examples: ["mby review build --limit 30 -o ./review_web --all-themes --json"]),
            ["cram"] = new(
                "review cram [--limit 30] [--workspace id] [--leeches-only] [--prune-orphans] [-o webDir] [--all-themes] [--theme name] [--preview] [--no-wait]",
                "Compiles a non-destructive exam cram WebApp.",
                Examples: ["mby review cram --workspace Session_2026... --leeches-only -o ./cram_web --json"]),
            ["export"] = new(
                "review export <desktop|android> [out.mbypkg] [--limit 30] [--workspace id] [--kind type] [--prune-orphans] [--include-layout]",
                "Exports a due review deck as a portable .mbypkg v0 archive.",
                Examples: ["mby review export android ./daily_review.mbypkg --limit 30 --json"])
        };

    public ReviewCliCommand()
        : base(new CommandDescriptor(
            Verb: "review",
            Usage: UsageText,
            Description: "Inspects due spaced-repetition cards, analytics dashboards, exam targets, hydrated weak/leech dossiers, refKey reconciliation, and review/cram decks.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Populated automatically when study telemetry is ingested via 'mby analyze --ingest' or live '/api/analysis' sessions (stored in <app-data>/review_schedule.db).",
            OptionsHelp:
            [
                "--limit <n>            Maximum items on status/build/cram/export (default 30, range 1..500).",
                "--top <n>              Maximum weak/leech items to hydrate on 'review insights' (default 15, range 1..200).",
                "--workspace <id>       Restrict queue/deck/dashboard/exam/insights to a workspace ID (or path for insights).",
                "--kind <type>          Restrict queue/deck to a single question kind (e.g. mcq, flashcard, case).",
                "--leeches-only         Restrict status/insights/cram to flagged leech cards.",
                "--prompt               Include pre-rendered remediationPrompt Markdown in 'review insights --json'.",
                "--days <n>             Rolling window in days for 'review dashboard' (default 30).",
                "--leech-threshold <n>  Leech lapse threshold for 'review dashboard' (default 4, range 1..50).",
                "--name <text>          Exam name for 'review exam set'.",
                "--date <iso>           Target exam date (YYYY-MM-DD or ISO-8601) for 'review exam set'.",
                "--daily-cap <n>        Daily review cap for 'review exam set' (default 40, range 1..500).",
                "-o, --out <dir>        Output WebApp directory for 'review build' or 'review cram'.",
                "--all-themes           Emit all 4 CSS themes (berry, light, dark, paper) on 'review build' or 'review cram'.",
                "--theme <name>         Override default theme on 'review build' or 'review cram' (berry|light|dark|paper).",
                "--include-layout       Bundle non-default layout profiles on 'review export'.",
                "--prune-orphans        Remove schedule rows whose source workspace or question no longer exists.",
                "--preview              Serve built WebApp locally after 'review build' or 'review cram'.",
                "--no-wait              Exit immediately after printing preview URL (with --preview)."
            ],
            Examples:
            [
                "mby review status --json",
                "mby review dashboard --json",
                "mby review insights --workspace . --top 15 --json",
                "mby review exam set Session_2026... --name \"Midterm\" --date 2026-05-15 --json",
                "mby review reconcile Session_2026... --json",
                "mby review build --limit 30 -o ./review_web --all-themes --json",
                "mby review cram --workspace Session_2026... --leeches-only -o ./cram_web --json",
                "mby review export android ./daily_review.mbypkg --limit 30 --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        GetDueReviewQueueHandler dueQueueHandler,
        GetAnalyticsDashboardHandler dashboardHandler,
        ManageExamTargetsHandler examTargetsHandler,
        ReconcileRefKeyWorkflow reconcileRefKeyWorkflow,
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
            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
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
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review insights [--workspace id|path] [--top 15] [--leeches-only] [--prompt]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "top", 1, 200, 15, out int top, out int? topErr))
                        return topErr!.Value;

                    var res = await hydrateInsightsWorkflow.HandleAsync(
                        new HydrateReviewInsightsQuery(workspaceFilter, top, leechesOnly),
                        context.CancellationToken);

                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var v = res.Value;
                    bool includePrompt = context.HasFlag("prompt") || context.GlobalOptions.Verbose;
                    object payload;
                    if (context.GlobalOptions.Quiet)
                    {
                        payload = new
                        {
                            v.WorkspaceFilter,
                            v.LeechesOnly,
                            v.TotalReturned,
                            v.LeechCount,
                            v.MissingSourceCount
                        };
                    }
                    else if (includePrompt)
                    {
                        payload = v;
                    }
                    else
                    {
                        payload = new
                        {
                            v.WorkspaceFilter,
                            v.LeechesOnly,
                            v.TotalReturned,
                            v.LeechCount,
                            v.MissingSourceCount,
                            v.Items
                        };
                    }

                    CliCommandHelpers.WriteOutput(context, payload, v.RemediationPrompt);
                    return ExitCodes.Success;
                }

                case "dashboard":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review dashboard [--workspace id] [--days 30] [--leech-threshold 4]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "days", 1, 3650, 30, out int days, out int? daysErr))
                        return daysErr!.Value;
                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "leech-threshold", 1, 50, ReviewCardState.DefaultLeechThreshold, out int threshold, out int? threshErr))
                        return threshErr!.Value;

                    var res = await dashboardHandler.HandleAsync(
                        new GetAnalyticsDashboardQuery(workspaceFilter, days, AsOfUtc: null, LeechThreshold: threshold),
                        context.CancellationToken);
                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var d = res.Value;
                    object payload = context.GlobalOptions.Quiet
                        ? new
                        {
                            d.WorkspaceFilter,
                            d.WindowDays,
                            d.LeechThreshold,
                            d.Kpis,
                            topicCount = d.TopicMastery.Count,
                            weakCardCount = d.WeakCards.Count,
                            examTargetCount = d.ExamTargets.Count
                        }
                        : d;

                    var sb = new StringBuilder();
                    sb.AppendLine($"Analytics Dashboard (window={d.WindowDays}d, leechThreshold={d.LeechThreshold}):");
                    sb.AppendLine($"  Cards: {d.Kpis.TotalTrackedCards} tracked | {d.Kpis.DueTodayCount} due today | {d.Kpis.OverdueCount} overdue | {d.Kpis.ActiveLeechCount} leeches");
                    sb.AppendLine($"  Streak: {d.Kpis.CurrentStreakDays}d (best {d.Kpis.BestStreakDays}d) | Accuracy: {d.Kpis.RecentFirstTryAccuracyPercent:F1}% first-try, {d.Kpis.RecentFinalAccuracyPercent:F1}% final");
                    sb.AppendLine($"  Topics: {d.TopicMastery.Count} | Exam Targets: {d.ExamTargets.Count} | Recent Sessions: {d.RecentSessions.Count}");
                    CliCommandHelpers.WriteOutput(context, payload, sb.ToString().TrimEnd());
                    return ExitCodes.Success;
                }

                case "exam":
                    return await HandleExamAsync(context, workspaceFilter);

                case "reconcile":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review reconcile <wsId>", context.GlobalOptions.Json);

                    var wsId = context.PositionalArgs[1].Trim();
                    int reconciled = await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(wsId, resolvedSession: null, context.CancellationToken);
                    var payload = new { workspaceId = wsId, reconciledCount = reconciled };
                    CliCommandHelpers.WriteOutput(context, payload, $"Reconciled {reconciled} refKey card identity mapping(s) for '{wsId}'.");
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
                        $"Unknown review subcommand '{sub}'. Use 'status', 'insights', 'dashboard', 'exam', 'reconcile', 'build', 'cram', or 'export'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleExamAsync(CliInvocationContext context, string? workspaceFilter)
        {
            var action = context.PositionalArgs.Count >= 2
                ? context.PositionalArgs[1].Trim().ToLowerInvariant()
                : "list";

            switch (action)
            {
                case "list" or "ls":
                {
                    var res = await examTargetsHandler.ListAsync(workspaceFilter, context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var targets = res.Value;
                    var payload = new { count = targets.Count, targets };
                    var text = targets.Count == 0
                        ? "No exam targets configured."
                        : string.Join(Environment.NewLine, targets.Select(t => $"  {t.WorkspaceId} | {t.ExamName} | target={t.TargetDateUtc:yyyy-MM-dd} | dailyCap={t.DailyCap}"));
                    CliCommandHelpers.WriteOutput(context, payload, text);
                    return ExitCodes.Success;
                }

                case "set":
                {
                    var wsId = context.PositionalArgs.Count >= 3 ? context.PositionalArgs[2].Trim() : workspaceFilter;
                    var name = context.GetOptionValue("name");
                    var rawDate = context.GetOptionValue("date");
                    if (string.IsNullOrWhiteSpace(wsId) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rawDate))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam set <wsId> --name <text> --date <yyyy-MM-dd> [--daily-cap 40]", context.GlobalOptions.Json);

                    if (!DateTimeOffset.TryParse(rawDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDate))
                        return CliResultExtensions.WriteValidationError(context.Console, "Analytics.InvalidDate", $"Invalid target exam date '{rawDate}'. Use YYYY-MM-DD or ISO-8601 format.", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "daily-cap", 1, 500, 40, out int dailyCap, out int? capErr))
                        return capErr!.Value;

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        examTargetsHandler.SetAsync(new SetExamTargetCommand(wsId, name, parsedDate, dailyCap), context.CancellationToken),
                        t => $"Set exam target '{t.ExamName}' for {t.WorkspaceId} on {t.TargetDateUtc:yyyy-MM-dd} (dailyCap={t.DailyCap}).");
                }

                case "rm" or "delete":
                {
                    var wsId = context.PositionalArgs.Count >= 3 ? context.PositionalArgs[2].Trim() : workspaceFilter;
                    if (string.IsNullOrWhiteSpace(wsId))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam rm <wsId>", context.GlobalOptions.Json);

                    var res = await examTargetsHandler.DeleteAsync(new DeleteExamTargetCommand(wsId), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var payload = new { workspaceId = wsId, deleted = res.Value };
                    CliCommandHelpers.WriteOutput(context, payload, res.Value ? $"Deleted exam target for '{wsId}'." : $"No exam target existed for '{wsId}'.");
                    return ExitCodes.Success;
                }

                case "leech-threshold":
                {
                    int threshold;
                    if (context.PositionalArgs.Count >= 3)
                    {
                        if (!int.TryParse(context.PositionalArgs[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out threshold) || threshold < 1 || threshold > 50)
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid leech threshold '{context.PositionalArgs[2]}'. Provide an integer between 1 and 50.", context.GlobalOptions.Json);
                    }
                    else
                    {
                        if (!CliCommandHelpers.TryParseOptionalIntOption(context, "leech-threshold", 1, 50, out int? optThresh, out int? optErr))
                            return optErr!.Value;
                        if (!optThresh.HasValue)
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam leech-threshold <1..50>", context.GlobalOptions.Json);
                        threshold = optThresh.Value;
                    }

                    var res = await examTargetsHandler.UpdateLeechThresholdAsync(new UpdateLeechThresholdCommand(threshold), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var payload = new { leechThreshold = threshold, activeLeechCount = res.Value };
                    CliCommandHelpers.WriteOutput(context, payload, $"Updated leech threshold to {threshold} (activeLeeches={res.Value}).");
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown exam action '{action}'. Use 'list', 'set', 'rm', or 'leech-threshold'.", context.GlobalOptions.Json);
            }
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
