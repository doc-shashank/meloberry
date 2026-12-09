using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Text;

public sealed class TextSpecDescriptor : IContentSpecDescriptor
{
    public static TextSpecDescriptor Instance { get; } = new();

    public string Topic => "text";
    public string Category => "block";
    public string DisplayName => "Text Block";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Text;

    public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
    {
        if (!string.IsNullOrWhiteSpace(block.TextContent))
            yield return block.TextContent;
    }
}
