using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Blocks;

internal sealed class DiagramExploreWebSpecPlugin : IWebSpecPlugin
{
    public static DiagramExploreWebSpecPlugin Instance { get; } = new();
    public string Kind => "diagram-explore";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.DiagramExplore;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.Images, WebCapabilities.CalloutBadges];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("diagram-explore", "blocks", f => f.HasSpec("diagram-explore"), WebAppRuntimeAssetLoader.Load("blocks", "diagram-explore.css"), WebAppRuntimeAssetLoader.Load("blocks", "diagram-explore.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public ArticleBlockRenderModel BuildArticleBlock(ArticleBlock b, WebSpecRenderContext ctx)
    {
        DiagramExploreRenderModel? diagModel = null;
        if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var dp) && dp is not null)
        {
            var imgPath = ctx.EncodeAssetPath(!string.IsNullOrWhiteSpace(dp.ImagePath) ? dp.ImagePath : b.ImagePath) ?? string.Empty;
            var hotspots = (dp.Hotspots ?? [])
                .Where(h => h is not null && h.Rect is { Count: 4 })
                .Select(h => new DiagramHotspotRenderModel(
                    h.Index,
                    h.Label,
                    ctx.RenderSafeMarkdownHtml(h.Note),
                    h.Rect[0],
                    h.Rect[1],
                    h.Rect[2],
                    h.Rect[3],
                    h.Rects is { Count: > 1 }
                        ? h.Rects.Where(r => r is { Count: 4 }).Select(r => r.ToList()).ToList()
                        : null))
                .ToList();
            var avoidRects = dp.AvoidRects is { Count: > 0 }
                ? dp.AvoidRects.Where(r => r is { Count: 4 }).Select(r => r.ToList()).ToList()
                : null;
            diagModel = new DiagramExploreRenderModel(
                imgPath,
                dp.Title,
                ctx.RenderOptionalTitleHtml(dp.Title),
                !string.IsNullOrWhiteSpace(dp.Caption) ? ctx.RenderSafeMarkdownHtml(dp.Caption) : null,
                b.Alt,
                hotspots,
                avoidRects is { Count: > 0 } ? avoidRects : null);
        }
        return new ArticleBlockRenderModel(
            b.Id, "diagram-explore", null, ctx.EncodeAssetPath(b.ImagePath),
            CaptionHtml: !string.IsNullOrWhiteSpace(b.Caption) ? ctx.RenderSafeMarkdownHtml(b.Caption) : null,
            Alt: b.Alt,
            Title: b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title),
            SpecData: diagModel);
    }

    public void ContributeBlockFeatures(ArticleBlockRenderModel b, WebAppFeatureAccumulator features)
    {
        if (b.SpecData is DiagramExploreRenderModel diag)
        {
            features.InspectHtml(diag.TitleHtml);
            features.InspectHtml(diag.CaptionHtml);
            foreach (var hs in diag.Hotspots) features.InspectHtml(hs.NoteHtml);
        }
    }

    public void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml)
    {
        if (!string.IsNullOrWhiteSpace(block.Title)) parts.Add(block.Title);
        if (block.SpecData is not DiagramExploreRenderModel diag) return;
        if (!string.IsNullOrWhiteSpace(diag.Title)) parts.Add(diag.Title);
        foreach (var hs in diag.Hotspots)
            parts.Add($"{hs.Label}: {stripHtml(hs.NoteHtml)}");
    }
}
