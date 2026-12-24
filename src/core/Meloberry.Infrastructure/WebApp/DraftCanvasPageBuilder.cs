using System.Net;
using System.Text;
using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Components;
using static Meloberry.Infrastructure.WebApp.SlidingWebAppGenerator;

namespace Meloberry.Infrastructure.WebApp;

/// <summary>
/// Builds the live 1:1 Organization Canvas preview HTML document rendered inside
/// Meloberry Desktop Studio's <c>&lt;iframe srcdoc&gt;</c> using <see cref="WebAppSharedStyles"/>,
/// tree-shaken <see cref="WebComponentCatalog"/> modules, and externalized runtime assets.
/// </summary>
public sealed class DraftCanvasPageBuilder(
    ISessionIrLoader sessionIrLoader,
    ISpecIconProvider specIconProvider,
    ISidecarFileReader sidecarFileReader) : IDraftCanvasPageBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    public async Task<string> BuildHtmlAsync(
        CanvasDraftModel draft,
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

                var normalized = PathConfinement.NormalizeRelativeAssetPath(rawPath) ?? rawPath.Trim();
                if (PathConfinement.TryResolveInsideAllowingAbsolute(fullWs, normalized, out var fullPath) &&
                    File.Exists(fullPath))
                {
                    return assetUrlResolver.ResolveAssetUrl(fullPath) ?? rawPath;
                }
                return rawPath;
            };
        }

        var renderContext = new WebRenderContext(
            AssetUrlRewriter: assetRewriter,
            MathStylesheetHref: assetUrlResolver?.ResolveAppAssetUrl("katex/katex.min.css"),
            MathScriptHref: assetUrlResolver?.ResolveAppAssetUrl("katex/katex.min.js"));

        var icons = specIconProvider.GetIcons();
        var activeComponents = draft.Components;
        var activeComp = !string.IsNullOrWhiteSpace(activeComponentId)
            ? activeComponents.FirstOrDefault(c => string.Equals(c.Id, activeComponentId, StringComparison.OrdinalIgnoreCase))
            : null;
        activeComp ??= activeComponents.FirstOrDefault();

        var profilesMap = SlidingWebAppGenerator.BuildProfilesMap(layouts);
        var specPayloads = new List<CanvasSpecPayload>();
        var linkCardsDict = new Dictionary<string, LinkCardRenderModel>(StringComparer.OrdinalIgnoreCase);
        bool probedMath = false;

        var quizQuestionPills = new List<CanvasQuizQuestionPill>();
        string? resolvedActiveQuestionSpecId = null;

        if (activeComp is not null)
        {
            var items = activeComp.OrderedItems ?? [];
            IEnumerable<CanvasSpecModel> targetSpecs;
            if (activeComp.IsQuiz && items.Count > 0)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    quizQuestionPills.Add(new CanvasQuizQuestionPill(items[i].Id, i + 1, items[i].Topic));
                }

                var qSpec = !string.IsNullOrWhiteSpace(activeQuestionSpecId)
                    ? items.FirstOrDefault(s => string.Equals(s.Id, activeQuestionSpecId, StringComparison.OrdinalIgnoreCase))
                    : null;
                qSpec ??= items[0];
                resolvedActiveQuestionSpecId = qSpec.Id;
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
                    renderContext,
                    linkCardsDict,
                    cancellationToken);

                if (payload.ContainsMath)
                    probedMath = true;

                specPayloads.Add(payload);
            }
        }

        var featureSlides = BuildFeatureAnalysisSlides(activeComp, specPayloads);
        var features = WebAppFeatureSet.Analyze(
            featureSlides,
            linkCardsDict.Count > 0 ? linkCardsDict : null,
            externalPreviews: null);
        var neededModules = WebComponentCatalog.ResolveNeeded(features);
        bool hasMath = features.HasMath || probedMath;

        var canvasData = new CanvasPagePayload(
            HasComponent: activeComp is not null,
            CompId: activeComp?.Id ?? string.Empty,
            CompKind: activeComp?.IsQuiz == true ? "quiz" : "article",
            CompTitle: activeComp?.Title ?? (activeComp?.IsQuiz == true ? "Untitled Quiz" : "Untitled Article"),
            Profiles: profilesMap,
            LinkCards: linkCardsDict,
            Specs: specPayloads,
            QuizQuestions: quizQuestionPills.Count > 0 ? quizQuestionPills : null,
            ActiveQuestionSpecId: resolvedActiveQuestionSpecId);

        var encodedDataJson = JsonSerializer.Serialize(canvasData, JsonOptions)
            .Replace("</script>", "<\\/script>", StringComparison.OrdinalIgnoreCase);

        var modulesJs = new StringBuilder();
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
                modulesJs.AppendLine(mod.Js.TrimEnd());
        }

        var katexHead = hasMath && !string.IsNullOrWhiteSpace(renderContext.MathStylesheetHref)
            ? $"  <link rel=\"stylesheet\" href=\"{WebUtility.HtmlEncode(renderContext.MathStylesheetHref)}\" />"
            : string.Empty;
        var katexScript = hasMath && !string.IsNullOrWhiteSpace(renderContext.MathScriptHref)
            ? $"  <script src=\"{WebUtility.HtmlEncode(renderContext.MathScriptHref)}\"></script>"
            : string.Empty;

        var renderMathBlock = hasMath
            ? WebAppRuntimeAssetLoader.Load("core", "render-math.js") + "\n"
            : "function renderMathIn() {}\n";

        var canvasJs = WebAppRuntimeAssetLoader.Load("canvas", "draft-canvas.js")
            .Replace("__CANVAS_DATA_JSON__", encodedDataJson, StringComparison.Ordinal)
            .Replace("/*!__RENDER_MATH_BLOCK__*/", renderMathBlock, StringComparison.Ordinal);

        return $$"""
<!DOCTYPE html>
<html lang="en" data-app-theme="{{resolvedTheme}}">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Meloberry Organization Canvas</title>
{{katexHead}}
  <style>
{{WebAppSharedStyles.BuildCanvasCss(features)}}
  </style>
</head>
<body data-canvas-mode="edit">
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
{{canvasJs}}
  </script>
</body>
</html>
""";
    }

    private static List<SlideRenderModel> BuildFeatureAnalysisSlides(
        CanvasComponentModel? activeComp,
        List<CanvasSpecPayload> specPayloads)
    {
        if (activeComp is null)
            return [];

        if (activeComp.IsQuiz)
        {
            var questionModels = specPayloads
                .Where(p => p.Question is not null)
                .Select(p => p.Question!)
                .ToList();
            return [new SlideRenderModel(activeComp.Id, "quiz", null, null, null, null, questionModels, activeComp.Title)];
        }

        var blockModels = specPayloads
            .Where(p => p.Blocks is { Count: > 0 })
            .SelectMany(p => p.Blocks!)
            .ToList();
        return [new SlideRenderModel(activeComp.Id, "article", null, null, null, blockModels, null, activeComp.Title)];
    }

    private async Task<CanvasSpecPayload> BuildSpecPayloadAsync(
        CanvasComponentModel comp,
        CanvasSpecModel spec,
        string fullWs,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string> icons,
        WebRenderContext renderContext,
        Dictionary<string, LinkCardRenderModel> allLinkCards,
        CancellationToken cancellationToken)
    {
        var iconSvg = icons.TryGetValue(spec.Topic, out var svg) ? svg : string.Empty;
        var mode = spec.Content?.Mode ?? CanvasContentMode.None;
        bool hasDataObj = spec.Content?.Data is { ValueKind: JsonValueKind.Object } dObj && dObj.EnumerateObject().Any();
        bool isEmpty = mode switch
        {
            CanvasContentMode.Data => !hasDataObj,
            CanvasContentMode.BodyFile => string.IsNullOrWhiteSpace(spec.Content?.BodyFile),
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

        string? linkedFilePath = null;
        string mathProbe = spec.Content?.Data is { ValueKind: JsonValueKind.Object } probeData
            ? probeData.GetRawText()
            : string.Empty;

        if (mode == CanvasContentMode.BodyFile)
        {
            linkedFilePath = spec.Content!.BodyFile;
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
            mathProbe += "\n" + await File.ReadAllTextAsync(fullFile, cancellationToken);
        }

        bool containsMath = mathProbe.Contains('$', StringComparison.Ordinal) ||
                            mathProbe.Contains(@"\(", StringComparison.Ordinal) ||
                            mathProbe.Contains(@"\[", StringComparison.Ordinal);

        var parseRes = await sessionIrLoader.ParseSpecDataAsync(
            spec.Topic,
            spec.Content?.Data,
            linkedFilePath,
            string.IsNullOrWhiteSpace(fullWs) ? null : fullWs,
            spec.Id,
            cancellationToken: cancellationToken);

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
        var issues = new List<SpecMaterializationIssue>();

        await SpecMaterializer.CollectInMemoryEntitiesAsync(
            comp.Id,
            spec.Id,
            parseRes.Value,
            fullWs,
            sidecarFileReader,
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

        var blockModels = articleBlocks
            .Select(b => SlidingWebAppGenerator.BuildArticleBlockRenderModel(b, renderContext))
            .ToList();
        var linkCardModels = new List<LinkCardRenderModel>(linkCards.Count);
        foreach (var lc in linkCards)
        {
            var model = new LinkCardRenderModel(
                lc.Id,
                lc.Title,
                !string.IsNullOrWhiteSpace(lc.Text) ? SlidingWebAppGenerator.RenderSafeMarkdownHtml(lc.Text, renderContext) : null,
                SlidingWebAppGenerator.EncodeAssetPath(lc.ImagePath, renderContext));
            linkCardModels.Add(model);
            allLinkCards[lc.Id] = model;
        }

        SlideRenderModel? questionModel = quizQuestions.Count > 0
            ? SlidingWebAppGenerator.BuildQuestionSlide(quizQuestions[0], layouts, null, renderContext)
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
    }

    private sealed record CanvasQuizQuestionPill(
        string SpecId,
        int Index,
        string Topic);

    private sealed record CanvasPagePayload(
        bool HasComponent,
        string CompId,
        string CompKind,
        string CompTitle,
        Dictionary<string, Dictionary<string, string>> Profiles,
        Dictionary<string, LinkCardRenderModel> LinkCards,
        List<CanvasSpecPayload> Specs,
        List<CanvasQuizQuestionPill>? QuizQuestions = null,
        string? ActiveQuestionSpecId = null);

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
