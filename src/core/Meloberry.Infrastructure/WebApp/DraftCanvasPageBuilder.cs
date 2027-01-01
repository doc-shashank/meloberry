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
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;
using Meloberry.Infrastructure.WebApp.Features;
using Meloberry.Infrastructure.WebApp.Pipeline;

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

        var profilesMap = WebLayoutResolver.BuildProfilesMap(layouts);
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
        var featureContext = new WebFeatureContext(
            WebHostSurface.DraftCanvas,
            features,
            IncludeAllThemes: true,
            SingleFile: true,
            ThemeMode: resolvedTheme,
            SessionMode: "standard");
        var neededModules = WebComponentCatalog.ResolveNeeded(featureContext);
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

        var svgSprite = WebHtmlShellRenderer.RenderSvgSprite(featureContext);
        var popoversHtml = WebHtmlShellRenderer.RenderSlot(WebHtmlSlot.Popovers, featureContext);
        var modalsHtml = WebHtmlShellRenderer.RenderSlot(WebHtmlSlot.Modals, featureContext);
        var svgBlock = string.IsNullOrWhiteSpace(svgSprite) ? string.Empty : svgSprite + "\n";
        var popoversBlock = string.IsNullOrWhiteSpace(popoversHtml) ? string.Empty : popoversHtml + "\n";
        var modalsBlock = string.IsNullOrWhiteSpace(modalsHtml) ? string.Empty : modalsHtml + "\n";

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
{{svgBlock}}  <div class="cv-scroll" id="canvasScroll">
    <div id="canvasStage" class="cv-stage" data-theme="{{resolvedTheme}}"></div>
  </div>
{{popoversBlock}}{{modalsBlock}}{{katexScript}}
  <script>
{{WebAppSharedStyles.BuildRegistryJs()}}
{{WebAppSharedStyles.BuildBaseCoreJs(features)}}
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
            return [new SlideRenderModel(activeComp.Id, "quiz", Title: activeComp.Title, Questions: questionModels)];
        }

        var blockModels = specPayloads
            .Where(p => p.Blocks is { Count: > 0 })
            .SelectMany(p => p.Blocks!)
            .ToList();
        return [new SlideRenderModel(activeComp.Id, "article", Title: activeComp.Title, ArticleBlocks: blockModels)];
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
            .Select(b => WebPayloadBuilder.BuildArticleBlockRenderModel(b, renderContext))
            .ToList();
        var linkCardModels = new List<LinkCardRenderModel>(linkCards.Count);
        foreach (var lc in linkCards)
        {
            var model = new LinkCardRenderModel(
                lc.Id,
                lc.Title,
                !string.IsNullOrWhiteSpace(lc.Text) ? WebMarkdownRenderer.RenderSafeMarkdownHtml(lc.Text, renderContext) : null,
                WebMarkdownRenderer.EncodeAssetPath(lc.ImagePath, renderContext));
            linkCardModels.Add(model);
            allLinkCards[lc.Id] = model;
        }

        SlideRenderModel? questionModel = quizQuestions.Count > 0
            ? WebPayloadBuilder.BuildQuestionSlide(quizQuestions[0], layouts, null, renderContext)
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
