using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Infrastructure.WebApp.Components;
using static Meloberry.Infrastructure.WebApp.SlidingWebAppGenerator;

namespace Meloberry.Infrastructure.WebApp.Specs;

internal sealed class TextWebSpecRenderer : IWebSpecRenderer
{
    public static TextWebSpecRenderer Instance { get; } = new();
    public string Kind => "text";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Text;

    public ArticleBlockRenderModel BuildArticleBlock(ArticleBlock b, WebSpecRenderContext ctx) =>
        new(
            b.Id,
            "text",
            !string.IsNullOrWhiteSpace(b.TextContent) ? ctx.RenderSafeMarkdownHtml(b.TextContent) : null,
            ctx.EncodeAssetPath(b.ImagePath),
            !string.IsNullOrWhiteSpace(b.Caption) ? ctx.RenderSafeMarkdownHtml(b.Caption) : null,
            b.Alt,
            b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null,
            b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title));
}

internal sealed class ImageWebSpecRenderer : IWebSpecRenderer
{
    public static ImageWebSpecRenderer Instance { get; } = new();
    public string Kind => "image";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Image;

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
}

internal sealed class CalloutWebSpecRenderer : IWebSpecRenderer
{
    public static CalloutWebSpecRenderer Instance { get; } = new();
    public string Kind => "callout";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Callout;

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

    public void ContributeBlockFeatures(ArticleBlockRenderModel block, WebAppFeatureAccumulator features) =>
        features.Add(WebAppFeatures.Callout);
}

internal sealed class TableWebSpecRenderer : IWebSpecRenderer
{
    public static TableWebSpecRenderer Instance { get; } = new();
    public string Kind => "table";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Table;

    public ArticleBlockRenderModel BuildArticleBlock(ArticleBlock b, WebSpecRenderContext ctx)
    {
        TableRenderModel? tableModel = null;
        if (PayloadCodec.TryDeserialize<TableBlockPayload>(b.PayloadJson, out var p) && p is not null)
        {
            var headersHtml = (p.Headers ?? []).Select(ctx.RenderInlineSafeMarkdownHtml).ToList();
            var rowsHtml = (p.Rows ?? []).Select(r => (r ?? []).Select(ctx.RenderInlineSafeMarkdownHtml).ToList()).ToList();
            tableModel = new TableRenderModel(
                p.Title,
                !string.IsNullOrWhiteSpace(p.Caption) ? ctx.RenderSafeMarkdownHtml(p.Caption) : null,
                p.StickyFirstCol,
                (p.HideableCols ?? []).ToList(),
                headersHtml,
                (p.Alignments ?? []).ToList(),
                rowsHtml,
                !string.IsNullOrWhiteSpace(p.Footnote) ? ctx.RenderSafeMarkdownHtml(p.Footnote) : null,
                ctx.RenderOptionalTitleHtml(p.Title));
        }
        return new ArticleBlockRenderModel(
            b.Id, "table", null, null,
            Title: b.Title,
            Table: tableModel,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title));
    }

    public void ContributeBlockFeatures(ArticleBlockRenderModel b, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Table);
        if (b.Table is not null)
        {
            features.InspectHtml(b.Table.TitleHtml);
            features.InspectHtml(b.Table.CaptionHtml);
            features.InspectHtml(b.Table.FootnoteHtml);
            foreach (var h in b.Table.HeadersHtml) features.InspectHtml(h);
            foreach (var r in b.Table.RowsHtml) foreach (var c in r) features.InspectHtml(c);
        }
    }
}

internal sealed class DiagramExploreWebSpecRenderer : IWebSpecRenderer
{
    public static DiagramExploreWebSpecRenderer Instance { get; } = new();
    public string Kind => "diagram-explore";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.DiagramExplore;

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
            DiagramExplore: diagModel);
    }

    public void ContributeBlockFeatures(ArticleBlockRenderModel b, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.DiagramExplore);
        features.Add(WebAppFeatures.Images);
        if (b.DiagramExplore is not null)
        {
            features.InspectHtml(b.DiagramExplore.TitleHtml);
            features.InspectHtml(b.DiagramExplore.CaptionHtml);
            foreach (var hs in b.DiagramExplore.Hotspots) features.InspectHtml(hs.NoteHtml);
        }
    }
}

internal sealed class RevealWebSpecRenderer : IWebSpecRenderer
{
    public static RevealWebSpecRenderer Instance { get; } = new();
    public string Kind => "reveal";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Reveal;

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
            b.Id, "reveal", null, null,
            Title: b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title),
            Reveal: revModel);
    }

    public void ContributeBlockFeatures(ArticleBlockRenderModel b, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Reveal);
        if (b.Reveal is not null)
        {
            features.InspectHtml(b.Reveal.TitleHtml);
            foreach (var st in b.Reveal.Steps)
            {
                features.InspectHtml(st.HeadingHtml);
                features.InspectHtml(st.BodyHtml);
            }
        }
    }
}
