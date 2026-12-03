using System.Text;
using System.Text.Json;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Quizzes;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;

namespace Meloberry.Cli.Commands;

public sealed class GetCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase) { "view", "out" };

    public GetCliCommand()
        : base(new CommandDescriptor(
            Verb: "get",
            Usage: "get <addr> [--view outline|full|ids|spec|markdown] [-o dir]",
            Description: "Inspects an entity by ID, path (#c1.b2), or #ref (defaults to compact outline).",
            HandlerType: typeof(Handler),
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Target entity must exist (direct ID, <wsId>#c<n>[.b<m>|.q<m>], <setId>#q<m>, or <wsId>#<ref>).",
            OptionsHelp:
            [
                "--view <mode>   Output verbosity: 'outline' (default), 'full', 'ids', 'spec' (canonical JSON), or 'markdown' (Modular Markdown).",
                "-o, --out <dir> Optional output directory when --view markdown is used (writes files and referenced assets)."
            ],
            Examples:
            [
                "mby get Session_2026... --json",
                "mby get Session_2026...#c1 --view full --json",
                "mby get Session_2026... --view spec --json",
                "mby get Session_2026... --view markdown -o ./exported_md --json",
                "mby get Session_2026... --view ids --json"
            ]))
    {
    }

    public sealed class Handler(InspectEntityHandler useCase) : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: get <addr> [--view outline|full|ids|spec|markdown] [-o dir]", context.GlobalOptions.Json));

            var rawView = context.GetOptionValue("view") ?? "outline";
            InspectViewMode view;
            switch (rawView.Trim().ToLowerInvariant())
            {
                case "outline": view = InspectViewMode.Outline; break;
                case "full": view = InspectViewMode.Full; break;
                case "ids": view = InspectViewMode.Ids; break;
                case "spec": view = InspectViewMode.Spec; break;
                case "markdown":
                case "md":
                    view = InspectViewMode.Markdown; break;
                default:
                    return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --view '{rawView}'. Use 'outline', 'full', 'ids', 'spec', or 'markdown'.", context.GlobalOptions.Json));
            }

            return CliCommandHelpers.FinishAsync(
                context,
                useCase.HandleAsync(new InspectEntityQuery(context.PositionalArgs[0], view, context.GetOptionValue("out")), context.CancellationToken),
                FormatHuman);
        }

        private static string FormatHuman(InspectEntityResponse r)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{r.EntityKind}] {r.Id} ({r.View})");
            if (r.MarkdownFiles is { Count: > 0 })
            {
                foreach (var (name, content) in r.MarkdownFiles)
                {
                    sb.AppendLine($"=== {name} ===");
                    sb.AppendLine(content.TrimEnd());
                }
                if (!string.IsNullOrWhiteSpace(r.WrittenDirectory))
                    sb.AppendLine($"Written to: {r.WrittenDirectory}");
                return sb.ToString().TrimEnd();
            }
            if (r.Spec is not null)
            {
                sb.AppendLine(r.Spec.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return sb.ToString().TrimEnd();
            }
            if (!string.IsNullOrWhiteSpace(r.Name)) sb.AppendLine($"  Name: {r.Name}");
            if (r.Components is not null)
            {
                foreach (var c in r.Components)
                    AppendComponent(sb, c, "  ");
            }
            else if (r.Component is not null)
            {
                AppendComponent(sb, r.Component, "  ");
            }
            else if (r.ArticleBlock is not null)
            {
                AppendBlock(sb, r.ArticleBlock, "  ");
            }
            else if (r.Questions is not null)
            {
                foreach (var q in r.Questions)
                    AppendQuestion(sb, q, "  ");
            }
            else if (r.Question is not null)
            {
                AppendQuestion(sb, r.Question, "  ");
            }
            return sb.ToString().TrimEnd();
        }

        private static void AppendComponent(StringBuilder sb, InspectComponentDto c, string indent)
        {
            var refPart = c.Ref is null ? string.Empty : $" #{c.Ref}";
            var titlePart = string.IsNullOrWhiteSpace(c.Title) ? string.Empty : $" \"{c.Title}\"";
            sb.AppendLine($"{indent}#{c.Path} {c.Id} [{c.Kind}{(c.QuizType is null ? "" : ":" + c.QuizType)}]{refPart}{titlePart}");
            if (c.ArticleBlocks is not null)
                foreach (var b in c.ArticleBlocks) AppendBlock(sb, b, indent + "  ");
            if (c.Questions is not null)
                foreach (var q in c.Questions) AppendQuestion(sb, q, indent + "  ");
        }

        private static void AppendBlock(StringBuilder sb, InspectArticleBlockDto b, string indent)
        {
            var refPart = b.Ref is null ? string.Empty : $" #{b.Ref}";
            var preview = b.Snippet ?? b.TextContent ?? b.ImagePath ?? b.PayloadJson ?? string.Empty;
            sb.AppendLine($"{indent}#{b.Path} {b.Id} [{b.Kind}]{refPart} {preview}".TrimEnd());
        }

        private static void AppendQuestion(StringBuilder sb, InspectQuestionDto q, string indent)
        {
            var refPart = q.Ref is null ? string.Empty : $" #{q.Ref}";
            var preview = q.Snippet ?? q.Text ?? q.Front?.Text ?? q.PayloadJson ?? string.Empty;
            sb.AppendLine($"{indent}#{q.Path} {q.Id} [{q.Type}]{refPart} {preview}".TrimEnd());
        }
    }
}

