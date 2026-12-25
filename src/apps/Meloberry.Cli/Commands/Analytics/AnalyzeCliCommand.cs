using Meloberry.Application.Analytics;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class AnalyzeCliCommand : CliCommand
{
    private const string UsageText = "analyze [webDir|report.json] [--all] [--live] [--ingest file|dir|-] [--update-schedule-on-cram] [--no-wait]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "all", "live", "no-wait", "update-schedule-on-cram" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "ingest" };

    public AnalyzeCliCommand()
        : base(new CommandDescriptor(
            Verb: "analyze",
            Usage: UsageText,
            Description: "Ingests single/folder study telemetry JSON (--ingest), captures live telemetry (--live), or analyzes saved *.analysis.json session reports.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Pass '<webDir> --ingest <file|->' to save into <webDir>/reports/ + SRS schedule, or '--ingest <file|dir|->' (no webDir) for standalone/folder batch SRS ingestion. For WebApp QA, use 'mby verify'.",
            OptionsHelp:
            [
                "--ingest <file|dir|->     Ingest a report JSON file, stdin ('-'), or folder of *.analysis.json reports into SRS schedule.",
                "--update-schedule-on-cram Also update SRS intervals when ingesting cram-mode telemetry reports.",
                "--live                    Start preview server + /api/analysis receiver to save runtime session telemetry.",
                "--all                     Aggregate all saved *.analysis.json telemetry files in <webDir>/reports.",
                "--no-wait                 Exit immediately after printing URL in --live mode."
            ],
            Examples:
            [
                "mby analyze ./study_web --ingest - --json",
                "mby analyze --ingest ./exported_reports --json",
                "mby analyze ./study_web --live --no-wait --json",
                "mby analyze ./study_web --all --json"
            ]))
    {
    }

    public sealed class Handler(
        AnalyzeWebAppHandler useCase,
        ILocalPreviewHost previewHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            var ingestTarget = context.GetOptionValue("ingest");
            bool updateScheduleOnCram = context.HasFlag("update-schedule-on-cram");

            if (!string.IsNullOrWhiteSpace(ingestTarget))
            {
                if (context.PositionalArgs.Count > 1)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

                // Folder batch ingest: --ingest <dir>
                if (!string.Equals(ingestTarget, "-", StringComparison.Ordinal) && Directory.Exists(ingestTarget))
                {
                    return await HandleIngestFolderAsync(context, ingestTarget, updateScheduleOnCram);
                }

                var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, ingestTarget);
                if (errExit is not null) return errExit.Value;

                // Standalone ingest (no WebApp dir)
                if (context.PositionalArgs.Count == 0)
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

                // WebApp-scoped ingest (saves into <webDir>/reports/ + updates SRS)
                var webDir = context.PositionalArgs[0];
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
                        completedAtUtc = saved.Report.CompletedAtUtc
                    }
                    : saved;
                CliCommandHelpers.WriteOutput(
                    context,
                    savedPayload,
                    $"Saved analysis report '{saved.JsonPath}' and summary '{saved.MarkdownPath}'.");
                return ExitCodes.Success;
            }

            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var targetPath = context.PositionalArgs[0];
            if (context.HasFlag("live"))
                return await previewHost.ServeForLiveAnalysisAsync(targetPath, context.Console, context.HasFlag("no-wait"), context.GlobalOptions.Json, context.GlobalOptions.Quiet, context.CancellationToken);

            var analyzeRes = await useCase.HandleAsync(new AnalyzeWebAppQuery(targetPath, context.HasFlag("all")), context.CancellationToken);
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

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Folder ingest complete ({fullFolder}): scanned={distinctFiles.Count}, imported={imported}, duplicates={duplicates}, failed={failed}.");
            return ExitCodes.Success;
        }
    }
}
