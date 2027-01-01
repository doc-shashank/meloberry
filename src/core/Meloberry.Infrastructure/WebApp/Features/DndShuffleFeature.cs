using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class DndShuffleFeature : IWebAppFeature
{
    public static DndShuffleFeature Instance { get; } = new();
    public string Id => "dnd-shuffle";
    public int Order => 60;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("dnd-shuffle", "auxiliary", f => f.HasCapability(WebCapabilities.DragAndDrop) || f.HasCapability(WebCapabilities.Shuffle), WebAppRuntimeAssetLoader.Load("auxiliary", "dnd-shuffle.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "dnd-shuffle.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.DragAndDrop) ||
        context.Features.HasCapability(WebCapabilities.Shuffle);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;
}
