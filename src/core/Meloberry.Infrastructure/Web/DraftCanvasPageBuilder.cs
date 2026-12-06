using System.Net;
using System.Text;
using System.Text.Json;
using Markdig;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Layouts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Infrastructure.Web;

/// <summary>
/// Builds the live 1:1 Organization Canvas preview HTML document rendered inside
/// Meloberry Desktop Studio's <c>&lt;iframe srcdoc&gt;</c> using <see cref="WebAppSharedStyles"/>.
/// </summary>
public sealed class DraftCanvasPageBuilder(ISpecIconProvider? specIconProvider = null) : IDraftCanvasPageBuilder
{
    private static readonly MarkdownPipeline MarkdownPipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    private readonly ISpecIconProvider _specIconProvider = specIconProvider ?? new EmbeddedSpecIconProvider();

    public string BuildHtml(
        WorkspaceDraft draft,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(layouts);

        var resolvedTheme = string.IsNullOrWhiteSpace(appTheme) ? "berry" : appTheme.Trim().ToLowerInvariant();
        if (resolvedTheme is not ("berry" or "light" or "dark" or "paper")) resolvedTheme = "berry";

        var icons = _specIconProvider.GetIcons();
        var activeComponents = draft.ResolveActiveComponents();
        var activeComp = !string.IsNullOrWhiteSpace(activeComponentId)
            ? activeComponents.FirstOrDefault(c => string.Equals(c.Id, activeComponentId, StringComparison.OrdinalIgnoreCase))
            : null;
        activeComp ??= activeComponents.FirstOrDefault();

        var profileKey = ResolveLayoutProfileKey(activeComp, activeQuestionSpecId);
        var layoutDict = ResolveLayoutValues(layouts, profileKey);
        var encodedLayoutJson = JsonSerializer.Serialize(layoutDict);

        var cardBodyHtml = BuildSlideBodyHtml(activeComp, activeQuestionSpecId, icons);

        return $$"""
<!DOCTYPE html>
<html lang="en" data-app-theme="{{resolvedTheme}}">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Meloberry Organization Canvas</title>
  <style>
{{WebAppSharedStyles.BuildEditorCss()}}
html, body { height: 100%; overflow: hidden; margin: 0; background: var(--bg); color: var(--text); }
.cv-scroll { height: 100%; overflow: auto; padding: 24px 28px 36px; display: flex; justify-content: center; align-items: flex-start; box-sizing: border-box; }
.cv-stage { width: 100%; max-width: 960px; display: flex; justify-content: center; }
.cv-spec-block { position: relative; border-radius: 12px; transition: outline-color 120ms ease, background 120ms ease; cursor: pointer; outline: 2px solid transparent; outline-offset: 4px; }
.cv-spec-block:hover { outline-color: color-mix(in srgb, var(--accent) 55%, transparent); }
.cv-spec-block.cv-selected { outline-color: var(--accent); }
.cv-empty-placeholder { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 14px 16px; border: 1.5px dashed var(--border); border-radius: 12px; background: color-mix(in srgb, var(--bg) 65%, var(--surface)); color: var(--muted); cursor: pointer; transition: border-color 140ms ease, background 140ms ease; }
.cv-empty-placeholder:hover, .cv-empty-placeholder.cv-selected { border-color: var(--accent); background: color-mix(in srgb, var(--accent-soft) 24%, var(--surface)); color: var(--text); }
.cv-empty-left { display: flex; align-items: center; gap: 10px; min-width: 0; }
.cv-empty-icon { width: 18px; height: 18px; display: inline-flex; align-items: center; justify-content: center; color: var(--accent); flex-shrink: 0; }
.cv-empty-icon svg { width: 18px; height: 18px; display: block; }
.cv-empty-title { font-size: 13px; font-weight: 700; color: var(--text); }
.cv-empty-sub { font-size: 12px; color: var(--muted); }
.cv-starter-btn { padding: 5px 10px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface); color: var(--text); font-size: 11.5px; font-weight: 650; cursor: pointer; flex-shrink: 0; }
.cv-starter-btn:hover { border-color: var(--accent); color: var(--accent); }
.cv-linked-file { display: flex; align-items: center; gap: 10px; padding: 12px 14px; border: 1px solid var(--border); border-radius: 10px; background: var(--bg); font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; color: var(--text); }
.cv-hover-tag { position: fixed; z-index: 60; pointer-events: none; padding: 3px 9px; border-radius: 6px; background: var(--accent); color: #ffffff; font-size: 11px; font-weight: 800; letter-spacing: 0.02em; box-shadow: 0 4px 12px rgba(15, 10, 20, 0.22); white-space: nowrap; }
.cv-hover-tag.hidden { display: none; }
.cv-empty-state { text-align: center; padding: 48px 24px; color: var(--muted); }
  </style>
</head>
<body>
  <div class="cv-scroll" id="canvasScroll">
    <div id="canvasStage" class="cv-stage" data-theme="{{resolvedTheme}}">
      {{cardBodyHtml}}
    </div>
  </div>
  <div id="cvHoverTag" class="cv-hover-tag hidden"></div>
  <script>
{{WebAppSharedStyles.BuildBaseCoreJs()}}
    const ACTIVE_LAYOUT = {{encodedLayoutJson}};
    const stageEl = document.getElementById('canvasStage');
    const hoverTag = document.getElementById('cvHoverTag');
    const cardEl = stageEl.querySelector('.mby-card');
    if (cardEl && typeof applySlideLayoutVars === 'function') {
      applySlideLayoutVars(cardEl, ACTIVE_LAYOUT);
    }

    window.addEventListener('message', (ev) => {
      const msg = ev.data;
      if (!msg || typeof msg !== 'object') return;
      if (msg.type === 'mby-host-theme' && typeof msg.theme === 'string') {
        const valid = ['berry', 'light', 'dark', 'paper'].includes(msg.theme) ? msg.theme : 'berry';
        document.documentElement.setAttribute('data-app-theme', valid);
        stageEl.setAttribute('data-theme', valid);
      } else if (msg.type === 'mby-canvas-highlight') {
        for (const el of stageEl.querySelectorAll('[data-canvas-spec-id]')) {
          el.classList.toggle('cv-selected', Boolean(msg.specId) && el.dataset.canvasSpecId === msg.specId);
        }
      }
    });

    stageEl.addEventListener('pointermove', (ev) => {
      const hit = ev.target.closest('[data-canvas-spec-id]');
      if (!hit) {
        hoverTag.classList.add('hidden');
        return;
      }
      const r = hit.getBoundingClientRect();
      hoverTag.textContent = hit.dataset.canvasTopic || 'Spec';
      hoverTag.classList.remove('hidden');
      hoverTag.style.left = Math.max(8, Math.min(r.left, window.innerWidth - 150)) + 'px';
      hoverTag.style.top = Math.max(8, r.top - 24) + 'px';
    });
    stageEl.addEventListener('pointerleave', () => hoverTag.classList.add('hidden'));

    document.addEventListener('click', (ev) => {
      const starterBtn = ev.target.closest('[data-cv-starter-spec]');
      if (starterBtn) {
        ev.preventDefault();
        ev.stopPropagation();
        window.parent.postMessage({
          type: 'mby-canvas-starter',
          compId: starterBtn.dataset.cvStarterComp || '',
          specId: starterBtn.dataset.cvStarterSpec || ''
        }, '*');
        return;
      }

      const specEl = ev.target.closest('[data-canvas-spec-id]');
      if (specEl) {
        ev.preventDefault();
        ev.stopPropagation();
        const r = specEl.getBoundingClientRect();
        window.parent.postMessage({
          type: 'mby-canvas-select',
          compId: specEl.dataset.canvasCompId || '',
          specId: specEl.dataset.canvasSpecId || '',
          rect: { left: r.left, top: r.top, right: r.right, bottom: r.bottom, width: r.width, height: r.height }
        }, '*');
        return;
      }

      window.parent.postMessage({ type: 'mby-canvas-dismiss' }, '*');
    });
  </script>
</body>
</html>
""";
    }

