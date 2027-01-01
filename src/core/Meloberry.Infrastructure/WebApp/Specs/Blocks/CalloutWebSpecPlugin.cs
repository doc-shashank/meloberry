using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Blocks;

internal sealed class CalloutWebSpecPlugin : IWebSpecPlugin
{
    public static CalloutWebSpecPlugin Instance { get; } = new();
    public string Kind => "callout";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Callout;

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("callout", "blocks", f => f.HasSpec("callout"), WebAppRuntimeAssetLoader.Load("blocks", "callout.css"), WebAppRuntimeAssetLoader.Load("blocks", "callout.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public ArticleBlockRenderModel BuildArticleBlock(ArticleBlock b, WebSpecRenderContext ctx) =>
        new(
            b.Id,
            "callout",
            !string.IsNullOrWhiteSpace(b.TextContent) ? ctx.RenderSafeMarkdownHtml(b.TextContent) : null,
            ctx.EncodeAssetPath(b.ImagePath),
            !string.IsNullOrWhiteSpace(b.Caption) ? ctx.RenderSafeMarkdownHtml(b.Caption) : null,
            b.Alt,
            b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null,
            b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title));

    public void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml)
    {
        if (!string.IsNullOrWhiteSpace(block.Title)) parts.Add(block.Title);
        if (!string.IsNullOrWhiteSpace(block.TextHtml)) parts.Add(stripHtml(block.TextHtml));
    }
}
