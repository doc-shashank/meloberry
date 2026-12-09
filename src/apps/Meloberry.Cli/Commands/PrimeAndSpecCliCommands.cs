using System.Text;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;

namespace Meloberry.Cli.Commands;

public sealed class PrimeCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "plain-text", "wrapper-shim"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "topics", "container", "format", "cli-prefix", "authoring-format", "workspace", "out", "mode", "blueprint"
    };

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: "prime [--workspace dir] [--format docs|card|agents-md|prompt] [--topics t1,t2|@grp] [--container session] [--mode direct|liveAgent|classicPrompt] [--blueprint file|-] [--cli-prefix cmd] [--plain-text] [-o file]",
            Description: "Exports full specification docs + mby_builder.py to the active workspace and updates AGENTS.md links (or prints compact card/prompt).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Exports docs/SDK in 'docs' mode; stateless for 'card'/'agents-md'; 'prompt' reads from --blueprint <file|-> or --workspace draft.",
            OptionsHelp:
            [
                "--topics <list|@grp>      Comma-separated topics or @group selector for --format agents-md (default: @content).",
                "--container <kind>        Target container: 'session' (default).",
                "--format <mode>           Output format: 'docs' (default), 'card', 'agents-md', or 'prompt'.",
                "--mode <workflowMode>     Prompt mode override for --format prompt: 'direct', 'liveAgent', or 'classicPrompt'.",
                "--blueprint <file|->      Draft blueprint JSON file or '-' (stdin) for --format prompt.",
                "--cli-prefix <cmd>        CLI command prefix embedded in AGENTS.md/prompt (default: 'mby').",
                "--authoring-format <fmt>  'markdownDirectory' (default), 'singleMarkdown', or 'json'.",
                "--workspace <dir>         Optional workspace path recorded in AGENTS.md or loaded for --format prompt.",
                "--wrapper-shim            Legacy flag (retained for compatibility) on --format prompt.",
                "--plain-text              Output plain text (stripped Markdown) in text mode and -o output for --format prompt.",
                "-o, --out <file>          Optional output file path for generated AGENTS.md or prompt."
            ],
            Examples:
            [
                "mby prime",
                "mby prime --json",
                "mby prime --topics mcq,flashcard,link --container session --format agents-md -o ./AGENTS.md --json",
                "mby prime --format prompt --workspace ./my_ws --mode liveAgent --json",
                "mby prime --format prompt --blueprint - --plain-text"
            ]))
    {
    }

    public sealed class Handler(GetPrimeGuideHandler useCase) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unexpected positional argument '{context.PositionalArgs[0]}' for 'prime'.", context.GlobalOptions.Json, hint: "Use '--format docs|card|agents-md|prompt' or '--topics ...'");

            var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
            if (errExit is not null) return errExit.Value;

            var topics = context.GetOptionValues("topics");
            bool plainText = context.HasFlag("plain-text");
            var query = new GetPrimeGuideQuery(
                Topics: topics.Count > 0 ? topics : null,
                Container: context.GetOptionValue("container"),
                Format: context.GetOptionValue("format") ?? "docs",
                CliPrefix: context.GetOptionValue("cli-prefix") ?? "mby",
                AuthoringFormat: context.GetOptionValue("authoring-format") ?? "markdownDirectory",
                WorkspacePath: context.GetOptionValue("workspace"),
                OutputFilePath: context.GetOptionValue("out"),
                BlueprintFilePath: blueprintFile,
                InlineBlueprintJson: inlineBlueprint,
                Mode: context.GetOptionValue("mode"),
                PlainText: plainText);

            return await CliCommandHelpers.FinishAsync(
                context,
                useCase.HandleAsync(query, context.CancellationToken),
                r => plainText ? (r.PlainText ?? r.Guide) : r.Guide);
        }
    }
}

