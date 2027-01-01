using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class GradedCoreFeature : IWebAppFeature
{
    public static GradedCoreFeature Instance { get; } = new();
    public string Id => "graded-core";
    public int Order => 40;

    internal static readonly string EditorGradedFeedbackJs =
        WebAppRuntimeAssetLoader.Load("auxiliary", "editor-graded-feedback.js");

    private static string BuildGradedCoreJs() =>
        WebAppRuntimeAssetLoader.Load("auxiliary", "graded-core.js")
            .Replace("/*!__EDITOR_GRADED_FEEDBACK_JS__*/", EditorGradedFeedbackJs + "\n", StringComparison.Ordinal);

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("graded-core", "auxiliary", f => f.HasCapability(WebCapabilities.GradedCore), WebAppRuntimeAssetLoader.Load("auxiliary", "graded-core.css"), BuildGradedCoreJs())
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.GradedCore);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;
}
