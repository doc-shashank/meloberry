using Meloberry.Infrastructure.WebApp.Components.AuxiliarySpecs;
using Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

namespace Meloberry.Infrastructure.WebApp.Components;

internal static class WebComponentCatalog
{
    public const string IifeFooter = "})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });";

    public static IReadOnlyList<WebComponentModule> AllModules { get; } =
    [
        .. AuxiliarySpecsCatalog.Modules,
        .. BlockSpecs.Modules,
        .. QuestionSpecsSet1.Modules,
        .. QuestionSpecsSet2.Modules,
        .. QuestionSpecsSet3.Modules
    ];

    public static IReadOnlyList<WebComponentModule> ResolveNeeded(WebAppFeatureSet features) =>
        AllModules.Where(m => m.IsNeeded(features)).ToList();

    public static string BuildCombinedCss(WebAppFeatureSet features) =>
        string.Join("\n", AllModules
            .Where(m => m.IsNeeded(features) && !string.IsNullOrWhiteSpace(m.Css))
            .Select(m => m.Css!.TrimEnd()));
}
