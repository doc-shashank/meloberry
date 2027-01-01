using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Features;
using Meloberry.Infrastructure.WebApp.Pipeline;
using Meloberry.Infrastructure.WebApp.Specs.Questions;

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

    public static string BuildEditorCss()
    {
        var editorCtx = new WebFeatureContext(
            WebHostSurface.LayoutEditor,
            WebAppFeatureSet.All,
            IncludeAllThemes: true,
            SingleFile: false,
            ThemeMode: "berry",
            SessionMode: "standard");
        return $"{BuildThemeCss(null)}\n{EditorAppThemeCss}\n{BuildBaseCss()}\n{WebComponentCatalog.BuildCombinedCss(WebAppFeatureSet.All, featureContext: editorCtx)}";
    }

    public static string BuildCanvasCss(WebAppFeatureSet features, WebFeatureContext? canvasContext = null)
    {
        var ctx = canvasContext ?? new WebFeatureContext(
            WebHostSurface.DraftCanvas,
            features,
            IncludeAllThemes: true,
            SingleFile: false,
            ThemeMode: "berry",
            SessionMode: "standard");
        return $"{BuildThemeCss(null)}\n{EditorAppThemeCss}\n{BuildBaseCss()}\n{WebComponentCatalog.BuildCombinedCss(features, featureContext: ctx)}\n{WebAppRuntimeAssetLoader.Load("canvas", "draft-canvas.css")}";
    }

    public static string BuildRegistryJs() =>
        WebAppRuntimeAssetLoader.Load("core", "mby-registry.js");

    public static string BuildBaseCoreJs(WebAppFeatureSet? features = null) =>
        $"{WebLayoutCssVarCatalog.BuildCssVarBootstrapJs(features ?? WebAppFeatureSet.All)}\n{WebAppRuntimeAssetLoader.Load("core", "shared-vars.js")}";

    public static string BuildEditorCoreJs() =>
        $"{BuildRegistryJs()}\n{BuildBaseCoreJs(WebAppFeatureSet.All)}\n{MediaZoomFeature.EditorMediaZoomJs}\n{GradedCoreFeature.EditorGradedFeedbackJs}\n{FlashcardWebSpecPlugin.FlashcardFlipJs}";
}
