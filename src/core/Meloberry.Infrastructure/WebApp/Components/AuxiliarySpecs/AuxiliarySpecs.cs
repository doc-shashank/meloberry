using System.Text.Json;
using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Components.AuxiliarySpecs;

internal static class AuxiliarySpecsCatalog
{
    private static string BuildCreateZoomableImageNodeJs(string magnifierIconSvgLiteral) =>
        WebAppRuntimeAssetLoader.Load("auxiliary", "create-zoomable-image-node.js")
            .Replace("__MAGNIFIER_ICON_SVG_JSON__", JsonSerializer.Serialize(magnifierIconSvgLiteral), StringComparison.Ordinal);

    internal static readonly string EditorMediaZoomJs = BuildCreateZoomableImageNodeJs(
        @"<svg class=""mby-zoom-icon"" viewBox=""0 0 24 24"" fill=""none"" stroke=""#ffffff"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round"" aria-hidden=""true""><circle cx=""11"" cy=""11"" r=""7""/><line x1=""21"" y1=""21"" x2=""16.65"" y2=""16.65""/></svg>");

    internal static readonly string EditorGradedFeedbackJs =
        WebAppRuntimeAssetLoader.Load("auxiliary", "editor-graded-feedback.js");

    private static string BuildMediaZoomJs() =>
        WebAppRuntimeAssetLoader.Load("auxiliary", "media-zoom.js")
            .Replace(
                "/*!__CREATE_ZOOMABLE_IMAGE_NODE_JS__*/",
                BuildCreateZoomableImageNodeJs(@"<svg class=""mby-zoom-icon"" viewBox=""0 0 24 24"" fill=""none"" stroke=""#ffffff"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round"" aria-hidden=""true""><use href=""#mby-ico-zoom""/></svg>") + "\n",
                StringComparison.Ordinal);

    private static string BuildGradedCoreJs() =>
        WebAppRuntimeAssetLoader.Load("auxiliary", "graded-core.js")
            .Replace("/*!__EDITOR_GRADED_FEEDBACK_JS__*/", EditorGradedFeedbackJs + "\n", StringComparison.Ordinal);

    public static IReadOnlyList<WebComponentModule> Modules { get; } =
    [
        new("media-zoom", "auxiliary", f => f.HasImages, WebAppRuntimeAssetLoader.Load("auxiliary", "media-zoom.css"), BuildMediaZoomJs()),
        new("links", "auxiliary", f => f.HasNativeLinks, WebAppRuntimeAssetLoader.Load("auxiliary", "links.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "links.js")),
        new("quiz-bundle", "auxiliary", f => f.Has(WebAppFeatures.QuizBundle) || f.Has(WebAppFeatures.Case), WebAppRuntimeAssetLoader.Load("auxiliary", "quiz-bundle.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "quiz-bundle.js")),
        new("graded-core", "auxiliary", f => f.HasAnyGradedQuestion, WebAppRuntimeAssetLoader.Load("auxiliary", "graded-core.css"), BuildGradedCoreJs()),
        new("rating-row", "auxiliary", f => f.HasRatingRow, WebAppRuntimeAssetLoader.Load("auxiliary", "rating-row.css"), null),
        new("dnd-shuffle", "auxiliary", f => f.HasShuffle, WebAppRuntimeAssetLoader.Load("auxiliary", "dnd-shuffle.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "dnd-shuffle.js")),
        new("callout-badges", "auxiliary", f => f.Has(WebAppFeatures.Relabel) || f.Has(WebAppFeatures.DiagramExplore), WebAppRuntimeAssetLoader.Load("auxiliary", "callout-badges.css"), WebAppRuntimeAssetLoader.Load("auxiliary", "callout-badges.js"))
    ];
}
