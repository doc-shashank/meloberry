using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

internal static class BlockSpecs
{
    public static IReadOnlyList<WebComponentModule> Modules { get; } =
    [
        new("article", "blocks", f => f.Has(WebAppFeatures.Article), WebAppRuntimeAssetLoader.Load("blocks", "article.css"), null),
        new("callout", "blocks", f => f.Has(WebAppFeatures.Callout), WebAppRuntimeAssetLoader.Load("blocks", "callout.css"), WebAppRuntimeAssetLoader.Load("blocks", "callout.js")),
        new("table", "blocks", f => f.Has(WebAppFeatures.Table), WebAppRuntimeAssetLoader.Load("blocks", "table.css"), WebAppRuntimeAssetLoader.Load("blocks", "table.js")),
        new("diagram-explore", "blocks", f => f.Has(WebAppFeatures.DiagramExplore), WebAppRuntimeAssetLoader.Load("blocks", "diagram-explore.css"), WebAppRuntimeAssetLoader.Load("blocks", "diagram-explore.js")),
        new("reveal", "blocks", f => f.Has(WebAppFeatures.Reveal), WebAppRuntimeAssetLoader.Load("blocks", "reveal.css"), WebAppRuntimeAssetLoader.Load("blocks", "reveal.js"))
    ];
}
