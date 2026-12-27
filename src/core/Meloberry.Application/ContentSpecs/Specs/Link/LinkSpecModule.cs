using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Specs.Link;

namespace Meloberry.Application.ContentSpecs.Specs.Link;

public sealed class LinkSpecModule : IContentSpecModule
{
    public static LinkSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => LinkSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["linkCard"] =
            [
                new("id", "string", true, "Unique link card slug referenced via [text](mby://card/<id>)."),
                new("title", "string", false, "Optional hover card header title."),
                new("text", "string", false, "Hover card Markdown/KaTeX body text."),
                new("imagePath", "string", false, "Optional hover card image path.")
            ]
        };
    public string AuthoringHint => "Define {id, title?, text?, imagePath?} (or bodyFile); reference inline via [label](mby://card/<id>).";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "link",
            CompactSignature: """
                // Article spec: link (hover definition card referenced via [label](mby://card/<id>))
                { id?:string, topic:"link", bodyFile?:"content/*.md", data:{ id:string, title?:string, text?:string, imagePath?:string } }
                """,
            Command: "Inside article or caseStudy specs[]",
            Summary: "Article hover link card referenced inline via [text](mby://card/<id>).",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("id", "string", true, "Unique link card slug referenced via [text](mby://card/<id>)."),
                new("title", "string", false, "Optional hover card header title."),
                new("text", "string", false, "Hover card Markdown/KaTeX body text (or use spec.bodyFile)."),
                new("imagePath", "string", false, "Optional hover card image path.")
            ],
            Example: new
            {
                id = "atp-synthase",
                title = "ATP Synthase",
                text = "Complex V uses the proton gradient to synthesize ATP."
            },
            Scope: "content",
            Category: "block");
}
