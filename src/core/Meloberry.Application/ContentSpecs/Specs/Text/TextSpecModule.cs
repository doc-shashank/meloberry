using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Text;

namespace Meloberry.Application.ContentSpecs.Specs.Text;

public sealed class TextSpecModule : IContentSpecModule
{
    public static TextSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => TextSpecDescriptor.Instance;
    public string AuthoringHint => "Plain Markdown + KaTeX in data.text or via bodyFile ('content/*.md').";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "text",
            CompactSignature: """
                // Article spec: text (inline data.text OR plain Markdown bodyFile)
                { id?:string, topic:"text", bodyFile?:"content/*.md", data?:{ text:string } }
                """,
            Command: "Inside article or caseStudy specs[]",
            Summary: "Markdown + KaTeX vertical text block (inline data.text or external plain .md bodyFile).",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("text"),
                new("text", "string", true, "Non-empty Markdown/KaTeX text (or use spec.bodyFile).")
            ],
            Example: new { text = "# Heading\n\nBody text with $E = mc^2$." },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(block.TextContent))
            context.AddError("Lint.EmptyArticleBlock", block.Id, "Article text block is empty.");
        return Task.CompletedTask;
    }
}
