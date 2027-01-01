using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Blocks;

internal sealed class ImageWebSpecPlugin : IWebSpecPlugin
{
    public static ImageWebSpecPlugin Instance { get; } = new();
    public string Kind => "image";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Image;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.Images];

    public ArticleBlockRenderModel BuildArticleBlock(ArticleBlock b, WebSpecRenderContext ctx) =>
        new(
            b.Id,
            "image",
            null,
            ctx.EncodeAssetPath(b.ImagePath),
            !string.IsNullOrWhiteSpace(b.Caption) ? ctx.RenderSafeMarkdownHtml(b.Caption) : null,
            b.Alt,
            b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null,
            b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title));

    public void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml)
    {
        if (!string.IsNullOrWhiteSpace(block.Title)) parts.Add(block.Title);
    }
}
