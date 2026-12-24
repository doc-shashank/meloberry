using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Callout;

public sealed class CalloutSpecDescriptor : IContentSpecDescriptor
{
    public static CalloutSpecDescriptor Instance { get; } = new();

    public string Topic => "callout";
    public string Category => "block";
    public string DisplayName => "Callout Box";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Callout;

    public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
    {
        if (!string.IsNullOrWhiteSpace(block.Title))
            yield return block.Title;
        if (!string.IsNullOrWhiteSpace(block.TextContent))
            yield return block.TextContent;
    }

    public string? InferBlockSubtype(ArticleBlock block) =>
        block.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value) : "pearl";
}
