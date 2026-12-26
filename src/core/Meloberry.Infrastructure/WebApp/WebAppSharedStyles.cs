using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Components.AuxiliarySpecs;
using Meloberry.Infrastructure.WebApp.Components.ContentSpecs;

namespace Meloberry.Infrastructure.WebApp;

/// <summary>
/// Canonical CSS tokens, base component styles, and shared DOM/flashcard runtime JS shared identically
/// between <see cref="SlidingWebAppGenerator"/>, <see cref="DraftCanvasPageBuilder"/>, and <see cref="LayoutEditorPageBuilder"/>.
/// </summary>
internal static class WebAppSharedStyles
{
    public static string BuildThemeCss(string? activeTheme) =>
        ThemeCssTokens.BuildThemeCss(activeTheme);

    private const string EditorAppThemeCss = ThemeCssTokens.EditorAppThemeCss;

    public static string BuildBaseCss() =>
        WebAppRuntimeAssetLoader.Load("core", "base.css");

    public static string BuildEditorCss() =>
        $"{BuildThemeCss(null)}\n{EditorAppThemeCss}\n{BuildBaseCss()}\n{WebComponentCatalog.BuildCombinedCss(WebAppFeatureSet.All)}";

    public static string BuildCanvasCss(WebAppFeatureSet features) =>
        $"{BuildThemeCss(null)}\n{EditorAppThemeCss}\n{BuildBaseCss()}\n{WebComponentCatalog.BuildCombinedCss(features)}\n{WebAppRuntimeAssetLoader.Load("canvas", "draft-canvas.css")}";

    public static string BuildBaseCoreJs() =>
        WebAppRuntimeAssetLoader.Load("core", "shared-vars.js");

    public static string BuildEditorCoreJs() =>
        $"{BuildBaseCoreJs()}\n{AuxiliarySpecsCatalog.EditorMediaZoomJs}\n{AuxiliarySpecsCatalog.EditorGradedFeedbackJs}\n{QuestionSpecsSet1.FlashcardFlipJs}";
}
