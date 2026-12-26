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
    private const string UsageText = "check <session|draft> [args...]";
    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["session"] = new(
                Usage: "check session [addr] [--session id]",
                Description: "Runs mandatory lint validation on a persisted workspace session or '#' sub-entity (<id>#c1, <id>#c1.b1, <id>#c1.q1, <id>#<refKey>) (exits 2 on errors).",
                OptionsHelp: ["--session <id>  Target managed session ID (auto-detected from .meloberry-session if present)."],
                Examples:
                [
                    "mby check session Session_2026... --quiet --json",
                    "mby check session Session_2026...#c1 --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "session" }),
            ["draft"] = new(
                Usage: "check draft [--readiness] [--workspace dir] [--session id] [--blueprint file|-]",
                Description: "Runs full completeness + content lint gate on a workspace draft or canonical session.json (exits 2 on errors unless --readiness is passed).",
                OptionsHelp:
                [
                    "--readiness           Always exit 0 with the structured readiness report instead of failing with exit 2.",
                    "--workspace <dir>     Target workspace directory (defaults to CWD or .meloberry-session pointer).",
                    "--session <id>        Target managed session ID.",
                    "--blueprint <file|->  Draft blueprint or canonical session.json file path, or '-' (stdin)."
                ],
                Examples:
                [
                    "mby check draft --workspace ./my_ws --json",
                    "mby check draft --readiness --workspace ./my_ws --json",
                    "mby check draft --blueprint ./session.json --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "readiness" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "session", "blueprint" })
        };

    public CheckCliCommand()
        : base(new CommandDescriptor(
            Verb: "check",
            Usage: UsageText,
            Description: "Runs lint validation on a persisted session ('check session') or evaluates & lints a workspace draft / session.json ('check draft').",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "readiness" },
            AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "session", "blueprint" },
            Prerequisites: "Use 'check session <addr>' to lint a persisted session, or 'check draft [--readiness]' to lint a workspace draft or session.json.",
            Examples:
            [
                "mby check session Session_2026... --quiet --json",
                "mby check draft --workspace ./my_ws --json",
                "mby check draft --readiness --workspace ./my_ws --json",
                "mby check draft --blueprint ./session.json --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        LintHandler useCase,
        CheckDraftReadinessHandler readinessHandler,
        ManagedSessionResolver sessionResolver,
        IWorkspaceRepository workspaceRepository) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            if (sub == "draft")
            {
                if (context.PositionalArgs.Count > 1)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby check draft [--readiness] [--workspace dir] [--session id] [--blueprint file|-]", context.GlobalOptions.Json);

                bool readinessOnly = context.HasFlag("readiness");
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "workspace", out var targetWorkspace, out var wsEmptyErr))
                    return wsEmptyErr!.Value;
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "session", out var explicitSession, out var sessEmptyErr))
                    return sessEmptyErr!.Value;
                if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "blueprint", out var rawBlueprint, out var bpEmptyErr))
                    return bpEmptyErr!.Value;

                bool hasWorkspace = targetWorkspace is not null;
                bool hasSession = explicitSession is not null;
                bool hasBlueprint = rawBlueprint is not null;
                if ((hasSession && hasWorkspace) || (hasSession && hasBlueprint))
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        "Cannot combine '--session' with '--workspace' or '--blueprint'. Specify a single draft target.",
                        context.GlobalOptions.Json);
                }
                if (hasBlueprint && hasWorkspace)
                {
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        "Cannot combine '--blueprint' with '--workspace'. Specify either '--blueprint <file|->' or '--workspace <dir>'.",
                        context.GlobalOptions.Json);
                }

                var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
                if (errExit is not null) return errExit.Value;

                if (!string.IsNullOrWhiteSpace(explicitSession))
                {
                    var resolved = await sessionResolver.ResolveTargetSessionAsync(explicitSession, workingDirectory: null, context.CancellationToken);
                    if (!resolved.IsSuccess)
                        return resolved.ToExitCode(context.Console, context.GlobalOptions.Json);
                    targetWorkspace = resolved.Value.StorageDirectory;
                }
                else if (string.IsNullOrWhiteSpace(targetWorkspace) && string.IsNullOrWhiteSpace(blueprintFile) && inlineBlueprint is null)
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
                if (!readinessOnly && !reportVal.IsReady)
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

            if (sub != "session")
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown check subcommand '{sub}'. Use 'session' or 'draft'.",
                    context.GlobalOptions.Json);
            }

            string targetAddr;
            if (context.PositionalArgs.Count == 2)
            {
                targetAddr = context.PositionalArgs[1];
            }
            else if (context.PositionalArgs.Count == 1 &&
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
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby check session [addr] [--session id]", context.GlobalOptions.Json);
            }

            var result = await useCase.HandleAsync(
                new LintCommand(targetAddr, context.GlobalOptions.Quiet, context.GlobalOptions.Verbose),
                context.CancellationToken);
            if (!result.IsSuccess)
            {
                if (result.Error?.Code == "Lint.TargetNotFound")
                {
                    var baseSessionId = targetAddr.Split('#')[0].Trim();
                    var cat = await workspaceRepository.GetCatalogEntryAsync(baseSessionId, context.CancellationToken);
                    if (cat is not null && string.Equals(cat.Status, "Draft", StringComparison.OrdinalIgnoreCase))
                    {
                        return Result.Failure(new Error(
                            "Session.NotPublished",
                            $"Session '{baseSessionId}' is still a draft and has not been finalized yet.",
                            ErrorType.Validation,
                            Hint: "Run 'mby draft finalize' first, or use 'mby check draft'."))
                            .ToExitCode(context.Console, context.GlobalOptions.Json);
                    }
                }
                return result.ToExitCode(context.Console, context.GlobalOptions.Json);
            }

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
