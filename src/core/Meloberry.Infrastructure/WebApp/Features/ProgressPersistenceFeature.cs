using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class ProgressPersistenceFeature : IWebAppFeature
{
    public static ProgressPersistenceFeature Instance { get; } = new();
    public string Id => "progress-persistence";
    public int Order => 110;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("progress-persistence", "features", _ => true, null, WebAppRuntimeAssetLoader.Load("features", "progress-persistence.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Surface == WebHostSurface.Player;

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;

    public string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context) => slot switch
    {
        WebHtmlSlot.SettingsFooter =>
            "              <button id=\"resetProgressBtn\" class=\"mby-reader-reset-btn\" type=\"button\">Reset Progress</button>",
        WebHtmlSlot.Modals => """
  <div id="resumeBanner" class="mby-resume-banner hidden" role="status" aria-live="polite">
    <span id="resumeBannerText">Resumed from slide 1</span>
    <button id="resumeBannerDismiss" class="mby-resume-dismiss" type="button" aria-label="Dismiss resume banner">✕</button>
  </div>
  <div id="resetProgressModal" class="mby-modal hidden" role="dialog" aria-modal="true" aria-labelledby="resetProgressTitle">
    <div class="mby-modal-card">
      <h2 id="resetProgressTitle" class="mby-modal-title">Reset all progress?</h2>
      <p class="mby-modal-text">This will clear all saved answers, ratings, and timers for this session and restart from the beginning. This action cannot be undone.</p>
      <div class="mby-modal-actions">
        <button id="resetProgressCancelBtn" class="mby-nav-btn" type="button">Cancel</button>
        <button id="resetProgressConfirmBtn" class="mby-nav-btn danger" type="button">Reset Progress</button>
      </div>
    </div>
  </div>
""",
        _ => null
    };
}
