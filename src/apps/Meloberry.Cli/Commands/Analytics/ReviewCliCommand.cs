using System.Globalization;
using System.Text;
using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class ReviewCliCommand : CliCommand
{
    private const string UsageText =
        "review <status|insights|dashboard|config|exam|reconcile|build|export> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "preview", "no-wait", "all-themes", "include-layout", "prune-orphans", "leeches-only", "prompt", "cram"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "limit", "workspace", "kind", "out", "theme", "days", "leech-threshold", "name", "date", "daily-cap", "platform"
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
                Examples: ["mby review status --json", "mby review status --quiet --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "leeches-only" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "kind", "limit" }),
            ["insights"] = new(
                "review insights [--workspace id|path] [--limit 15] [--leeches-only] [--prompt]",
                "Hydrates weak/leech question diagnostics (compact structured items by default; pass --prompt to include Markdown brief in JSON).",
                OptionsHelp:
                [
                    "--workspace <id|path>  Filter to a workspace ID or workspace path.",
                    "--limit <n>            Max weak/leech items to hydrate (default 15, range 1..200).",
                    "--leeches-only         Restrict to flagged leech cards.",
                    "--prompt               Include pre-rendered remediationPrompt Markdown inside --json output."
                ],
                Examples: ["mby review insights --workspace . --limit 15 --json", "mby review insights --workspace . --prompt --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "leeches-only", "prompt" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "limit" }),
            ["dashboard"] = new(
                "review dashboard [--workspace id] [--days 30] [--leech-threshold 4]",
                "Returns SRS analytics KPIs, 14-day forecast, accuracy trend, topic mastery, weak cards, and exam targets.",
                OptionsHelp:
                [
                    "--workspace <id>       Filter dashboard to one workspace ID.",
                    "--days <n>             Rolling window in days (default 30, range 1..3650).",
                    "--leech-threshold <n>  Lapse threshold for leech classification (default 4, range 1..50)."
                ],
                Examples: ["mby review dashboard --json", "mby review dashboard --workspace Session_2026... --days 14 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "days", "leech-threshold" }),
            ["config"] = new(
                "review config --leech-threshold <1..50>",
                "Updates global spaced-repetition review configuration (such as the leech lapse threshold).",
                OptionsHelp: ["--leech-threshold <1..50>  Global lapse threshold for classifying leeches."],
                Examples: ["mby review config --leech-threshold 5 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "leech-threshold" }),
            ["exam"] = new(
                "review exam <list|set|rm> [args...]",
                "Manages exam countdown targets ('list', 'set', 'rm').",
                Examples:
                [
                    "mby review exam list --json",
                    "mby review exam set Session_2026... --name \"Pathology Midterm\" --date 2026-05-15 --daily-cap 50 --json",
                    "mby review exam rm Session_2026... --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace" }),
            ["exam list"] = new(
                "review exam list [--workspace id]",
                "Lists configured exam countdown targets.",
                OptionsHelp: ["--workspace <id>  Filter to one workspace."],
                Examples: ["mby review exam list --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace" }),
            ["exam set"] = new(
                "review exam set <wsId> --name <text> --date <yyyy-MM-dd> [--daily-cap 40]",
                "Sets or updates an exam countdown target for a workspace.",
                OptionsHelp:
                [
                    "--name <text>     Exam display name (required).",
                    "--date <iso>      Target exam date YYYY-MM-DD or ISO-8601 (required).",
                    "--daily-cap <n>   Daily review cap (default 40, range 1..500)."
                ],
                Examples: ["mby review exam set Session_2026... --name \"Pathology Midterm\" --date 2026-05-15 --daily-cap 50 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "name", "date", "daily-cap" }),
            ["exam rm"] = new(
                "review exam rm <wsId>",
                "Removes an exam countdown target.",
                Examples: ["mby review exam rm Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace" }),
            ["reconcile"] = new(
                "review reconcile <wsId>",
                "Reconciles SRS card IDs against stable refKey values for a persisted study session.",
                Examples: ["mby review reconcile Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["build"] = new(
                "review build [--cram] [--limit 30] [--workspace id] [--kind type] [--leeches-only] [--prune-orphans] [-o webDir] [--all-themes] [--theme name] [--preview] [--no-wait]",
                "Compiles a cross-workspace spaced-repetition review WebApp (or non-destructive exam cram WebApp with --cram).",
                OptionsHelp:
                [
                    "--cram             Build a non-destructive exam cram deck from weakest/leech items instead of due SRS items.",
                    "--limit <n>        Max items included (default 30, range 1..500).",
                    "--workspace <id>   Restrict to one workspace ID.",
                    "--kind <type>      Restrict standard review deck to one question kind.",
                    "--leeches-only     Restrict --cram deck to flagged leeches.",
                    "--prune-orphans    Remove schedule rows whose source workspace or question no longer exists.",
                    "-o, --out <dir>    Output WebApp directory.",
                    "--all-themes       Emit all 4 CSS themes.",
                    "--theme <name>     Override default theme (berry|light|dark|paper).",
                    "--preview          Serve built WebApp locally.",
                    "--no-wait          Exit immediately after printing preview URL (with --preview)."
                ],
                Examples:
                [
                    "mby review build --limit 30 -o ./review_web --all-themes --json",
                    "mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cram", "leeches-only", "prune-orphans", "all-themes", "preview", "no-wait" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "limit", "workspace", "kind", "out", "theme" }),
            ["export"] = new(
                "review export [--platform desktop|android] [--cram] [-o out.mbypkg] [--limit 30] [--workspace id] [--kind type] [--leeches-only] [--prune-orphans] [--include-layout]",
                "Exports a due review deck (or non-destructive cram deck with --cram) as a portable .mbypkg v0 archive.",
                OptionsHelp:
                [
                    "--platform <p>     Target platform: 'desktop' (default) or 'android'.",
                    "--cram             Export a cram deck from weakest/leech items instead of due SRS items.",
                    "-o, --out <path>   Output .mbypkg file path or directory.",
                    "--limit <n>        Max items included (default 30, range 1..500).",
                    "--workspace <id>   Restrict to one workspace ID.",
                    "--kind <type>      Restrict standard review deck to one question kind.",
                    "--leeches-only     Restrict --cram deck to flagged leeches.",
                    "--prune-orphans    Remove orphaned schedule rows.",
                    "--include-layout   Bundle non-default layout profiles."
                ],
                Examples:
                [
                    "mby review export --platform android -o ./daily_review.mbypkg --limit 30 --json",
                    "mby review export --platform android --cram --leeches-only -o ./cram_pack.mbypkg --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cram", "leeches-only", "prune-orphans", "include-layout" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "platform", "out", "limit", "workspace", "kind" })
        };

    public ReviewCliCommand()
        : base(new CommandDescriptor(
            Verb: "review",
            Usage: UsageText,
            Description: "Inspects due spaced-repetition cards, analytics dashboards, SRS config, exam targets, hydrated weak/leech dossiers, refKey reconciliation, and review/cram decks.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Populated automatically when study telemetry is ingested via 'mby analyze ingest' or live '/api/analysis' sessions (stored in <app-data>/review_schedule.db).",
            Examples:
            [
                "mby review status --json",
                "mby review dashboard --json",
                "mby review insights --workspace . --limit 15 --json",
                "mby review config --leech-threshold 5 --json",
                "mby review exam set Session_2026... --name \"Midterm\" --date 2026-05-15 --json",
                "mby review reconcile Session_2026... --json",
                "mby review build --limit 30 -o ./review_web --all-themes --json",
                "mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json",
                "mby review export --platform android -o ./daily_review.mbypkg --limit 30 --json"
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
        IWorkspaceRepository workspaceRepository,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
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

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
                        return limitErr!.Value;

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
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review insights [--workspace id|path] [--limit 15] [--leeches-only] [--prompt]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 200, 15, out int top, out int? topErr))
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
                            v.MissingSourceCount,
                            remediationPrompt = context.HasFlag("prompt") ? v.RemediationPrompt : null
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

                case "config":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review config --leech-threshold <1..50>", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseOptionalIntOption(context, "leech-threshold", 1, 50, out int? optThresh, out int? optErr))
                        return optErr!.Value;
                    if (!optThresh.HasValue)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review config --leech-threshold <1..50>", context.GlobalOptions.Json);

                    var res = await examTargetsHandler.UpdateLeechThresholdAsync(new UpdateLeechThresholdCommand(optThresh.Value), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var payload = new { leechThreshold = optThresh.Value, activeLeechCount = res.Value };
                    CliCommandHelpers.WriteOutput(context, payload, $"Updated leech threshold to {optThresh.Value} (activeLeeches={res.Value}).");
                    return ExitCodes.Success;
                }

                case "exam":
                    return await HandleExamAsync(context, workspaceFilter);

                case "reconcile":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review reconcile <wsId>", context.GlobalOptions.Json);

                    var wsId = context.PositionalArgs[1].Trim();
                    var foundSession = await workspaceRepository.FindSessionAsync(wsId, context.CancellationToken);
                    if (foundSession is null)
                    {
                        var cat = await workspaceRepository.GetCatalogEntryAsync(wsId, context.CancellationToken);
                        if (cat is not null && string.Equals(cat.Status, "Draft", StringComparison.OrdinalIgnoreCase))
                        {
                            return Result.Failure(new Error(
                                "Session.NotPublished",
                                $"Session '{wsId}' is still a draft and has not been finalized yet.",
                                ErrorType.Validation,
                                Hint: "Finalize the session before reconciling review card keys.")).ToExitCode(context.Console, context.GlobalOptions.Json);
                        }
                        return Result.Failure(SessionErrors.NotFound(wsId)).ToExitCode(context.Console, context.GlobalOptions.Json);
                    }

                    int reconciled = await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(wsId, resolvedSession: foundSession.Session, context.CancellationToken);
                    var payload = new { workspaceId = wsId, reconciledCount = reconciled };
                    CliCommandHelpers.WriteOutput(context, payload, $"Reconciled {reconciled} refKey card identity mapping(s) for '{wsId}'.");
                    return ExitCodes.Success;
                }

                case "build":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review build [--cram] [--limit 30] [--workspace id] [--kind type] [--leeches-only] [--prune-orphans] [-o webDir] [--all-themes] [--theme name] [--preview] [--no-wait]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
                        return limitErr!.Value;

                    var outDir = context.GetOptionValue("out");
                    if (outDir is not null && string.IsNullOrWhiteSpace(outDir))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--out' cannot be empty or whitespace.", context.GlobalOptions.Json);

                    bool cramMode = context.HasFlag("cram");
                    if (cramMode && !string.IsNullOrWhiteSpace(kindFilter))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--kind' is not supported together with '--cram'.", context.GlobalOptions.Json);
                    if (!cramMode && leechesOnly)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--leeches-only' requires '--cram' on 'review build'.", context.GlobalOptions.Json);
                    bool preview = context.HasFlag("preview");
                    bool noWait = context.HasFlag("no-wait");
                    bool allThemes = context.HasFlag("all-themes");
                    if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "theme", out var rawTheme, out var themeEmptyErr))
                        return themeEmptyErr!.Value;
                    var themeCheck = ThemeTokens.ValidateOptionalTheme(rawTheme);
                    if (!themeCheck.IsSuccess)
                        return themeCheck.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var themeOverride = themeCheck.Value;

                    var buildRes = cramMode
                        ? await buildCramDeckWorkflow.BuildWebAppAsync(
                            new BuildCramDeckCommand(
                                Limit: limit,
                                WorkspaceId: workspaceFilter,
                                LeechesOnly: leechesOnly,
                                OutputDirectory: outDir,
                                IncludeAllThemes: allThemes,
                                ThemeOverride: themeOverride,
                                PruneOrphans: pruneOrphans),
                            context.CancellationToken)
                        : await buildReviewDeckWorkflow.BuildWebAppAsync(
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
                        var label = cramMode ? "non-destructive cram deck" : "review deck";
                        CliCommandHelpers.WriteOutput(
                            context,
                            v,
                            $"Built {label} '{v.Title}' ({v.IncludedCount} item(s) across {v.SourceWorkspaceCount} workspace(s)) at '{v.IndexHtmlPath}'.");
                        return ExitCodes.Success;
                    }

                    return await previewHost.ServeDirectoryAsync(
                        buildRes.Value.OutputDirectory,
                        context.Console,
                        noWait,
                        context.GlobalOptions.Json,
                        context.GlobalOptions.Quiet,
                        context.CancellationToken,
                        extraMetadata: buildRes.Value);
                }

                case "export":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review export [--platform desktop|android] [--cram] [-o out.mbypkg] [--limit 30] [--workspace id] [--kind type] [--leeches-only] [--prune-orphans] [--include-layout]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
                        return limitErr!.Value;

                    var platform = context.GetOptionValue("platform") ?? "desktop";
                    var outPath = context.GetOptionValue("out");
                    if (outPath is not null && string.IsNullOrWhiteSpace(outPath))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--out' cannot be empty or whitespace.", context.GlobalOptions.Json);
                    bool cramMode = context.HasFlag("cram");
                    if (cramMode && !string.IsNullOrWhiteSpace(kindFilter))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--kind' is not supported together with '--cram'.", context.GlobalOptions.Json);
                    if (!cramMode && leechesOnly)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--leeches-only' requires '--cram' on 'review export'.", context.GlobalOptions.Json);
                    bool includeLayout = context.HasFlag("include-layout");

                    var exportTask = cramMode
                        ? buildCramDeckWorkflow.ExportPackageAsync(
                            new ExportCramDeckCommand(
                                TargetPlatform: platform,
                                OutputPath: outPath,
                                Limit: limit,
                                WorkspaceId: workspaceFilter,
                                LeechesOnly: leechesOnly,
                                IncludeLayout: includeLayout,
                                PruneOrphans: pruneOrphans),
                            context.CancellationToken)
                        : buildReviewDeckWorkflow.ExportPackageAsync(
                            new ExportReviewDeckCommand(
                                TargetPlatform: platform,
                                OutputPath: outPath,
                                Limit: limit,
                                WorkspaceId: workspaceFilter,
                                QuestionKind: kindFilter,
                                IncludeLayout: includeLayout,
                                PruneOrphans: pruneOrphans),
                            context.CancellationToken);

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        exportTask,
                        v => $"Exported {v.TargetPlatform} {(cramMode ? "cram" : "review")} package '{v.Title}' ({v.IncludedCount} item(s)) to '{v.PackagePath}'.");
                }

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown review subcommand '{sub}'. Use 'status', 'insights', 'dashboard', 'config', 'exam', 'reconcile', 'build', or 'export'.",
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
                case "list":
                {
                    if (context.PositionalArgs.Count > 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam list [--workspace id]", context.GlobalOptions.Json);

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
                    if (context.PositionalArgs.Count > 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam set <wsId> --name <text> --date <yyyy-MM-dd> [--daily-cap 40]", context.GlobalOptions.Json);

                    var wsId = context.PositionalArgs.Count >= 3 ? context.PositionalArgs[2].Trim() : workspaceFilter;
                    var name = context.GetOptionValue("name");
                    var rawDate = context.GetOptionValue("date");
                    if (string.IsNullOrWhiteSpace(wsId) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rawDate))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam set <wsId> --name <text> --date <yyyy-MM-dd> [--daily-cap 40]", context.GlobalOptions.Json);

                    if (!DateTimeOffset.TryParse(rawDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDate))
                        return CliResultExtensions.WriteValidationError(context.Console, "Analytics.InvalidDate", $"Invalid target exam date '{rawDate}'. Use YYYY-MM-DD or ISO-8601 format.", context.GlobalOptions.Json);

                    if (parsedDate.UtcDateTime.Date < DateTimeOffset.UtcNow.UtcDateTime.Date)
                        return CliResultExtensions.WriteValidationError(context.Console, "Analytics.PastExamDate", $"Target exam date '{parsedDate:yyyy-MM-dd}' cannot be in the past.", context.GlobalOptions.Json);

                    var sessionEntry = await workspaceRepository.GetCatalogEntryAsync(wsId, context.CancellationToken);
                    if (sessionEntry is null && await workspaceRepository.FindSessionAsync(wsId, context.CancellationToken) is null)
                        return Result.Failure(SessionErrors.NotFound(wsId)).ToExitCode(context.Console, context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "daily-cap", 1, 500, 40, out int dailyCap, out int? capErr))
                        return capErr!.Value;

                    return await CliCommandHelpers.FinishAsync(
                        context,
                        examTargetsHandler.SetAsync(new SetExamTargetCommand(wsId, name, parsedDate, dailyCap), context.CancellationToken),
                        t => $"Set exam target '{t.ExamName}' for {t.WorkspaceId} on {t.TargetDateUtc:yyyy-MM-dd} (dailyCap={t.DailyCap}).");
                }

                case "rm":
                {
                    if (context.PositionalArgs.Count > 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam rm <wsId>", context.GlobalOptions.Json);

                    var wsId = context.PositionalArgs.Count >= 3 ? context.PositionalArgs[2].Trim() : workspaceFilter;
                    if (string.IsNullOrWhiteSpace(wsId))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exam rm <wsId>", context.GlobalOptions.Json);

                    var res = await examTargetsHandler.DeleteAsync(new DeleteExamTargetCommand(wsId), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    if (!res.Value)
                    {
                        return Result.Failure(new Error(
                            "Analytics.ExamTargetNotFound",
                            $"No exam target exists for '{wsId}'.",
                            ErrorType.NotFound)).ToExitCode(context.Console, context.GlobalOptions.Json);
                    }

                    var payload = new { workspaceId = wsId, deleted = true };
                    CliCommandHelpers.WriteOutput(context, payload, $"Deleted exam target for '{wsId}'.");
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown exam action '{action}'. Use 'list', 'set', or 'rm' (leech threshold moved to 'mby review config --leech-threshold <n>').", context.GlobalOptions.Json);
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
