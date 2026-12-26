using System.Text;
using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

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
            Prerequisites: $"Stateless; pass topic names ({string.Join(", ", GetSchemaHandler.SupportedTopics)}, layouts, pkg, build, analyze, verify) or group selectors ({string.Join(", ", GetSchemaHandler.SupportedGroups)}), or omit for a compact index.",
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
            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "subtype", out var subtype, out var subtypeErr))
                return subtypeErr!.Value;
            bool includeTemplates = context.HasFlag("templates") || subtype is not null;
            bool includeSchema = context.HasFlag("schema");
            bool bareIndex = context.PositionalArgs.Count == 0 &&
                             !includeIcons &&
                             !includeNested &&
                             !includeTemplates &&
                             !includeSchema &&
                             !context.GlobalOptions.Verbose;

            bool iconsOnlyIndex = context.PositionalArgs.Count == 0 &&
                                  includeIcons &&
                                  !includeNested &&
                                  !includeTemplates &&
                                  !includeSchema &&
                                  !context.GlobalOptions.Verbose;

            bool schemaOnly = context.PositionalArgs.Count == 0 &&
                              includeSchema &&
                              !includeIcons &&
                              !includeNested &&
                              !includeTemplates &&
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

            if (includeIcons && !context.GlobalOptions.Json && !context.GlobalOptions.Quiet)
                context.Console.Error.WriteLine("Note: '--icons' embeds SVG icon markup in '--json' output; human text output omits raw SVG markup.");

            if (iconsOnlyIndex)
            {
                var v = res.Value;
                object iconsPayload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.SchemaVersion,
                        mode = "icons",
                        iconCount = v.Icons?.Count ?? 0,
                        iconKeys = v.Icons?.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList()
                    }
                    : new
                    {
                        v.SchemaVersion,
                        mode = "icons",
                        topics = v.Schemas.Select(s => new { s.Topic, s.Scope, s.Category }).ToList(),
                        icons = v.Icons
                    };
                CliCommandHelpers.WriteOutput(context, iconsPayload, FormatCompactIndex(v));
                return ExitCodes.Success;
            }

            if (bareIndex)
            {
                var v = res.Value;
                object indexPayload = context.GlobalOptions.Quiet
                    ? new
                    {
                        v.SchemaVersion,
                        mode = "index",
                        topics = v.Schemas.Select(s => s.Topic).ToList()
                    }
                    : new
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

            CliCommandHelpers.WriteOutput(context, res.Value, FormatSpec(res.Value, schemaOnly));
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

        private static string FormatSpec(GetSchemaResponse res, bool schemaOnly)
        {
            if (schemaOnly && res.SessionIrJsonSchema is { ValueKind: JsonValueKind.Object } onlySchemaEl)
                return JsonSerializer.Serialize(onlySchemaEl, MeloberryJsonOptions.IndentedCamelCase);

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

            if (res.SessionIrJsonSchema is { ValueKind: JsonValueKind.Object } schemaEl)
            {
                sb.AppendLine();
                sb.AppendLine("// sessionIrJsonSchema (Draft 2020-12)");
                sb.AppendLine(JsonSerializer.Serialize(schemaEl, MeloberryJsonOptions.IndentedCamelCase));
            }

            sb.AppendLine("Canonical IR: session.json (schemaVersion: \"0.0\") | Run 'mby spec --schema --json' for Draft 2020-12 JSON Schema.");
            sb.AppendLine("Exhaustive reference (subtypes, enums, good/bad practices): ./docs/python-sdk.md, ./docs/article-blocks.md, ./docs/quiz-questions.md");
            return sb.ToString().TrimEnd();
        }
    }
}
