using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Features;
using Meloberry.Infrastructure.WebApp.Specs;

namespace Meloberry.Infrastructure.WebApp.Components;

internal static class WebComponentCatalog
{
    public const string IifeFooter = "})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });";

    public static IReadOnlyList<WebComponentModule> ResolveNeeded(
        WebFeatureContext featureContext,
        WebSpecPluginRegistry? specRegistry = null,
        WebAppFeatureRegistry? featureRegistry = null) =>
        ResolveNeeded(featureContext.Features, specRegistry, featureContext, featureRegistry);

    public static IReadOnlyList<WebComponentModule> ResolveNeeded(
        WebAppFeatureSet features,
        WebSpecPluginRegistry? specRegistry = null,
        WebFeatureContext? featureContext = null,
        WebAppFeatureRegistry? featureRegistry = null)
    {
        var specs = specRegistry ?? WebSpecPluginRegistry.Default;
        var feats = featureRegistry ?? WebAppFeatureRegistry.Default;
        var ctx = featureContext ?? new WebFeatureContext(
            WebHostSurface.Player,
            features,
            IncludeAllThemes: true,
            SingleFile: false,
            ThemeMode: "berry",
            SessionMode: "standard");

        var list = new List<WebComponentModule>();
        foreach (var feature in feats.ResolveEnabled(ctx))
            list.AddRange(feature.GetRuntimeModules(ctx));

        foreach (var plugin in specs.All)
        {
            foreach (var mod in plugin.GetRuntimeModules())
            {
                if (mod.IsNeeded(features))
                    list.Add(mod);
            }
        }

        return list;
    }

    public static string BuildCombinedCss(
        WebAppFeatureSet features,
        WebSpecPluginRegistry? specRegistry = null,
        WebFeatureContext? featureContext = null,
        WebAppFeatureRegistry? featureRegistry = null) =>
        string.Join("\n", ResolveNeeded(features, specRegistry, featureContext, featureRegistry)
            .Where(m => !string.IsNullOrWhiteSpace(m.Css))
            .Select(m => m.Css!.TrimEnd()));
}
