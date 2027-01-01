using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Blocks;

internal sealed class TableWebSpecPlugin : IWebSpecPlugin
{
    public static TableWebSpecPlugin Instance { get; } = new();
    public string Kind => "table";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Table;

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("table", "blocks", f => f.HasSpec("table"), WebAppRuntimeAssetLoader.Load("blocks", "table.css"), WebAppRuntimeAssetLoader.Load("blocks", "table.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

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
            b.Id, "table",
            Title: b.Title,
            TitleHtml: ctx.RenderOptionalTitleHtml(b.Title),
            SpecData: tableModel);
    }

    public void ContributeBlockFeatures(ArticleBlockRenderModel b, WebAppFeatureAccumulator features)
    {
        if (b.SpecData is TableRenderModel table)
        {
            features.InspectHtml(table.TitleHtml);
            features.InspectHtml(table.CaptionHtml);
            features.InspectHtml(table.FootnoteHtml);
            foreach (var h in table.HeadersHtml) features.InspectHtml(h);
            foreach (var r in table.RowsHtml) foreach (var c in r) features.InspectHtml(c);
        }
    }

    public void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml)
    {
        if (!string.IsNullOrWhiteSpace(block.Title)) parts.Add(block.Title);
        if (block.SpecData is not TableRenderModel table) return;
        if (!string.IsNullOrWhiteSpace(table.Title)) parts.Add(table.Title);
        parts.AddRange(table.HeadersHtml.Select(stripHtml));
        foreach (var row in table.RowsHtml)
            parts.AddRange(row.Select(stripHtml));
    }
}
