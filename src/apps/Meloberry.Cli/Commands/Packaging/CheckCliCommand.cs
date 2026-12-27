using System.Text;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Cli.Commands;

public sealed class CheckCliCommand : CliCommand
{
    private const string UsageText = "check [sessionId[#addr]|session.json|-] [--readiness]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "readiness" };
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    public CheckCliCommand()
        : base(new CommandDescriptor(
            Verb: "check",
            Usage: UsageText,
            Description: "Validates a managed session (or #sub-entity) or canonical session.json / stdin. Fails with exit 2 on any pending/invalid spec or lint error unless --readiness is passed.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: EmptySet,
            Prerequisites: "Omit [target] inside a checked-out workbench (.meloberry-session pointer) to check the linked session.",
            OptionsHelp:
            [
                "--readiness  Always exit 0 with the structured completeness/readiness report instead of failing with exit 2."
            ],
            Examples:
            [
                "mby check ./session.json --json",
                "mby check Session_2026... --quiet --json",
                "mby check Session_2026...#c1 --json",
                "mby check Session_2026... --readiness --json"
            ],
            MaxArgs: 1))
    {
    }

    public sealed class Handler(
        LintHandler lintHandler,
        CheckSessionReadinessHandler readinessHandler,
        ManagedSessionResolver sessionResolver) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            bool readinessOnly = context.HasFlag("readiness");
            string? rawTarget = context.PositionalArgs.Count == 1 ? context.PositionalArgs[0].Trim() : null;

            bool isStdin = string.Equals(rawTarget, "-", StringComparison.Ordinal);
            bool isSessionAddr = !string.IsNullOrWhiteSpace(rawTarget) &&
                                 rawTarget.StartsWith("Session_", StringComparison.Ordinal);
            bool hasSubAddress = isSessionAddr && rawTarget!.Contains('#', StringComparison.Ordinal);
            bool isJsonFileTarget = !string.IsNullOrWhiteSpace(rawTarget) &&
                                    !isSessionAddr &&
                                    (isStdin || rawTarget.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || File.Exists(rawTarget));

            if (isJsonFileTarget)
            {
                var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, rawTarget!);
                if (errExit is not null) return errExit.Value;

