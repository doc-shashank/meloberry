using System.Text;
using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;

namespace Meloberry.Cli.Commands;

public sealed class PrimeCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "plain-text"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "format", "workspace", "out", "mode", "blueprint", "role"
    };

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: "prime [--workspace dir] [--format docs|prompt] [--mode direct|liveAgent] [--blueprint file|-] [--role text] [--plain-text] [-o file]",
            Description: "Exports full specification docs + mby_builder.py + AGENTS.md to the active workspace (or prints a compact prompt).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Exports docs/SDK + AGENTS.md in 'docs' mode; 'prompt' reads from --blueprint <file|-> or --workspace draft.",
            OptionsHelp:
            [
                "--format <mode>           Output format: 'docs' (default) or 'prompt'.",
                "--mode <workflowMode>     Prompt mode override for --format prompt: 'direct' or 'liveAgent'.",
                "--blueprint <file|->      Draft blueprint JSON file or '-' (stdin) for --format prompt.",
                "--workspace <dir>         Optional workspace path recorded in AGENTS.md or loaded for --format prompt.",
                "--role <persona>          Optional educator persona for --format prompt (defaults to subject-neutral educator).",
                "--plain-text              Output plain text (stripped Markdown) in text mode and -o output for --format prompt.",
                "-o, --out <file>          Optional output file path for generated AGENTS.md or prompt."
            ],
            Examples:
            [
                "mby prime",
                "mby prime --json",
                "mby prime --workspace ./my_ws --json",
                "mby prime --format prompt --workspace ./my_ws --mode liveAgent --json",
                "mby prime --format prompt --blueprint - --plain-text"
            ]))
    {
    }

    public sealed class Handler(
        ExportWorkspaceDocsHandler exportDocsHandler,
        BuildAgentPromptHandler buildPromptHandler,
        IEnumerable<CliCommand> registeredCommands) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unexpected positional argument '{context.PositionalArgs[0]}' for 'prime'.", context.GlobalOptions.Json, hint: "Use '--format docs|prompt'");

            var commandVerbs = registeredCommands.Select(c => c.Descriptor.Verb).ToArray();
            var format = (context.GetOptionValue("format") ?? "docs").Trim().ToLowerInvariant();
            bool plainText = context.HasFlag("plain-text");

            if (format is "" or "docs")
            {
                var res = await exportDocsHandler.HandleAsync(
                    new ExportWorkspaceDocsCommand(
                        WorkspacePath: context.GetOptionValue("workspace"),
                        OutputFilePath: context.GetOptionValue("out")),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var r = res.Value;
                var payload = new
                {
                    version = r.Version,
                    guide = r.Message,
                    specTopics = r.SpecTopics,
                    commands = commandVerbs,
                    approximateTokens = r.ApproximateTokens,
                    characterCount = r.CharacterCount,
                    writtenPath = r.WrittenPath,
                    exportedFiles = r.ExportedFiles
                };
                CliCommandHelpers.WriteOutput(context, payload, r.Message);
                return ExitCodes.Success;
            }

            if (format is "prompt")
            {
                var (blueprintFile, inlineBlueprint, errExit) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "blueprint");
                if (errExit is not null) return errExit.Value;

                var res = await buildPromptHandler.HandleAsync(
                    new BuildAgentPromptQuery(
                        WorkspacePath: context.GetOptionValue("workspace"),
                        OutputFilePath: context.GetOptionValue("out"),
                        BlueprintFilePath: blueprintFile,
                        InlineBlueprintJson: inlineBlueprint,
                        Mode: context.GetOptionValue("mode"),
                        PlainText: plainText,
                        EducatorRole: context.GetOptionValue("role")),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                var r = res.Value;
                var payload = new
                {
                    version = r.Version,
                    guide = r.Markdown,
                    specTopics = r.SpecTopics,
                    commands = commandVerbs,
                    approximateTokens = r.ApproximateTokens,
                    characterCount = r.CharacterCount,
                    writtenPath = r.WrittenPath,
                    plainText = r.PlainText,
                    readiness = r.Readiness
                };
                CliCommandHelpers.WriteOutput(context, payload, plainText ? r.PlainText : r.Markdown);
                return ExitCodes.Success;
            }

            return CliResultExtensions.WriteValidationError(
                context.Console,
                "Prime.InvalidFormat",
                $"Invalid --format '{context.GetOptionValue("format")}'. Use 'docs' or 'prompt'.",
                context.GlobalOptions.Json,
                hint: "Use '--format docs|prompt'");
        }
    }
}

