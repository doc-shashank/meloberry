using System.Net;
using System.Text;
using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.Infrastructure.WebApp.Components;
using static Meloberry.Infrastructure.WebApp.SlidingWebAppGenerator;

namespace Meloberry.Infrastructure.WebApp;

/// <summary>
/// Builds the live 1:1 Organization Canvas preview HTML document rendered inside
/// Meloberry Desktop Studio's <c>&lt;iframe srcdoc&gt;</c> using <see cref="WebAppSharedStyles"/>
/// and the real 19-spec <see cref="WebComponentCatalog"/> renderers.
/// </summary>
public sealed class DraftCanvasPageBuilder(
    IDeclarativeSpecLoader? specLoader = null,
    ISpecIconProvider? specIconProvider = null) : IDraftCanvasPageBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    private readonly IDeclarativeSpecLoader _specLoader = specLoader ?? new DeclarativeSpecLoader();
    private readonly ISpecIconProvider _specIconProvider = specIconProvider ?? new EmbeddedSpecIconProvider();

    public string BuildHtml(
        WorkspaceDraft draft,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null) =>
        BuildHtmlAsync(draft, draft.WorkingDirectory ?? string.Empty, layouts, activeComponentId, activeQuestionSpecId, appTheme)
            .GetAwaiter()
            .GetResult();

    public async Task<string> BuildHtmlAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? activeComponentId,
        string? activeQuestionSpecId,
        string? appTheme = null,
        IAssetUrlResolver? assetUrlResolver = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(layouts);

        var resolvedTheme = string.IsNullOrWhiteSpace(appTheme) ? "berry" : appTheme.Trim().ToLowerInvariant();
        if (resolvedTheme is not ("berry" or "light" or "dark" or "paper")) resolvedTheme = "berry";

        var fullWs = string.IsNullOrWhiteSpace(workspaceDirectory)
            ? string.Empty
            : Path.GetFullPath(workspaceDirectory);

        Func<string?, string?>? assetRewriter = null;
        if (!string.IsNullOrWhiteSpace(fullWs) && assetUrlResolver is not null)
        {
            assetRewriter = rawPath =>
            {
                if (string.IsNullOrWhiteSpace(rawPath)) return rawPath;
                if (rawPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    rawPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return rawPath;

                var normalized = ContentTopicCatalog.NormalizeRelativeAssetPath(rawPath) ?? rawPath.Trim();
                if (PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, normalized, out var fullPath) &&
                    File.Exists(fullPath))
                {
                    return assetUrlResolver.ResolveAssetUrl(fullPath) ?? rawPath;
                }
                return rawPath;
            };
        }

        var icons = _specIconProvider.GetIcons();
        var activeComponents = draft.ResolveActiveComponents();
        var activeComp = !string.IsNullOrWhiteSpace(activeComponentId)
            ? activeComponents.FirstOrDefault(c => string.Equals(c.Id, activeComponentId, StringComparison.OrdinalIgnoreCase))
            : null;
        activeComp ??= activeComponents.FirstOrDefault();

        var profilesMap = SlidingWebAppGenerator.BuildProfilesMap(layouts);
        var specPayloads = new List<CanvasSpecPayload>();
        var linkCardsDict = new Dictionary<string, LinkCardRenderModel>(StringComparer.OrdinalIgnoreCase);
        bool hasMath = false;

        if (activeComp is not null)
        {
            var items = activeComp.OrderedItems ?? [];
            IEnumerable<BlueprintSpecInstance> targetSpecs;
            if (activeComp.Kind == BlueprintComponentKind.Quiz && items.Count > 0)
            {
                var qSpec = !string.IsNullOrWhiteSpace(activeQuestionSpecId)
                    ? items.FirstOrDefault(s => string.Equals(s.Id, activeQuestionSpecId, StringComparison.OrdinalIgnoreCase))
                    : null;
                qSpec ??= items[0];
                targetSpecs = [qSpec];
            }
            else
            {
                targetSpecs = items;
            }

            foreach (var spec in targetSpecs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = await BuildSpecPayloadAsync(
                    activeComp,
                    spec,
                    fullWs,
                    layouts,
                    icons,
                    assetRewriter,
                    linkCardsDict,
                    cancellationToken);

                if (payload.ContainsMath)
                    hasMath = true;

                specPayloads.Add(payload);
            }
        }

        var canvasData = new CanvasPagePayload(
            HasComponent: activeComp is not null,
            CompId: activeComp?.Id ?? string.Empty,
            CompKind: activeComp?.Kind == BlueprintComponentKind.Quiz ? "quiz" : "article",
            CompTitle: activeComp?.Title ?? (activeComp?.Kind == BlueprintComponentKind.Quiz ? "Untitled Quiz" : "Untitled Article"),
            Profiles: profilesMap,
            LinkCards: linkCardsDict,
            Specs: specPayloads);

        var encodedDataJson = JsonSerializer.Serialize(canvasData, JsonOptions)
            .Replace("</script>", "<\\/script>", StringComparison.OrdinalIgnoreCase);

        var modulesJs = new StringBuilder();
        foreach (var mod in WebComponentCatalog.AllModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
            {
                modulesJs.AppendLine(mod.Js.TrimEnd());
            }
        }

        var katexHead = hasMath
            ? """  <link rel="stylesheet" href="https://app.meloberry.local/katex/katex.min.css" />"""
            : string.Empty;
        var katexScript = hasMath
            ? """  <script src="https://app.meloberry.local/katex/katex.min.js"></script>"""
            : string.Empty;

        return $$"""
<!DOCTYPE html>
<html lang="en" data-app-theme="{{resolvedTheme}}">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Meloberry Organization Canvas</title>
{{katexHead}}
  <style>
{{WebAppSharedStyles.BuildEditorCss()}}
html, body { height: 100%; overflow: hidden; margin: 0; background: var(--bg); color: var(--text); }
.cv-scroll { height: 100%; overflow: auto; padding: 24px 28px 36px; display: flex; justify-content: center; align-items: flex-start; box-sizing: border-box; }
.cv-stage { width: 100%; max-width: 960px; display: flex; justify-content: center; }
.cv-spec-block { position: relative; border-radius: 12px; transition: outline-color 120ms ease, background 120ms ease; outline: 2px solid transparent; outline-offset: 4px; }
.cv-spec-block:hover { outline-color: color-mix(in srgb, var(--accent) 55%, transparent); }
.cv-spec-block.cv-selected { outline-color: var(--accent); }
.cv-spec-chrome { position: absolute; top: -12px; right: 8px; z-index: 25; display: inline-flex; align-items: center; gap: 5px; opacity: 0; pointer-events: none; transition: opacity 120ms ease; }
.cv-spec-block:hover > .cv-spec-chrome,
.cv-spec-block.cv-selected > .cv-spec-chrome { opacity: 1; pointer-events: auto; }
.cv-spec-pill { padding: 2px 8px; border-radius: 6px; background: var(--surface); border: 1px solid var(--border); color: var(--muted); font-size: 10.5px; font-weight: 700; box-shadow: 0 3px 10px rgba(15, 10, 20, 0.14); white-space: nowrap; }
.cv-spec-edit-btn { padding: 2px 9px; border-radius: 6px; border: 1px solid var(--accent); background: var(--accent); color: #ffffff; font-size: 10.5px; font-weight: 750; cursor: pointer; box-shadow: 0 3px 10px rgba(15, 10, 20, 0.18); white-space: nowrap; }
.cv-spec-edit-btn:hover { filter: brightness(1.08); }
.cv-empty-placeholder { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 14px 16px; border: 1.5px dashed var(--border); border-radius: 12px; background: color-mix(in srgb, var(--bg) 65%, var(--surface)); color: var(--muted); cursor: pointer; transition: border-color 140ms ease, background 140ms ease; }
.cv-empty-placeholder:hover, .cv-empty-placeholder.cv-selected { border-color: var(--accent); background: color-mix(in srgb, var(--accent-soft) 24%, var(--surface)); color: var(--text); }
.cv-empty-left { display: flex; align-items: center; gap: 10px; min-width: 0; }
.cv-empty-icon { width: 18px; height: 18px; display: inline-flex; align-items: center; justify-content: center; color: var(--accent); flex-shrink: 0; }
.cv-empty-icon svg { width: 18px; height: 18px; display: block; }
.cv-empty-title { font-size: 13px; font-weight: 700; color: var(--text); display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.cv-empty-sub { font-size: 12px; color: var(--muted); }
.cv-starter-btn { padding: 5px 10px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface); color: var(--text); font-size: 11.5px; font-weight: 650; cursor: pointer; flex-shrink: 0; }
.cv-starter-btn:hover { border-color: var(--accent); color: var(--accent); }
.cv-spec-error { padding: 12px 14px; border-radius: 10px; border: 1px solid color-mix(in srgb, var(--bad) 50%, var(--border)); border-left: 4px solid var(--bad); background: color-mix(in srgb, var(--bad) 8%, var(--surface)); color: var(--text); font-size: 12.5px; display: flex; flex-direction: column; gap: 4px; cursor: pointer; }
.cv-spec-error-title { font-weight: 750; color: var(--bad); }
.cv-spec-error-hint { font-size: 11.5px; color: var(--muted); }
.cv-link-card-preview { padding: 11px 14px; border-radius: 11px; border: 1px dashed color-mix(in srgb, var(--select) 48%, var(--border)); background: color-mix(in srgb, var(--select-soft) 35%, var(--surface)); display: flex; flex-direction: column; gap: 6px; cursor: pointer; }
.cv-link-card-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; font-size: 12px; }
.cv-link-card-badge { padding: 2px 8px; border-radius: 999px; background: var(--select-soft); color: var(--select); font-size: 10px; font-weight: 800; letter-spacing: 0.04em; text-transform: uppercase; }
.cv-linked-badge { display: inline-flex; align-items: center; gap: 5px; font-family: ui-monospace, Consolas, monospace; font-size: 10.5px; color: var(--muted); padding: 2px 7px; border-radius: 6px; background: var(--bg); border: 1px solid var(--border); margin-bottom: 6px; }
.cv-empty-state { text-align: center; padding: 48px 24px; color: var(--muted); }
.cv-quiz-wrap { width: 100%; max-width: var(--card-max-width, 840px); }
.cv-quiz-wrap > .mby-card, .cv-quiz-wrap > .mby-flashcard-scene { margin: 0 auto; }
  </style>
</head>
<body>
  <svg class="hidden" aria-hidden="true">
    <defs>
      <symbol id="mby-ico-zoom" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></symbol>
      <symbol id="mby-ico-eye" viewBox="0 0 24 24"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/></symbol>
      <symbol id="mby-ico-eye-off" viewBox="0 0 24 24"><path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24"/><line x1="1" y1="1" x2="23" y2="23"/></symbol>
    </defs>
  </svg>
  <div class="cv-scroll" id="canvasScroll">
    <div id="canvasStage" class="cv-stage" data-theme="{{resolvedTheme}}"></div>
  </div>
  <div id="linkPreviewPopover" class="mby-link-popover hidden"></div>
  <div id="imageZoomModal" class="mby-zoom-modal hidden" role="dialog" aria-modal="true" aria-label="Zoomed image">
    <div class="mby-zoom-topbar">
      <span id="zoomPercentBadge" class="mby-zoom-pill">100%</span>
      <div class="mby-zoom-actions">
        <button id="zoomOutBtn" class="mby-zoom-btn" type="button">−</button>
        <button id="zoomInBtn" class="mby-zoom-btn" type="button">+</button>
        <button id="zoomResetBtn" class="mby-zoom-btn hidden" type="button">Reset</button>
        <button id="zoomCloseBtn" class="mby-zoom-btn" type="button">Close</button>
      </div>
    </div>
    <div id="zoomStage" class="mby-zoom-stage">
      <img id="zoomTargetImg" class="mby-zoom-img" alt="Zoomed diagram" draggable="false" />
    </div>
  </div>
{{katexScript}}
  <script>
{{WebAppSharedStyles.BuildBaseCoreJs()}}
{{modulesJs}}
    const CANVAS_DATA = {{encodedDataJson}};
    const DATA = {
      id: 'draft-canvas',
      title: CANVAS_DATA.compTitle || 'Draft',
      profiles: CANVAS_DATA.profiles || {},
      linkCards: CANVAS_DATA.linkCards || {},
      slides: []
    };
    const MBY = window.MBY;
    const stageEl = document.getElementById('canvasStage');
    const _plainDiv = document.createElement('div');
    function htmlToPlainText(html) {
      if (!html) return '';
      _plainDiv.innerHTML = html;
      return (_plainDiv.textContent || _plainDiv.innerText || '').replace(/\s+/g, ' ').trim();
    }
    function renderMathIn(root) {
      if (!root || typeof katex === 'undefined') return;
      root.querySelectorAll('.math').forEach(el => {
        let tex = (el.textContent || '').trim();
        const isDisplay = el.tagName === 'DIV' || (tex.startsWith('\\[') && tex.endsWith('\\]'));
        if ((tex.startsWith('\\(') && tex.endsWith('\\)')) || (tex.startsWith('\\[') && tex.endsWith('\\]')))
          tex = tex.slice(2, -2).trim();
        try { katex.render(tex, el, { displayMode: isDisplay, throwOnError: false }); } catch {}
      });
    }
    MBY.helpers.renderMathIn = renderMathIn;

    const mcqStateMap = new Map();
    const flashcardStateMap = new Map();
    const gradedStateMap = new Map();
    const metricById = new Map();
    const isGradedKind = k => Boolean(MBY.gradedKinds && MBY.gradedKinds[k]);
    const ctx = {
      DATA,
      getCurrentIndex: () => 0,
      setSessionStarted: () => {},
      greetingScreen: { classList: { contains: () => true } },
      activeQuizQuestionIdx: new Map(),
      quizControllers: new Map(),
      mcqStateMap,
      flashcardStateMap,
      gradedStateMap,
      metricById,
      isGradedKind,
      renderMathIn,
      htmlToPlainText,
      makeZoomImg: (src, alt) => MBY.helpers.makeZoomImg ? MBY.helpers.makeZoomImg(src, alt, ctx) : mk('img', 'mby-media-img'),
      openZoomLightbox: (src, alt) => MBY.helpers.openZoomLightbox?.(src, alt),
      updateScrollDownHint: () => {},
      renderSingleQuestionWidget: (q, onChanged, onFlipStart, onFlipEnd) => {
        const builder = MBY.questions[q.kind];
        return builder ? builder(q, ctx, onChanged, onFlipStart, onFlipEnd) : mk('div', 'mby-card', 'Unsupported question type: ' + q.kind);
      },
      closePrevCompMenu: () => {},
      flushActiveLeafTime: () => {},
      enterActiveLeaf: () => {},
      updateNavButtonsUi: () => {},
      scrollSlideToTop: () => {},
      goToSlide: () => {}
    };

    MBY.helpers.initZoom?.();
    if (DATA.profiles?.link) applyLinkRootLayoutVars(DATA.profiles.link, stageEl);

    function createSpecChrome(spec) {
      const chrome = mk('div', 'cv-spec-chrome');
      const label = spec.subtype ? `${spec.topic} · ${spec.subtype}` : spec.topic;
      chrome.appendChild(mk('span', 'cv-spec-pill', label));
      const editBtn = mk('button', 'cv-spec-edit-btn', 'Edit');
      editBtn.type = 'button';
      editBtn.dataset.cvEditSpec = spec.specId;
      editBtn.dataset.cvEditComp = CANVAS_DATA.compId;
      chrome.appendChild(editBtn);
      return chrome;
    }

    function renderEmptyPlaceholder(spec) {
      const wrap = mk('div', 'cv-empty-placeholder');
      wrap.dataset.canvasCompId = CANVAS_DATA.compId;
      wrap.dataset.canvasSpecId = spec.specId;
      wrap.dataset.canvasTopic = spec.topic;
      const left = mk('div', 'cv-empty-left');
      const icon = mk('span', 'cv-empty-icon');
      icon.setAttribute('aria-hidden', 'true');
      icon.innerHTML = spec.iconSvg || '';
      const meta = mk('div');
      const title = mk('div', 'cv-empty-title', spec.topic);
      if (spec.subtype) title.appendChild(mk('span', 'cv-spec-pill', spec.subtype));
      meta.appendChild(title);
      meta.appendChild(mk('div', 'cv-empty-sub', 'Click to add content...'));
      left.appendChild(icon);
      left.appendChild(meta);
      const starterBtn = mk('button', 'cv-starter-btn', '+ Starter');
      starterBtn.type = 'button';
      starterBtn.dataset.cvStarterComp = CANVAS_DATA.compId;
      starterBtn.dataset.cvStarterSpec = spec.specId;
      wrap.appendChild(left);
      wrap.appendChild(starterBtn);
      return wrap;
    }

    function renderErrorBlock(spec) {
      const box = mk('div', 'cv-spec-error');
      box.appendChild(mk('div', 'cv-spec-error-title', `${spec.topic}: ${spec.errorMessage || 'Invalid spec syntax'}`));
      if (spec.errorHint) box.appendChild(mk('div', 'cv-spec-error-hint', spec.errorHint));
      box.appendChild(mk('div', 'cv-spec-error-hint', 'Click to edit and fix this spec.'));
      return box;
    }

    function renderArticleBlockNode(b, slideStub) {
      if (b.kind === 'text' && b.textHtml) {
        const d = mk('div');
        d.dataset.blockId = b.id;
        d.innerHTML = b.textHtml;
        renderMathIn(d);
        return d;
      }
      if (b.kind === 'image' && b.imagePath) {
        const plainCap = htmlToPlainText(b.captionHtml);
        const figChildren = [ctx.makeZoomImg(b.imagePath, b.alt || plainCap)];
        if (b.captionHtml) {
          const figCap = mk('figcaption', 'mby-figcaption');
          figCap.innerHTML = b.captionHtml;
          renderMathIn(figCap);
          figChildren.push(figCap);
        }
        const fig = mk('figure', 'mby-figure', null, figChildren);
        fig.dataset.blockId = b.id;
        applySlideLayoutVars(fig, resolveSlideLayout(slideStub, 'article', 'image'));
        return fig;
      }
      const builder = MBY.blocks[b.kind];
      if (!builder) return null;
      const el = builder(b, ctx);
      if (el) applySlideLayoutVars(el, resolveSlideLayout(slideStub, 'article', b.kind));
      return el;
    }

    function renderLinkCardPreview(lc) {
      const box = mk('div', 'cv-link-card-preview');
      const head = mk('div', 'cv-link-card-head');
      head.appendChild(mk('span', 'cv-link-card-badge', `Link Card · mby://card/${lc.id}`));
      if (lc.title) head.appendChild(mk('strong', null, lc.title));
      box.appendChild(head);
      if (lc.imagePath) {
        box.appendChild(ctx.makeZoomImg(lc.imagePath, lc.title || lc.id));
      }
      if (lc.textHtml) {
        const body = mk('div', 'mby-link-popover-body');
        body.innerHTML = lc.textHtml;
        renderMathIn(body);
        box.appendChild(body);
      }
      return box;
    }

    function renderCanvas() {
      stageEl.innerHTML = '';
      if (!CANVAS_DATA.hasComponent) {
        const card = mk('div', 'mby-card', null, [
          mk('div', 'mby-card-body cv-empty-state', null, [
            mk('h3', null, 'No slides yet'),
            mk('p', null, 'Use the filmstrip below to add an Article or Quiz.')
          ])
        ]);
        applySlideLayoutVars(card, DATA.profiles.article || {});
        stageEl.appendChild(card);
        return;
      }

      const specs = CANVAS_DATA.specs || [];
      if (CANVAS_DATA.compKind === 'quiz') {
        const qSpec = specs[0];
        if (!qSpec) {
          const card = mk('div', 'mby-card', null, [
            createUpperTab(`QUIZ · ${CANVAS_DATA.compTitle}`),
            mk('div', 'mby-card-body cv-empty-state', null, [
              mk('p', null, 'This quiz has no questions yet. Click + Question in the filmstrip below.')
            ])
          ]);
          applySlideLayoutVars(card, DATA.profiles.mcq || {});
          stageEl.appendChild(card);
          return;
        }

        if (qSpec.isEmpty) {
          const card = mk('div', 'mby-card', null, [
            createUpperTab(`QUIZ · ${CANVAS_DATA.compTitle}`),
            mk('div', 'mby-card-body', null, [renderEmptyPlaceholder(qSpec)])
          ]);
          applySlideLayoutVars(card, DATA.profiles.mcq || {});
          stageEl.appendChild(card);
          return;
        }

        const wrap = mk('div', 'cv-spec-block cv-quiz-wrap');
        wrap.dataset.canvasCompId = CANVAS_DATA.compId;
        wrap.dataset.canvasSpecId = qSpec.specId;
        wrap.dataset.canvasTopic = qSpec.topic;
        wrap.appendChild(createSpecChrome(qSpec));
        if (qSpec.linkedFilePath) {
          wrap.appendChild(mk('div', 'cv-linked-badge', `Linked: ${qSpec.linkedFilePath}`));
        }
        if (qSpec.errorMessage || !qSpec.question) {
          const card = mk('div', 'mby-card', null, [
            createUpperTab(`QUIZ · ${CANVAS_DATA.compTitle}`),
            mk('div', 'mby-card-body', null, [renderErrorBlock(qSpec)])
          ]);
          applySlideLayoutVars(card, DATA.profiles.mcq || {});
          wrap.appendChild(card);
        } else {
          const widget = ctx.renderSingleQuestionWidget(qSpec.question, null, null, null);
          wrap.appendChild(widget);
        }
        stageEl.appendChild(wrap);
        return;
      }

      const slideStub = { id: CANVAS_DATA.compId, kind: 'article' };
      const card = mk('div', 'mby-card');
      applySlideLayoutVars(card, resolveSlideLayout(slideStub, 'article', 'article'));
      card.appendChild(createUpperTab(`ARTICLE · ${CANVAS_DATA.compTitle}`));
      const cardBody = mk('div', 'mby-card-body');

      if (specs.length === 0) {
        cardBody.appendChild(mk('div', 'cv-empty-state', null, [
          mk('p', null, 'This article has no blocks yet. Click + Block in the filmstrip below.')
        ]));
      } else {
        const stack = mk('div', 'mby-article-blocks');
        for (const spec of specs) {
          if (spec.isEmpty) {
            stack.appendChild(renderEmptyPlaceholder(spec));
            continue;
          }
          const wrapper = mk('div', 'cv-spec-block');
          wrapper.dataset.canvasCompId = CANVAS_DATA.compId;
          wrapper.dataset.canvasSpecId = spec.specId;
          wrapper.dataset.canvasTopic = spec.topic;
          wrapper.appendChild(createSpecChrome(spec));

          if (spec.linkedFilePath) {
            wrapper.appendChild(mk('div', 'cv-linked-badge', `Linked: ${spec.linkedFilePath}`));
          }

          if (spec.errorMessage) {
            wrapper.appendChild(renderErrorBlock(spec));
          } else {
            let renderedAny = false;
            for (const b of spec.blocks || []) {
              const node = renderArticleBlockNode(b, slideStub);
              if (node) { wrapper.appendChild(node); renderedAny = true; }
            }
            for (const lc of spec.linkCards || []) {
              wrapper.appendChild(renderLinkCardPreview(lc));
              renderedAny = true;
            }
            if (!renderedAny) {
              wrapper.appendChild(renderErrorBlock({ ...spec, errorMessage: 'No renderable content parsed for this spec.' }));
            }
          }
          stack.appendChild(wrapper);
        }
        cardBody.appendChild(stack);
      }

      card.appendChild(cardBody);
      stageEl.appendChild(card);

      if (MBY.helpers.initLinks && Object.keys(DATA.linkCards || {}).length > 0) {
        MBY.helpers.initLinks(DATA, ctx);
      }
    }

    renderCanvas();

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

    const INTERACTIVE_SELECTOR = [
      'button', 'input', 'textarea', 'select', 'a', 'label',
      '.mby-th-hideable', '.mby-cell-masked', '.mby-diagram-hotspot',
      '.mby-flashcard-scene', '.mby-case-tab', '.mby-native-link',
      '.mby-reveal-card', '.mby-mcq-opt', '.mby-error-chip',
      '.mby-classify-chip', '.mby-match-card', '.mby-mech-card',
      '.mby-relabel-box', '.mby-media-wrap:not(.is-static)'
    ].join(',');

    function selectSpecBlock(specEl) {
      const r = specEl.getBoundingClientRect();
      window.parent.postMessage({
        type: 'mby-canvas-select',
        compId: specEl.dataset.canvasCompId || '',
        specId: specEl.dataset.canvasSpecId || '',
        rect: { left: r.left, top: r.top, right: r.right, bottom: r.bottom, width: r.width, height: r.height }
      }, '*');
    }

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

      const editBtn = ev.target.closest('[data-cv-edit-spec]');
      if (editBtn) {
        ev.preventDefault();
        ev.stopPropagation();
        const specEl = editBtn.closest('[data-canvas-spec-id]');
        if (specEl) selectSpecBlock(specEl);
        return;
      }

      if (ev.target.closest('#imageZoomModal, #linkPreviewPopover')) return;

      const specEl = ev.target.closest('[data-canvas-spec-id]');
      if (specEl) {
        if (!specEl.classList.contains('cv-empty-placeholder') &&
            !ev.target.closest('.cv-spec-error') &&
            ev.target.closest(INTERACTIVE_SELECTOR)) {
          return;
        }
        ev.preventDefault();
        ev.stopPropagation();
        selectSpecBlock(specEl);
        return;
      }

      window.parent.postMessage({ type: 'mby-canvas-dismiss' }, '*');
    });
  </script>
</body>
</html>
""";
    }

    private async Task<CanvasSpecPayload> BuildSpecPayloadAsync(
        BlueprintComponent comp,
        BlueprintSpecInstance spec,
        string fullWs,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string> icons,
        Func<string?, string?>? assetRewriter,
        Dictionary<string, LinkCardRenderModel> allLinkCards,
        CancellationToken cancellationToken)
    {
        var iconSvg = icons.TryGetValue(spec.Topic, out var svg) ? svg : string.Empty;
        var mode = spec.Content?.Mode ?? BlueprintContentMode.None;
        bool isEmpty = mode switch
        {
            BlueprintContentMode.RawText => string.IsNullOrWhiteSpace(spec.Content?.RawText),
            BlueprintContentMode.MarkdownFile => string.IsNullOrWhiteSpace(spec.Content?.MarkdownFilePath),
            BlueprintContentMode.ImageFile => string.IsNullOrWhiteSpace(spec.Content?.ImagePath) && string.IsNullOrWhiteSpace(spec.Content?.RawText),
            _ => true
        };

        if (isEmpty)
        {
            return new CanvasSpecPayload(
                SpecId: spec.Id,
                Topic: spec.Topic,
                Subtype: spec.Subtype,
                IconSvg: iconSvg,
                IsEmpty: true);
        }

        string rawBody = string.Empty;
        string? linkedFilePath = null;
        if (mode == BlueprintContentMode.MarkdownFile)
        {
            linkedFilePath = spec.Content!.MarkdownFilePath;
            if (string.IsNullOrWhiteSpace(fullWs) ||
                !PathConfinement.TryResolveInside(fullWs, linkedFilePath, out var fullFile) ||
                !File.Exists(fullFile))
            {
                return new CanvasSpecPayload(
                    SpecId: spec.Id,
                    Topic: spec.Topic,
                    Subtype: spec.Subtype,
                    IconSvg: iconSvg,
                    IsEmpty: false,
                    LinkedFilePath: linkedFilePath,
                    ErrorMessage: $"Linked Markdown file '{linkedFilePath}' was not found.",
                    ErrorHint: "Check that the file exists inside the active workspace.");
            }
            rawBody = await File.ReadAllTextAsync(fullFile, cancellationToken);
        }
        else
        {
            rawBody = spec.Content?.RawText ?? string.Empty;
        }

        bool containsMath = rawBody.Contains('$', StringComparison.Ordinal) ||
                            rawBody.Contains(@"\(", StringComparison.Ordinal) ||
                            rawBody.Contains(@"\[", StringComparison.Ordinal);

        var parseRes = await _specLoader.ParseFragmentAsync(
            spec.Topic,
            rawBody,
            spec.Subtype,
            spec.Content?.ImagePath,
            spec.Content?.Caption,
            spec.Content?.AltText,
            cancellationToken);

        if (!parseRes.IsSuccess)
        {
            return new CanvasSpecPayload(
                SpecId: spec.Id,
                Topic: spec.Topic,
                Subtype: spec.Subtype,
                IconSvg: iconSvg,
                IsEmpty: false,
                LinkedFilePath: linkedFilePath,
                ErrorMessage: parseRes.Error!.Description,
                ErrorHint: parseRes.Error.Hint);
        }

        var articleBlocks = new List<ArticleBlock>();
        var linkCards = new List<ArticleLinkCard>();
        var quizQuestions = new List<Question>();
        var issues = new List<DraftSpecValidationIssue>();

        await DraftSpecMaterializer.CollectInMemoryEntitiesAsync(
            comp,
            spec,
            parseRes.Value,
            fullWs,
            articleBlocks,
            linkCards,
            quizQuestions,
            targetLookup: null,
            issues,
            cancellationToken);

        if (issues.Count > 0 && articleBlocks.Count == 0 && linkCards.Count == 0 && quizQuestions.Count == 0)
        {
            return new CanvasSpecPayload(
                SpecId: spec.Id,
                Topic: spec.Topic,
                Subtype: spec.Subtype,
                IconSvg: iconSvg,
                IsEmpty: false,
                LinkedFilePath: linkedFilePath,
                ErrorMessage: issues[0].Message,
                ErrorHint: issues[0].Hint);
        }

        return SlidingWebAppGenerator.WithAssetUrlRewriter(assetRewriter, () =>
        {
            var blockModels = articleBlocks.Select(SlidingWebAppGenerator.BuildArticleBlockRenderModel).ToList();
            var linkCardModels = new List<LinkCardRenderModel>(linkCards.Count);
            foreach (var lc in linkCards)
            {
                var model = new LinkCardRenderModel(
                    lc.Id,
                    lc.Title,
                    !string.IsNullOrWhiteSpace(lc.Text) ? SlidingWebAppGenerator.RenderSafeMarkdownHtml(lc.Text) : null,
                    SlidingWebAppGenerator.EncodeAssetPath(lc.ImagePath));
                linkCardModels.Add(model);
                allLinkCards[lc.Id] = model;
            }

            SlideRenderModel? questionModel = quizQuestions.Count > 0
                ? SlidingWebAppGenerator.BuildQuestionSlide(quizQuestions[0], layouts, null)
                : null;

            return new CanvasSpecPayload(
                SpecId: spec.Id,
                Topic: spec.Topic,
                Subtype: spec.Subtype,
                IconSvg: iconSvg,
                IsEmpty: false,
                LinkedFilePath: linkedFilePath,
                Blocks: blockModels.Count > 0 ? blockModels : null,
                LinkCards: linkCardModels.Count > 0 ? linkCardModels : null,
                Question: questionModel,
                ContainsMath: containsMath);
        });
    }

    private sealed record CanvasPagePayload(
        bool HasComponent,
        string CompId,
        string CompKind,
        string CompTitle,
        Dictionary<string, Dictionary<string, string>> Profiles,
        Dictionary<string, LinkCardRenderModel> LinkCards,
        List<CanvasSpecPayload> Specs);

    private sealed record CanvasSpecPayload(
        string SpecId,
        string Topic,
        string? Subtype,
        string IconSvg,
        bool IsEmpty,
        string? LinkedFilePath = null,
        string? ErrorMessage = null,
        string? ErrorHint = null,
        List<ArticleBlockRenderModel>? Blocks = null,
        List<LinkCardRenderModel>? LinkCards = null,
        SlideRenderModel? Question = null,
        bool ContainsMath = false);
}
