using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

internal static class BlockSpecs
{
    public static IReadOnlyList<WebComponentModule> Modules { get; } =
    [
        new("article", "blocks", f => f.HasArticle, WebAppRuntimeAssetLoader.Load("blocks", "article.css"), null),
        new("callout", "blocks", f => f.HasCallout, WebAppRuntimeAssetLoader.Load("blocks", "callout.css"), WebAppRuntimeAssetLoader.Load("blocks", "callout.js")),
        new("table", "blocks", f => f.HasTable, WebAppRuntimeAssetLoader.Load("blocks", "table.css"), WebAppRuntimeAssetLoader.Load("blocks", "table.js")),
        new("diagram-explore", "blocks", f => f.HasDiagramExplore, WebAppRuntimeAssetLoader.Load("blocks", "diagram-explore.css"), WebAppRuntimeAssetLoader.Load("blocks", "diagram-explore.js")),
        new("reveal", "blocks", f => f.HasReveal, WebAppRuntimeAssetLoader.Load("blocks", "reveal.css"), WebAppRuntimeAssetLoader.Load("blocks", "reveal.js"))
    ];
}
