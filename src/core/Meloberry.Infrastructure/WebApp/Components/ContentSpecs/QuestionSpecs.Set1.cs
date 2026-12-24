using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

internal static class QuestionSpecsSet1
{
    internal static readonly string FlashcardFlipJs =
        WebAppRuntimeAssetLoader.Load("questions", "flashcard-flip.js");

    private static string BuildFlashcardJs() =>
        WebAppRuntimeAssetLoader.Load("questions", "flashcard.js")
            .Replace("/*!__FLASHCARD_FLIP_JS__*/", FlashcardFlipJs + "\n", StringComparison.Ordinal);

    public static IReadOnlyList<WebComponentModule> Modules { get; } =
    [
        new("choice-grid", "questions", f => f.HasChoiceGrid, WebAppRuntimeAssetLoader.Load("questions", "choice-grid.css"), null),
        new("mcq", "questions", f => f.Has(WebAppFeatures.Mcq), null, WebAppRuntimeAssetLoader.Load("questions", "mcq.js")),
        new("assertion-reason", "questions", f => f.Has(WebAppFeatures.AssertionReason), WebAppRuntimeAssetLoader.Load("questions", "assertion-reason.css"), WebAppRuntimeAssetLoader.Load("questions", "assertion-reason.js")),
        new("flashcard", "questions", f => f.Has(WebAppFeatures.Flashcard), WebAppRuntimeAssetLoader.Load("questions", "flashcard.css"), BuildFlashcardJs()),
        new("numeric", "questions", f => f.Has(WebAppFeatures.Numeric), WebAppRuntimeAssetLoader.Load("questions", "numeric.css"), WebAppRuntimeAssetLoader.Load("questions", "numeric.js"))
    ];
}
