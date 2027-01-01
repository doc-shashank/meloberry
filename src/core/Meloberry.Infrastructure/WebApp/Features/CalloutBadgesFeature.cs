using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class CalloutBadgesFeature : IWebAppFeature
{
    public static CalloutBadgesFeature Instance { get; } = new();
    public string Id => "callout-badges";
    public int Order => 70;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("callout-badges", "auxiliary", f => f.HasCapability(WebCapabilities.CalloutBadges), WebAppRuntimeAssetLoader.Load("auxiliary", "callout-badges.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "callout-badges.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.CalloutBadges);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;
}