public sealed class SpecCliCommand : CliCommand
{
    public SpecCliCommand()
        : base(new CommandDescriptor(
            Verb: "spec",
            Usage: "spec [type|@group...] [--icons] [--nested] [--templates]",
            Description: "Prints compact schemas for implemented specs (Session & Quiz Content Specs vs. Other Specs) and layout bounds.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "icons", "nested", "templates" },
            Prerequisites: $"Stateless; pass topic names ({string.Join(", ", GetSchemaHandler.SupportedTopics)}) or group selectors ({string.Join(", ", GetSchemaHandler.SupportedGroups)}), or omit to print all.",
            OptionsHelp:
            [
                "--icons      Include embedded SVG spec/subtype icons in JSON output.",
                "--nested     Include machine-readable schemas for nested item types (e.g., mcqOption, relabelBox, linkCard).",
                "--templates  Include markdownHint and markdownStarter authoring templates on content topics."
            ],
            Examples:
            [
                "mby spec @questions --json",
                "mby spec --icons --templates --json",
                "mby spec relabel --nested --json",
                "mby spec @content @other --json",
                "mby spec mcq flashcard layouts --json"
            ]))
    {
    }

    public sealed class Handler(GetSchemaHandler useCase) : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context) =>
            CliCommandHelpers.FinishAsync(
                context,
                useCase.HandleAsync(
                    new GetSchemaQuery(
                        context.PositionalArgs,
                        context.HasFlag("icons"),
                        context.HasFlag("nested"),
                        context.HasFlag("templates")),
                    context.CancellationToken),
                FormatSpec);

        private static string FormatSpec(GetSchemaResponse res)
        {
            var sb = new StringBuilder();
            foreach (var s in res.Schemas)
            {
                var scopeLabel = string.Equals(s.Category, "block", StringComparison.OrdinalIgnoreCase)
                    ? "article-only"
                    : string.Equals(s.Category, "question", StringComparison.OrdinalIgnoreCase)
                        ? "quiz-only"
                        : s.Category;
                sb.AppendLine($"[{s.Topic}] ({scopeLabel}) {s.Summary}");
                if (!string.IsNullOrWhiteSpace(s.MarkdownHint))
                    sb.AppendLine($"  Hint: {s.MarkdownHint}");
                if (!string.IsNullOrWhiteSpace(s.MarkdownStarter))
                    sb.AppendLine(s.MarkdownStarter.TrimEnd());
                else
                    sb.AppendLine(s.CompactSignature.TrimEnd());
                sb.AppendLine();
            }

            if (res.LayoutProperties is { Count: > 0 })
            {
                sb.AppendLine("// layouts (LayoutBoundsCatalog)");
                foreach (var p in res.LayoutProperties)
                {
                    var bounds = p.AllowedValues is { Count: > 0 }
                        ? string.Join('|', p.AllowedValues)
                        : string.Equals(p.ValueType, "color", StringComparison.OrdinalIgnoreCase)
                            ? "theme|#RRGGBB"
                            : string.Equals(p.ValueType, "boolean", StringComparison.OrdinalIgnoreCase)
                                ? "true|false"
                                : $"{p.MinValue}..{p.MaxValue}";
                    sb.AppendLine($"{p.Name} ({p.ValueType}, def={p.DefaultValue}, bounds={bounds}, targets={string.Join(',', p.ApplicableTargets)})");
                }
            }

            if (res.NestedTypes is { Count: > 0 })
            {
                sb.AppendLine();
                sb.AppendLine("// nestedTypes");
                foreach (var (typeName, fields) in res.NestedTypes)
                {
                    var sig = string.Join(", ", fields.Select(f => $"{f.Name}{(f.Required ? "" : "?")}:{f.Type}"));
                    sb.AppendLine($"{typeName}: {{ {sig} }}");
                }
            }

            sb.AppendLine("SDK vocabulary mapping: JSON 'ref' -> SDK 'id=' | JSON 'imagePath' -> SDK 'image=' | JSON 'hotspots' -> SDK 'boxes=' | rect=[x,y,w,h] uses normalized 0..1 image fractions.");
            sb.AppendLine("Exhaustive reference (subtypes, enums, good/bad practices): ./docs/python-sdk.md, ./docs/article-blocks.md, ./docs/quiz-questions.md");
            return sb.ToString().TrimEnd();
        }
    }
}
