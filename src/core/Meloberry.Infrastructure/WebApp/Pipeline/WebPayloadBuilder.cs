using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Contracts;
using Meloberry.Infrastructure.WebApp.Features;
using Meloberry.Infrastructure.WebApp.Specs;
using Meloberry.Infrastructure.WebApp.Specs.Blocks;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal sealed record WebPayloadBuildResult(
    WebBundlePayload Payload,
    WebAppFeatureSet Features,
    IReadOnlyList<string> ReferencedAssets,
    SessionPreviewSidecarModel? PreviewSidecar);

internal sealed class WebPayloadBuilder(
    IHostMetadataProvider metadataProvider,
    IExternalSessionPreviewProvider? externalSessionPreviewProvider = null)
{
    private static readonly WebSpecRenderContext DefaultSpecRenderContext = CreateSpecRenderContext(WebRenderContext.Default);

    public async Task<WebPayloadBuildResult> BuildAsync(
        StudySession session,
        string storageDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins = null,
        bool singleFile = false,
        string sessionMode = "standard",
        string? themeOverride = null,
        CancellationToken cancellationToken = default)
    {
        WebRenderContext? renderContext = singleFile
            ? new WebRenderContext(AssetUrlRewriter: EmbeddedAssetCopier.BuildInlineDataUriRewriter(storageDirectory))
            : null;

        var slides = new List<SlideRenderModel>();
        var linkCards = new Dictionary<string, LinkCardRenderModel>(StringComparer.OrdinalIgnoreCase);
        var referencedSessionIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var comp in session.Components)
        {
            if (comp.Kind == ComponentKind.Article)
            {
                slides.Add(BuildArticleSlide(comp, layouts, renderContext));
                CollectComponentLinksAndExternalRefs(comp, linkCards, referencedSessionIds, renderContext);
            }
            else if (comp.Kind == ComponentKind.CaseStudy)
            {
                CollectComponentLinksAndExternalRefs(comp, linkCards, referencedSessionIds, renderContext);
                var blocks = comp.ArticleBlocks.Select(b => BuildArticleBlockRenderModel(b, renderContext)).ToList();
                var topicTitle = !string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : (string.IsNullOrWhiteSpace(session.Name) ? session.Id : session.Name);
                var questionSlides = (comp.Quiz?.Questions ?? [])
                    .Select(q => ApplySlideOrigin(BuildQuestionSlide(q, layouts, comp.LayoutOverrides, renderContext) with
                    {
                        ComponentId = comp.Id,
                        TopicTitle = topicTitle
                    }, slideOrigins))
                    .ToList();
                var mergedCaseLayout = WebLayoutResolver.MergeProfile(layouts, "case-study", comp.LayoutOverrides, null);
                slides.Add(new SlideRenderModel(
                    comp.Id,
                    "case-study",
                    LayoutOverrides: mergedCaseLayout,
                    Title: comp.Title,
                    RefKey: comp.RefKey,
                    ComponentIndex: comp.Index,
                    ArticleBlocks: blocks,
                    Questions: questionSlides));
            }
            else if (comp.Quiz is not null && comp.Quiz.Questions.Count > 0)
            {
                var baseProfile = comp.Quiz.Type == QuizType.Flashcard ? "flashcard" : "mcq";
                var mergedQuizLayout = WebLayoutResolver.MergeProfile(layouts, baseProfile, comp.LayoutOverrides, null);
                var topicTitle = !string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : (string.IsNullOrWhiteSpace(session.Name) ? session.Id : session.Name);
                var questionSlides = comp.Quiz.Questions
                    .Select(q => ApplySlideOrigin(BuildQuestionSlide(q, layouts, comp.LayoutOverrides, renderContext) with
                    {
                        ComponentId = comp.Id,
                        TopicTitle = topicTitle
                    }, slideOrigins))
                    .ToList();
                slides.Add(new SlideRenderModel(
                    comp.Id,
                    "quiz",
                    LayoutOverrides: mergedQuizLayout,
                    Title: comp.Title,
                    RefKey: comp.RefKey,
                    ComponentIndex: comp.Index,
                    Questions: questionSlides));
            }
        }

        var externalPreviews = new Dictionary<string, SessionPreviewSidecarModel>(StringComparer.Ordinal);
        if (externalSessionPreviewProvider is not null && referencedSessionIds.Count > 0)
        {
            foreach (var extId in referencedSessionIds)
            {
                var extSession = await externalSessionPreviewProvider.FindSessionAsync(extId, cancellationToken);
                if (extSession is not null)
                {
                    var extSlides = extSession.Components
                        .Where(c => c.Kind == ComponentKind.Article)
                        .Select(c => BuildArticleSlide(c, layouts, renderContext))
                        .ToList();
                    var extTitle = string.IsNullOrWhiteSpace(extSession.Name) ? extSession.Id : extSession.Name;
                    externalPreviews[extId] = BuildSessionPreviewSidecar(extSession.Id, extTitle, extSession.Description, extSlides);
                }
            }
        }

        var normalizedSessionMode = (sessionMode ?? "standard").Trim().ToLowerInvariant() is "review" or "cram"
            ? sessionMode!.Trim().ToLowerInvariant()
            : "standard";
        var title = string.IsNullOrWhiteSpace(session.Name) ? "Meloberry Session" : session.Name;
        var normalizedOverride = themeOverride?.Trim().ToLowerInvariant() is "berry" or "light" or "dark" or "paper"
            ? themeOverride.Trim().ToLowerInvariant()
            : null;
        var globalTheme = normalizedOverride ?? LayoutBoundsCatalog.GetDeckGlobalValue(layouts, "themeMode");
        var slideMs = LayoutBoundsCatalog.GetDeckGlobalValue(layouts, "slideTransitionMs");
        var profiles = WebLayoutResolver.BuildProfilesMap(layouts);
        var toolMeta = metadataProvider.GetMetadata();
        var generatorInfo = new WebGeneratorInfoModel(
            toolMeta.ProductName,
            toolMeta.ExecutableName,
            toolMeta.Version,
            toolMeta.Runtime,
            DateTimeOffset.UtcNow.ToString("O"),
            toolMeta.AppName,
            toolMeta.RepositoryUrl);

        var finalLinkCards = linkCards.Count > 0 ? linkCards : null;
        var finalExternalPreviews = externalPreviews.Count > 0 ? externalPreviews : null;

        var features = WebAppFeatureSet.Analyze(slides, finalLinkCards, finalExternalPreviews);
        var featureContext = new WebFeatureContext(
            WebHostSurface.Player,
            features,
            IncludeAllThemes: true,
            SingleFile: singleFile,
            ThemeMode: globalTheme,
            SessionMode: normalizedSessionMode);
        var extInput = new WebPayloadExtensionInput(finalLinkCards, finalExternalPreviews);
        Dictionary<string, object?>? extensions = null;
        foreach (var feat in WebAppFeatureRegistry.Default.ResolveEnabled(featureContext))
        {
            var extVal = feat.BuildPayloadExtension(extInput, featureContext);
            if (extVal is not null)
            {
                extensions ??= new Dictionary<string, object?>(StringComparer.Ordinal);
                extensions[feat.Id] = extVal;
            }
        }

        var payload = new WebBundlePayload(
            session.Id,
            title,
            session.Description,
            globalTheme,
            slideMs,
            profiles,
            generatorInfo,
            slides,
            normalizedSessionMode,
            string.IsNullOrWhiteSpace(session.Subject) ? null : session.Subject,
            string.IsNullOrWhiteSpace(session.Topic) ? null : session.Topic,
            PayloadVersion: 2,
            Extensions: extensions);

        var referencedAssets = WorkspaceAssetCollector.CollectSessionAssets(session);
        var previewSidecar = !singleFile && slides.Any(s => s.Kind == "article")
            ? BuildSessionPreviewSidecar(session.Id, title, session.Description, slides)
            : null;

        return new WebPayloadBuildResult(payload, features, referencedAssets, previewSidecar);
    }

    internal static ArticleBlockRenderModel BuildArticleBlockRenderModel(
        ArticleBlock b,
        WebRenderContext? renderContext = null,
        WebSpecPluginRegistry? specRegistry = null)
    {
        var specCtx = CreateSpecRenderContext(renderContext);
        var registry = specRegistry ?? WebSpecPluginRegistry.Default;
        var model = registry.TryGetByBlockKind(b.Kind, out var plugin)
            ? plugin.BuildArticleBlock(b, specCtx)
            : TextWebSpecPlugin.Instance.BuildArticleBlock(b, specCtx);

        return b.SourceCitation is not null
            ? model with { SourceCitation = ToSourceCitationRenderModel(b.SourceCitation) }
            : model;
    }

    internal static SlideRenderModel BuildQuestionSlide(
        Question question,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides,
        WebRenderContext? renderContext = null,
        WebSpecPluginRegistry? specRegistry = null)
    {
        var specTarget = Question.ToWireString(question.Type);
        var fullLayout = WebLayoutResolver.MergeProfileRaw(layouts, specTarget, componentOverrides, question.LayoutOverrides);
        var mergedLayout = WebLayoutResolver.PruneLayoutForWire(specTarget, layouts, fullLayout);
        var specCtx = CreateSpecRenderContext(renderContext);
        var registry = specRegistry ?? WebSpecPluginRegistry.Default;

        var model = registry.TryGetByQuestionType(question.Type, out var plugin)
            ? plugin.BuildQuestionSlide(question, layouts, componentOverrides, mergedLayout, fullLayout, specCtx)
            : new SlideRenderModel(question.Id, specTarget, LayoutOverrides: mergedLayout);

        if (model.RefKey is null && !string.IsNullOrWhiteSpace(question.RefKey))
            model = model with { RefKey = question.RefKey };

        return question.SourceCitation is not null
            ? model with { SourceCitation = ToSourceCitationRenderModel(question.SourceCitation) }
            : model;
    }

    internal static SessionPreviewSidecarModel BuildSessionPreviewSidecar(
        string sessionId,
        string title,
        string? description,
        List<SlideRenderModel> slides,
        WebSpecPluginRegistry? specRegistry = null)
    {
        var registry = specRegistry ?? WebSpecPluginRegistry.Default;
        var articlePreviews = new List<ArticlePreviewSidecarModel>();
        int artIndex = 0;
        foreach (var s in slides)
        {
            if (s.Kind != "article") continue;
            artIndex++;
            var parts = new List<string>();
            foreach (var b in s.ArticleBlocks ?? [])
            {
                if (registry.TryGetByKind(b.Kind, out var plugin))
                {
                    plugin.CollectBlockPreviewText(b, parts, WebMarkdownRenderer.StripHtmlToPlainText);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(b.Title)) parts.Add(b.Title);
                    if (!string.IsNullOrWhiteSpace(b.TextHtml)) parts.Add(WebMarkdownRenderer.StripHtmlToPlainText(b.TextHtml));
                }
            }
            var excerpt = WebMarkdownRenderer.TruncateExcerpt(string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p))), 650);
            articlePreviews.Add(new ArticlePreviewSidecarModel(s.Id, s.RefKey, s.ComponentIndex ?? artIndex, s.Title ?? $"Article {artIndex}", excerpt));
        }

        var sessionExcerpt = WebMarkdownRenderer.TruncateExcerpt(
            !string.IsNullOrWhiteSpace(description)
                ? description
                : string.Join(" • ", articlePreviews.Select(a => string.IsNullOrWhiteSpace(a.Excerpt) ? a.Title : $"{a.Title}: {a.Excerpt}")),
            650);

        return new SessionPreviewSidecarModel(sessionId, title, sessionExcerpt, articlePreviews);
    }

    private static WebSpecRenderContext CreateSpecRenderContext(WebRenderContext? renderContext)
    {
        var effective = renderContext ?? WebRenderContext.Default;
        if (ReferenceEquals(effective, WebRenderContext.Default) && DefaultSpecRenderContext is not null)
            return DefaultSpecRenderContext;

        return new WebSpecRenderContext(
            md => WebMarkdownRenderer.RenderSafeMarkdownHtml(md, effective),
            md => WebMarkdownRenderer.RenderInlineSafeMarkdownHtml(md, effective),
            title => WebMarkdownRenderer.RenderOptionalTitleHtml(title, effective),
            path => WebMarkdownRenderer.EncodeAssetPath(path, effective),
            (q, layouts, overrides) => BuildQuestionSlide(q, layouts, overrides, effective),
            WebLayoutResolver.MergeSparseOverrides,
            WebLayoutResolver.FilterOverridesForTarget);
    }

    private static SlideRenderModel BuildArticleSlide(
        SessionComponent comp,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        WebRenderContext? renderContext = null) =>
        new(
            comp.Id,
            "article",
            LayoutOverrides: WebLayoutResolver.MergeArticleComponentOverrides(layouts, comp.LayoutOverrides),
            Title: comp.Title,
            RefKey: comp.RefKey,
            ComponentIndex: comp.Index,
            ArticleBlocks: comp.ArticleBlocks.Select(b => BuildArticleBlockRenderModel(b, renderContext)).ToList());

    private static SlideRenderModel ApplySlideOrigin(
        SlideRenderModel slide,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins)
    {
        if (slideOrigins is not null && slideOrigins.TryGetValue(slide.Id, out var origin))
        {
            return slide with
            {
                SourceWorkspaceId = origin.SourceWorkspaceId,
                SourceQuestionId = origin.SourceQuestionId,
                SourceRefKey = origin.SourceRefKey ?? slide.RefKey
            };
        }
        return slide;
    }

    private static void CollectComponentLinksAndExternalRefs(
        SessionComponent comp,
        Dictionary<string, LinkCardRenderModel> linkCards,
        HashSet<string> referencedSessionIds,
        WebRenderContext? renderContext)
    {
        foreach (var lc in comp.LinkCards)
        {
            linkCards[lc.Id] = new LinkCardRenderModel(
                lc.Id,
                lc.Title,
                !string.IsNullOrWhiteSpace(lc.Text) ? WebMarkdownRenderer.RenderSafeMarkdownHtml(lc.Text, renderContext) : null,
                WebMarkdownRenderer.EncodeAssetPath(lc.ImagePath, renderContext));
        }
        foreach (var mdStr in PayloadRules.EnumerateArticleBlockMarkdownStrings(comp))
        {
            foreach (var parsed in ArticleLinkRules.ExtractMbyLinksFromMarkdown(mdStr))
            {
                if (parsed.Kind == "session")
                    referencedSessionIds.Add(parsed.TargetId);
            }
        }
    }

    private static SourceCitationRenderModel ToSourceCitationRenderModel(SourceCitation c) =>
        new(c.PageNumber, c.ToDisplayLabel(), c.DocumentId, c.SourceTitle, c.SourcePath, c.FigureId, c.Region);
}
