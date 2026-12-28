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
        "review <ingest|report|status|insights|dashboard|exams|reconcile|build|export> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["ingest"] = new(
                "review ingest <file|dir|-> [webDir] [--update-schedule-on-cram]",
                "Validates and ingests a report JSON file, stdin ('-'), or folder of *.analysis.json reports into the SRS schedule (and into <webDir>/reports/ when webDir is supplied).",
                OptionsHelp: ["--update-schedule-on-cram  Also update SRS intervals when ingesting cram-mode telemetry reports."],
                Examples:
                [
                    "mby review ingest - ./study_web --json",
                    "mby review ingest ./exported_reports --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "update-schedule-on-cram" },
                AllowedValueOptions: EmptySet),
            ["report"] = new(
                "review report <webDir|report.json> [--all]",
                "Summarizes saved *.analysis.json session telemetry from a report file or WebApp directory.",
                OptionsHelp: ["--all  Aggregate all saved *.analysis.json telemetry files in <webDir>/reports."],
                Examples: ["mby review report ./study_web --all --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: EmptySet),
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
            ["exams"] = new(
                "review exams [--workspace id]",
                "Lists configured exam countdown targets read-only.",
                OptionsHelp: ["--workspace <id>  Filter to one workspace."],
                Examples: ["mby review exams --json", "mby review exams --workspace Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace" },
                MaxArgs: 0),
            ["reconcile"] = new(
                "review reconcile <wsId>",
                "Reconciles SRS card IDs against stable refKey values for a persisted study session.",
                Examples: ["mby review reconcile Session_2026... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["build"] = new(
                "review build [--cram] [--limit 30] [--workspace id] [--kind type] [--leeches-only] [--prune-orphans] [-o webDir] [--all-themes] [--theme name]",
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
                    "--theme <name>     Override default theme (berry|light|dark|paper)."
                ],
                Examples:
                [
                    "mby review build --limit 30 -o ./review_web --all-themes --json",
                    "mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cram", "leeches-only", "prune-orphans", "all-themes" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "limit", "workspace", "kind", "out", "theme" },
                MaxArgs: 0,
                MutuallyExclusiveOptions: [new("kind", "cram", "Option '--kind' is not supported together with '--cram'.")],
                RequiredWithOptions: [new("leeches-only", "cram", "Option '--leeches-only' requires '--cram' on 'review build'.")]),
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
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "platform", "out", "limit", "workspace", "kind" },
                MaxArgs: 0,
                MutuallyExclusiveOptions: [new("kind", "cram", "Option '--kind' is not supported together with '--cram'.")],
                RequiredWithOptions: [new("leeches-only", "cram", "Option '--leeches-only' requires '--cram' on 'review export'.")])
        };

    public ReviewCliCommand()
        : base(new CommandDescriptor(
            Verb: "review",
            Usage: UsageText,
            Description: "Ingests and summarizes attempted WebApp telemetry, inspects spaced-repetition queues, analytics dashboards, exam targets, and weak/leech dossiers, reconciles refKeys, and builds/exports review or cram decks.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            Prerequisites: "Use 'review ingest' to import *.analysis.json attempt telemetry from completed WebApps (or study in Meloberry Studio).",
            Examples:
            [
                "mby review ingest ./exported_reports --json",
                "mby review report ./study_web --all --json",
                "mby review status --json",
                "mby review dashboard --json",
                "mby review insights --workspace . --limit 15 --json",
                "mby review exams --json",
                "mby review reconcile Session_2026... --json",
                "mby review build --limit 30 -o ./review_web --all-themes --json",
                "mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json",
                "mby review export --platform android -o ./daily_review.mbypkg --limit 30 --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        AnalyzeWebAppHandler analyzeHandler,
        GetDueReviewQueueHandler dueQueueHandler,
        GetAnalyticsDashboardHandler dashboardHandler,
        ManageExamTargetsHandler examTargetsHandler,
        ReconcileRefKeyWorkflow reconcileRefKeyWorkflow,
        BuildReviewDeckWorkflow buildReviewDeckWorkflow,
        BuildCramDeckWorkflow buildCramDeckWorkflow,
        HydrateReviewInsightsWorkflow hydrateInsightsWorkflow,
        IWorkspaceRepository workspaceRepository,
        ValidateAnalysisReportTargetsWorkflow? reportTargetValidator = null) : ICommandHandler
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
                case "ingest":
                    return await HandleIngestAsync(context);

                case "report":
                    return await HandleReportAsync(context);

                case "status":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review status [--workspace id] [--kind type] [--limit 30] [--leeches-only]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
                        return limitErr!.Value;

                    if (!string.IsNullOrWhiteSpace(workspaceFilter))
                    {
                        var wsErr = await EnsureWorkspaceExistsAsync(workspaceFilter, context.CancellationToken);
                        if (wsErr is not null)
                            return Result.Failure(wsErr).ToExitCode(context.Console, context.GlobalOptions.Json);
                    }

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

                    if (!string.IsNullOrWhiteSpace(workspaceFilter))
                    {
                        var wsErr = await EnsureWorkspaceExistsAsync(workspaceFilter, context.CancellationToken);
                        if (wsErr is not null)
                            return Result.Failure(wsErr).ToExitCode(context.Console, context.GlobalOptions.Json);
                    }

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

                case "exams":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review exams [--workspace id]", context.GlobalOptions.Json);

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

                case "reconcile":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review reconcile <wsId>", context.GlobalOptions.Json);

                    var wsId = context.PositionalArgs[1].Trim();
                    var foundSession = await workspaceRepository.FindSessionAsync(wsId, context.CancellationToken);
                    if (foundSession is null)
                        return Result.Failure(SessionErrors.NotFound(wsId)).ToExitCode(context.Console, context.GlobalOptions.Json);

                    int reconciled = await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(wsId, resolvedSession: foundSession.Session, context.CancellationToken);
                    var payload = new { workspaceId = wsId, reconciledCount = reconciled };
                    CliCommandHelpers.WriteOutput(context, payload, $"Reconciled {reconciled} refKey card identity mapping(s) for '{wsId}'.");
                    return ExitCodes.Success;
                }

                case "build":
                {
                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
                        return limitErr!.Value;

                    var outDir = context.GetTrimmedOptionValue("out");
                    bool cramMode = context.HasFlag("cram");
                    bool allThemes = context.HasFlag("all-themes");
                    var themeCheck = ThemeTokens.ValidateOptionalTheme(context.GetTrimmedOptionValue("theme"));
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

                    var v = buildRes.Value;
                    var label = cramMode ? "non-destructive cram deck" : "review deck";
                    CliCommandHelpers.WriteOutput(
                        context,
                        v,
                        $"Built {label} '{v.Title}' ({v.IncludedCount} item(s) across {v.SourceWorkspaceCount} workspace(s)) at '{v.IndexHtmlPath}'.");
                    return ExitCodes.Success;
                }

                case "export":
                {
                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 30, out int limit, out int? limitErr))
                        return limitErr!.Value;

                    var platform = context.GetTrimmedOptionValue("platform") ?? "desktop";
                    var outPath = context.GetTrimmedOptionValue("out");
                    bool cramMode = context.HasFlag("cram");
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
                        $"Unknown review subcommand '{sub}'. Use 'ingest', 'report', 'status', 'insights', 'dashboard', 'exams', 'reconcile', 'build', or 'export'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleIngestAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count is < 2 or > 3)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review ingest <file|dir|-> [webDir] [--update-schedule-on-cram]", context.GlobalOptions.Json);

            var ingestTarget = context.PositionalArgs[1];
            bool updateScheduleOnCram = context.HasFlag("update-schedule-on-cram");

            if (!string.Equals(ingestTarget, "-", StringComparison.Ordinal) && Directory.Exists(ingestTarget))
            {
                if (context.PositionalArgs.Count == 3)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Folder batch ingest does not take a <webDir> argument.", context.GlobalOptions.Json);
                return await HandleIngestFolderAsync(context, ingestTarget, updateScheduleOnCram);
            }

            var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, ingestTarget);
            if (errExit is not null) return errExit.Value;

            if (reportTargetValidator is not null)
            {
                var targetCheck = await reportTargetValidator.ValidateFileOrInlineAsync(filePath, inlineJson, context.CancellationToken);
                if (!targetCheck.IsSuccess)
                    return targetCheck.ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            if (context.PositionalArgs.Count == 2)
            {
                var standaloneRes = await analyzeHandler.IngestStandaloneAsync(
                    new IngestStandaloneReportCommand(filePath, inlineJson, SourceOrigin: "cli-import", UpdateScheduleOnCram: updateScheduleOnCram),
                    context.CancellationToken);
                if (!standaloneRes.IsSuccess)
                    return standaloneRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var v = standaloneRes.Value;
                var payload = new
                {
                    workspaceId = v.Report.WorkspaceId,
                    title = v.Report.Title,
                    completedAtUtc = v.Report.CompletedAtUtc,
                    sessionMode = v.Report.SessionMode,
                    alreadyIngested = v.ScheduleResult?.AlreadyIngested ?? false,
                    cardsUpdated = v.ScheduleResult?.CardsUpdated ?? 0,
                    slidesSkipped = v.ScheduleResult?.SlidesSkipped ?? 0,
                    reconciledRefKeys = v.ScheduleResult?.ReconciledRefKeys ?? 0,
                    scheduleModified = v.ScheduleResult?.ScheduleModified ?? false
                };
                CliCommandHelpers.WriteOutput(
                    context,
                    payload,
                    $"Ingested standalone report for '{v.Report.WorkspaceId}' (cardsUpdated={payload.cardsUpdated}, duplicate={payload.alreadyIngested}).");
                return ExitCodes.Success;
            }

            var webDir = context.PositionalArgs[2];
            var savedRes = await analyzeHandler.IngestAsync(
                new IngestAnalysisCommand(webDir, filePath, inlineJson, updateScheduleOnCram),
                context.CancellationToken);
            if (!savedRes.IsSuccess)
                return savedRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var saved = savedRes.Value;
            object savedPayload = context.GlobalOptions.Quiet
                ? new
                {
                    saved.JsonPath,
                    saved.MarkdownPath,
                    workspaceId = saved.Report.WorkspaceId,
                    completedAtUtc = saved.Report.CompletedAtUtc,
                    alreadyIngested = saved.ScheduleResult?.AlreadyIngested ?? false,
                    cardsUpdated = saved.ScheduleResult?.CardsUpdated ?? 0,
                    slidesSkipped = saved.ScheduleResult?.SlidesSkipped ?? 0
                }
                : new
                {
                    saved.JsonPath,
                    saved.MarkdownPath,
                    saved.Report,
                    alreadyIngested = saved.ScheduleResult?.AlreadyIngested ?? false,
                    cardsUpdated = saved.ScheduleResult?.CardsUpdated ?? 0,
                    slidesSkipped = saved.ScheduleResult?.SlidesSkipped ?? 0,
                    reconciledRefKeys = saved.ScheduleResult?.ReconciledRefKeys ?? 0,
                    scheduleModified = saved.ScheduleResult?.ScheduleModified ?? false
                };
            CliCommandHelpers.WriteOutput(
                context,
                savedPayload,
                $"Saved analysis report '{saved.JsonPath}' and summary '{saved.MarkdownPath}' (cardsUpdated={saved.ScheduleResult?.CardsUpdated ?? 0}, duplicate={saved.ScheduleResult?.AlreadyIngested ?? false}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleReportAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review report <webDir|report.json> [--all]", context.GlobalOptions.Json);

            var analyzeRes = await analyzeHandler.HandleAsync(
                new AnalyzeWebAppQuery(context.PositionalArgs[1], context.HasFlag("all")),
                context.CancellationToken);
            if (!analyzeRes.IsSuccess)
                return analyzeRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var reportVal = analyzeRes.Value;
            object analyzePayload;
            if (context.GlobalOptions.Quiet)
            {
                analyzePayload = new
                {
                    reportVal.TargetPath,
                    reportVal.TotalRunsFound,
                    workspaceId = reportVal.LatestReport.WorkspaceId,
                    completedAtUtc = reportVal.LatestReport.CompletedAtUtc,
                    summary = reportVal.LatestReport.Summary,
                    weakItemCount = reportVal.LatestReport.WeakItemIds?.Count ?? 0
                };
            }
            else if (context.GlobalOptions.Verbose)
            {
                analyzePayload = reportVal;
            }
            else
            {
                analyzePayload = new
                {
                    reportVal.TargetPath,
                    reportVal.TotalRunsFound,
                    reportVal.LatestReport,
                    reportsAnalyzed = reportVal.ReportsAnalyzed.Count > 1 ? reportVal.ReportsAnalyzed : null
                };
            }

            CliCommandHelpers.WriteOutput(context, analyzePayload, reportVal.MarkdownSummary);
            return ExitCodes.Success;
        }

        private async Task<Error?> EnsureWorkspaceExistsAsync(string workspaceId, CancellationToken cancellationToken)
        {
            var trimmed = workspaceId.Trim();
            var entry = await workspaceRepository.GetCatalogEntryAsync(trimmed, cancellationToken);
            if (entry is not null)
                return null;
            var found = await workspaceRepository.FindSessionAsync(trimmed, cancellationToken);
            return found is not null ? null : SessionErrors.NotFound(trimmed);
        }

        private async Task<int> HandleIngestFolderAsync(CliInvocationContext context, string folderPath, bool updateScheduleOnCram)
        {
            var fullFolder = Path.GetFullPath(folderPath.Trim());
            if (!Directory.Exists(fullFolder))
                return Result.Failure(new Error("Analytics.FolderNotFound", $"Import folder '{folderPath}' does not exist.", ErrorType.NotFound))
                    .ToExitCode(context.Console, context.GlobalOptions.Json);

            var candidateFiles = new List<string>();
            candidateFiles.AddRange(Directory.EnumerateFiles(fullFolder, "*.analysis.json", SearchOption.TopDirectoryOnly));
            var reportsSub = Path.Combine(fullFolder, "reports");
            if (Directory.Exists(reportsSub))
                candidateFiles.AddRange(Directory.EnumerateFiles(reportsSub, "*.analysis.json", SearchOption.TopDirectoryOnly));

            var distinctFiles = candidateFiles
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int imported = 0;
            int duplicates = 0;
            int failed = 0;
            var items = new List<object>(distinctFiles.Count);

            foreach (var file in distinctFiles)
            {
                if (reportTargetValidator is not null)
                {
                    var targetCheck = await reportTargetValidator.ValidateFileOrInlineAsync(file, inlineJson: null, context.CancellationToken);
                    if (!targetCheck.IsSuccess)
                    {
                        failed++;
                        items.Add(new { fileName = Path.GetFileName(file), status = "failed", error = targetCheck.Error!.Description });
                        continue;
                    }
                }

                var res = await analyzeHandler.IngestStandaloneAsync(
                    new IngestStandaloneReportCommand(file, InlineJson: null, SourceOrigin: "cli-folder-import", UpdateScheduleOnCram: updateScheduleOnCram),
                    context.CancellationToken);
                if (!res.IsSuccess)
                {
                    failed++;
                    items.Add(new { fileName = Path.GetFileName(file), status = "failed", error = res.Error!.Description });
                    continue;
                }

                bool dup = res.Value.ScheduleResult?.AlreadyIngested == true;
                if (dup) duplicates++;
                else imported++;

                items.Add(new
                {
                    fileName = Path.GetFileName(file),
                    status = dup ? "duplicate" : "imported",
                    workspaceId = res.Value.Report.WorkspaceId,
                    cardsUpdated = res.Value.ScheduleResult?.CardsUpdated ?? 0
                });
            }

            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    folderPath = fullFolder,
                    scannedFiles = distinctFiles.Count,
                    importedCount = imported,
                    duplicateCount = duplicates,
                    failedCount = failed
                }
                : new
                {
                    folderPath = fullFolder,
                    scannedFiles = distinctFiles.Count,
                    importedCount = imported,
                    duplicateCount = duplicates,
                    failedCount = failed,
                    items
                };

            if (failed > 0)
            {
                return Result.Failure(new Error(
                    "Analytics.PartialIngestFailure",
                    $"Folder ingest completed with {failed} failure(s) out of {distinctFiles.Count} file(s).",
                    ErrorType.Validation,
                    Data: payload)).ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Folder ingest complete ({fullFolder}): scanned={distinctFiles.Count}, imported={imported}, duplicates={duplicates}, failed={failed}.");
            return ExitCodes.Success;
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