    private static string ResolveLayoutProfileKey(BlueprintComponent? comp, string? activeQuestionSpecId)
    {
        if (comp is null) return "article";
        if (comp.Kind == BlueprintComponentKind.Article) return "article";
        var items = comp.OrderedItems ?? [];
        var qSpec = !string.IsNullOrWhiteSpace(activeQuestionSpecId)
            ? items.FirstOrDefault(s => string.Equals(s.Id, activeQuestionSpecId, StringComparison.OrdinalIgnoreCase))
            : items.FirstOrDefault();
        return string.Equals(qSpec?.Topic, "flashcard", StringComparison.OrdinalIgnoreCase) ? "flashcard" : "mcq";
    }

    private static Dictionary<string, string> ResolveLayoutValues(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string profileKey)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (layouts.TryGetValue(profileKey, out var profile))
        {
            foreach (var kv in profile.Values)
                result[kv.Key] = kv.Value;
        }
        return result;
    }

    private static string BuildSlideBodyHtml(
        BlueprintComponent? comp,
        string? activeQuestionSpecId,
        IReadOnlyDictionary<string, string> icons)
    {
        if (comp is null)
        {
            return """<div class="mby-card"><div class="mby-card-body cv-empty-state"><h3>No slides yet</h3><p>Use the filmstrip below to add an Article or Quiz.</p></div></div>""";
        }

        var sb = new StringBuilder();
        var compTitle = WebUtility.HtmlEncode(comp.Title ?? (comp.Kind == BlueprintComponentKind.Quiz ? "Untitled Quiz" : "Untitled Article"));
        var tabLabel = comp.Kind == BlueprintComponentKind.Quiz
            ? $"QUIZ · {compTitle}"
            : $"ARTICLE · {compTitle}";

        sb.Append("""<div class="mby-card">""");
        sb.Append($"""<div class="mby-upper-tab">{tabLabel}</div>""");
        sb.Append("""<div class="mby-card-body">""");

        var items = comp.OrderedItems ?? [];
        if (items.Count == 0)
        {
            sb.Append("""<div class="cv-empty-state"><p>This slide has no specs yet. Add a spec from the filmstrip or toolbar.</p></div>""");
        }
        else if (comp.Kind == BlueprintComponentKind.Quiz)
        {
            var qSpec = !string.IsNullOrWhiteSpace(activeQuestionSpecId)
                ? items.FirstOrDefault(s => string.Equals(s.Id, activeQuestionSpecId, StringComparison.OrdinalIgnoreCase))
                : null;
            qSpec ??= items[0];
            AppendSpecHtml(sb, comp.Id, qSpec, icons);
        }
        else
        {
            sb.Append("""<div class="mby-article-blocks">""");
            foreach (var spec in items)
            {
                AppendSpecHtml(sb, comp.Id, spec, icons);
            }
            sb.Append("</div>");
        }

        sb.Append("</div></div>");
        return sb.ToString();
    }

    private static void AppendSpecHtml(
        StringBuilder sb,
        string compId,
        BlueprintSpecInstance spec,
        IReadOnlyDictionary<string, string> icons)
    {
        var encCompId = WebUtility.HtmlEncode(compId);
        var encSpecId = WebUtility.HtmlEncode(spec.Id);
        var encTopic = WebUtility.HtmlEncode(spec.Topic);
        var iconSvg = icons.TryGetValue(spec.Topic, out var svg) ? svg : string.Empty;

        var mode = spec.Content?.Mode ?? BlueprintContentMode.None;
        bool isEmpty = mode switch
        {
            BlueprintContentMode.RawText => string.IsNullOrWhiteSpace(spec.Content?.RawText),
            BlueprintContentMode.MarkdownFile => string.IsNullOrWhiteSpace(spec.Content?.MarkdownFilePath),
            BlueprintContentMode.ImageFile => string.IsNullOrWhiteSpace(spec.Content?.ImagePath),
            _ => true
        };

        if (isEmpty)
        {
            sb.Append($"""
<div class="cv-empty-placeholder" data-canvas-comp-id="{encCompId}" data-canvas-spec-id="{encSpecId}" data-canvas-topic="{encTopic}">
  <div class="cv-empty-left">
    <span class="cv-empty-icon" aria-hidden="true">{iconSvg}</span>
    <div>
      <div class="cv-empty-title">{encTopic}</div>
      <div class="cv-empty-sub">Click to add content...</div>
    </div>
  </div>
  <button type="button" class="cv-starter-btn" data-cv-starter-comp="{encCompId}" data-cv-starter-spec="{encSpecId}">+ Starter</button>
</div>
""");
            return;
        }

        sb.Append($"""<div class="cv-spec-block" data-canvas-comp-id="{encCompId}" data-canvas-spec-id="{encSpecId}" data-canvas-topic="{encTopic}">""");

        if (mode == BlueprintContentMode.RawText)
        {
            var rendered = Markdown.ToHtml(spec.Content!.RawText!, MarkdownPipeline);
            sb.Append(rendered);
        }
        else if (mode == BlueprintContentMode.MarkdownFile)
        {
            var path = WebUtility.HtmlEncode(spec.Content!.MarkdownFilePath!);
            sb.Append($"""<div class="cv-linked-file"><span>Linked Markdown:</span> <strong>{path}</strong></div>""");
        }
        else if (mode == BlueprintContentMode.ImageFile)
        {
            var path = WebUtility.HtmlEncode(spec.Content!.ImagePath!);
            var caption = WebUtility.HtmlEncode(spec.Content.Caption ?? string.Empty);
            sb.Append($"""<figure class="mby-figure"><div class="cv-linked-file"><span>Image:</span> <strong>{path}</strong></div>""");
            if (!string.IsNullOrWhiteSpace(caption))
                sb.Append($"""<figcaption class="mby-figcaption">{caption}</figcaption>""");
            sb.Append("</figure>");
        }

        sb.Append("</div>");
    }
}
