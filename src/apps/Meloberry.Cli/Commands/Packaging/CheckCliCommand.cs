using System.Text;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class CheckCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "readiness", "lint" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "workspace", "session", "blueprint" };

    public CheckCliCommand()
        : base(new CommandDescriptor(
            Verb: "check",
            Usage: "check <addr> [--quiet] [--verbose] | check --readiness|--lint [--workspace dir] [--blueprint file|-]",
            Description: "Runs mandatory lint validation on a persisted workspace/sub-entity, or evaluates & lints the active workspace draft (--readiness / --lint).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Target workspace or sub-entity must exist for '<addr>' lint (exits 2 on errors). '--readiness' inspects & lints the workspace draft (exits 0 with isReady/invalidSpecs). '--lint' runs the same full draft lint gate and exits 2 if any spec is missing or invalid.",
            OptionsHelp:
            [
                "--quiet               Omit empty issues/components arrays when clean.",
                "--verbose             Include full issue/component details.",
                "--readiness           Evaluate draft completeness and full content lint (always exits 0 for valid drafts).",
                "--lint                Run full content lint + completeness gate on the active workspace draft (exits 2 on any missing or invalid spec).",
                "--session <id>        Target managed session ID (auto-detected from .meloberry-session if present).",
                "--workspace <dir>     Workspace directory for --readiness / --lint (defaults to CWD or .meloberry-session pointer).",
                "--blueprint <file|->  Draft blueprint JSON file or '-' (stdin) for --readiness / --lint."
            ],
            Examples:
            [
                "mby check Session_2026... --quiet --json",
                "mby check --readiness --workspace ./my_ws --json",
                "mby check --lint --workspace ./my_ws --json",
                "mby check --readiness --blueprint - --json"
            ]))
    {
    }

    public sealed class Handler(
        LintHandler useCase,
        CheckDraftReadinessHandler readinessHandler,
        ManagedSessionResolver sessionResolver) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            bool isReadiness = context.HasFlag("readiness");
            bool isDraftLint = context.HasFlag("lint");

            if (isReadiness || isDraftLint)
            {
                var modeFlag = isDraftLint ? "--lint" : "--readiness";
                if (context.PositionalArgs.Count > 0)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Do not pass a positional <addr> when using {modeFlag}.", context.GlobalOptions.Json);

                var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
                if (errExit is not null) return errExit.Value;

                var targetWorkspace = context.GetOptionValue("workspace");
                var explicitSession = context.GetOptionValue("session");
                if (!string.IsNullOrWhiteSpace(explicitSession))
                {
                    var resolved = await sessionResolver.ResolveTargetSessionAsync(explicitSession, workingDirectory: null, context.CancellationToken);
                    if (!resolved.IsSuccess)
                        return resolved.ToExitCode(context.Console, context.GlobalOptions.Json);
                    targetWorkspace = resolved.Value.StorageDirectory;
                }
                else if (string.IsNullOrWhiteSpace(targetWorkspace))
                {
                    var pointerId = sessionResolver.TryReadPointerSessionId();
                    if (!string.IsNullOrWhiteSpace(pointerId))
                    {
                        var resolved = await sessionResolver.ResolveTargetSessionAsync(pointerId, workingDirectory: null, context.CancellationToken);
                        if (resolved.IsSuccess)
                            targetWorkspace = resolved.Value.StorageDirectory;
                    }
                }

                var readinessRes = await readinessHandler.HandleAsync(
                    new CheckDraftReadinessQuery(targetWorkspace, blueprintFile, inlineBlueprint),
                    context.CancellationToken);
                if (!readinessRes.IsSuccess)
                    return readinessRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                var reportVal = readinessRes.Value;
                var jsonReport = BuildReadinessJsonPayload(reportVal, context.GlobalOptions.Verbose, context.GlobalOptions.Quiet);
                if (isDraftLint && !reportVal.IsReady)
                {
                    if (context.GlobalOptions.Json)
                    {
                        return Result.Failure(new Error(
                            "Lint.Failed",
                            $"Draft lint failed: {reportVal.MissingSpecs} missing spec(s), {reportVal.InvalidSpecs} invalid spec(s).",
                            ErrorType.Validation,
                            Data: jsonReport)).ToExitCode(context.Console, json: true);
                    }
                    context.Console.Error.WriteLine(FormatReadiness(reportVal));
                    return ExitCodes.ValidationError;
                }

                CliCommandHelpers.WriteOutput(context, jsonReport, FormatReadiness(reportVal));
                return ExitCodes.Success;
            }

            if (context.NamedOptions.ContainsKey("workspace") || context.NamedOptions.ContainsKey("blueprint"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Options '--workspace' and '--blueprint' on 'check' require '--readiness' or '--lint'.", context.GlobalOptions.Json);

            string targetAddr;
            if (context.PositionalArgs.Count == 1)
            {
                targetAddr = context.PositionalArgs[0];
            }
            else if (context.PositionalArgs.Count == 0 &&
                     (!string.IsNullOrWhiteSpace(context.GetOptionValue("session")) ||
                      !string.IsNullOrWhiteSpace(sessionResolver.TryReadPointerSessionId())))
            {
                var resolved = await sessionResolver.ResolveTargetSessionAsync(context.GetOptionValue("session"), workingDirectory: null, context.CancellationToken);
                if (!resolved.IsSuccess)
                    return resolved.ToExitCode(context.Console, context.GlobalOptions.Json);
                targetAddr = resolved.Value.SessionId;
            }
            else
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: check <addr> | check --readiness|--lint [--session id] [--workspace dir] [--blueprint file|-]", context.GlobalOptions.Json);
            }

            var result = await useCase.HandleAsync(
                new LintCommand(targetAddr, context.GlobalOptions.Quiet, context.GlobalOptions.Verbose),
                context.CancellationToken);
            if (!result.IsSuccess) return result.ToExitCode(context.Console, context.GlobalOptions.Json);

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

        private static object BuildReadinessJsonPayload(DraftReadinessReport report, bool verbose, bool quiet)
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
                warningCount = report.Warnings?.Count ?? 0,
                warnings = report.Warnings,
                components = incompleteComponents
            };
        }

        private static string FormatReadiness(DraftReadinessReport report)
        {
            var sb = new StringBuilder();
            int warnCount = report.Warnings?.Count ?? 0;
            sb.AppendLine($"Readiness: {(report.IsReady ? "READY" : "INCOMPLETE")} ({report.FilledSpecs}/{report.TotalSpecs} filled, {report.MissingSpecs} missing, {report.InvalidSpecs} invalid, {warnCount} warning(s))");
            foreach (var comp in report.Components)
            {
                sb.AppendLine($"  {comp.Title} [{comp.ComponentId}]: {comp.FilledSpecs}/{comp.TotalSpecs} {(comp.IsReady ? "ready" : "incomplete")}");
                foreach (var spec in comp.Specs.Where(s => !s.IsFilled))
                    sb.AppendLine($"    - missing {spec.SpecId} ({spec.Topic}): {spec.Reason}");
                foreach (var spec in comp.Specs.Where(s => s.IsFilled && !s.IsValid))
                    sb.AppendLine($"    - [INVALID] {spec.SpecId} ({spec.Topic}) [{spec.ValidationErrorCode}]: {spec.Reason}");
            }
            if (report.Warnings is { Count: > 0 })
            {
                foreach (var w in report.Warnings)
                    sb.AppendLine($"  [Warning] {w.Code} ({w.ComponentId}.{w.SpecId}): {w.Message}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
