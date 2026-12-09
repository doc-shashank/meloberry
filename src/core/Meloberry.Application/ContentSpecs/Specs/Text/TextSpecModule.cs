using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Text;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Text;

public sealed class TextSpecModule : IContentSpecModule
{
    public static TextSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => TextSpecDescriptor.Instance;
    public string MarkdownHint => "Standard Markdown + KaTeX ($inline$ or $$block$$). No outer fence needed.";
    public string MarkdownStarter => "## Heading\n\nExplain the core concept clearly here.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "text",
            CompactSignature: """
                // Article block: text
                { kind:"text", ref?:string /* max 32, ^[a-z0-9][a-z0-9_-]{0,31}$ */, text:string }
                // Ex: {"kind":"text","ref":"summary","text":"# Summary\nKey points."}
                """,
            Command: "Inside article.blocks[]",
            Summary: "Markdown + KaTeX vertical text block.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.KindField("text"),
                SpecModuleHelpers.RefField,
                new("text", "string", true, "Non-empty Markdown/KaTeX text.")
            ],
            Example: new { kind = "text", text = "# Heading\n\nBody text with $E = mc^2$." },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(block.TextContent))
            context.AddError("Lint.EmptyArticleBlock", block.Id, "Article text block is empty.");
        return Task.CompletedTask;
    }

    public JsonObject ProjectBlockSpec(ArticleBlock block)
    {
        var obj = new JsonObject { ["kind"] = "text" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        obj["text"] = block.TextContent ?? string.Empty;
        return obj;
    }

    public string ProjectBlockMarkdown(ArticleBlock block) => block.TextContent ?? string.Empty;

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase) { "text", "ref" };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public Task<Result> PatchBlockAsync(ArticleBlock block, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (SpecPatchHelpers.TryGetProp(patch, "text", out var textNode))
        {
            if (textNode is null || textNode.GetValueKind() != JsonValueKind.String)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'text' must be a non-empty string.", ErrorType.Validation, Path: "text"));
            var res = block.UpdateText(textNode.GetValue<string>());
            if (!res.IsSuccess) return Task.FromResult<Result>(res.Error!);
        }
        return Task.FromResult(Result.Success());
    }
}
