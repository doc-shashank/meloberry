namespace Meloberry.Application.ContentSpecs;

/// <summary>
/// Extension point allowing sibling domains (Layouts, Packaging, WebApp, Orchestration)
/// to contribute non-content schema topics to <see cref="GetSchemaHandler"/> without
/// coupling <c>ContentSpecs</c> to those domains.
/// </summary>
public interface ISchemaTopicContributor
{
    string Topic { get; }
    string Scope { get; }
    string Category { get; }
    string DisplayName { get; }

    SchemaTopicDefinition? BuildSchemaDefinition() => null;

    IReadOnlyList<SchemaLayoutPropertySpec>? BuildLayoutProperties() => null;
}
