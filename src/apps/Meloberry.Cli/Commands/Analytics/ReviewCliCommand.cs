using System.Text;
using System.Text.Json;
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
        "review <ingest|insights|feedback|dashboard|build|export> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["ingest"] = new(
                Usage: "review ingest <file|dir|-> [--update-schedule-on-cram]",
                Summary: "Import study attempt reports into spaced-repetition history.",
                Description: "Validates and imports an exported *.analysis.json report file, stdin ('-'), or a directory of reports into your review history.\nReturns counts of ingested reports and updated question states.",
                Options:
                [
                    new("--update-schedule-on-cram", "Also update spaced-repetition intervals when importing cram-mode reports.")
                ],
                Examples:
                [
                    "mby review ingest ./session.analysis.json --json",
                    "mby review ingest ./exported_reports --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "update-schedule-on-cram" },
                AllowedValueOptions: EmptySet,
                MinArgs: 1,
                MaxArgs: 1),
            ["insights"] = new(
                Usage: "review insights [--workspace id|path] [--kind type] [--limit 15] [--leeches-only] [--prompt]",
                Summary: "Return weak, leech, or free-recall questions with hydrated responses for remediation.",
                Description: "Lists weak or repeatedly missed (leech) questions with prompts, missed sub-items, recurring wrong answers, and Free Recall learner responses/model answers.\nReturns compact structured items by default; pass --prompt to also include a Markdown remediation brief.",
                Options:
                [
                    new("--workspace <id|path>", "Filter insights to a single session ID or workbench folder."),
                    new("--kind <type>", "Filter insights to a specific question kind (e.g. 'free-recall' to inspect all written recall attempts)."),
                    new("--limit <n>", "Maximum questions to return (default 15, range 1..200)."),
                    new("--leeches-only", "Return only questions flagged as leeches."),
                    new("--prompt", "Include a pre-formatted Markdown remediationPrompt in JSON output.")
                ],
                Examples:
                [
                    "mby review insights --workspace . --limit 15 --json",
                    "mby review insights --kind free-recall --prompt --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "leeches-only", "prompt" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "kind", "limit" }),
            ["feedback"] = new(
                Usage: "review feedback <add <file|-> | list [--workspace id] [--question id] [--limit 25]>",
                Summary: "Record or list non-destructive AI critiques for review questions.",
                Description: "Persists structured AI evaluations (score, matched/missed keyPoints, suggested outcome, critiqueMarkdown) without mutating raw learner ReviewLog history.\n'add' accepts a single JSON object or JSON array of feedback objects from a file or stdin ('-').",
                Options:
                [
                    new("--workspace <id>", "Filter listed feedback to a single session ID."),
                    new("--question <id>", "Filter listed feedback to a single question ID."),
                    new("--limit <n>", "Maximum feedback entries to list (default 25, range 1..200).")
                ],
                Examples:
                [
                    "mby review feedback add ./feedback.json --json",
                    "mby review feedback list --workspace Session_2026... --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "question", "limit" },
                MinArgs: 1,
                MaxArgs: 2),
            ["dashboard"] = new(
                Usage: "review dashboard [--workspace id] [--days 30] [--leech-threshold 4]",
                Summary: "Return study analytics, forecast, mastery, and weak-card metrics.",
                Description: "Returns spaced-repetition KPIs, a 14-day review forecast, accuracy trend, topic mastery, weak cards, and exam targets.\nOptionally scope to a single session ID or custom rolling day window.",
                Options:
                [
                    new("--workspace <id>", "Filter dashboard metrics to one session ID."),
                    new("--days <n>", "Rolling history window in days (default 30, range 1..3650)."),
                    new("--leech-threshold <n>", "Lapse count threshold for flagging leech cards (default 4, range 1..50).")
                ],
                Examples:
                [
                    "mby review dashboard --json",
                    "mby review dashboard --workspace Session_2026... --days 14 --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "days", "leech-threshold" }),
            ["build"] = new(
                Usage: "review build [--cram] [options]",
                Summary: "Compile a due review or cram deck into a standalone WebApp.",
                Description: "Builds an interactive review WebApp from due spaced-repetition questions (or weakest/leech questions when --cram is set).\nReturns the output WebApp directory and included question count.",
                Options:
                [
                    new("--cram", "Build a non-destructive cram deck from weakest/leech items instead of due items."),
                    new("--limit <n>", "Maximum questions to include (default 30, range 1..500)."),
                    new("--workspace <id>", "Restrict the deck to one session ID."),
                    new("--kind <type>", "Restrict a standard review deck to one question type."),
                    new("--leeches-only", "Restrict a --cram deck to flagged leech questions."),
                    new("--prune-orphans", "Remove review entries whose source session or question no longer exists."),
                    new("-o, --out <dir>", "Output directory for the built review WebApp."),
                    new("--all-themes", "Include all 4 themes (berry, light, dark, paper)."),
                    new("--theme <name>", "Set the default theme (berry, light, dark, or paper).")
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
                Usage: "review export [--cram] [options]",
                Summary: "Export a due review or cram deck as a portable .mbypkg archive.",
                Description: "Packages due spaced-repetition questions (or weakest/leech questions with --cram) into a portable .mbypkg file for desktop or Android.\nReturns the exported package path and included question count.",
                Options:
                [
                    new("--platform <p>", "Target platform: 'desktop' (default) or 'android'."),
                    new("--cram", "Export a cram deck from weakest/leech items instead of due items."),
                    new("-o, --out <path>", "Output .mbypkg file path or destination directory."),
                    new("--limit <n>", "Maximum questions to include (default 30, range 1..500)."),
                    new("--workspace <id>", "Restrict the deck to one session ID."),
                    new("--kind <type>", "Restrict a standard review deck to one question type."),
                    new("--leeches-only", "Restrict a --cram deck to flagged leech questions."),
                    new("--prune-orphans", "Remove review entries whose source session or question no longer exists."),
                    new("--include-layout", "Include custom layout styling settings in the exported package.")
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
            Summary: "Ingest study attempt reports, view analytics, and build or export review decks.",
            Description: "Imports completed study attempt reports (*.analysis.json), surfaces weak-question insights and analytics KPIs, and generates spaced-repetition or cram decks as WebApps or .mbypkg archives.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        AnalyzeWebAppHandler analyzeHandler,
        GetAnalyticsDashboardHandler dashboardHandler,
        BuildReviewDeckWorkflow buildReviewDeckWorkflow,
        BuildCramDeckWorkflow buildCramDeckWorkflow,
        HydrateReviewInsightsWorkflow hydrateInsightsWorkflow,
        RecordReviewFeedbackHandler recordFeedbackHandler,
        ListReviewFeedbackHandler listFeedbackHandler,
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

                case "insights":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: review insights [--workspace id|path] [--kind type] [--limit 15] [--leeches-only] [--prompt]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 200, 15, out int top, out int? topErr))
                        return topErr!.Value;

                    var res = await hydrateInsightsWorkflow.HandleAsync(
                        new HydrateReviewInsightsQuery(workspaceFilter, top, leechesOnly, QuestionKindFilter: kindFilter),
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

                case "feedback":
                    return await HandleFeedbackAsync(context);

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
                        $"Unknown review subcommand '{sub}'. Use 'ingest', 'insights', 'feedback', 'dashboard', 'build', or 'export'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleFeedbackAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review feedback <add <file|-> | list [--workspace id] [--question id] [--limit 25]>", context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            if (action == "list")
            {
                if (context.PositionalArgs.Count != 2)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review feedback list [--workspace id] [--question id] [--limit 25]", context.GlobalOptions.Json);

                if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 200, 25, out int limit, out int? limErr))
                    return limErr!.Value;

                var wsFilter = context.GetTrimmedOptionValue("workspace");
                var qFilter = context.GetTrimmedOptionValue("question");
                var res = await listFeedbackHandler.HandleAsync(new ListReviewFeedbackQuery(wsFilter, qFilter, limit), context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var items = res.Value;
                CliCommandHelpers.WriteOutput(
                    context,
                    new { count = items.Count, items },
                    $"Found {items.Count} review feedback entry(ies).");
                return ExitCodes.Success;
            }

            if (action == "add")
            {
                if (context.PositionalArgs.Count != 3)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review feedback add <file|->", context.GlobalOptions.Json);

                var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[2]);
                if (errExit is not null) return errExit.Value;

                string rawJson = inlineJson ?? await File.ReadAllTextAsync(filePath!, context.CancellationToken);
                List<RecordReviewFeedbackCommand> commands;
                try
                {
                    using var doc = JsonDocument.Parse(rawJson);
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    opts.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        commands = JsonSerializer.Deserialize<List<RecordReviewFeedbackCommand>>(rawJson, opts) ?? [];
                    }
                    else if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        var single = JsonSerializer.Deserialize<RecordReviewFeedbackCommand>(rawJson, opts);
                        commands = single is not null ? [single] : [];
                    }
                    else
                    {
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidJson", "Feedback input must be a JSON object or JSON array.", context.GlobalOptions.Json);
                    }
                }
                catch (JsonException ex)
                {
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidJson", $"Invalid feedback JSON: {ex.Message}", context.GlobalOptions.Json);
                }

                if (commands.Count == 0)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Feedback input contained no items.", context.GlobalOptions.Json);

                var saved = new List<ReviewFeedbackRecord>(commands.Count);
                foreach (var cmd in commands)
                {
                    var res = await recordFeedbackHandler.HandleAsync(cmd, context.CancellationToken);
                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    saved.Add(res.Value);
                }

                CliCommandHelpers.WriteOutput(
                    context,
                    new { addedCount = saved.Count, items = saved },
                    $"Recorded {saved.Count} review feedback entry(ies).");
                return ExitCodes.Success;
            }

            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown feedback action '{action}'. Use 'add' or 'list'.", context.GlobalOptions.Json);
        }

        private async Task<int> HandleIngestAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby review ingest <file|dir|-> [--update-schedule-on-cram]", context.GlobalOptions.Json);

            var ingestTarget = context.PositionalArgs[1];
            bool updateScheduleOnCram = context.HasFlag("update-schedule-on-cram");

            if (!string.Equals(ingestTarget, "-", StringComparison.Ordinal) && Directory.Exists(ingestTarget))
                return await HandleIngestFolderAsync(context, ingestTarget, updateScheduleOnCram);

            var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, ingestTarget);
            if (errExit is not null) return errExit.Value;

            if (reportTargetValidator is not null)
            {
                var targetCheck = await reportTargetValidator.ValidateFileOrInlineAsync(filePath, inlineJson, context.CancellationToken);
                if (!targetCheck.IsSuccess)
                    return targetCheck.ToExitCode(context.Console, context.GlobalOptions.Json);
            }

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
    }
}