                var readinessRes = await readinessHandler.HandleAsync(
                    new CheckSessionReadinessQuery(
                        Target: filePath,
                        InlineSessionJson: inlineJson),
                    context.CancellationToken);
                if (!readinessRes.IsSuccess)
                    return readinessRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                return FinishReadinessReport(context, readinessRes.Value, readinessOnly);
            }

            if (rawTarget is not null && !isSessionAddr)
            {
                return Result.Failure(new Error(
                    "Json.FileNotFound",
                    $"Target '{rawTarget}' is neither an existing session.json file nor a valid Session_* ID.",
                    ErrorType.NotFound,
                    Hint: "Pass a Session_* ID (with optional #c1/#refKey sub-address), a path to session.json, or '-' for stdin.")).ToExitCode(context.Console, context.GlobalOptions.Json);
            }

            string targetAddr;
            if (!string.IsNullOrWhiteSpace(rawTarget))
            {
                targetAddr = rawTarget;
            }
            else
            {
                var resolved = await sessionResolver.ResolveTargetSessionAsync(null, workingDirectory: null, context.CancellationToken);
                if (!resolved.IsSuccess)
                    return resolved.ToExitCode(context.Console, context.GlobalOptions.Json);
                targetAddr = resolved.Value.SessionId;
            }

            if (readinessOnly)
            {
                if (hasSubAddress)
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        "Option '--readiness' operates on a full session or session.json, not a '#' sub-entity address.",
                        context.GlobalOptions.Json);
                }

                var readinessRes = await readinessHandler.HandleAsync(
                    new CheckSessionReadinessQuery(SessionId: targetAddr),
                    context.CancellationToken);
                if (!readinessRes.IsSuccess)
                    return readinessRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                return FinishReadinessReport(context, readinessRes.Value, readinessOnly: true);
            }

            var result = await lintHandler.HandleAsync(
                new LintCommand(targetAddr, context.GlobalOptions.Quiet, context.GlobalOptions.Verbose),
                context.CancellationToken);
            if (!result.IsSuccess)
                return result.ToExitCode(context.Console, context.GlobalOptions.Json);

            var report = result.Value;
            var lines = new List<string>
            {
                $"Check {report.TargetId}: {report.ErrorCount} error(s), {report.WarningCount} warning(s)."
            };
            lines.AddRange(report.Issues.Select(i => $"  [{i.Severity}] {i.Code} ({i.TargetId}): {i.Message}"));

            if (report.ErrorCount > 0)
            {
                if (context.GlobalOptions.Json)
                {
                    return Result.Failure(new Error(
                        "Lint.Failed",
                        $"Check {report.TargetId}: {report.ErrorCount} error(s), {report.WarningCount} warning(s).",
                        ErrorType.Validation,
                        Data: report)).ToExitCode(context.Console, json: true);
                }
                foreach (var line in lines) context.Console.Error.WriteLine(line);
                return ExitCodes.ValidationError;
            }

            CliCommandHelpers.WriteOutput(context, report, string.Join(Environment.NewLine, lines));
            return ExitCodes.Success;
        }

        private static int FinishReadinessReport(CliInvocationContext context, SessionReadinessReport reportVal, bool readinessOnly)
        {
            var jsonReport = BuildReadinessJsonPayload(reportVal, context.GlobalOptions.Verbose, context.GlobalOptions.Quiet);
            if (!readinessOnly && !reportVal.IsReady)
            {
                if (context.GlobalOptions.Json)
                {
                    return Result.Failure(new Error(
                        "Lint.Failed",
                        $"Session check failed: {reportVal.MissingSpecs} missing spec(s), {reportVal.InvalidSpecs} invalid spec(s).",
                        ErrorType.Validation,
                        Data: jsonReport)).ToExitCode(context.Console, json: true);
                }
                context.Console.Error.WriteLine(FormatReadiness(reportVal));
                return ExitCodes.ValidationError;
            }

            CliCommandHelpers.WriteOutput(context, jsonReport, FormatReadiness(reportVal));
            return ExitCodes.Success;
        }

        private static object BuildReadinessJsonPayload(SessionReadinessReport report, bool verbose, bool quiet)
        {
            if (verbose)
                return report;

            if (quiet)
            {
                return new
                {
                    report.IsReady,
                    report.TotalSpecs,
                    report.FilledSpecs,
                    report.MissingSpecs,
                    report.InvalidSpecs,
                    warningCount = report.Warnings?.Count ?? 0
                };
            }

            var incompleteComponents = report.Components
                .Where(c => !c.IsReady)
                .Select(c => new
                {
                    c.ComponentId,
                    c.Title,
                    c.Kind,
                    c.TotalSpecs,
                    c.FilledSpecs,
                    c.IsReady,
                    specs = c.Specs.Where(s => !s.IsFilled || !s.IsValid).ToList()
                })
                .ToList();

            return new
            {
                report.IsReady,
                report.TotalSpecs,
                report.FilledSpecs,
                report.MissingSpecs,
                report.InvalidSpecs,
                warnings = report.Warnings,
                issues = report.Issues,
                incompleteComponents
            };
        }

        private static string FormatReadiness(SessionReadinessReport r)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Session Readiness: {(r.IsReady ? "READY" : "INCOMPLETE")} ({r.FilledSpecs}/{r.TotalSpecs} filled, {r.MissingSpecs} missing, {r.InvalidSpecs} invalid)");
            if (r.Issues is { Count: > 0 })
            {
                foreach (var iss in r.Issues)
                    sb.AppendLine($"  ! [{iss.Code}] {iss.Path}: {iss.Message}");
            }
            foreach (var c in r.Components)
            {
                sb.AppendLine($"  - [{(c.IsReady ? "OK" : "TODO")}] {c.ComponentId} ({c.Title}): {c.FilledSpecs}/{c.TotalSpecs}");
                foreach (var s in c.Specs.Where(x => !x.IsFilled || !x.IsValid))
                    sb.AppendLine($"      * {s.SpecId} ({s.Topic}): {s.Reason ?? s.ValidationErrorCode ?? "incomplete"}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
