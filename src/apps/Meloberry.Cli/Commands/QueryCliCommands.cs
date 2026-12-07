using System.Text;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;

namespace Meloberry.Cli.Commands;

public sealed class CheckCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "readiness" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "workspace", "blueprint" };

    public CheckCliCommand()
        : base(new CommandDescriptor(
            Verb: "check",
            Usage: "check <addr> [--quiet] [--verbose] | check --readiness [--workspace dir] [--blueprint file|-]",
            Description: "Runs mandatory lint validation on a workspace/sub-entity, or evaluates Direct-build draft readiness (--readiness).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Target workspace or sub-entity must exist for lint (exits 2 on lint errors). For --readiness, inspects workspace draft or --blueprint JSON and exits 0 with isReady true/false.",
            OptionsHelp:
            [
                "--quiet               Omit empty issues array when lint is clean.",
                "--verbose             Include full issue details.",
                "--readiness           Evaluate draft build readiness instead of SQLite workspace lint (always exits 0 for valid drafts).",
                "--workspace <dir>     Workspace directory for --readiness (defaults to CWD).",
                "--blueprint <file|->  Draft blueprint JSON file or '-' (stdin) for --readiness."
            ],
            Examples:
            [
                "mby check Session_2026... --quiet --json",
                "mby check --readiness --workspace ./my_ws --json",
                "mby check --readiness --blueprint - --json"
            ]))
    {
    }

    public sealed class Handler(
        LintHandler useCase,
        CheckDraftReadinessHandler readinessHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.HasFlag("readiness"))
            {
                if (context.PositionalArgs.Count > 0)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Do not pass a positional <addr> when using --readiness.", context.GlobalOptions.Json);

                var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
                if (errExit is not null) return errExit.Value;

                var readinessRes = await readinessHandler.HandleAsync(
                    new CheckDraftReadinessQuery(context.GetOptionValue("workspace"), blueprintFile, inlineBlueprint),
                    context.CancellationToken);
                if (!readinessRes.IsSuccess)
                    return readinessRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                CliCommandHelpers.WriteOutput(context, readinessRes.Value, FormatReadiness(readinessRes.Value));
                return ExitCodes.Success;
            }

            if (context.NamedOptions.ContainsKey("workspace") || context.NamedOptions.ContainsKey("blueprint"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Options '--workspace' and '--blueprint' on 'check' require '--readiness'.", context.GlobalOptions.Json);

            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: check <addr> | check --readiness [--workspace dir] [--blueprint file|-]", context.GlobalOptions.Json);

            var result = await useCase.HandleAsync(
                new LintCommand(context.PositionalArgs[0], context.GlobalOptions.Quiet, context.GlobalOptions.Verbose),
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

        private static string FormatReadiness(DraftReadinessReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Readiness: {(report.IsReady ? "READY" : "INCOMPLETE")} ({report.FilledSpecs}/{report.TotalSpecs} filled, {report.MissingSpecs} missing, {report.InvalidSpecs} invalid)");
            foreach (var comp in report.Components)
            {
                sb.AppendLine($"  {comp.Title} [{comp.ComponentId}]: {comp.FilledSpecs}/{comp.TotalSpecs} {(comp.IsReady ? "ready" : "incomplete")}");
                foreach (var spec in comp.Specs.Where(s => !s.IsFilled))
                    sb.AppendLine($"    - missing {spec.SpecId} ({spec.Topic}): {spec.Reason}");
                foreach (var spec in comp.Specs.Where(s => s.IsFilled && !s.IsValid))
                    sb.AppendLine($"    - [INVALID] {spec.SpecId} ({spec.Topic}) [{spec.ValidationErrorCode}]: {spec.Reason}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
