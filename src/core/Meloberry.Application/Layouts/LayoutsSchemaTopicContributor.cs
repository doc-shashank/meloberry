using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Layouts;

public sealed class LayoutsSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "layouts";
    public string Scope => "other";
    public string Category => "format";
    public string DisplayName => "Layout Properties";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Layout bounds and global/base/per-spec profiles (see layoutProperties[] for full bounds)
                // mby layout get [targetType] [--json]
                // mby layout set <targetType> <property> <value> [--json]
                // mby layout reset [targetType] [property...] [--json]
                """,
            Command: "mby layout <get|set|reset> ...",
            Summary: "Layout bounds and target property profiles (global, article, mcq, flashcard, case-study, and 18 content specs).",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("targetType", "string", true, "'global', a base profile ('article'|'mcq'|'flashcard'|'case-study'), or a content spec topic."),
                new("property", "string", true, "Layout property name defined in layoutProperties[]."),
                new("value", "string", true, "Bounded numeric, enum, boolean, or #RRGGBB/theme value.")
            ],
            Example: new { getCmd = "mby layout get article --json", setCmd = "mby layout set article blockSpacingPx 24 --json" },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);

    public IReadOnlyList<SchemaLayoutPropertySpec> BuildLayoutProperties() =>
        EntityLayoutValidationRegistry.GetAllLayoutPropertyDescriptors()
            .Select(v => new SchemaLayoutPropertySpec(
                v.Name,
                v.ValueType,
                v.DefaultValue,
                v.MinValue,
                v.MaxValue,
                v.AllowedValues,
                v.ApplicableTargets,
                v.Description))
            .ToList();
}