public sealed class SpecCliCommand : CliCommand
{
    public SpecCliCommand()
        : base(new CommandDescriptor(
            Verb: "spec",
            Usage: "spec [type|@group...] [--icons] [--nested] [--templates] [--subtype variant] [--schema]",
            Description: "Prints compact schemas for implemented specs (Session IR v0.0 & 19 Content Specs) and layout bounds.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "icons", "nested", "templates", "schema" },
            AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subtype" },
            Prerequisites: $"Stateless; pass topic names ({string.Join(", ", GetSchemaHandler.SupportedTopics)}, layouts, pkg, build, analyze) or group selectors ({string.Join(", ", GetSchemaHandler.SupportedGroups)}), or omit to print all.",
            OptionsHelp:
            [
                "--icons              Include embedded SVG spec/subtype icons in JSON output.",
                "--nested             Include machine-readable schemas for nested item types (e.g., mcqOption, relabelBox, linkCard).",
                "--templates          Include authoringHint and typed JSON starterData templates on content topics.",
                "--subtype <variant>  Optional variant/mode token(s) for --templates (e.g. 'multi', 'spot-wrong', 'blur recall').",
                "--schema             Emit strict JSON Schema (Draft 2020-12) for canonical session.json (schemaVersion '0.0')."
            ],
            Examples:
            [
                "mby spec --schema --json",
                "mby spec @questions --json",
                "mby spec --icons --templates --json",
                "mby spec mcq --templates --subtype multi --json",
                "mby spec relabel --nested --json",
                "mby spec mcq flashcard layouts --json"
            ]))
    {
    }

    public sealed class Handler(GetSchemaHandler useCase) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            bool includeIcons = context.HasFlag("icons");
            bool includeNested = context.HasFlag("nested");
            var subtype = context.GetOptionValue("subtype");
            bool includeTemplates = context.HasFlag("templates") || !string.IsNullOrWhiteSpace(subtype);
            bool includeSchema = context.HasFlag("schema");
            bool bareIndex = context.PositionalArgs.Count == 0 &&
                             !includeIcons &&
                             !includeNested &&
                             !includeTemplates &&
                             !includeSchema &&
                             !context.GlobalOptions.Verbose;

            var res = await useCase.HandleAsync(
                new GetSchemaQuery(
                    context.PositionalArgs,
                    includeIcons,
                    includeNested,
                    includeTemplates,
                    includeSchema,
                    subtype),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            if (bareIndex)
            {
                var v = res.Value;
                var indexPayload = new
                {
                    v.SchemaVersion,
                    mode = "index",
                    hint = "Pass topic names (e.g. 'mby spec mcq relabel --json'), group selectors ('@blocks', '@questions'), '--schema', or '--verbose' for full field definitions.",
                    topics = v.Schemas.Select(s => new
                    {
                        s.Topic,
                        s.Scope,
                        s.Category,
                        s.Summary
                    }).ToList()
                };
                CliCommandHelpers.WriteOutput(context, indexPayload, FormatCompactIndex(v));
                return ExitCodes.Success;
            }

            CliCommandHelpers.WriteOutput(context, res.Value, FormatSpec(res.Value));
            return ExitCodes.Success;
        }

        private static string FormatCompactIndex(GetSchemaResponse res)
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
            }
            sb.AppendLine();
            sb.AppendLine("Pass specific topics ('mby spec mcq relabel'), groups ('@blocks', '@questions'), '--schema', or '--verbose' for full details.");
            return sb.ToString().TrimEnd();
        }

        private static string FormatSpec(GetSchemaResponse res)
        {
            if (res.SessionIrJsonSchema is { ValueKind: JsonValueKind.Object } schemaEl)
                return JsonSerializer.Serialize(schemaEl, MeloberryJsonOptions.IndentedCamelCase);

            var sb = new StringBuilder();
            foreach (var s in res.Schemas)
            {
                var scopeLabel = string.Equals(s.Category, "block", StringComparison.OrdinalIgnoreCase)
                    ? "article-only"
                    : string.Equals(s.Category, "question", StringComparison.OrdinalIgnoreCase)
                        ? "quiz-only"
                        : s.Category;
                sb.AppendLine($"[{s.Topic}] ({scopeLabel}) {s.Summary}");
                if (!string.IsNullOrWhiteSpace(s.AuthoringHint))
                    sb.AppendLine($"  Hint: {s.AuthoringHint}");
                if (s.StarterData is { ValueKind: JsonValueKind.Object } starterEl)
                    sb.AppendLine(JsonSerializer.Serialize(starterEl, MeloberryJsonOptions.IndentedCamelCase));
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

            sb.AppendLine("Canonical IR: session.json (schemaVersion: \"0.0\") | Run 'mby spec --schema --json' for Draft 2020-12 JSON Schema.");
            sb.AppendLine("Exhaustive reference (subtypes, enums, good/bad practices): ./docs/python-sdk.md, ./docs/article-blocks.md, ./docs/quiz-questions.md");
            return sb.ToString().TrimEnd();
        }
    }
}
