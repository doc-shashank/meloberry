using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class QuizBundleFeature : IWebAppFeature
{
    public static QuizBundleFeature Instance { get; } = new();
    public string Id => "quiz-bundle";
    public int Order => 30;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("quiz-bundle", "auxiliary", f => f.HasCapability(WebCapabilities.QuizBundle), WebAppRuntimeAssetLoader.Load("auxiliary", "quiz-bundle.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "quiz-bundle.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.QuizBundle);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;
}
