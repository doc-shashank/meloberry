using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

internal static class QuestionSpecsSet2
{
    public static IReadOnlyList<WebComponentModule> Modules { get; } =
    [
        new("recall-utils", "questions", f => f.HasRecallMatching, null, WebAppRuntimeAssetLoader.Load("questions", "recall-utils.js")),
        new("blank-input", "questions", f => f.HasBlankInput, WebAppRuntimeAssetLoader.Load("questions", "blank-input.css"), null),
        new("no-error", "questions", f => f.HasNoErrorToggle, WebAppRuntimeAssetLoader.Load("questions", "no-error.css"), null),
        new("fill-blank", "questions", f => f.Has(WebAppFeatures.FillBlank), WebAppRuntimeAssetLoader.Load("questions", "fill-blank.css"), WebAppRuntimeAssetLoader.Load("questions", "fill-blank.js")),
        new("spot-error", "questions", f => f.Has(WebAppFeatures.SpotError), WebAppRuntimeAssetLoader.Load("questions", "spot-error.css"), WebAppRuntimeAssetLoader.Load("questions", "spot-error.js")),
        new("diff", "questions", f => f.Has(WebAppFeatures.Diff), WebAppRuntimeAssetLoader.Load("questions", "diff.css"), WebAppRuntimeAssetLoader.Load("questions", "diff.js")),
        new("relabel", "questions", f => f.Has(WebAppFeatures.Relabel), WebAppRuntimeAssetLoader.Load("questions", "relabel.css"), WebAppRuntimeAssetLoader.Load("questions", "relabel.js"))
    ];
}