public sealed class LsCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase) { "all", "web" };

    public LsCliCommand()
        : base(new CommandDescriptor(
            Verb: "ls",
            Usage: "ls [directory] [--all|--web]",
            Description: "Lists discovered study workspaces in CWD + .meloberry/workspaces (or compiled WebApp bundles with --web).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            Prerequisites: "Scans [directory] (or CWD + .meloberry/workspaces when omitted); pass --all for global workspaces or --web for compiled WebApp bundles.",
            OptionsHelp:
            [
                "--all   List all workspaces registered globally in app_settings.db across all directories.",
                "--web   Discover compiled WebApp directories (containing index.html + app.js) and report telemetry counts."
            ],
            Examples:
            [
                "mby ls --json",
                "mby ls ./custom_dir --json",
                "mby ls ./workspace --web --json",
                "mby ls --all --json"
            ]))
    {
    }

    public sealed class Handler(ListWorkspacesHandler useCase) : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 1)
                return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: ls [directory] [--all|--web]", context.GlobalOptions.Json));

            var dir = context.PositionalArgs.Count == 1 ? context.PositionalArgs[0] : null;
            if (context.HasFlag("web"))
            {
                return CliCommandHelpers.FinishAsync(
                    context,
                    useCase.DiscoverWebAppsAsync(dir, context.CancellationToken),
                    items => items.Count == 0
                        ? "No compiled WebApps found."
                        : string.Join(Environment.NewLine, items.Select(x => $"{x.Name} | reports:{x.ReportCount} | latest:{x.LatestCompletedAtUtc ?? "none"} | {x.Path}")));
            }

            bool includeAll = context.HasFlag("all");
            return CliCommandHelpers.FinishAsync(
                context,
                useCase.HandleAsync(new ListWorkspacesQuery(dir, includeAll), context.CancellationToken),
                items => items.Count == 0
                    ? "No workspaces found."
                    : string.Join(Environment.NewLine, items.Select(x => $"{x.Id} | {x.Kind} ({x.SubType}) | items:{x.ItemCount} | {x.StorageDirectory}")));
        }
    }
}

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

                string? blueprintFile = null;
                string? inlineBlueprint = null;
                var rawBlueprint = context.GetOptionValue("blueprint");
                if (!string.IsNullOrWhiteSpace(rawBlueprint))
                {
                    var (fp, ij, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, rawBlueprint);
                    if (errExit is not null) return errExit.Value;
                    blueprintFile = fp;
                    inlineBlueprint = ij;
                }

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
