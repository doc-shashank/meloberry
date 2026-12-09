using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Specs.Link;

namespace Meloberry.Application.ContentSpecs.Specs.Link;

public sealed class LinkSpecModule : IContentSpecModule
{
    public static LinkSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => LinkSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public string MarkdownHint => "Wrap in `:::link{id=\"card-1\" title=\"Title\"}` ... `:::`; reference via `[text](mby://card/card-1)`.";
    public string MarkdownStarter => ":::link{id=\"card-1\" title=\"Reference\"}\nConcise definition or clinical note shown on hover.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "link",
            CompactSignature: """
                // Article hover link card (inside article.links[] or :::link{id="slug" title?="..." image?="path"} in Markdown)
                { id:string, title?:string, text?:string, imagePath?:string }
                // Inline reference: [label](mby://card/<id>)
                """,
            Command: "Inside article.links[] or :::link{id=\"slug\"} in Markdown",
            Summary: "Article hover link card referenced inline via [text](mby://card/<id>) or :::link blocks.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("id", "string", true, "Unique link card slug referenced via [text](mby://card/<id>)."),
                new("title", "string", false, "Optional hover card header title."),
                new("text", "string", false, "Hover card Markdown/KaTeX body text."),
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
