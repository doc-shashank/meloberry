using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class ReaderControlsFeature : IWebAppFeature
{
    public static ReaderControlsFeature Instance { get; } = new();
    public string Id => "reader-controls";
    public int Order => 100;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("reader-controls", "features", _ => true, null, WebAppRuntimeAssetLoader.Load("features", "reader-controls.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Surface == WebHostSurface.Player;

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;

    public string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context)
    {
        if (slot != WebHtmlSlot.SettingsSections)
            return null;

        return """
            <div class="mby-reader-section">
              <span class="mby-reader-label">Theme</span>
              <div class="mby-theme-swatches">
                <button class="mby-theme-swatch" type="button" data-reader-theme="berry"><span class="mby-swatch-dot" style="background:#b92b5d"></span>Berry</button>
                <button class="mby-theme-swatch" type="button" data-reader-theme="light"><span class="mby-swatch-dot" style="background:#f8f9fc"></span>Light</button>
                <button class="mby-theme-swatch" type="button" data-reader-theme="dark"><span class="mby-swatch-dot" style="background:#181a24"></span>Dark</button>
                <button class="mby-theme-swatch" type="button" data-reader-theme="paper"><span class="mby-swatch-dot" style="background:#f6efe2"></span>Paper</button>
              </div>
            </div>
            <div class="mby-reader-section">
              <span class="mby-reader-label">Text Scale</span>
              <div class="mby-scale-group">
                <button class="mby-scale-btn" type="button" data-reader-scale="s">S</button>
                <button class="mby-scale-btn" type="button" data-reader-scale="m">M</button>
                <button class="mby-scale-btn" type="button" data-reader-scale="l">L</button>
                <button class="mby-scale-btn" type="button" data-reader-scale="xl">XL</button>
              </div>
            </div>
            <div class="mby-reader-section">
              <span class="mby-reader-label">Reading Width</span>
              <div class="mby-width-group">
                <button class="mby-width-btn" type="button" data-reader-width="comfortable">Comfortable</button>
                <button class="mby-width-btn" type="button" data-reader-width="wide">Wide</button>
              </div>
            </div>
            <div class="mby-reader-section">
              <span class="mby-reader-label">Question Grading</span>
              <div class="mby-width-group">
                <button class="mby-width-btn" type="button" data-reader-grading-mode="immediate">Immediate</button>
                <button class="mby-width-btn" type="button" data-reader-grading-mode="deferred">At End</button>
              </div>
            </div>
            <div class="mby-reader-section">
              <span class="mby-reader-label">Flashcard / SRS Rating</span>
              <div class="mby-width-group">
                <button class="mby-width-btn" type="button" data-reader-fc-mode="4-tier">4-Tier</button>
                <button class="mby-width-btn" type="button" data-reader-fc-mode="2-state">2-State</button>
              </div>
            </div>
""";
    }
}
