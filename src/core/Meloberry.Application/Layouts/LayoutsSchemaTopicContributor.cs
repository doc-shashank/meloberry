using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Layouts;

public sealed class LayoutsSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "layouts";
    public string Scope => "other";
    public string Category => "format";
    public string DisplayName => "Layout Properties";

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
