using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Markdig;
using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Specs;

namespace Meloberry.Infrastructure.WebApp;

public sealed partial class SlidingWebAppGenerator(
    IHostMetadataProvider metadataProvider,
    ChainTransactionManager? transactionManager = null,
    IExternalSessionPreviewProvider? externalSessionPreviewProvider = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null) : IWebAppGenerator
{
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    [GeneratedRegex(@"(?<attr>\b(?:href|src)\s*=\s*)(?<quote>[""'])(?<url>[^""']*)\k<quote>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MarkdownUrlAttributeRegex();

    [GeneratedRegex(@"<a\b(?<before>[^>]*?\bhref\s*=\s*)(?<quote>[""'])(?<url>[^""']*)\k<quote>(?<after>[^>]*)>(?<inner>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagStripRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceCollapseRegex();

    [GeneratedRegex(@"url\(\s*[""']?(?:fonts/)?(?<file>KaTeX_[^""')\s]+\.woff2)[""']?\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex KatexFontUrlRegex();

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    private sealed class MarkdownComplexityException(string message) : Exception(message);

    private const int MaxMarkdownNestingDepth = 64;
    private const int MaxMarkdownPipesPerLine = 128;

    private static void ValidateMarkdownComplexity(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return;

        int listDepth = 0;
        int prevListIndent = -1;
        int lineStart = 0;
        while (lineStart <= markdown.Length)
        {
            int lineEnd = markdown.IndexOf('\n', lineStart);
            if (lineEnd < 0) lineEnd = markdown.Length;
            var line = markdown.AsSpan(lineStart, lineEnd - lineStart);
            lineStart = lineEnd + 1;

            int quoteDepth = 0;
            int pipesOnLine = 0;
            int idx = 0;
            while (idx < line.Length)
            {
                char c = line[idx];
                if (c == '>')
                {
                    quoteDepth++;
                    idx++;
                }
                else if (c is ' ' or '\t')
                {
                    idx++;
                }
                else
                {
                    break;
                }
            }
            if (quoteDepth > MaxMarkdownNestingDepth)
            {
                throw new MarkdownComplexityException(
                    $"Markdown blockquote nesting depth ({quoteDepth}) exceeds the maximum supported depth of {MaxMarkdownNestingDepth}.");
            }

            int indent = 0;
            while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t'))
                indent++;

            if (indent < line.Length && IsListMarker(line[indent..]))
            {
                if (prevListIndent < 0)
                    listDepth = 1;
                else if (indent > prevListIndent)
                    listDepth++;
                else if (indent == 0)
                    listDepth = 1;
                prevListIndent = indent;

                if (listDepth > MaxMarkdownNestingDepth || indent > MaxMarkdownNestingDepth * 2)
                {
                    throw new MarkdownComplexityException(
                        $"Markdown list nesting depth exceeds the maximum supported depth of {MaxMarkdownNestingDepth}.");
                }
            }
            else if (line.Trim().IsEmpty)
            {
                listDepth = 0;
                prevListIndent = -1;
            }

            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] == '|')
                {
                    pipesOnLine++;
                    if (pipesOnLine > MaxMarkdownPipesPerLine)
                    {
                        throw new MarkdownComplexityException(
                            $"Markdown line contains more than {MaxMarkdownPipesPerLine} unescaped '|' delimiters.");
                    }
                }
            }
        }
    }

    private static bool IsListMarker(ReadOnlySpan<char> trimmed)
    {
        if (trimmed.Length >= 2 && (trimmed[0] is '-' or '*' or '+') && (trimmed[1] is ' ' or '\t'))
            return true;

        int i = 0;
        while (i < trimmed.Length && i < 9 && char.IsAsciiDigit(trimmed[i]))
            i++;
        return i > 0 && i + 1 < trimmed.Length && (trimmed[i] is '.' or ')') && (trimmed[i + 1] is ' ' or '\t');
    }

    internal static string RenderSafeMarkdownHtml(string markdown, WebRenderContext? renderContext = null)
    {
        ValidateMarkdownComplexity(markdown);
        string rawHtml;
        try
        {
            rawHtml = Markdown.ToHtml(markdown, MarkdownPipeline);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InsufficientExecutionStackException)
        {
            throw new MarkdownComplexityException($"Markdown exceeds safe parsing depth or complexity limits: {ex.Message}");
        }

        rawHtml = AnchorTagRegex().Replace(rawHtml, match =>
        {
            var rawUrl = match.Groups["url"].Value;
            if (MarkdownUrlPolicy.IsSafeLinkHref(rawUrl))
                return match.Value;

            var q = match.Groups["quote"].Value;
            var inner = match.Groups["inner"].Value;
            var decodedUrl = WebUtility.HtmlDecode(rawUrl).Trim();
            var decodedInner = WebUtility.HtmlDecode(HtmlTagStripRegex().Replace(inner, string.Empty)).Trim();
            bool innerLeaksBlockedUrl =
                string.Equals(decodedInner, decodedUrl, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(decodedInner) && !MarkdownUrlPolicy.IsSafeLinkHref(decodedInner));
            var safeInner = innerLeaksBlockedUrl ? "[blocked link]" : inner;
            return $"<a{match.Groups["before"].Value}{q}#{q}{match.Groups["after"].Value}>{safeInner}</a>";
        });

        var rewriter = renderContext?.AssetUrlRewriter;
        return MarkdownUrlAttributeRegex().Replace(rawHtml, match =>
        {
            var rawAttr = match.Groups["attr"].Value;
            var q = match.Groups["quote"].Value;
            var rawUrl = match.Groups["url"].Value;
            bool isHref = rawAttr.TrimStart().StartsWith("href", StringComparison.OrdinalIgnoreCase);
            bool isSrc = rawAttr.TrimStart().StartsWith("src", StringComparison.OrdinalIgnoreCase);

            if ((isHref && !MarkdownUrlPolicy.IsSafeLinkHref(rawUrl)) ||
                (isSrc && !MarkdownUrlPolicy.IsSafeImageSrc(rawUrl)))
            {
                return $"{rawAttr}{q}#{q}";
            }

            var decoded = WebUtility.HtmlDecode(rawUrl);

            if (isSrc &&
                rewriter is not null &&
                !decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var rewritten = rewriter(decoded);
                if (!string.IsNullOrWhiteSpace(rewritten))
                    return $"{rawAttr}{q}{WebUtility.HtmlEncode(rewritten)}{q}";
            }

            if (isHref &&
                ArticleLinkRules.TryParseMbyUri(decoded, out var mbyTarget))
            {
                if (mbyTarget.Kind == "card")
                {
                    return $"href={q}#{q} class={q}mby-native-link{q} data-mby-kind={q}card{q} data-mby-target={q}{WebUtility.HtmlEncode(mbyTarget.TargetId)}{q}";
                }
                if (mbyTarget.Kind == "article")
                {
                    var artHash = $"#article={Uri.EscapeDataString(mbyTarget.TargetId)}";
                    return $"href={q}{WebUtility.HtmlEncode(artHash)}{q} class={q}mby-native-link{q} data-mby-kind={q}article{q} data-mby-target={q}{WebUtility.HtmlEncode(mbyTarget.TargetId)}{q}";
                }
                if (mbyTarget.Kind == "session")
                {
                    var resolvedHref = ArticleLinkRules.ResolveSessionHref(mbyTarget);
                    var previewDir = ArticleLinkRules.ResolveSessionPreviewDir(resolvedHref);
                    var subAttr = string.IsNullOrWhiteSpace(mbyTarget.SubTargetId) ? string.Empty : $" data-mby-sub={q}{WebUtility.HtmlEncode(mbyTarget.SubTargetId)}{q}";
                    return $"href={q}{WebUtility.HtmlEncode(resolvedHref)}{q} class={q}mby-native-link{q} data-mby-kind={q}session{q} data-mby-target={q}{WebUtility.HtmlEncode(mbyTarget.TargetId)}{q}{subAttr} data-mby-preview-dir={q}{WebUtility.HtmlEncode(previewDir)}{q}";
                }
            }

            return match.Value;
        });
    }

    internal static string? EncodeAssetPath(string? path, WebRenderContext? renderContext = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return path;
        if (renderContext?.AssetUrlRewriter is { } rewriter)
        {
            var rewritten = rewriter(path);
            if (!string.IsNullOrWhiteSpace(rewritten))
                return rewritten;
        }
        return string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
    }

    public async Task<Result<string>> GenerateForSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = true, string? themeOverride = null, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins = null,
        bool singleFile = false,
        string sessionMode = "standard")
    {
        try
        {
            return await GenerateForSessionCoreAsync(
                session, storageDirectory, layouts, outputDirectory, includeAllThemes, themeOverride,
                cancellationToken, slideOrigins, singleFile, sessionMode);
        }
        catch (MarkdownComplexityException ex)
        {
            return new Error("Build.MarkdownTooComplex", ex.Message, ErrorType.Validation);
        }
    }

    private async Task<Result<string>> GenerateForSessionCoreAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes, string? themeOverride, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, SlideOriginMetadata>? slideOrigins,
        bool singleFile,
        string sessionMode)
    {
        WebRenderContext? renderContext = singleFile
            ? new WebRenderContext(AssetUrlRewriter: BuildInlineDataUriRewriter(storageDirectory))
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
                var mergedCaseLayout = MergeProfile(layouts, "case-study", comp.LayoutOverrides, null);
                slides.Add(new SlideRenderModel(
                    comp.Id,
                    "case-study",
                    mergedCaseLayout,
                    null,
                    null,
                    blocks,
                    questionSlides,
                    comp.Title,
                    RefKey: comp.RefKey,
                    ComponentIndex: comp.Index));
            }
            else if (comp.Quiz is not null && comp.Quiz.Questions.Count > 0)
            {
                var baseProfile = comp.Quiz.Type == QuizType.Flashcard ? "flashcard" : "mcq";
                var mergedQuizLayout = MergeProfile(layouts, baseProfile, comp.LayoutOverrides, null);
                var topicTitle = !string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : (string.IsNullOrWhiteSpace(session.Name) ? session.Id : session.Name);
                var questionSlides = comp.Quiz.Questions
                    .Select(q => ApplySlideOrigin(BuildQuestionSlide(q, layouts, comp.LayoutOverrides, renderContext) with
                    {
                        ComponentId = comp.Id,
                        TopicTitle = topicTitle
                    }, slideOrigins))
                    .ToList();
                slides.Add(new SlideRenderModel(comp.Id, "quiz", mergedQuizLayout, null, null, null, questionSlides, comp.Title, RefKey: comp.RefKey, ComponentIndex: comp.Index));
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
        return await WriteWebAppBundleAsync(
            session.Id, title, session.Description, storageDirectory, slides, layouts,
            WorkspaceAssetCollector.CollectSessionAssets(session), outputDirectory,
            linkCards.Count > 0 ? linkCards : null,
            externalPreviews.Count > 0 ? externalPreviews : null,
            emitPreviewSidecar: !singleFile && slides.Any(s => s.Kind == "article"),
            includeAllThemes: includeAllThemes,
            themeOverride,
            singleFile,
            normalizedSessionMode,
            session.Subject,
            session.Topic,
            cancellationToken);
    }

    private static Func<string?, string?> BuildInlineDataUriRewriter(string storageDirectory)
    {
        var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return rawPath =>
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return rawPath;
            if (rawPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                rawPath.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return rawPath;
            }

            if (!PathConfinement.TryResolveInside(storageDirectory, rawPath, out var fullSrc) || !File.Exists(fullSrc))
                return rawPath;

            var key = Path.GetFullPath(fullSrc);
            if (cache.TryGetValue(key, out var cached))
                return cached;

            var bytes = File.ReadAllBytes(key);
            var mime = InferImageMimeType(key, bytes);
            var dataUri = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            cache[key] = dataUri;
            return dataUri;
        };
    }

    private static string InferImageMimeType(string filePath, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 6 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
            return "image/gif";
        if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[8] == (byte)'W' && bytes[9] == (byte)'E')
            return "image/webp";
        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return "image/bmp";

        return MediaAssetTypes.GetMimeType(filePath);
    }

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

    private static readonly WebSpecRenderContext DefaultSpecRenderContext = CreateSpecRenderContext(WebRenderContext.Default);

    private static WebSpecRenderContext CreateSpecRenderContext(WebRenderContext? renderContext)
    {
        var effective = renderContext ?? WebRenderContext.Default;
        if (ReferenceEquals(effective, WebRenderContext.Default) && DefaultSpecRenderContext is not null)
            return DefaultSpecRenderContext;

        return new WebSpecRenderContext(
            md => RenderSafeMarkdownHtml(md, effective),
            md => RenderInlineSafeMarkdownHtml(md, effective),
            title => RenderOptionalTitleHtml(title, effective),
            path => EncodeAssetPath(path, effective),
            (q, layouts, overrides) => BuildQuestionSlide(q, layouts, overrides, effective),
            MergeSparseOverrides,
            FilterOverridesForTarget);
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
                !string.IsNullOrWhiteSpace(lc.Text) ? RenderSafeMarkdownHtml(lc.Text, renderContext) : null,
                EncodeAssetPath(lc.ImagePath, renderContext));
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

    private static SlideRenderModel BuildArticleSlide(SessionComponent comp, IReadOnlyDictionary<string, LayoutProfile> layouts, WebRenderContext? renderContext = null) =>
        new(comp.Id, "article", MergeArticleComponentOverrides(layouts, comp.LayoutOverrides), null, null,
            comp.ArticleBlocks.Select(b => BuildArticleBlockRenderModel(b, renderContext)).ToList(), null, comp.Title, RefKey: comp.RefKey, ComponentIndex: comp.Index);

    internal static ArticleBlockRenderModel BuildArticleBlockRenderModel(ArticleBlock b, WebRenderContext? renderContext = null)
    {
        var specCtx = CreateSpecRenderContext(renderContext);
        var model = WebSpecRendererRegistry.Default.TryGetByBlockKind(b.Kind, out var renderer)
            ? renderer.BuildArticleBlock(b, specCtx)
            : TextWebSpecRenderer.Instance.BuildArticleBlock(b, specCtx);

        return b.SourceCitation is not null
            ? model with { SourceCitation = ToSourceCitationRenderModel(b.SourceCitation) }
            : model;
    }

    private static string? RenderOptionalTitleHtml(string? title, WebRenderContext? renderContext = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var rendered = RenderInlineSafeMarkdownHtml(title, renderContext);
        return string.Equals(rendered, WebUtility.HtmlEncode(title.Trim()), StringComparison.Ordinal) ? null : rendered;
    }

    private static string RenderInlineSafeMarkdownHtml(string markdown, WebRenderContext? renderContext = null)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        var html = RenderSafeMarkdownHtml(markdown, renderContext).Trim();
        if (html.StartsWith("<p>", StringComparison.OrdinalIgnoreCase) &&
            html.EndsWith("</p>", StringComparison.OrdinalIgnoreCase) &&
            html.IndexOf("<p>", 3, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return html[3..^4];
        }
        return html;
    }

    internal static SlideRenderModel BuildQuestionSlide(
        Question question,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides,
        WebRenderContext? renderContext = null)
    {
        var specTarget = Question.ToWireString(question.Type);
        var fullLayout = MergeProfileRaw(layouts, specTarget, componentOverrides, question.LayoutOverrides);
        var mergedLayout = PruneLayoutForWire(specTarget, layouts, fullLayout);
        var specCtx = CreateSpecRenderContext(renderContext);

        var model = WebSpecRendererRegistry.Default.TryGetByQuestionType(question.Type, out var renderer)
            ? renderer.BuildQuestionSlide(question, layouts, componentOverrides, mergedLayout, fullLayout, specCtx)
            : new SlideRenderModel(question.Id, specTarget, mergedLayout, null, null, null, null);

        if (model.RefKey is null && !string.IsNullOrWhiteSpace(question.RefKey))
            model = model with { RefKey = question.RefKey };

        return question.SourceCitation is not null
            ? model with { SourceCitation = ToSourceCitationRenderModel(question.SourceCitation) }
            : model;
    }

    private static SourceCitationRenderModel ToSourceCitationRenderModel(SourceCitation c) =>
        new(c.PageNumber, c.ToDisplayLabel(), c.DocumentId, c.SourceTitle, c.SourcePath, c.FigureId, c.Region);

    internal static Dictionary<string, Dictionary<string, string>> BuildProfilesMap(IReadOnlyDictionary<string, LayoutProfile> layouts)
    {
        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in LayoutBoundsCatalog.SupportedTargets)
        {
            var profile = layouts.TryGetValue(target, out var p) ? p : LayoutProfile.CreateDefault(target).Value;
            map[target] = new Dictionary<string, string>(profile.Values, StringComparer.OrdinalIgnoreCase);
        }
        foreach (var (target, profile) in layouts)
        {
            if (LayoutBoundsCatalog.IsGlobalTarget(target) || LayoutBoundsCatalog.IsBaseProfileTarget(target) || !LayoutBoundsCatalog.IsValidTargetType(target))
                continue;
            map[target.ToLowerInvariant()] = new Dictionary<string, string>(profile.Values, StringComparer.OrdinalIgnoreCase);
        }
        return map;
    }

    private static void CopyValidOverrides(
        string targetType,
        IReadOnlyDictionary<string, string>? source,
        Dictionary<string, string> destination)
    {
        if (source is null) return;
        foreach (var kv in source)
        {
            if (LayoutBoundsCatalog.IsValidPropertyForTarget(targetType, kv.Key) && !LayoutBoundsCatalog.IsGlobalProperty(kv.Key))
                destination[LayoutBoundsCatalog.GetCanonicalPropertyName(targetType, kv.Key)] = kv.Value;
        }
    }

    private static Dictionary<string, string> MergeSparseOverrides(
        string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides,
        IReadOnlyDictionary<string, string>? questionOverrides)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CopyValidOverrides(targetType, componentOverrides, result);
        CopyValidOverrides(targetType, questionOverrides, result);
        return result;
    }

    private static Dictionary<string, string> FilterOverridesForTarget(
        string targetType,
        IReadOnlyDictionary<string, string> overrides)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CopyValidOverrides(targetType, overrides, result);
        return result;
    }

    private static Dictionary<string, string>? MergeArticleComponentOverrides(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides)
    {
        if (componentOverrides is not { Count: > 0 })
            return null;

        string[] articleTargets = ["article", .. LayoutBoundsCatalog.ArticleSpecTargets];
        var pruned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawKey, val) in componentOverrides)
        {
            if (LayoutBoundsCatalog.IsGlobalProperty(rawKey) ||
                string.Equals(rawKey, "defaultTextPosition", StringComparison.OrdinalIgnoreCase))
                continue;

            string? canonicalKey = null;
            bool differsFromAnyTarget = false;
            foreach (var target in articleTargets)
            {
                if (!LayoutBoundsCatalog.IsValidPropertyForTarget(target, rawKey))
                    continue;
                canonicalKey ??= LayoutBoundsCatalog.GetCanonicalPropertyName(target, rawKey);
                var effective = ResolveEffectiveProfile(layouts, target);
                if (!string.Equals(val, effective.GetValue(canonicalKey), StringComparison.OrdinalIgnoreCase))
                {
                    differsFromAnyTarget = true;
                    break;
                }
            }

            if (canonicalKey is not null && differsFromAnyTarget)
                pruned[canonicalKey] = val;
        }

        return pruned.Count == 0 ? null : pruned;
    }

    private static Dictionary<string, string>? MergeProfile(
        IReadOnlyDictionary<string, LayoutProfile> layouts, string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides, IReadOnlyDictionary<string, string>? questionOverrides) =>
        PruneLayoutForWire(targetType, layouts, MergeProfileRaw(layouts, targetType, componentOverrides, questionOverrides));

    private static LayoutProfile ResolveEffectiveProfile(
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string targetType)
    {
        if (layouts.TryGetValue(targetType, out var exact))
            return exact;

        if (!LayoutBoundsCatalog.IsBaseProfileTarget(targetType))
        {
            var baseTarget = LayoutBoundsCatalog.GetBaseProfileForTarget(targetType);
            if (layouts.TryGetValue(baseTarget, out var baseProfile))
                return LayoutProfile.Rehydrate(targetType, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), baseProfile);
        }

        return LayoutProfile.CreateDefault(targetType).Value;
    }

    private static Dictionary<string, string> MergeProfileRaw(
        IReadOnlyDictionary<string, LayoutProfile> layouts, string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides, IReadOnlyDictionary<string, string>? questionOverrides)
    {
        var baseProfile = ResolveEffectiveProfile(layouts, targetType);
        var result = new Dictionary<string, string>(baseProfile.Values, StringComparer.OrdinalIgnoreCase);
        CopyValidOverrides(targetType, componentOverrides, result);
        CopyValidOverrides(targetType, questionOverrides, result);
        return result;
    }

    private static Dictionary<string, string>? PruneLayoutForWire(
        string targetType,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        Dictionary<string, string> merged)
    {
        var baseProfile = ResolveEffectiveProfile(layouts, targetType);
        var pruned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, val) in merged)
        {
            if (LayoutBoundsCatalog.IsGlobalProperty(key) ||
                string.Equals(key, "defaultTextPosition", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(val, baseProfile.GetValue(key), StringComparison.OrdinalIgnoreCase))
                continue;
            pruned[key] = val;
        }
        return pruned.Count == 0 ? null : pruned;
    }

    private async Task<Result<string>> WriteWebAppBundleAsync(
        string id, string title, string? description, string storageDirectory, List<SlideRenderModel> slides,
        IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyList<string> referencedAssets, string? outputDirectory,
        Dictionary<string, LinkCardRenderModel>? linkCards,
        Dictionary<string, SessionPreviewSidecarModel>? externalPreviews,
        bool emitPreviewSidecar,
        bool includeAllThemes,
        string? themeOverride,
        bool singleFile,
        string sessionMode,
        string? subject,
        string? topic,
        CancellationToken cancellationToken)
    {
        var normalizedOverride = themeOverride?.Trim().ToLowerInvariant() is "berry" or "light" or "dark" or "paper"
            ? themeOverride.Trim().ToLowerInvariant()
            : null;
        var globalTheme = normalizedOverride ?? LayoutBoundsCatalog.GetDeckGlobalValue(layouts, "themeMode");
        var slideMs = LayoutBoundsCatalog.GetDeckGlobalValue(layouts, "slideTransitionMs");
        var profiles = BuildProfilesMap(layouts);
        var toolMeta = metadataProvider.GetMetadata();
        var generatorInfo = new WebGeneratorInfoModel(toolMeta.ProductName, toolMeta.ExecutableName, toolMeta.Version, toolMeta.Runtime, DateTimeOffset.UtcNow.ToString("O"), toolMeta.AppName, toolMeta.RepositoryUrl);
        var payloadJson = JsonSerializer.Serialize(new WebBundlePayload(id, title, description, globalTheme, slideMs, profiles, generatorInfo, slides, linkCards, externalPreviews, sessionMode, string.IsNullOrWhiteSpace(subject) ? null : subject, string.IsNullOrWhiteSpace(topic) ? null : topic), JsonOptions);

        var features = WebAppFeatureSet.Analyze(slides, linkCards, externalPreviews);
        var neededModules = WebComponentCatalog.ResolveNeeded(features);

        if (singleFile)
        {
            var htmlOutPath = ResolveSingleFileHtmlPath(id, storageDirectory, outputDirectory, workingDirectoryProvider);
            transactionManager?.NotifyOutputFileMutating(htmlOutPath);
            var parentDir = Path.GetDirectoryName(htmlOutPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                Directory.CreateDirectory(parentDir);

            var singleHtml = BuildSingleFileHtml(
                title,
                description,
                globalTheme,
                toolMeta,
                features,
                neededModules,
                BuildCss(globalTheme, includeAllThemes),
                BuildJs(payloadJson, features, includeAllThemes));

            await File.WriteAllTextAsync(htmlOutPath, singleHtml, cancellationToken);
            return htmlOutPath;
        }

        var outDir = !string.IsNullOrWhiteSpace(outputDirectory)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(outputDirectory) ?? Path.GetFullPath(outputDirectory))
            : Path.Combine(WorkspaceOutputPaths.ResolveDefaultOutputBaseDirectory(storageDirectory, workingDirectoryProvider), $"{id}_web");
        transactionManager?.NotifyOutputDirectoryMutating(outDir);
        Directory.CreateDirectory(outDir);

        var dstAssets = Path.Combine(outDir, "assets");
        var copiedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var srcAssetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(storageDirectory, "assets")));
        foreach (var relAsset in referencedAssets.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (PathConfinement.TryResolveInside(storageDirectory, relAsset, out var src) && File.Exists(src))
            {
                var fullSrc = Path.GetFullPath(src);
                var relUnderAssets = fullSrc.StartsWith(srcAssetsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetRelativePath(srcAssetsRoot, fullSrc)
                    : Path.GetFileName(fullSrc);
                if (!PathConfinement.TryResolveInside(dstAssets, relUnderAssets, out var dstPath))
                    continue;
                var dstParent = Path.GetDirectoryName(dstPath);
                if (!string.IsNullOrWhiteSpace(dstParent))
                    Directory.CreateDirectory(dstParent);
                File.Copy(fullSrc, dstPath, overwrite: true);
                copiedAssets.Add(Path.GetFullPath(dstPath));
            }
        }
        if (Directory.Exists(dstAssets))
        {
            foreach (var existingFile in Directory.EnumerateFiles(dstAssets, "*", SearchOption.AllDirectories))
            {
                if (!copiedAssets.Contains(Path.GetFullPath(existingFile)))
                    File.Delete(existingFile);
            }
            foreach (var subDir in Directory.EnumerateDirectories(dstAssets, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                if (Directory.GetFileSystemEntries(subDir).Length == 0)
                    Directory.Delete(subDir);
            }
            if (copiedAssets.Count == 0 && Directory.GetFileSystemEntries(dstAssets).Length == 0)
                Directory.Delete(dstAssets);
        }

        var katexDir = Path.Combine(outDir, "katex");
        if (features.HasMath)
            await CopyEmbeddedKatexAssetsAsync(outDir, cancellationToken);
        else if (Directory.Exists(katexDir))
            Directory.Delete(katexDir, recursive: true);

        await CopyEmbeddedMiniSearchAssetAsync(outDir, cancellationToken);

        var componentsDir = Path.Combine(outDir, "components");
        if (Directory.Exists(componentsDir))
            Directory.Delete(componentsDir, recursive: true);

        foreach (var mod in neededModules)
        {
            var subDir = Path.Combine(componentsDir, mod.OutputSubDir);
            if (!string.IsNullOrWhiteSpace(mod.Css))
            {
                Directory.CreateDirectory(subDir);
                await File.WriteAllTextAsync(Path.Combine(subDir, $"{mod.Name}.css"), mod.Css.Trim() + "\n", cancellationToken);
            }
            if (!string.IsNullOrWhiteSpace(mod.Js))
            {
                Directory.CreateDirectory(subDir);
                await File.WriteAllTextAsync(Path.Combine(subDir, $"{mod.Name}.js"), mod.Js.Trim() + "\n", cancellationToken);
            }
        }

        var indexPath = Path.Combine(outDir, "index.html");
        await File.WriteAllTextAsync(indexPath, BuildHtml(title, description, globalTheme, toolMeta, features, neededModules), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(outDir, "styles.css"), BuildCss(globalTheme, includeAllThemes).Trim() + "\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(outDir, "app.js"), BuildJs(payloadJson, features, includeAllThemes).Trim() + "\n", cancellationToken);

        var previewJsonPath = Path.Combine(outDir, "preview-index.json");
        var previewJsPath = Path.Combine(outDir, "preview-index.js");
        if (emitPreviewSidecar)
        {
            var sidecarJson = JsonSerializer.Serialize(BuildSessionPreviewSidecar(id, title, description, slides), JsonOptions);
            await File.WriteAllTextAsync(previewJsonPath, sidecarJson, cancellationToken);
            await File.WriteAllTextAsync(previewJsPath, $"window.__mbyRegisterSessionPreview&&window.__mbyRegisterSessionPreview({sidecarJson});", cancellationToken);
        }
        else
        {
            if (File.Exists(previewJsonPath)) File.Delete(previewJsonPath);
            if (File.Exists(previewJsPath)) File.Delete(previewJsPath);
        }
        return indexPath;
    }

    private static string ResolveSingleFileHtmlPath(
        string id,
        string storageDirectory,
        string? outputPath,
        IWorkingDirectoryProvider? workingDirectoryProvider)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return Path.Combine(WorkspaceOutputPaths.ResolveDefaultOutputBaseDirectory(storageDirectory, workingDirectoryProvider), $"{id}.html");

        var trimmed = outputPath.Trim();
        bool endsWithDirSep = trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar);
        var full = workingDirectoryProvider?.NormalizeDirectoryPath(trimmed) ?? Path.GetFullPath(trimmed);
        if (endsWithDirSep || Directory.Exists(full))
            return Path.Combine(full, $"{id}.html");

        return full.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
            ? full
            : $"{full}.html";
    }

    private static string EscapeInlineScript(string script) =>
        script.Replace("</script>", "<\\/script>", StringComparison.OrdinalIgnoreCase);

    private static string LoadEmbeddedKatexText(string fileName)
    {
        var asm = typeof(SlidingWebAppGenerator).Assembly;
        using var stream = asm.GetManifestResourceStream($"Meloberry.Infrastructure.Web.Assets.katex.{fileName}")
            ?? throw new InvalidOperationException($"Missing embedded KaTeX asset '{fileName}'.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string LoadEmbeddedMiniSearchText()
    {
        var asm = typeof(SlidingWebAppGenerator).Assembly;
        using var stream = asm.GetManifestResourceStream("Meloberry.Infrastructure.Web.Assets.minisearch.minisearch.min.js")
            ?? throw new InvalidOperationException("Missing embedded MiniSearch asset 'minisearch.min.js'.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string BuildInlinedKatexCss()
    {
        var css = LoadEmbeddedKatexText("katex.min.css");
        var asm = typeof(SlidingWebAppGenerator).Assembly;
        var fontCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        return KatexFontUrlRegex().Replace(css, match =>
        {
            var fileName = match.Groups["file"].Value;
            if (!fontCache.TryGetValue(fileName, out var dataUri))
            {
                var resName = $"Meloberry.Infrastructure.Web.Assets.katex.fonts.{fileName}";
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream is null)
                    return match.Value;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                dataUri = $"url(data:font/woff2;base64,{Convert.ToBase64String(ms.ToArray())})";
                fontCache[fileName] = dataUri;
            }
            return dataUri;
        });
    }

    private static string BuildSingleFileHtml(
        string title,
        string? description,
        string themeMode,
        HostMetadata toolMeta,
        WebAppFeatureSet features,
        IReadOnlyList<WebComponentModule> neededModules,
        string baseCss,
        string appJs)
    {
        var headCss = new System.Text.StringBuilder();
        headCss.Append("  <style>\n");
        if (features.HasMath)
            headCss.Append(BuildInlinedKatexCss()).Append('\n');
        headCss.Append(baseCss.Trim()).Append('\n');
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Css))
                headCss.Append(mod.Css.Trim()).Append('\n');
        }
        headCss.Append("  </style>");

        var bodyScripts = new System.Text.StringBuilder();
        if (features.HasMath)
            bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(LoadEmbeddedKatexText("katex.min.js"))).Append("\n  </script>\n");
        bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(LoadEmbeddedMiniSearchText().Trim())).Append("\n  </script>\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
                bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(mod.Js.Trim())).Append("\n  </script>\n");
        }
        bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(appJs.Trim())).Append("\n  </script>");

        return BuildHtmlDocument(title, description, themeMode, toolMeta, features, headCss.ToString(), bodyScripts.ToString());
    }

    private static SessionPreviewSidecarModel BuildSessionPreviewSidecar(string sessionId, string title, string? description, List<SlideRenderModel> slides)
    {
        var articlePreviews = new List<ArticlePreviewSidecarModel>();
        int artIndex = 0;
        foreach (var s in slides)
        {
            if (s.Kind != "article") continue;
            artIndex++;
            var parts = new List<string>();
            foreach (var b in s.ArticleBlocks ?? [])
            {
                if (!string.IsNullOrWhiteSpace(b.Title)) parts.Add(b.Title);
                if (!string.IsNullOrWhiteSpace(b.TextHtml)) parts.Add(StripHtmlToPlainText(b.TextHtml));
                if (b.Table is not null)
                {
                    if (!string.IsNullOrWhiteSpace(b.Table.Title)) parts.Add(b.Table.Title);
                    parts.AddRange(b.Table.HeadersHtml.Select(StripHtmlToPlainText));
                    foreach (var row in b.Table.RowsHtml)
                        parts.AddRange(row.Select(StripHtmlToPlainText));
                }
                if (b.DiagramExplore is not null)
                {
                    if (!string.IsNullOrWhiteSpace(b.DiagramExplore.Title)) parts.Add(b.DiagramExplore.Title);
                    foreach (var hs in b.DiagramExplore.Hotspots)
                        parts.Add($"{hs.Label}: {StripHtmlToPlainText(hs.NoteHtml)}");
                }
                if (b.Reveal is not null)
                {
                    if (!string.IsNullOrWhiteSpace(b.Reveal.Title)) parts.Add(b.Reveal.Title);
                    foreach (var st in b.Reveal.Steps)
                        parts.Add($"{StripHtmlToPlainText(st.HeadingHtml)} {StripHtmlToPlainText(st.BodyHtml)}");
                }
            }
            var excerpt = TruncateExcerpt(string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p))), 650);
            articlePreviews.Add(new ArticlePreviewSidecarModel(s.Id, s.RefKey, s.ComponentIndex ?? artIndex, s.Title ?? $"Article {artIndex}", excerpt));
        }

        var sessionExcerpt = TruncateExcerpt(
            !string.IsNullOrWhiteSpace(description)
                ? description
                : string.Join(" • ", articlePreviews.Select(a => string.IsNullOrWhiteSpace(a.Excerpt) ? a.Title : $"{a.Title}: {a.Excerpt}")),
            650);

        return new SessionPreviewSidecarModel(sessionId, title, sessionExcerpt, articlePreviews);
    }

    private static string StripHtmlToPlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var decoded = WebUtility.HtmlDecode(HtmlTagStripRegex().Replace(html, " "));
        return WhitespaceCollapseRegex().Replace(decoded, " ").Trim();
    }

    private static string TruncateExcerpt(string text, int maxLen)
    {
        var clean = WhitespaceCollapseRegex().Replace(text ?? string.Empty, " ").Trim();
        if (clean.Length <= maxLen) return clean;
        return clean[..Math.Max(0, maxLen - 1)].TrimEnd() + "…";
    }

    private static async Task CopyEmbeddedKatexAssetsAsync(string outDir, CancellationToken ct)
    {
        const string rootPrefix = "Meloberry.Infrastructure.Web.Assets.katex.";
        const string fontPrefix = rootPrefix + "fonts.";
        var katexDir = Path.Combine(outDir, "katex");
        var fontsDir = Path.Combine(katexDir, "fonts");
        Directory.CreateDirectory(fontsDir);

        var copiedFontFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var asm = typeof(SlidingWebAppGenerator).Assembly;
        foreach (var resName in asm.GetManifestResourceNames())
        {
            if (!resName.StartsWith(rootPrefix, StringComparison.Ordinal))
                continue;

            string destPath;
            if (resName.StartsWith(fontPrefix, StringComparison.Ordinal))
            {
                var fontFile = resName[fontPrefix.Length..];
                copiedFontFiles.Add(fontFile);
                destPath = Path.Combine(fontsDir, fontFile);
            }
            else
            {
                destPath = Path.Combine(katexDir, resName[rootPrefix.Length..]);
            }

            await using var src = asm.GetManifestResourceStream(resName)!;
            await using var dst = File.Create(destPath);
            await src.CopyToAsync(dst, ct);
        }

        if (Directory.Exists(fontsDir))
        {
            foreach (var existingFont in Directory.GetFiles(fontsDir))
            {
                if (!copiedFontFiles.Contains(Path.GetFileName(existingFont)))
                    File.Delete(existingFont);
            }
        }
    }

    private static async Task CopyEmbeddedMiniSearchAssetAsync(string outDir, CancellationToken ct)
    {
        const string resName = "Meloberry.Infrastructure.Web.Assets.minisearch.minisearch.min.js";
        var miniDir = Path.Combine(outDir, "minisearch");
        Directory.CreateDirectory(miniDir);
        var destPath = Path.Combine(miniDir, "minisearch.min.js");
        var asm = typeof(SlidingWebAppGenerator).Assembly;
        await using var src = asm.GetManifestResourceStream(resName)
            ?? throw new InvalidOperationException("Missing embedded MiniSearch asset 'minisearch.min.js'.");
        await using var dst = File.Create(destPath);
        await src.CopyToAsync(dst, ct);
    }

    private static string BuildHtml(
        string title,
        string? description,
        string themeMode,
        HostMetadata toolMeta,
        WebAppFeatureSet features,
        IReadOnlyList<WebComponentModule> neededModules)
    {
        var headLinks = new System.Text.StringBuilder();
        if (features.HasMath)
            headLinks.Append("  <link rel=\"stylesheet\" href=\"katex/katex.min.css\" />\n");
        headLinks.Append("  <link rel=\"stylesheet\" href=\"styles.css\" />\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Css))
                headLinks.Append($"  <link rel=\"stylesheet\" href=\"components/{mod.OutputSubDir}/{mod.Name}.css\" />\n");
        }

        var bodyScripts = new System.Text.StringBuilder();
        if (features.HasMath)
            bodyScripts.Append("  <script src=\"katex/katex.min.js\"></script>\n");
        bodyScripts.Append("  <script src=\"minisearch/minisearch.min.js\"></script>\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
                bodyScripts.Append($"  <script src=\"components/{mod.OutputSubDir}/{mod.Name}.js\"></script>\n");
        }
        bodyScripts.Append("  <script src=\"app.js\"></script>");

        return BuildHtmlDocument(title, description, themeMode, toolMeta, features, headLinks.ToString().TrimEnd(), bodyScripts.ToString());
    }

    private static string BuildHtmlDocument(
        string title,
        string? description,
        string themeMode,
        HostMetadata toolMeta,
        WebAppFeatureSet features,
        string headResourcesHtml,
        string bodyScriptsHtml)
    {
        var zoomModalHtml = features.HasImages
            ? """
  <div id="imageZoomModal" class="mby-zoom-modal hidden" role="dialog" aria-modal="true" aria-label="Zoomable image viewer">
    <div class="mby-zoom-topbar">
      <span id="zoomPercentBadge" class="mby-zoom-pill">100%</span>
      <div class="mby-zoom-actions">
        <button id="zoomResetBtn" class="mby-zoom-btn hidden" type="button">Reset</button>
        <button id="zoomOutBtn" class="mby-zoom-btn" type="button">−</button>
        <button id="zoomInBtn" class="mby-zoom-btn" type="button">+</button>
        <button id="zoomCloseBtn" class="mby-zoom-btn" type="button" aria-label="Close zoom view">✕</button>
      </div>
    </div>
    <div id="zoomStage" class="mby-zoom-stage"><div id="zoomTargetWrap" class="mby-zoom-target-wrap"><img id="zoomTargetImg" class="mby-zoom-img" alt="Zoomed diagram" draggable="false" /><div id="zoomOverlayHost" class="mby-zoom-overlay-host"></div></div></div>
  </div>

"""
            : string.Empty;

        var linkPopoverHtml = features.HasNativeLinks
            ? "  <div id=\"linkPreviewPopover\" class=\"mby-link-popover hidden\" role=\"dialog\" aria-live=\"polite\"></div>\n"
            : string.Empty;

        return $$"""
<!DOCTYPE html>
<html lang="en" data-theme="{{WebUtility.HtmlEncode(themeMode)}}">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <meta name="generator" content="{{WebUtility.HtmlEncode($"{toolMeta.ProductName} ({toolMeta.ExecutableName}) {toolMeta.Version}")}}" />
  <title>{{WebUtility.HtmlEncode(title)}} — Meloberry</title>
  <link rel="icon" href="data:," />
{{headResourcesHtml}}
</head>
<body>
  <svg class="hidden" aria-hidden="true">
    <defs>
      <symbol id="mby-ico-zoom" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></symbol>
      <symbol id="mby-ico-eye" viewBox="0 0 24 24"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/></symbol>
      <symbol id="mby-ico-eye-off" viewBox="0 0 24 24"><path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24"/><line x1="1" y1="1" x2="23" y2="23"/></symbol>
      <symbol id="mby-ico-save" viewBox="0 0 24 24"><path d="M17 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7l-4-4zm-5 16c-1.66 0-3-1.34-3-3s1.34-3 3-3 3 1.34 3 3-1.34 3-3 3zm3-10H5V5h10v4z"/></symbol>
      <symbol id="mby-ico-github" viewBox="0 0 24 24"><path d="M12 .5C5.65.5.5 5.65.5 12c0 5.08 3.29 9.39 7.86 10.91.58.11.79-.25.79-.56 0-.28-.01-1.02-.02-2-3.2.7-3.87-1.54-3.87-1.54-.52-1.33-1.28-1.68-1.28-1.68-1.05-.71.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.77 2.7 1.26 3.36.96.1-.75.4-1.26.73-1.55-2.55-.29-5.24-1.28-5.24-5.68 0-1.26.45-2.29 1.19-3.09-.12-.29-.52-1.47.11-3.06 0 0 .97-.31 3.17 1.18a11.1 11.1 0 0 1 5.78 0c2.2-1.49 3.17-1.18 3.17-1.18.63 1.59.23 2.77.11 3.06.74.8 1.19 1.83 1.19 3.09 0 4.41-2.69 5.39-5.25 5.67.41.36.78 1.07.78 2.15 0 1.55-.01 2.8-.01 3.18 0 .31.21.67.8.56A11.51 11.51 0 0 0 23.5 12C23.5 5.65 18.35.5 12 .5z"/></symbol>
      <symbol id="mby-ico-article" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Z"/><path d="M14 2v6h6"/><line x1="8" y1="13" x2="16" y2="13"/><line x1="8" y1="17" x2="13" y2="17"/></symbol>
      <symbol id="mby-ico-quiz" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="4" y="3" width="16" height="18" rx="2"/><path d="m8.5 9.5 1.5 1.5 3-3"/><line x1="14.5" y1="9.5" x2="17" y2="9.5"/><path d="m8.5 14.5 1.5 1.5 3-3"/><line x1="14.5" y1="14.5" x2="17" y2="14.5"/></symbol>
      <symbol id="mby-ico-case-study" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 12h6"/><path d="M12 9v6"/></symbol>
      <symbol id="mby-ico-summary" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 3v18h18"/><path d="M7 15v2"/><path d="M11 11v6"/><path d="M15 7v10"/><path d="M19 10v7"/></symbol>
      <symbol id="mby-ico-retry" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/><path d="M3 21v-5h5"/><path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/></symbol>
    </defs>
  </svg>
  <div class="mby-shell">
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
      </div>
      <div class="mby-topbar-actions">
        <span id="idlePauseCue" class="mby-idle-cue hidden" aria-live="polite">Timer paused</span>
        <div id="topbarQuestionActions" class="mby-topbar-q-actions hidden" aria-label="Question actions"></div>
        <div class="mby-prev-wrap">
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
            <div class="mby-settings-quick-actions">
              <button id="topbarSearchBtn" class="mby-dropdown-item" type="button" title="Search (Ctrl+K or /)"><span>🔍 Search</span><kbd>Ctrl+K</kbd></button>
              <button id="printSheetBtn" class="mby-dropdown-item" type="button" title="Print or save PDF study sheet"><span>🖨 Print / PDF</span></button>
            </div>
            <hr class="mby-popover-sep" />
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
            <div class="mby-reader-footer">
              <button id="resetProgressBtn" class="mby-reader-reset-btn" type="button">Reset Progress</button>
            </div>
          </div>
        </div>
      </div>
    </header>
    <main id="playerViewport" class="mby-viewport hidden">
      <button id="backToSummaryBtn" class="mby-back-summary-btn hidden" type="button">← Back to Session Summary</button>
      <div id="slidesTrack" class="mby-slides-track"></div>
      <section id="printAnswerKey" class="mby-print-answer-key" aria-label="Printable Answer Key"></section>
      <button id="scrollDownBtn" class="mby-scroll-down-btn hidden" type="button" title="Scroll down" aria-label="Scroll down">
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
  <div id="resumeBanner" class="mby-resume-banner hidden" role="status" aria-live="polite">
    <span id="resumeBannerText">Resumed from slide 1</span>
    <button id="resumeBannerDismiss" class="mby-resume-dismiss" type="button" aria-label="Dismiss resume banner">✕</button>
  </div>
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
{{zoomModalHtml}}  <div id="searchModal" class="mby-modal mby-search-modal hidden" role="dialog" aria-modal="true" aria-label="Search study materials">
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
{{linkPopoverHtml}}{{bodyScriptsHtml}}
</body>
</html>
""";
    }

    private static string BuildCss(string themeMode, bool includeAllThemes) =>
        WebAppSharedStyles.BuildThemeCss(includeAllThemes ? null : themeMode) + "\n" +
        WebAppSharedStyles.BuildBaseCss() + "\n" +
        WebAppRuntimeAssetLoader.Load("core", "player.css");

    private static string BuildJs(string payloadJson, WebAppFeatureSet features, bool includeAllThemes)
    {
        var themeBridgeJs = includeAllThemes
            ? WebAppRuntimeAssetLoader.Load("core", "theme-bridge.js")
            : string.Empty;
        var renderMathBlock = features.HasMath
            ? WebAppRuntimeAssetLoader.Load("core", "render-math.js") + "\n"
            : "function renderMathIn() {}\n";

        return WebAppRuntimeAssetLoader.Load("core", "player.js")
            .Replace("__PAYLOAD_JSON__", payloadJson, StringComparison.Ordinal)
            .Replace("/*!__BASE_CORE_JS__*/", WebAppSharedStyles.BuildBaseCoreJs() + "\n", StringComparison.Ordinal)
            .Replace("/*!__RENDER_MATH_BLOCK__*/", renderMathBlock, StringComparison.Ordinal)
            .Replace("/*!__THEME_BRIDGE_JS__*/", "\n" + themeBridgeJs, StringComparison.Ordinal);
    }

    private sealed record WebBundlePayload(
        string Id,
        string Title,
        string? Description,
        string ThemeMode,
        string SlideTransitionMs,
        Dictionary<string, Dictionary<string, string>> Profiles,
        WebGeneratorInfoModel Generator,
        List<SlideRenderModel> Slides,
        Dictionary<string, LinkCardRenderModel>? LinkCards = null,
        Dictionary<string, SessionPreviewSidecarModel>? ExternalPreviews = null,
        string SessionMode = "standard",
        string? Subject = null,
        string? Topic = null);
    private sealed record WebGeneratorInfoModel(string ToolName, string Executable, string Version, string Runtime, string GeneratedAtUtc, string AppName = "Meloberry", string RepositoryUrl = "https://github.com/doc-shashank/meloberry");
    internal sealed record LinkCardRenderModel(string Id, string? Title, string? TextHtml, string? ImagePath);
    internal sealed record ArticlePreviewSidecarModel(string Id, string? RefKey, int Index, string Title, string Excerpt);
    internal sealed record SessionPreviewSidecarModel(string SessionId, string Title, string Description, List<ArticlePreviewSidecarModel> Articles);
    internal sealed record SlideRenderModel(
        string Id,
        string Kind,
        Dictionary<string, string>? LayoutOverrides,
        McqRenderModel? Mcq,
        FlashcardRenderModel? Flashcard,
        List<ArticleBlockRenderModel>? ArticleBlocks,
        List<SlideRenderModel>? Questions,
        string? Title = null,
        FillBlankRenderModel? FillBlank = null,
        AssertionReasonRenderModel? AssertionReason = null,
        SpotErrorRenderModel? SpotError = null,
        DifferentiationRenderModel? Differentiation = null,
        MechanismRenderModel? Mechanism = null,
        RelabelRenderModel? Relabel = null,
        string? RefKey = null,
        int? ComponentIndex = null,
        ClassifyRenderModel? Classify = null,
        MatchRenderModel? Match = null,
        NumericRenderModel? Numeric = null,
        string? SourceWorkspaceId = null,
        string? SourceQuestionId = null,
        SourceCitationRenderModel? SourceCitation = null,
        string? ComponentId = null,
        string? TopicTitle = null,
        string? SourceRefKey = null);
    internal sealed record SourceCitationRenderModel(
        int PageNumber,
        string Label,
        string? DocumentId = null,
        string? SourceTitle = null,
        string? SourcePath = null,
        string? FigureId = null,
        double[]? Region = null);
    internal sealed record ArticleBlockRenderModel(
        string Id,
        string Kind,
        string? TextHtml,
        string? ImagePath,
        string? CaptionHtml = null,
        string? Alt = null,
        string? Tone = null,
        string? Title = null,
        TableRenderModel? Table = null,
        string? TitleHtml = null,
        DiagramExploreRenderModel? DiagramExplore = null,
        RevealBlockRenderModel? Reveal = null,
        SourceCitationRenderModel? SourceCitation = null);
    internal sealed record TableRenderModel(
        string? Title,
        string? CaptionHtml,
        bool StickyFirstCol,
        List<int> HideableCols,
        List<string> HeadersHtml,
        List<string> Alignments,
        List<List<string>> RowsHtml,
        string? FootnoteHtml,
        string? TitleHtml = null);
    internal sealed record McqRenderModel(string PromptHtml, bool IsMultiCorrect, List<McqOptionRenderModel> Options, string? ImagePath = null, string? ExplanationHtml = null, bool ShuffleOptions = false);
    internal sealed record McqOptionRenderModel(int Index, string? TextHtml, string? ImagePath, bool IsCorrect, string? ExplanationHtml = null);
    internal sealed record FlashcardRenderModel(FlashcardSideRenderModel Front, FlashcardSideRenderModel Back);
    internal sealed record FlashcardSideRenderModel(string? TextHtml, string? ImagePath, string Position);
    internal sealed record FillBlankSlotRenderModel(int Index, List<string> Answers, string? PrimaryAnswerHtml = null);
    internal sealed record FillBlankRenderModel(string PromptHtml, List<FillBlankSlotRenderModel> Blanks, bool Fuzzy, bool CaseSensitive, string? ExplanationHtml, string? Placeholder = null, string? ImagePath = null);
    internal sealed record AssertionReasonCustomOptionRenderModel(string Code, string LabelHtml);
    internal sealed record AssertionReasonRenderModel(string AssertionHtml, string ReasonHtml, string Answer, string Scheme, string? ExplanationHtml, string? ImagePath = null, List<AssertionReasonCustomOptionRenderModel>? CustomOptions = null);
    internal sealed record SpotErrorSegmentRenderModel(int? SpanIndex, string Html, bool IsCandidate, bool IsError, List<string>? Corrections, string? PrimaryCorrectionHtml = null);
    internal sealed record SpotErrorRenderModel(List<SpotErrorSegmentRenderModel> Segments, bool RequireFix, bool AllowNoError, bool NoError, string? ExplanationHtml, string? ImagePath = null);
    internal sealed record DiffCellRenderModel(
        int RowIndex,
        int ColIndex,
        int SlotIndex,
        bool IsBlank,
        List<string>? Answers,
        string? PrimaryAnswerHtml,
        bool IsError,
        List<string>? Corrections,
        string? PrimaryCorrectionHtml);
    internal sealed record DifferentiationRenderModel(
        string Mode,
        string? Title,
        string? TitleHtml,
        bool Bank,
        bool Fuzzy,
        bool CaseSensitive,
        bool AllowNoError,
        List<string> HeadersHtml,
        List<string>? Alignments,
        List<List<string>> RowsHtml,
        List<List<string>>? RowsRaw,
        List<DiffCellRenderModel> SpecialCells,
        string? ExplanationHtml,
        string? Placeholder = null,
        List<string>? DistractorsHtml = null,
        List<string>? DistractorsRaw = null,
        bool RequireFix = false,
        bool ShuffleBank = true);
    internal sealed record MechanismStepRenderModel(int StepId, int OrderGroup, string Html, bool IsDistractor);
    internal sealed record MechanismRenderModel(string? Title, string? TitleHtml, List<MechanismStepRenderModel> Steps, string? ExplanationHtml, string? ImagePath = null, bool ShowTargetCount = false, bool ShuffleBank = true);
    internal sealed record RelabelBoxRenderModel(
        int Index,
        string Label,
        List<string> Aliases,
        double X,
        double Y,
        double W,
        double H,
        List<List<double>>? Rects = null);
    internal sealed record RelabelRenderModel(
        string ImagePath,
        string? PromptHtml,
        string Mode,
        string Style,
        bool Fuzzy,
        bool CaseSensitive,
        List<RelabelBoxRenderModel> Boxes,
        List<string> Distractors,
        string? ExplanationHtml,
        List<List<double>>? AvoidRects = null,
        bool UniformMaskWidth = false,
        bool ShuffleBank = true);
    internal sealed record DiagramHotspotRenderModel(
        int Index,
        string Label,
        string NoteHtml,
        double X,
        double Y,
        double W,
        double H,
        List<List<double>>? Rects = null);
    internal sealed record DiagramExploreRenderModel(
        string ImagePath,
        string? Title,
        string? TitleHtml,
        string? CaptionHtml,
        string? Alt,
        List<DiagramHotspotRenderModel> Hotspots,
        List<List<double>>? AvoidRects = null);
    internal sealed record RevealStepRenderModel(int Index, string HeadingHtml, string BodyHtml);
    internal sealed record RevealBlockRenderModel(string? Title, string? TitleHtml, bool ShowFirst, List<RevealStepRenderModel> Steps);
    internal sealed record ClassifyBucketRenderModel(int BucketId, string NameHtml);
    internal sealed record ClassifyItemRenderModel(int ItemId, int? BucketId, string? Html, string? ImagePath = null, bool IsDistractor = false);
    internal sealed record ClassifyRenderModel(string? Title, string? TitleHtml, List<ClassifyBucketRenderModel> Buckets, List<ClassifyItemRenderModel> Items, string? ExplanationHtml, bool ShuffleBank = true);
    internal sealed record MatchPairRenderModel(int PairId, string? LeftHtml, string? RightHtml, string? LeftImagePath = null, string? RightImagePath = null);
    internal sealed record MatchBankOptionRenderModel(int OptionId, string? Html, int? CorrectPairId, string? ImagePath = null);
    internal sealed record MatchRenderModel(string? Title, string? TitleHtml, List<MatchPairRenderModel> Pairs, List<MatchBankOptionRenderModel> RightPool, string? ExplanationHtml, string? LeftHeaderHtml = null, string? RightHeaderHtml = null, bool ShuffleBank = true);
    internal sealed record NumericRenderModel(string PromptHtml, double Answer, double Tolerance, string ToleranceMode, string? Unit, string? Placeholder, string? ImagePath, string? ExplanationHtml, List<string>? UnitAliases = null, string ImagePosition = "above");
}
