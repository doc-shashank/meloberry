using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class PrintSheetFeature : IWebAppFeature
{
    public static PrintSheetFeature Instance { get; } = new();
    public string Id => "print-sheet";
    public int Order => 90;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("print-sheet", "features", _ => true, null, WebAppRuntimeAssetLoader.Load("features", "print-sheet.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Surface == WebHostSurface.Player;

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;

    public string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context) => slot switch
    {
        WebHtmlSlot.SettingsQuickActions =>
            "              <button id=\"printSheetBtn\" class=\"mby-dropdown-item\" type=\"button\" title=\"Print or save PDF study sheet\"><span>🖨 Print / PDF</span></button>",
        WebHtmlSlot.ViewportOverlays =>
            "      <section id=\"printAnswerKey\" class=\"mby-print-answer-key\" aria-label=\"Printable Answer Key\"></section>",
        WebHtmlSlot.Modals => """
  <div id="printModal" class="mby-modal hidden" role="dialog" aria-modal="true" aria-labelledby="printModalTitle">
    <div class="mby-modal-card">
      <h2 id="printModalTitle" class="mby-modal-title">Print / Save as PDF</h2>
      <p class="mby-modal-text">Choose how to format this study session for paper or PDF export.</p>
      <div class="mby-print-options">
        <label class="mby-print-choice">
          <input type="radio" name="mbyPrintMode" value="worksheet" checked />
          <span>
            <span class="mby-print-choice-title">Blank Study Worksheet</span>
            <span class="mby-print-choice-sub">Hides answers, flashcard backs, locked reveals, and explanations for practice on paper.</span>
          </span>
        </label>
        <label class="mby-print-choice">
          <input type="radio" name="mbyPrintMode" value="answer-key" />
          <span>
            <span class="mby-print-choice-title">Complete Guide with Answer Key</span>
            <span class="mby-print-choice-sub">Expands all reveals and appends a structured Answer Key &amp; Explanations section.</span>
          </span>
        </label>
      </div>
      <div class="mby-modal-actions">
        <button id="printCancelBtn" class="mby-nav-btn" type="button">Cancel</button>
        <button id="printConfirmBtn" class="mby-nav-btn primary" type="button">Print / Save PDF</button>
      </div>
    </div>
  </div>
""",
        _ => null
    };
}
