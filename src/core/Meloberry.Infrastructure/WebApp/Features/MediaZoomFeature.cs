using System.Text.Json;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class MediaZoomFeature : IWebAppFeature
{
    public static MediaZoomFeature Instance { get; } = new();
    public string Id => "media-zoom";
    public int Order => 10;

    private static string BuildCreateZoomableImageNodeJs(string magnifierIconSvgLiteral) =>
        WebAppRuntimeAssetLoader.Load("auxiliary", "create-zoomable-image-node.js")
            .Replace("__MAGNIFIER_ICON_SVG_JSON__", JsonSerializer.Serialize(magnifierIconSvgLiteral), StringComparison.Ordinal);

    internal static readonly string EditorMediaZoomJs = BuildCreateZoomableImageNodeJs(
        @"<svg class=""mby-zoom-icon"" viewBox=""0 0 24 24"" fill=""none"" stroke=""#ffffff"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round"" aria-hidden=""true""><circle cx=""11"" cy=""11"" r=""7""/><line x1=""21"" y1=""21"" x2=""16.65"" y2=""16.65""/></svg>");

    private static string BuildMediaZoomJs() =>
        WebAppRuntimeAssetLoader.Load("features", "media-zoom.js")
            .Replace(
                "/*!__CREATE_ZOOMABLE_IMAGE_NODE_JS__*/",
                BuildCreateZoomableImageNodeJs(@"<svg class=""mby-zoom-icon"" viewBox=""0 0 24 24"" fill=""none"" stroke=""#ffffff"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round"" aria-hidden=""true""><use href=""#mby-ico-zoom""/></svg>") + "\n",
                StringComparison.Ordinal);

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("media-zoom", "auxiliary", f => f.HasCapability(WebCapabilities.Images), WebAppRuntimeAssetLoader.Load("auxiliary", "media-zoom.css"), BuildMediaZoomJs())
    ]);

    private static readonly IReadOnlyList<WebSvgSymbol> Symbols =
    [
        new("mby-ico-zoom", "0 0 24 24", "<circle cx=\"11\" cy=\"11\" r=\"7\"/><line x1=\"21\" y1=\"21\" x2=\"16.65\" y2=\"16.65\"/>")
    ];

    public bool IsEnabled(WebFeatureContext context) =>
        context.Features.HasCapability(WebCapabilities.Images);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;

    public IReadOnlyList<WebSvgSymbol> GetSvgSymbols(WebFeatureContext context) => Symbols;

    public string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context)
    {
        if (slot != WebHtmlSlot.Modals)
            return null;

        return """
  <div id="imageZoomModal" class="mby-zoom-modal hidden" role="dialog" aria-modal="true" aria-label="Zoomable image viewer">
    <div class="mby-zoom-topbar">
      <span id="zoomPercentBadge" class="mby-zoom-pill">100%</span>
      <div class="mby-zoom-actions">
        <button id="zoomResetBtn" class="mby-zoom-btn hidden" type="button">Reset</button>
        <button id="zoomOutBtn" class="mby-zoom-btn" type="button">−</button>
        <button id="zoomInBtn" class="mby-zoom-btn" type="button">+</button>
        <button id="zoomCloseBtn" class="mby-zoom-btn" type="button" aria-label="Close zoom view">✕</button>
      </div>
    </div>
    <div id="zoomStage" class="mby-zoom-stage"><div id="zoomTargetWrap" class="mby-zoom-target-wrap"><img id="zoomTargetImg" class="mby-zoom-img" alt="Zoomed diagram" draggable="false" /><div id="zoomOverlayHost" class="mby-zoom-overlay-host"></div></div></div>
  </div>
""";
    }
}
