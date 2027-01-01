using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Blocks;

internal sealed class RevealWebSpecPlugin : IWebSpecPlugin
{
    public static RevealWebSpecPlugin Instance { get; } = new();
    public string Kind => "reveal";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Reveal;

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("reveal", "blocks", f => f.HasSpec("reveal"), WebAppRuntimeAssetLoader.Load("blocks", "reveal.css"), WebAppRuntimeAssetLoader.Load("blocks", "reveal.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public ArticleBlockRenderModel BuildArticleBlock(ArticleBlock b, WebSpecRenderContext ctx)
    {
        RevealBlockRenderModel? revModel = null;
        if (PayloadCodec.TryDeserialize<RevealBlockPayload>(b.PayloadJson, out var rp) && rp is not null)
        {
            var steps = (rp.Steps ?? [])
                .Where(s => s is not null)
                .Select(s => new RevealStepRenderModel(s.Index, ctx.RenderInlineSafeMarkdownHtml(s.Heading), ctx.RenderSafeMarkdownHtml(s.Body)))
                .ToList();
            revModel = new RevealBlockRenderModel(
                rp.Title,
                ctx.RenderOptionalTitleHtml(rp.Title),
                rp.ShowFirst,
                steps);
        }
        return new ArticleBlockRenderModel(
            b.Id, "reveal",
            Title: b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title),
            SpecData: revModel);
    }

    public void ContributeBlockFeatures(ArticleBlockRenderModel b, WebAppFeatureAccumulator features)
    {
        if (b.SpecData is RevealBlockRenderModel rev)
        {
            features.InspectHtml(rev.TitleHtml);
            foreach (var st in rev.Steps)
            {
                features.InspectHtml(st.HeadingHtml);
                features.InspectHtml(st.BodyHtml);
            }
        }
    }

    public void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml)
    {
        if (!string.IsNullOrWhiteSpace(block.Title)) parts.Add(block.Title);
        if (block.SpecData is not RevealBlockRenderModel rev) return;
        if (!string.IsNullOrWhiteSpace(rev.Title)) parts.Add(rev.Title);
        foreach (var st in rev.Steps)
            parts.Add($"{stripHtml(st.HeadingHtml)} {stripHtml(st.BodyHtml)}");
    }
}
