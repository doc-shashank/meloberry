using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Callout;

namespace Meloberry.Application.ContentSpecs.Specs.Callout;

public sealed class CalloutSpecModule : IContentSpecModule
{
    public static CalloutSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => CalloutSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("tone", "Tone", true,
        [
            new("pearl", "Pearl", "callout-pearl"),
            new("clinical", "Clinical", "callout-clinical"),
            new("warning", "Warning", "callout-warning")
        ])
    ];
    public string AuthoringHint => "Set tone ('pearl'|'clinical'|'warning'), optional title, and Markdown text (or bodyFile).";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "callout",
            CompactSignature: """
                // Article spec: callout
                { id?:string, topic:"callout", bodyFile?:"content/*.md", data:{ tone?:"pearl"|"clinical"|"warning", title?:string, text?:string } }
                """,
            Command: "Inside article or caseStudy specs[]",
            Summary: "High-yield textbook callout box ('pearl' | 'clinical' | 'warning').",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("callout"),
                new("tone", "string", false, "Callout style tone (defaults to 'pearl').", ["pearl", "clinical", "warning"]),
                new("title", "string", false, "Optional callout header title."),
                new("text", "string", true, "Non-empty Markdown/KaTeX body (or provide spec.bodyFile).")
            ],
            Example: new { tone = "clinical", title = "Clinical Correlation", text = "Elevated serum troponin indicates cardiac myocyte necrosis." },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(block.TextContent))
            context.AddError("Lint.EmptyArticleBlock", block.Id, "Article callout block is empty.");
        return Task.CompletedTask;
    }
}
