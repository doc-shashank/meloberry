using Meloberry.Application.Analytics;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class AnalyzeCliCommand : CliCommand
{
    private const string UsageText = "analyze <ingest|live|report> [args...]";
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["ingest"] = new(
                Usage: "analyze ingest <file|dir|-> [webDir] [--update-schedule-on-cram]",
                Description: "Validates and ingests a report JSON file, stdin ('-'), or folder of *.analysis.json reports into the SRS schedule (and into <webDir>/reports/ when webDir is supplied).",
                OptionsHelp: ["--update-schedule-on-cram  Also update SRS intervals when ingesting cram-mode telemetry reports."],
                Examples:
                [
                    "mby analyze ingest - ./study_web --json",
                    "mby analyze ingest ./exported_reports --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "update-schedule-on-cram" },
                AllowedValueOptions: EmptySet),
            ["live"] = new(
                Usage: "analyze live <webDir> [--no-wait]",
                Description: "Starts a preview server + /api/analysis receiver to record live session telemetry.",
                OptionsHelp: ["--no-wait  Exit immediately after printing the preview URL."],
                Examples: ["mby analyze live ./study_web --no-wait --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "no-wait" },
                AllowedValueOptions: EmptySet),
            ["report"] = new(
                Usage: "analyze report <webDir|report.json> [--all]",
                Description: "Summarizes saved *.analysis.json session telemetry from a report file or WebApp directory.",
                OptionsHelp: ["--all  Aggregate all saved *.analysis.json telemetry files in <webDir>/reports."],
                Examples: ["mby analyze report ./study_web --all --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: EmptySet)
        };

    public AnalyzeCliCommand()
        : base(new CommandDescriptor(
            Verb: "analyze",
            Usage: UsageText,
            Description: "Ingests study telemetry JSON ('ingest'), captures live telemetry ('live'), or summarizes saved *.analysis.json reports ('report').",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all", "no-wait", "update-schedule-on-cram" },
            AllowedValueOptions: EmptySet,
            Prerequisites: "Subcommands: 'ingest <file|dir|-> [webDir]', 'live <webDir>', 'report <webDir|report.json>'. For WebApp QA, use 'mby verify'.",
            Examples:
            [
                "mby analyze ingest - ./study_web --json",
                "mby analyze ingest ./exported_reports --json",
                "mby analyze live ./study_web --no-wait --json",
                "mby analyze report ./study_web --all --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        AnalyzeWebAppHandler useCase,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            switch (sub)
            {
                case "ingest":
                {
                    if (context.PositionalArgs.Count is < 2 or > 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby analyze ingest <file|dir|-> [webDir] [--update-schedule-on-cram]", context.GlobalOptions.Json);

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

                    if (context.PositionalArgs.Count == 2)
                    {
                        var standaloneRes = await useCase.IngestStandaloneAsync(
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
                    var savedRes = await useCase.IngestAsync(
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

                case "live":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby analyze live <webDir> [--no-wait]", context.GlobalOptions.Json);

                    return await previewHost.ServeForLiveAnalysisAsync(
                        context.PositionalArgs[1],
                        context.Console,
                        context.HasFlag("no-wait"),
                        context.GlobalOptions.Json,
                        context.GlobalOptions.Quiet,
                        context.CancellationToken);
                }

                case "report":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby analyze report <webDir|report.json> [--all]", context.GlobalOptions.Json);

                    var analyzeRes = await useCase.HandleAsync(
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

                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown analyze subcommand '{sub}'. Use 'ingest', 'live', or 'report'.",
                        context.GlobalOptions.Json);
            }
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
                var res = await useCase.IngestStandaloneAsync(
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
