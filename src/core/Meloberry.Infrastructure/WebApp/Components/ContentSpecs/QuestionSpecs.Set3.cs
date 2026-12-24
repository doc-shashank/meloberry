using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

internal static class QuestionSpecsSet3
{
    public static IReadOnlyList<WebComponentModule> Modules { get; } =
    [
        new("mechanism", "questions", f => f.Has(WebAppFeatures.Mechanism), WebAppRuntimeAssetLoader.Load("questions", "mechanism.css"), WebAppRuntimeAssetLoader.Load("questions", "mechanism.js")),
        new("classify", "questions", f => f.Has(WebAppFeatures.Classify), WebAppRuntimeAssetLoader.Load("questions", "classify.css"), WebAppRuntimeAssetLoader.Load("questions", "classify.js")),
        new("match", "questions", f => f.Has(WebAppFeatures.Match), WebAppRuntimeAssetLoader.Load("questions", "match.css"), WebAppRuntimeAssetLoader.Load("questions", "match.js")),
        new("case", "questions", f => f.Has(WebAppFeatures.Case), WebAppRuntimeAssetLoader.Load("questions", "case.css"), WebAppRuntimeAssetLoader.Load("questions", "case.js"))
    ];
}
