using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class RatingRowFeature : IWebAppFeature
{
    public static RatingRowFeature Instance { get; } = new();
    public string Id => "rating-row";
    public int Order => 50;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("rating-row", "auxiliary", f => f.HasCapability(WebCapabilities.RatingRow), WebAppRuntimeAssetLoader.Load("auxiliary", "rating-row.css"), null)
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.RatingRow);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;
}
