using Meloberry.Application.Verification;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed class VerifyCliCommand : CliCommand
{
    private const string UsageText = "verify <webDir|out.html> [--static-only] [--timeout 30]";
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "static-only" };
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "timeout" };

    public VerifyCliCommand()
        : base(new CommandDescriptor(
            Verb: "verify",
            Usage: UsageText,
            Description: "Verifies a compiled study WebApp statically or via zero-touch headless Edge/Chrome CDP inspection.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "For headless mode: Microsoft Edge or Google Chrome installed (or MBY_BROWSER_PATH set). Pass --static-only for offline file/asset checks without a browser.",
            OptionsHelp:
            [
                "--static-only    Verify HTML/JS/CSS, DATA JSON, and referenced local image assets on disk without launching a browser.",
                "--timeout <n>    Timeout in seconds for headless CDP verification (default 30, range 5..180)."
            ],
            Examples:
            [
                "mby verify ./study_web --json",
                "mby verify ./study_web --static-only --json",
                "mby verify ./study_portable.html --static-only --json"
            ]))
    {
    }

    public sealed class Handler(VerifyWebAppHandler verifyUseCase) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseTimeoutOption(context, out int timeout, out int? timeoutErr))
                return timeoutErr!.Value;

            var targetPath = context.PositionalArgs[0];
            bool staticOnly = context.HasFlag("static-only");

            var verRes = await verifyUseCase.HandleAsync(new VerifyWebAppCommand(targetPath, staticOnly, timeout), context.CancellationToken);
            if (!verRes.IsSuccess) return verRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var report = verRes.Value;
            var summary = $"Verify {(report.Passed ? "PASSED" : "FAILED")} ({report.Engine}): slides={report.SlidesChecked}, images={report.ImagesChecked}, consoleErrors={report.ConsoleErrors.Count}, brokenAssets={report.BrokenAssets.Count}, overflow={report.OverflowIssues.Count}, katexErrors={report.KatexErrors.Count}";

            if (!report.Passed)
            {
                if (context.GlobalOptions.Json)
                {
                    return Result.Failure(new Error(
                        "Verify.Failed",
                        summary,
                        ErrorType.Validation,
                        Hint: string.IsNullOrWhiteSpace(report.ReportPath) ? null : $"Inspect verification details at '{report.ReportPath}'.",
                        Data: report)).ToExitCode(context.Console, json: true);
                }

                context.Console.Error.WriteLine(summary);
                return ExitCodes.ValidationError;
            }

            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    report.Passed,
                    report.Engine,
                    report.SlidesChecked,
                    report.ImagesChecked,
                    consoleErrors = report.ConsoleErrors.Count,
                    brokenAssets = report.BrokenAssets.Count,
                    overflowIssues = report.OverflowIssues.Count,
                    katexErrors = report.KatexErrors.Count
                }
                : report;
            CliCommandHelpers.WriteOutput(context, payload, summary);
            return ExitCodes.Success;
        }
    }
}
