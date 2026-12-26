using System.Text;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed class TaxonomyCliCommand : CliCommand
{
    private const string UsageText = "taxonomy <list|prune-orphans> [args...]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = new(
                Usage: "taxonomy list [--subject name] [--status active|orphaned|all]",
                Description: "Lists registered Subjects and their scoped Topics with active session counts and orphan status. Always inspect this before creating a new session so existing canonical names are reused.",
                OptionsHelp:
                [
                    "--subject <name>             Filter to a specific Subject (case-insensitive).",
                    "--status <active|orphaned|all> Filter by status (default: all)."
                ],
                Examples:
                [
                    "mby taxonomy list --json",
                    "mby taxonomy list --subject \"Biology\" --json",
                    "mby taxonomy list --status active --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subject", "status" }),
            ["prune-orphans"] = new(
                Usage: "taxonomy prune-orphans",
                Description: "Deletes all orphaned Subjects and Topics that are no longer referenced by any session.",
                Examples: ["mby taxonomy prune-orphans --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet)
        };

    public TaxonomyCliCommand()
        : base(new CommandDescriptor(
            Verb: "taxonomy",
            Usage: UsageText,
            Description: "Inspects and manages canonical Study Subjects and Subject-scoped Topics.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            Prerequisites: "Run 'mby taxonomy list --json' before 'mby session create --subject \"...\" --topic \"...\"' so AI agents reuse existing Subject and Topic names instead of creating duplicates.",
            Subcommands: SubcommandDocs))
    {
    }

    public sealed class Handler(
        ListTaxonomyHandler listHandler,
        PruneOrphanTaxonomyHandler pruneHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            return sub switch
            {
                "list" => await HandleListAsync(context),
                "prune-orphans" => await HandlePruneAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown taxonomy subcommand '{sub}'. Use 'list' or 'prune-orphans'.",
                    context.GlobalOptions.Json)
            };
        }

        private async Task<int> HandleListAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: taxonomy list [--subject name] [--status active|orphaned|all]",
                    context.GlobalOptions.Json);

            var subjectFilter = context.GetOptionValue("subject");
            var statusFilter = context.GetOptionValue("status");
            var res = await listHandler.HandleAsync(
                new ListTaxonomyQuery(SubjectFilter: subjectFilter, StatusFilter: statusFilter),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var subjects = res.Value;
            object payload = new
            {
                subjectCount = subjects.Count,
                topicCount = subjects.Sum(s => s.Topics.Count),
                subjects
            };

            CliCommandHelpers.WriteOutput(context, payload, FormatTaxonomy(subjects));
            return ExitCodes.Success;
        }

        private async Task<int> HandlePruneAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: taxonomy prune-orphans",
                    context.GlobalOptions.Json);

            var res = await pruneHandler.HandleAsync(context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var r = res.Value;
            CliCommandHelpers.WriteOutput(
                context,
                r,
                $"Pruned {r.RemovedSubjectCount} orphaned subject(s) and {r.RemovedTopicCount} orphaned topic(s).");
            return ExitCodes.Success;
        }

        private static string FormatTaxonomy(IReadOnlyList<TaxonomySubjectRecord> subjects)
        {
            if (subjects.Count == 0)
                return "No subjects or topics registered yet.";

            var sb = new StringBuilder();
            sb.AppendLine($"Registered taxonomy ({subjects.Count} subject(s)):");
            foreach (var s in subjects)
            {
                var statusTag = string.Equals(s.Status, TaxonomyStatus.Orphaned, StringComparison.OrdinalIgnoreCase)
                    ? " [orphaned]"
                    : string.Empty;
                sb.AppendLine($"  {s.Name}{statusTag} ({s.ActiveSessionCount} session(s))");
                foreach (var t in s.Topics)
                {
                    var tTag = string.Equals(t.Status, TaxonomyStatus.Orphaned, StringComparison.OrdinalIgnoreCase)
                        ? " [orphaned]"
                        : string.Empty;
                    sb.AppendLine($"    - {t.Name}{tTag} ({t.ActiveSessionCount} session(s))");
                }
            }
            return sb.ToString().TrimEnd();
        }
    }
}
