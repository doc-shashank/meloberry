using System.Text.Json.Nodes;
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
    public string MarkdownHint => "Wrap in `:::callout{tone=\"pearl|clinical|warning\"}` ... `:::`.";
    public string MarkdownStarter => ":::callout{tone=\"pearl\"}\n**Key takeaway:** Highlight the clinical pearl or pitfall here.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "callout",
            CompactSignature: """
                // Article block: callout
                { kind:"callout", tone:"pearl"|"clinical"|"warning", title?:string, text:string, ref?:string /* max 32, ^[a-z0-9][a-z0-9_-]{0,31}$ */ }
                // Ex: {"kind":"callout","tone":"clinical","title":"Clinical Correlation","text":"ATP depletion swells mitochondria."}
                """,
            Command: "Inside article.blocks[] or :::callout{tone=\"clinical\" title=\"...\"} in Markdown",
            Summary: "High-yield textbook callout box ('pearl' | 'clinical' | 'warning').",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.KindField("callout"),
                new("tone", "string", false, "Callout style tone (defaults to 'pearl' when omitted).", ["pearl", "clinical", "warning"]),
                new("title", "string", false, "Optional callout header title."),
                new("text", "string", true, "Non-empty Markdown/KaTeX body."),
                SpecModuleHelpers.RefField
            ],
            Example: new { kind = "callout", tone = "clinical", title = "Clinical Correlation", text = "Elevated serum troponin indicates cardiac myocyte necrosis." },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(block.TextContent))
            context.AddError("Lint.EmptyArticleBlock", block.Id, "Article callout block is empty.");
        return Task.CompletedTask;
    }

    public JsonObject ProjectBlockSpec(ArticleBlock block)
    {
        var obj = new JsonObject { ["kind"] = "callout" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        obj["tone"] = block.CalloutTone.HasValue
            ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value)
            : "pearl";
        SpecModuleHelpers.AddIfNotEmpty(obj, "title", block.CalloutTitle);
        obj["text"] = block.TextContent ?? string.Empty;
        return obj;
    }

    public string ProjectBlockMarkdown(ArticleBlock block)
    {
        var attrs = new List<string>();
        if (!string.IsNullOrWhiteSpace(block.RefKey)) attrs.Add($"ref=\"{block.RefKey}\"");
        var tone = block.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value) : "pearl";
        attrs.Add($"tone=\"{tone}\"");
        if (!string.IsNullOrWhiteSpace(block.CalloutTitle)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(block.CalloutTitle)}\"");
        return $":::callout{{{string.Join(' ', attrs)}}}\n{block.TextContent ?? string.Empty}\n:::";
    }
}
