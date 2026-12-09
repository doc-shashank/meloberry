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
        if (!string.IsNullOrWhiteSpace(block.CalloutTitle))
            yield return block.CalloutTitle;
        if (!string.IsNullOrWhiteSpace(block.TextContent))
            yield return block.TextContent;
    }
}
