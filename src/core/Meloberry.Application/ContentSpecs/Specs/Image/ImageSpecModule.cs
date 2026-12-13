using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Image;

namespace Meloberry.Application.ContentSpecs.Specs.Image;

public sealed class ImageSpecModule : IContentSpecModule
{
    public static ImageSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => ImageSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public string AuthoringHint => "Workspace-relative imagePath with optional caption and alt text.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "image",
            CompactSignature: """
                // Article spec: image
                { id?:string, topic:"image", data:{ imagePath:string, caption?:string, alt?:string } }
                """,
            Command: "Inside article.specs[]",
            Summary: "Validated image block with optional caption (<figcaption>) and alt text.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("image"),
                new("imagePath", "string", true, "Relative path inside workspace root (assets/...)."),
                new("caption", "string", false, "Optional caption rendered inside <figcaption> (Markdown/KaTeX supported)."),
                new("alt", "string", false, "Optional accessibility alt text.")
            ],
            Example: new { imagePath = "assets/fig_2.1.png", caption = "Fig. 2.1 Overview", alt = "Overview diagram" },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct) =>
        context.CheckImageAssetAsync(block.ImagePath, block.Id, ct);
}
