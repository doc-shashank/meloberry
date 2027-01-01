using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class SearchFeature : IWebAppFeature
{
    public static SearchFeature Instance { get; } = new();
    public string Id => "search";
    public int Order => 80;

    private static readonly Lazy<IReadOnlyList<WebComponentModule>> Modules = new(() =>
    [
        new("search", "features", _ => true, null, WebAppRuntimeAssetLoader.Load("features", "search.js"))
    ]);

    public bool IsEnabled(WebFeatureContext context) =>
        context.Surface == WebHostSurface.Player;

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => Modules.Value;

    public string? RenderHtmlSlot(WebHtmlSlot slot, WebFeatureContext context) => slot switch
    {
        WebHtmlSlot.SettingsQuickActions =>
            "              <button id=\"topbarSearchBtn\" class=\"mby-dropdown-item\" type=\"button\" title=\"Search (Ctrl+K or /)\"><span>🔍 Search</span><kbd>Ctrl+K</kbd></button>",
        WebHtmlSlot.Modals => """
  <div id="searchModal" class="mby-modal mby-search-modal hidden" role="dialog" aria-modal="true" aria-label="Search study materials">
    <div class="mby-search-card">
      <div class="mby-search-header">
        <span class="mby-search-icon-wrap" aria-hidden="true"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg></span>
        <input id="searchInput" class="mby-search-input" type="search" placeholder="Search concepts, figures, tables, callouts, questions..." autocomplete="off" />
        <button id="searchClearBtn" class="mby-search-clear-btn hidden" type="button" aria-label="Clear search">Clear</button>
        <button id="searchCloseBtn" class="mby-icon-btn" type="button" aria-label="Close search"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg></button>
      </div>
      <div id="searchFilters" class="mby-search-filters" role="tablist" aria-label="Search category filters"></div>
      <div id="searchMeta" class="mby-search-meta"></div>
      <div id="searchResults" class="mby-search-results" role="listbox"></div>
      <div id="searchFooter" class="mby-search-footer">
        <span><kbd>↑</kbd><kbd>↓</kbd> navigate</span>
        <span><kbd>Enter</kbd> jump</span>
        <span><kbd>Tab</kbd> filter</span>
        <span><kbd>Esc</kbd> close</span>
      </div>
    </div>
  </div>
""",
        _ => null
    };
}
