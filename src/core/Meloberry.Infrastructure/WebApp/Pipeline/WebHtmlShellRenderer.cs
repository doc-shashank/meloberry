using System.Net;
using System.Text;
using Meloberry.Application.Kernel;
using Meloberry.Infrastructure.WebApp.Features;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal static class WebHtmlShellRenderer
{
    private static readonly IReadOnlyList<WebSvgSymbol> PlayerCoreSymbols =
    [
        new("mby-ico-save", "0 0 24 24", "<path d=\"M17 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7l-4-4zm-5 16c-1.66 0-3-1.34-3-3s1.34-3 3-3 3 1.34 3 3-1.34 3-3 3zm3-10H5V5h10v4z\"/>"),
        new("mby-ico-github", "0 0 24 24", "<path d=\"M12 .5C5.65.5.5 5.65.5 12c0 5.08 3.29 9.39 7.86 10.91.58.11.79-.25.79-.56 0-.28-.01-1.02-.02-2-3.2.7-3.87-1.54-3.87-1.54-.52-1.33-1.28-1.68-1.28-1.68-1.05-.71.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.77 2.7 1.26 3.36.96.1-.75.4-1.26.73-1.55-2.55-.29-5.24-1.28-5.24-5.68 0-1.26.45-2.29 1.19-3.09-.12-.29-.52-1.47.11-3.06 0 0 .97-.31 3.17 1.18a11.1 11.1 0 0 1 5.78 0c2.2-1.49 3.17-1.18 3.17-1.18.63 1.59.23 2.77.11 3.06.74.8 1.19 1.83 1.19 3.09 0 4.41-2.69 5.39-5.25 5.67.41.36.78 1.07.78 2.15 0 1.55-.01 2.8-.01 3.18 0 .31.21.67.8.56A11.51 11.51 0 0 0 23.5 12C23.5 5.65 18.35.5 12 .5z\"/>"),
        new("mby-ico-article", "0 0 24 24", "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Z\"/><path d=\"M14 2v6h6\"/><line x1=\"8\" y1=\"13\" x2=\"16\" y2=\"13\"/><line x1=\"8\" y1=\"17\" x2=\"13\" y2=\"17\"/>", "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\""),
        new("mby-ico-quiz", "0 0 24 24", "<rect x=\"4\" y=\"3\" width=\"16\" height=\"18\" rx=\"2\"/><path d=\"m8.5 9.5 1.5 1.5 3-3\"/><line x1=\"14.5\" y1=\"9.5\" x2=\"17\" y2=\"9.5\"/><path d=\"m8.5 14.5 1.5 1.5 3-3\"/><line x1=\"14.5\" y1=\"14.5\" x2=\"17\" y2=\"14.5\"/>", "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\""),
        new("mby-ico-case-study", "0 0 24 24", "<rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2\"/><path d=\"M9 12h6\"/><path d=\"M12 9v6\"/>", "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\""),
        new("mby-ico-summary", "0 0 24 24", "<path d=\"M3 3v18h18\"/><path d=\"M7 15v2\"/><path d=\"M11 11v6\"/><path d=\"M15 7v10\"/><path d=\"M19 10v7\"/>", "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\""),
        new("mby-ico-retry", "0 0 24 24", "<path d=\"M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16\"/><path d=\"M3 21v-5h5\"/><path d=\"M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8\"/><path d=\"M21 3v5h-5\"/>", "fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"")
    ];

    private static readonly IReadOnlyList<WebSvgSymbol> TableSymbols =
    [
        new("mby-ico-eye", "0 0 24 24", "<path d=\"M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>"),
        new("mby-ico-eye-off", "0 0 24 24", "<path d=\"M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24\"/><line x1=\"1\" y1=\"1\" x2=\"23\" y2=\"23\"/>")
    ];

    public static string RenderSvgSprite(WebFeatureContext context, WebAppFeatureRegistry? featureRegistry = null)
    {
        var registry = featureRegistry ?? WebAppFeatureRegistry.Default;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var symbols = new List<WebSvgSymbol>();

        void AddSymbol(WebSvgSymbol sym)
        {
            if (seen.Add(sym.Id))
                symbols.Add(sym);
        }

        if (context.Surface == WebHostSurface.Player)
        {
            foreach (var sym in PlayerCoreSymbols)
                AddSymbol(sym);
        }

        if (context.Features.HasSpec("table"))
        {
            foreach (var sym in TableSymbols)
                AddSymbol(sym);
        }

        foreach (var feat in registry.ResolveEnabled(context))
        {
            foreach (var sym in feat.GetSvgSymbols(context))
                AddSymbol(sym);
        }

        if (symbols.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("  <svg class=\"hidden\" aria-hidden=\"true\">");
        sb.AppendLine("    <defs>");
        foreach (var sym in symbols)
        {
            var extra = string.IsNullOrWhiteSpace(sym.ExtraAttributes) ? string.Empty : " " + sym.ExtraAttributes.Trim();
            sb.Append("      <symbol id=\"").Append(sym.Id).Append("\" viewBox=\"").Append(sym.ViewBox).Append('"').Append(extra).Append('>').Append(sym.InnerMarkup).AppendLine("</symbol>");
        }
        sb.AppendLine("    </defs>");
        sb.Append("  </svg>");
        return sb.ToString();
    }

    public static string RenderSlot(WebHtmlSlot slot, WebFeatureContext context, WebAppFeatureRegistry? featureRegistry = null)
    {
        var registry = featureRegistry ?? WebAppFeatureRegistry.Default;
        var parts = new List<string>();
        foreach (var feat in registry.ResolveEnabled(context))
        {
            var snippet = feat.RenderHtmlSlot(slot, context);
            if (!string.IsNullOrWhiteSpace(snippet))
                parts.Add(snippet.TrimEnd('\r', '\n'));
        }
        return parts.Count == 0 ? string.Empty : string.Join('\n', parts);
    }

    public static string RenderPlayerDocument(
        string title,
        string? description,
        HostMetadata toolMeta,
        WebFeatureContext context,
        string headResourcesHtml,
        string bodyScriptsHtml,
        WebAppFeatureRegistry? featureRegistry = null)
    {
        var headExtra = RenderSlot(WebHtmlSlot.HeadExtra, context, featureRegistry);
        var svgSprite = RenderSvgSprite(context, featureRegistry);
        var topbarLeftExtra = RenderSlot(WebHtmlSlot.TopbarLeftActions, context, featureRegistry);
        var topbarRightExtra = RenderSlot(WebHtmlSlot.TopbarRightActions, context, featureRegistry);
        var settingsQuickActions = RenderSlot(WebHtmlSlot.SettingsQuickActions, context, featureRegistry);
        var settingsSections = RenderSlot(WebHtmlSlot.SettingsSections, context, featureRegistry);
        var settingsFooter = RenderSlot(WebHtmlSlot.SettingsFooter, context, featureRegistry);
        var viewportOverlays = RenderSlot(WebHtmlSlot.ViewportOverlays, context, featureRegistry);
        var modalsHtml = RenderSlot(WebHtmlSlot.Modals, context, featureRegistry);
        var popoversHtml = RenderSlot(WebHtmlSlot.Popovers, context, featureRegistry);

        var quickActionsBlock = string.IsNullOrWhiteSpace(settingsQuickActions)
            ? string.Empty
            : $"            <div class=\"mby-settings-quick-actions\">\n{settingsQuickActions}\n            </div>\n            <hr class=\"mby-popover-sep\" />\n";

        var settingsSectionsBlock = string.IsNullOrWhiteSpace(settingsSections)
            ? string.Empty
            : settingsSections + "\n";

        var settingsFooterBlock = string.IsNullOrWhiteSpace(settingsFooter)
            ? string.Empty
            : $"            <div class=\"mby-reader-footer\">\n{settingsFooter}\n            </div>\n";

        var headExtraBlock = string.IsNullOrWhiteSpace(headExtra) ? string.Empty : headExtra + "\n";
        var svgBlock = string.IsNullOrWhiteSpace(svgSprite) ? string.Empty : svgSprite + "\n";
        var topbarLeftBlock = string.IsNullOrWhiteSpace(topbarLeftExtra) ? string.Empty : topbarLeftExtra + "\n";
        var topbarRightBlock = string.IsNullOrWhiteSpace(topbarRightExtra) ? string.Empty : topbarRightExtra + "\n";
        var viewportOverlaysBlock = string.IsNullOrWhiteSpace(viewportOverlays) ? string.Empty : viewportOverlays + "\n";
        var modalsBlock = string.IsNullOrWhiteSpace(modalsHtml) ? string.Empty : modalsHtml + "\n";
        var popoversBlock = string.IsNullOrWhiteSpace(popoversHtml) ? string.Empty : popoversHtml + "\n";

        return $$"""
<!DOCTYPE html>
<html lang="en" data-theme="{{WebUtility.HtmlEncode(context.ThemeMode)}}">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <meta name="generator" content="{{WebUtility.HtmlEncode($"{toolMeta.ProductName} ({toolMeta.ExecutableName}) {toolMeta.Version}")}}" />
  <title>{{WebUtility.HtmlEncode(title)}} — Meloberry</title>
  <link rel="icon" href="data:," />
{{headExtraBlock}}{{headResourcesHtml}}
</head>
<body>
{{svgBlock}}  <div class="mby-shell">
    <section id="greetingScreen" class="mby-greeting">
      <div class="mby-greeting-card">
        <div class="mby-type-tab">MELOBERRY</div>
        <div class="mby-greeting-body">
          <h1 id="greetingTitle" class="mby-greeting-title">{{WebUtility.HtmlEncode(title)}}</h1>
          <p id="greetingDesc" class="mby-greeting-desc">{{WebUtility.HtmlEncode(description ?? string.Empty)}}</p>
          <div id="greetingMeta" class="mby-greeting-meta"></div>
          <div class="mby-greeting-grading">
            <span class="mby-reader-label">Question Grading</span>
            <div class="mby-grading-cards" role="group" aria-label="Question Grading">
              <button class="mby-grading-card active" type="button" data-reader-grading-mode="immediate">
                <span class="mby-grading-card-ico" aria-hidden="true">
                  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>
                </span>
                <span class="mby-grading-card-copy">
                  <span class="mby-grading-card-title">Immediate</span>
                  <span class="mby-grading-card-sub">Check each question as you go</span>
                </span>
              </button>
              <button class="mby-grading-card" type="button" data-reader-grading-mode="deferred">
                <span class="mby-grading-card-ico" aria-hidden="true">
                  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 11l3 3L22 4"/><path d="M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11"/></svg>
                </span>
                <span class="mby-grading-card-copy">
                  <span class="mby-grading-card-title">After Completing All</span>
                  <span class="mby-grading-card-sub">Grade everything at session end</span>
                </span>
              </button>
            </div>
          </div>
          <div class="mby-greeting-actions">
            <button id="startSessionBtn" class="mby-nav-btn primary mby-start-btn" type="button">Start</button>
          </div>
        </div>
        <div id="greetingGeneratorFooter" class="mby-generator-footer"></div>
      </div>
    </section>
    <header id="playerTopbar" class="mby-topbar hidden">
      <div class="mby-topbar-left">
        <div class="mby-brand-shell">
          <div class="mby-brand-mark" aria-hidden="true">M</div>
          <div class="mby-brand-stack">
            <button id="topbarTitleBtn" class="mby-brand-back-btn" type="button" title="Back to greeting screen">
              <span class="mby-brand-back-ico" aria-hidden="true">←</span>
              <span id="topbarTitle" class="mby-brand">{{WebUtility.HtmlEncode(title)}}</span>
            </button>
            <div class="mby-comp-switcher-wrap">
              <button id="compSwitcherBtn" class="mby-comp-switcher-btn" type="button" aria-expanded="false" aria-controls="compSwitcherMenu">
                <span class="mby-comp-caret" aria-hidden="true">›</span>
                <span id="compSwitcherLabel" class="mby-comp-label"></span>
              </button>
              <div id="compSwitcherMenu" class="mby-dropdown-menu hidden" role="menu"></div>
            </div>
          </div>
        </div>
{{topbarLeftBlock}}      </div>
      <div class="mby-topbar-actions">
        <span id="idlePauseCue" class="mby-idle-cue hidden" aria-live="polite">Timer paused</span>
        <div id="topbarQuestionActions" class="mby-topbar-q-actions hidden" aria-label="Question actions"></div>
{{topbarRightBlock}}        <div class="mby-prev-wrap">
          <div id="prevCompMenu" class="mby-prev-menu hidden" role="menu">
            <button id="prevCompMenuItem" class="mby-prev-menu-item" type="button" role="menuitem">Previous Article</button>
          </div>
          <button id="prevBtn" class="mby-icon-btn" type="button" title="Previous (hold for previous section)" aria-label="Previous">&lt;</button>
        </div>
        <button id="nextBtn" class="mby-icon-btn primary" type="button" title="Next (hold to finish early)" aria-label="Next">&gt;</button>
        <div class="mby-reader-wrap">
          <button id="readerControlsBtn" class="mby-icon-btn" type="button" aria-expanded="false" aria-controls="readerControlsPopover" title="Menu &amp; Reader Settings" aria-label="Settings">
            <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
          </button>
          <div id="readerControlsPopover" class="mby-reader-popover hidden" role="dialog" aria-label="Settings and reader controls">
{{quickActionsBlock}}{{settingsSectionsBlock}}{{settingsFooterBlock}}          </div>
        </div>
      </div>
    </header>
    <main id="playerViewport" class="mby-viewport hidden">
      <button id="backToSummaryBtn" class="mby-back-summary-btn hidden" type="button">← Back to Session Summary</button>
      <div id="slidesTrack" class="mby-slides-track"></div>
{{viewportOverlaysBlock}}      <button id="scrollDownBtn" class="mby-scroll-down-btn hidden" type="button" title="Scroll down" aria-label="Scroll down">
        <svg class="mby-scroll-down-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="6 9 12 15 18 9"/></svg>
      </button>
    </main>
    <main id="finishScreen" class="mby-finish-viewport hidden"></main>
    <footer id="playerControls" class="mby-controls mby-qstrip-dock hidden" aria-label="Question selector">
      <div id="qStripHoverEdge" class="mby-qstrip-edge" aria-hidden="true"></div>
      <div class="mby-qstrip-inner">
        <button id="qStripLeftBtn" class="mby-qstrip-arrow hidden" type="button" aria-label="Scroll questions left">&lt;</button>
        <div id="qStripTrack" class="mby-qstrip-track"></div>
        <button id="qStripRightBtn" class="mby-qstrip-arrow hidden" type="button" aria-label="Scroll questions right">&gt;</button>
      </div>
      <div id="dotsNav" class="mby-dots hidden"></div>
    </footer>
  </div>
  <div id="earlyFinishModal" class="mby-modal hidden" role="dialog" aria-modal="true" aria-labelledby="earlyFinishTitle">
    <div class="mby-modal-card">
      <h2 id="earlyFinishTitle" class="mby-modal-title">Finish session early?</h2>
      <p class="mby-modal-text">You are in between components. Do you want to finish now and save your session analysis?</p>
      <div class="mby-modal-actions">
        <button id="continueSessionBtn" class="mby-nav-btn" type="button">Continue</button>
        <button id="finishBtn" class="mby-nav-btn primary" type="button">Finish</button>
      </div>
    </div>
  </div>
{{modalsBlock}}{{popoversBlock}}{{bodyScriptsHtml}}
</body>
</html>
""";
    }
}
