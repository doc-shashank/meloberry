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

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagStripRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceCollapseRegex();

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    [ThreadStatic]
    private static Func<string?, string?>? _activeAssetUrlRewriter;

    internal static T WithAssetUrlRewriter<T>(Func<string?, string?>? rewriter, Func<T> action)
    {
        var prev = _activeAssetUrlRewriter;
        _activeAssetUrlRewriter = rewriter;
        try { return action(); }
        finally { _activeAssetUrlRewriter = prev; }
    }

    internal static string RenderSafeMarkdownHtml(string markdown) =>
        MarkdownUrlAttributeRegex().Replace(Markdown.ToHtml(markdown, MarkdownPipeline), static match =>
        {
            var rawAttr = match.Groups["attr"].Value;
            var q = match.Groups["quote"].Value;
            var decoded = WebUtility.HtmlDecode(match.Groups["url"].Value);
            var normalized = new string(decoded.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray());
            if (normalized.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return $"{rawAttr}{q}#{q}";
            }

            if (rawAttr.TrimStart().StartsWith("src", StringComparison.OrdinalIgnoreCase) &&
                _activeAssetUrlRewriter is { } rewriter &&
                !decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var rewritten = rewriter(decoded);
                if (!string.IsNullOrWhiteSpace(rewritten))
                    return $"{rawAttr}{q}{WebUtility.HtmlEncode(rewritten)}{q}";
            }

            if (rawAttr.TrimStart().StartsWith("href", StringComparison.OrdinalIgnoreCase) &&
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

    internal static string? EncodeAssetPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return path;
        if (_activeAssetUrlRewriter is { } rewriter)
        {
            var rewritten = rewriter(path);
            if (!string.IsNullOrWhiteSpace(rewritten))
                return rewritten;
        }
        return string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
    }

    public async Task<Result<string>> GenerateForSessionAsync(
        StudySession session, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default)
    {
        var slides = new List<SlideRenderModel>();
        var linkCards = new Dictionary<string, LinkCardRenderModel>(StringComparer.OrdinalIgnoreCase);
        var referencedSessionIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var comp in session.Components)
        {
            if (comp.Kind == ComponentKind.Article)
            {
                slides.Add(BuildArticleSlide(comp, layouts));
                foreach (var lc in comp.LinkCards)
                {
                    linkCards[lc.Id] = new LinkCardRenderModel(
                        lc.Id,
                        lc.Title,
                        !string.IsNullOrWhiteSpace(lc.Text) ? RenderSafeMarkdownHtml(lc.Text) : null,
                        EncodeAssetPath(lc.ImagePath));
                }
                foreach (var mdStr in Phase3PayloadRules.EnumerateArticleBlockMarkdownStrings(comp))
                {
                    foreach (var parsed in ArticleLinkRules.ExtractMbyLinksFromMarkdown(mdStr))
                    {
                        if (parsed.Kind == "session")
                            referencedSessionIds.Add(parsed.TargetId);
                    }
                }
            }
            else if (comp.Quiz is not null && comp.Quiz.Questions.Count > 0)
            {
                var baseProfile = comp.Quiz.Type == QuizType.Flashcard ? "flashcard" : "mcq";
                var mergedQuizLayout = MergeProfile(layouts, baseProfile, comp.LayoutOverrides, null);
                var questionSlides = comp.Quiz.Questions.Select(q => BuildQuestionSlide(q, layouts, comp.LayoutOverrides)).ToList();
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
                        .Select(c => BuildArticleSlide(c, layouts))
                        .ToList();
                    var extTitle = string.IsNullOrWhiteSpace(extSession.Name) ? extSession.Id : extSession.Name;
                    externalPreviews[extId] = BuildSessionPreviewSidecar(extSession.Id, extTitle, extSession.Description, extSlides);
                }
            }
        }

        var title = string.IsNullOrWhiteSpace(session.Name) ? "Meloberry Session" : session.Name;
        return await WriteWebAppBundleAsync(
            session.Id, title, session.Description, storageDirectory, slides, layouts,
            WorkspaceAssetCollector.CollectSessionAssets(session), outputDirectory,
            linkCards.Count > 0 ? linkCards : null,
            externalPreviews.Count > 0 ? externalPreviews : null,
            isSession: true,
            includeAllThemes,
            themeOverride,
            cancellationToken);
    }

    public Task<Result<string>> GenerateForQuizAsync(
        Quiz quiz, string storageDirectory, IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputDirectory, bool includeAllThemes = false, string? themeOverride = null, CancellationToken cancellationToken = default)
    {
        var title = string.IsNullOrWhiteSpace(quiz.Name) ? "Meloberry Quiz" : quiz.Name;
        var desc = string.IsNullOrWhiteSpace(quiz.Description) ? $"Standalone quiz ({quiz.Questions.Count} questions)" : quiz.Description;
        return WriteWebAppBundleAsync(quiz.Id, title, desc, storageDirectory,
            quiz.Questions.Select(q => BuildQuestionSlide(q, layouts, null)).ToList(), layouts, WorkspaceAssetCollector.CollectQuizAssets(quiz), outputDirectory, null, null, isSession: false, includeAllThemes, themeOverride, cancellationToken);
    }

    private static SlideRenderModel BuildArticleSlide(SessionComponent comp, IReadOnlyDictionary<string, LayoutProfile> layouts) =>
        new(comp.Id, "article", MergeArticleComponentOverrides(layouts, comp.LayoutOverrides), null, null,
            comp.ArticleBlocks.Select(BuildArticleBlockRenderModel).ToList(), null, comp.Title, RefKey: comp.RefKey, ComponentIndex: comp.Index);

    internal static ArticleBlockRenderModel BuildArticleBlockRenderModel(ArticleBlock b)
    {
        if (b.Kind == ArticleBlockKind.Table)
        {
            TableRenderModel? tableModel = null;
            if (Phase1PayloadCodec.TryDeserialize<TableBlockPayload>(b.PayloadJson, out var p) && p is not null)
            {
                var headersHtml = (p.Headers ?? []).Select(RenderInlineSafeMarkdownHtml).ToList();
                var rowsHtml = (p.Rows ?? []).Select(r => (r ?? []).Select(RenderInlineSafeMarkdownHtml).ToList()).ToList();
                tableModel = new TableRenderModel(
                    p.Title,
                    !string.IsNullOrWhiteSpace(p.Caption) ? RenderSafeMarkdownHtml(p.Caption) : null,
                    p.StickyFirstCol,
                    (p.HideableCols ?? []).ToList(),
                    headersHtml,
                    (p.Alignments ?? []).ToList(),
                    rowsHtml,
                    !string.IsNullOrWhiteSpace(p.Footnote) ? RenderSafeMarkdownHtml(p.Footnote) : null,
                    RenderOptionalTitleHtml(p.Title));
            }
            return new ArticleBlockRenderModel(
                b.Id, "table", null, null,
                Title: b.CalloutTitle,
                Table: tableModel,
                TitleHtml: RenderOptionalTitleHtml(b.CalloutTitle));
        }

        if (b.Kind == ArticleBlockKind.DiagramExplore)
        {
            DiagramExploreRenderModel? diagModel = null;
            if (Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var dp) && dp is not null)
            {
                var imgPath = EncodeAssetPath(!string.IsNullOrWhiteSpace(dp.ImagePath) ? dp.ImagePath : b.ImagePath) ?? string.Empty;
                var hotspots = (dp.Hotspots ?? [])
                    .Where(h => h is not null)
                    .Select(h => new DiagramHotspotRenderModel(h.Index, h.Label, RenderSafeMarkdownHtml(h.Note), h.X, h.Y, h.W, h.H))
                    .ToList();
                var diagTitle = dp.Title ?? b.CalloutTitle;
                diagModel = new DiagramExploreRenderModel(
                    imgPath,
                    diagTitle,
                    RenderOptionalTitleHtml(diagTitle),
                    !string.IsNullOrWhiteSpace(dp.Caption ?? b.Caption) ? RenderSafeMarkdownHtml((dp.Caption ?? b.Caption)!) : null,
                    b.Alt,
                    hotspots);
            }
            return new ArticleBlockRenderModel(
                b.Id, "diagram-explore", null, EncodeAssetPath(b.ImagePath),
                CaptionHtml: !string.IsNullOrWhiteSpace(b.Caption) ? RenderSafeMarkdownHtml(b.Caption) : null,
                Alt: b.Alt,
                Title: b.CalloutTitle,
                TitleHtml: RenderOptionalTitleHtml(b.CalloutTitle),
                DiagramExplore: diagModel);
        }

        if (b.Kind == ArticleBlockKind.Reveal)
        {
            RevealBlockRenderModel? revModel = null;
            if (Phase1PayloadCodec.TryDeserialize<RevealBlockPayload>(b.PayloadJson, out var rp) && rp is not null)
            {
                var steps = (rp.Steps ?? [])
                    .Where(s => s is not null)
                    .Select(s => new RevealStepRenderModel(s.Index, RenderInlineSafeMarkdownHtml(s.Heading), RenderSafeMarkdownHtml(s.Body)))
                    .ToList();
                var revTitle = rp.Title ?? b.CalloutTitle;
                revModel = new RevealBlockRenderModel(
                    revTitle,
                    RenderOptionalTitleHtml(revTitle),
                    rp.ShowFirst,
                    steps);
            }
            return new ArticleBlockRenderModel(
                b.Id, "reveal", null, null,
                Title: b.CalloutTitle,
                TitleHtml: RenderOptionalTitleHtml(b.CalloutTitle),
                Reveal: revModel);
        }

        return new ArticleBlockRenderModel(
            b.Id,
            b.Kind switch
            {
                ArticleBlockKind.Image => "image",
                ArticleBlockKind.Callout => "callout",
                _ => "text"
            },
            (b.Kind is ArticleBlockKind.Text or ArticleBlockKind.Callout) && !string.IsNullOrWhiteSpace(b.TextContent)
                ? RenderSafeMarkdownHtml(b.TextContent)
                : null,
            EncodeAssetPath(b.ImagePath),
            !string.IsNullOrWhiteSpace(b.Caption) ? RenderSafeMarkdownHtml(b.Caption) : null,
            b.Alt,
            b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null,
            b.CalloutTitle,
            TitleHtml: RenderOptionalTitleHtml(b.CalloutTitle));
    }

    private static string? RenderOptionalTitleHtml(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var rendered = RenderInlineSafeMarkdownHtml(title);
        return string.Equals(rendered, WebUtility.HtmlEncode(title.Trim()), StringComparison.Ordinal) ? null : rendered;
    }

    private static string RenderInlineSafeMarkdownHtml(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        var html = RenderSafeMarkdownHtml(markdown).Trim();
        if (html.StartsWith("<p>", StringComparison.OrdinalIgnoreCase) &&
            html.EndsWith("</p>", StringComparison.OrdinalIgnoreCase) &&
            html.IndexOf("<p>", 3, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return html[3..^4];
        }
        return html;
    }

    internal static SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides)
    {
        if (question is McqQuestion mcq)
        {
            var merged = MergeProfile(layouts, "mcq", componentOverrides, mcq.LayoutOverrides);
            var options = mcq.Options.Select(o => new McqOptionRenderModel(
                o.Index, !string.IsNullOrWhiteSpace(o.Text) ? RenderSafeMarkdownHtml(o.Text) : null, EncodeAssetPath(o.ImagePath), o.IsCorrect)).ToList();
            var explanationHtml = !string.IsNullOrWhiteSpace(mcq.Explanation) ? RenderSafeMarkdownHtml(mcq.Explanation) : null;
            return new SlideRenderModel(mcq.Id, "mcq", merged, new McqRenderModel(RenderSafeMarkdownHtml(mcq.Text), mcq.IsMultiCorrect, options, EncodeAssetPath(mcq.ImagePath), explanationHtml), null, null, null);
        }

        if (question is FlashcardQuestion card)
        {
            var fullLayout = MergeProfileRaw(layouts, "flashcard", componentOverrides, card.LayoutOverrides);
            var prunedLayout = PruneLayoutForWire("flashcard", layouts, fullLayout);
            return new SlideRenderModel(card.Id, "flashcard", prunedLayout, null,
                new FlashcardRenderModel(BuildSideRenderModel(card.Front, fullLayout), BuildSideRenderModel(card.Back, fullLayout)), null, null);
        }

        var specTarget = Question.ToWireString(question.Type);
        var fullQuestionLayout = MergeProfileRaw(layouts, specTarget, componentOverrides, question.LayoutOverrides);
        var mergedLayout = PruneLayoutForWire(specTarget, layouts, fullQuestionLayout);
        if (question.Type == QuestionType.FillBlank && Phase1PayloadCodec.TryDeserialize<FillBlankPayload>(question.PayloadJson, out var fb) && fb is not null)
        {
            var promptHtml = RenderFillBlankPromptHtml(fb.Template);
            var blanks = (fb.Blanks ?? []).Select(b =>
            {
                var answers = (b.Answers ?? []).ToList();
                var primaryHtml = answers.Count > 0 ? RenderInlineSafeMarkdownHtml(answers[0]) : null;
                return new FillBlankSlotRenderModel(b.Index, answers, primaryHtml);
            }).ToList();
            var expHtml = !string.IsNullOrWhiteSpace(fb.Explanation) ? RenderSafeMarkdownHtml(fb.Explanation) : null;
            return new SlideRenderModel(question.Id, "fill-blank", mergedLayout, null, null, null, null,
                FillBlank: new FillBlankRenderModel(promptHtml, blanks, fb.Fuzzy, fb.CaseSensitive, expHtml, fb.Placeholder));
        }

        if (question.Type == QuestionType.AssertionReason && Phase1PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) && ar is not null)
        {
            var expHtml = !string.IsNullOrWhiteSpace(ar.Explanation) ? RenderSafeMarkdownHtml(ar.Explanation) : null;
            return new SlideRenderModel(question.Id, "assertion-reason", mergedLayout, null, null, null, null,
                AssertionReason: new AssertionReasonRenderModel(
                    RenderSafeMarkdownHtml(ar.Assertion),
                    RenderSafeMarkdownHtml(ar.Reason),
                    ar.Answer,
                    ar.Scheme,
                    expHtml));
        }

        if (question.Type == QuestionType.SpotError && Phase1PayloadCodec.TryDeserialize<SpotErrorPayload>(question.PayloadJson, out var se) && se is not null)
        {
            var segs = (se.Segments ?? []).Select(s =>
            {
                var corrections = s.Corrections?.ToList();
                var primaryFixHtml = corrections is { Count: > 0 } ? RenderInlineSafeMarkdownHtml(corrections[0]) : null;
                return new SpotErrorSegmentRenderModel(
                    s.SpanIndex,
                    RenderInlineSafeMarkdownHtml(s.Text),
                    s.IsCandidate,
                    s.IsError,
                    corrections,
                    primaryFixHtml);
            }).ToList();
            var expHtml = !string.IsNullOrWhiteSpace(se.Explanation) ? RenderSafeMarkdownHtml(se.Explanation) : null;
            return new SlideRenderModel(question.Id, "spot-error", mergedLayout, null, null, null, null,
                SpotError: new SpotErrorRenderModel(segs, se.RequireFix, se.AllowNoError, se.NoError, expHtml, EncodeAssetPath(se.ImagePath)));
        }

        if (question.Type == QuestionType.Differentiation && Phase1PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var dp) && dp is not null)
        {
            var mode = Phase2PayloadRules.NormalizeDiffMode(dp.Mode);
            var headersList = dp.Headers ?? [];
            var alignmentsList = dp.Alignments ?? [];
            var rowsList = dp.Rows ?? [];
            var specials = dp.SpecialCells ?? [];
            var specialMap = specials
                .Where(sc => sc is not null)
                .GroupBy(sc => (sc.RowIndex, sc.ColIndex))
                .ToDictionary(g => g.Key, g => g.First());

            var headersHtml = headersList.Select(h => RenderInlineSafeMarkdownHtml(h ?? string.Empty)).ToList();
            var rowsHtml = new List<List<string>>(rowsList.Count);
            var rowsRaw = mode == "rearrange" ? new List<List<string>>(rowsList.Count) : null;
            int blankCounter = 0;

            for (int r = 0; r < rowsList.Count; r++)
            {
                var srcRow = rowsList[r] ?? [];
                var htmlRow = new List<string>(srcRow.Count);
                var rawRow = rowsRaw is not null ? new List<string>(srcRow.Count) : null;
                for (int c = 0; c < srcRow.Count; c++)
                {
                    var cellText = srcRow[c] ?? string.Empty;
                    rawRow?.Add(cellText);
                    if (specialMap.TryGetValue((r, c), out var spec))
                    {
                        if (mode == "fill" && spec.IsBlank)
                        {
                            htmlRow.Add(RenderDiffFillCellHtml(cellText, blankCounter++));
                            continue;
                        }
                        if (mode == "spot-wrong" && spec.IsError)
                        {
                            htmlRow.Add(RenderInlineSafeMarkdownHtml(spec.WrongText ?? cellText));
                            continue;
                        }
                    }
                    htmlRow.Add(RenderInlineSafeMarkdownHtml(cellText));
                }
                rowsHtml.Add(htmlRow);
                rowsRaw?.Add(rawRow!);
            }

            int slotIdx = 0;
            var specialModels = specials
                .Where(sc => sc is not null)
                .Select(sc =>
                {
                    var answers = sc.BlankAnswers?.ToList();
                    var corrections = sc.Corrections?.ToList();
                    return new DiffCellRenderModel(
                        sc.RowIndex,
                        sc.ColIndex,
                        sc.IsBlank ? slotIdx++ : -1,
                        sc.IsBlank,
                        answers,
                        answers is { Count: > 0 } ? RenderInlineSafeMarkdownHtml(answers[0]) : null,
                        sc.IsError,
                        corrections,
                        corrections is { Count: > 0 } ? RenderInlineSafeMarkdownHtml(corrections[0]) : null);
                }).ToList();

            var expHtml = !string.IsNullOrWhiteSpace(dp.Explanation) ? RenderSafeMarkdownHtml(dp.Explanation) : null;
            var effectiveAlignments = (alignmentsList.Count == 0 || alignmentsList.All(a => string.Equals(a, "left", StringComparison.OrdinalIgnoreCase)))
                ? null
                : alignmentsList.ToList();
            return new SlideRenderModel(question.Id, "diff", mergedLayout, null, null, null, null,
                Differentiation: new DifferentiationRenderModel(
                    mode,
                    dp.Title,
                    RenderOptionalTitleHtml(dp.Title),
                    dp.Bank,
                    dp.Fuzzy,
                    dp.CaseSensitive,
                    dp.AllowNoError,
                    headersHtml,
                    effectiveAlignments,
                    rowsHtml,
                    rowsRaw,
                    specialModels,
                    expHtml,
                    dp.Placeholder));
        }

        if (question.Type == QuestionType.Mechanism && Phase1PayloadCodec.TryDeserialize<MechanismPayload>(question.PayloadJson, out var mp) && mp is not null)
        {
            var steps = (mp.Steps ?? [])
                .Where(s => s is not null)
                .Select(s => new MechanismStepRenderModel(s.StepId, s.OrderGroup, RenderInlineSafeMarkdownHtml(s.Text ?? string.Empty), s.IsDistractor))
                .ToList();
            var expHtml = !string.IsNullOrWhiteSpace(mp.Explanation) ? RenderSafeMarkdownHtml(mp.Explanation) : null;
            return new SlideRenderModel(question.Id, "mechanism", mergedLayout, null, null, null, null,
                Mechanism: new MechanismRenderModel(
                    mp.Title,
                    RenderOptionalTitleHtml(mp.Title),
                    steps,
                    expHtml));
        }

        if (question.Type == QuestionType.RelabelImage && Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) && rel is not null)
        {
            var boxes = (rel.Boxes ?? [])
                .Where(b => b is not null)
                .Select(b => new RelabelBoxRenderModel(b.Index, b.Label, (b.Aliases ?? []).ToList(), b.X, b.Y, b.W, b.H))
                .ToList();
            var promptHtml = !string.IsNullOrWhiteSpace(rel.Prompt) ? RenderSafeMarkdownHtml(rel.Prompt) : null;
            var expHtml = !string.IsNullOrWhiteSpace(rel.Explanation) ? RenderSafeMarkdownHtml(rel.Explanation) : null;
            return new SlideRenderModel(question.Id, "relabel", mergedLayout, null, null, null, null,
                Relabel: new RelabelRenderModel(
                    EncodeAssetPath(rel.ImagePath) ?? string.Empty,
                    promptHtml,
                    Phase2PayloadRules.NormalizeRelabelMode(rel.Mode),
                    Phase2PayloadRules.NormalizeRelabelStyle(rel.Style),
                    rel.Fuzzy,
                    rel.CaseSensitive,
                    boxes,
                    (rel.Distractors ?? []).ToList(),
                    expHtml));
        }

        if (question.Type == QuestionType.Classify && Phase1PayloadCodec.TryDeserialize<ClassifyPayload>(question.PayloadJson, out var cl) && cl is not null)
        {
            var buckets = (cl.Buckets ?? [])
                .Where(b => b is not null)
                .Select(b => new ClassifyBucketRenderModel(b.BucketId, b.Name, RenderInlineSafeMarkdownHtml(b.Name)))
                .ToList();
            var items = (cl.Items ?? [])
                .Where(it => it is not null)
                .Select(it => new ClassifyItemRenderModel(it.ItemId, it.BucketId, RenderInlineSafeMarkdownHtml(it.Text)))
                .ToList();
            var expHtml = !string.IsNullOrWhiteSpace(cl.Explanation) ? RenderSafeMarkdownHtml(cl.Explanation) : null;
            return new SlideRenderModel(question.Id, "classify", mergedLayout, null, null, null, null,
                Classify: new ClassifyRenderModel(
                    cl.Title,
                    RenderOptionalTitleHtml(cl.Title),
                    buckets,
                    items,
                    expHtml),
                RefKey: question.RefKey);
        }

        if (question.Type == QuestionType.Match && Phase1PayloadCodec.TryDeserialize<MatchPayload>(question.PayloadJson, out var mt) && mt is not null)
        {
            var pairs = (mt.Pairs ?? [])
                .Where(p => p is not null)
                .Select(p => new MatchPairRenderModel(p.PairId, RenderInlineSafeMarkdownHtml(p.Left), RenderInlineSafeMarkdownHtml(p.Right)))
                .ToList();
            var pool = pairs.Select((p, idx) => new MatchBankOptionRenderModel(idx, p.RightHtml, p.PairId)).ToList();
            int nextOptId = pool.Count;
            foreach (var dec in (mt.Distractors ?? []).Where(d => !string.IsNullOrWhiteSpace(d)))
                pool.Add(new MatchBankOptionRenderModel(nextOptId++, RenderInlineSafeMarkdownHtml(dec), null));
            var expHtml = !string.IsNullOrWhiteSpace(mt.Explanation) ? RenderSafeMarkdownHtml(mt.Explanation) : null;
            return new SlideRenderModel(question.Id, "match", mergedLayout, null, null, null, null,
                Match: new MatchRenderModel(
                    mt.Title,
                    RenderOptionalTitleHtml(mt.Title),
                    pairs,
                    pool,
                    expHtml),
                RefKey: question.RefKey);
        }

        if (question.Type == QuestionType.Numeric && Phase1PayloadCodec.TryDeserialize<NumericPayload>(question.PayloadJson, out var nm) && nm is not null)
        {
            var expHtml = !string.IsNullOrWhiteSpace(nm.Explanation) ? RenderSafeMarkdownHtml(nm.Explanation) : null;
            return new SlideRenderModel(question.Id, "numeric", mergedLayout, null, null, null, null,
                Numeric: new NumericRenderModel(
                    RenderSafeMarkdownHtml(nm.Prompt),
                    nm.Answer,
                    nm.Tolerance,
                    Phase3PayloadRules.NormalizeToleranceMode(nm.ToleranceMode),
                    nm.Unit,
                    nm.Placeholder,
                    EncodeAssetPath(nm.ImagePath),
                    expHtml),
                RefKey: question.RefKey);
        }

        if (question.Type == QuestionType.CaseGroup && Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(question.PayloadJson, out var cs) && cs is not null)
        {
            var parentExplicitOverrides = MergeSparseOverrides("mcq", componentOverrides, question.LayoutOverrides);
            var subSlides = new List<SlideRenderModel>();
            foreach (var sub in cs.Questions ?? [])
            {
                if (sub is null || !Quiz.TryParseQuestionType(sub.Type, out var subType) || subType == QuestionType.CaseGroup)
                    continue;
                var subTargetType = subType == QuestionType.Flashcard ? "flashcard" : "mcq";
                var filteredOverrides = FilterOverridesForTarget(subTargetType, parentExplicitOverrides);
                var subId = $"{question.Id}_sub{sub.Index}";
                var childDomain = sub.RehydrateToDomainQuestion(subType, subId, question.ContainerId);
                subSlides.Add(BuildQuestionSlide(childDomain, layouts, filteredOverrides));
            }

            var expHtml = !string.IsNullOrWhiteSpace(cs.Explanation) ? RenderSafeMarkdownHtml(cs.Explanation) : null;
            return new SlideRenderModel(question.Id, "case", mergedLayout, null, null, null, null,
                CaseGroup: new CaseGroupRenderModel(
                    cs.Title,
                    RenderOptionalTitleHtml(cs.Title),
                    RenderSafeMarkdownHtml(cs.Stem),
                    EncodeAssetPath(cs.ImagePath),
                    !string.IsNullOrWhiteSpace(cs.Caption) ? RenderSafeMarkdownHtml(cs.Caption) : null,
                    subSlides,
                    expHtml),
                RefKey: question.RefKey);
        }

        return new SlideRenderModel(question.Id, Question.ToWireString(question.Type), mergedLayout, null, null, null, null);
    }

    private static string RenderFillBlankPromptHtml(string template)
    {
        if (string.IsNullOrWhiteSpace(template)) return string.Empty;
        var spansRes = Phase1PayloadRules.FindFillBlankSpans(template);
        if (!spansRes.IsSuccess || spansRes.Value.Count == 0)
            return RenderSafeMarkdownHtml(template);

        var sb = new System.Text.StringBuilder();
        int pos = 0;
        for (int slotIdx = 0; slotIdx < spansRes.Value.Count; slotIdx++)
        {
            var span = spansRes.Value[slotIdx];
            sb.Append(template, pos, span.OpenIndex - pos);
            sb.Append($"MBYBLANKSLOT{slotIdx}END");
            pos = span.CloseIndex + 2;
        }
        if (pos < template.Length)
            sb.Append(template, pos, template.Length - pos);
        return RenderSafeMarkdownHtml(sb.ToString());
    }

    private static string RenderDiffFillCellHtml(string cellText, int slotIdx)
    {
        var spansRes = Phase1PayloadRules.FindFillBlankSpans(cellText);
        if (!spansRes.IsSuccess || spansRes.Value.Count == 0)
            return RenderInlineSafeMarkdownHtml(cellText);
        var span = spansRes.Value[0];
        var replaced = string.Concat(
            cellText.AsSpan(0, span.OpenIndex),
            $"MBYDIFFSLOT{slotIdx}END",
            cellText.AsSpan(span.CloseIndex + 2));
        return RenderInlineSafeMarkdownHtml(replaced);
    }

    private static FlashcardSideRenderModel BuildSideRenderModel(FlashcardSide side, IReadOnlyDictionary<string, string> cardLayout)
    {
        var defaultPos = cardLayout.TryGetValue("defaultTextPosition", out var dtp) && string.Equals(dtp, "aboveImage", StringComparison.OrdinalIgnoreCase)
            ? "aboveImage" : "belowImage";
        var pos = side.IsPositionExplicit
            ? (side.Position == MediaPosition.TextAboveImage ? "aboveImage" : "belowImage")
            : (side.Position == MediaPosition.TextAboveImage ? "aboveImage" : defaultPos);
        return new(!string.IsNullOrWhiteSpace(side.Text) ? RenderSafeMarkdownHtml(side.Text) : null, EncodeAssetPath(side.ImagePath), pos);
    }

    internal static Dictionary<string, Dictionary<string, string>> BuildProfilesMap(IReadOnlyDictionary<string, LayoutProfile> layouts)
    {
        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in LayoutBoundsCatalog.SupportedTargets)
        {
            var profile = layouts.TryGetValue(target, out var p) ? p : LayoutProfile.CreateDefault(target).Value;
            map[target] = LayoutBoundsCatalog.StripGlobalOnlyProperties(profile.Values);
        }
        foreach (var (target, profile) in layouts)
        {
            if (LayoutBoundsCatalog.IsBaseProfileTarget(target) || !LayoutBoundsCatalog.IsValidTargetType(target))
                continue;
            map[target.ToLowerInvariant()] = LayoutBoundsCatalog.StripGlobalOnlyProperties(profile.Values);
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
            if (LayoutBoundsCatalog.IsValidPropertyForTarget(targetType, kv.Key) && !LayoutBoundsCatalog.IsGlobalOnlyProperty(kv.Key))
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
            if (LayoutBoundsCatalog.IsGlobalOnlyProperty(rawKey) ||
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
            if (LayoutBoundsCatalog.IsGlobalOnlyProperty(key) ||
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
        bool isSession,
        bool includeAllThemes,
        string? themeOverride,
        CancellationToken cancellationToken)
    {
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

        var normalizedOverride = themeOverride?.Trim().ToLowerInvariant() is "berry" or "light" or "dark" or "paper"
            ? themeOverride.Trim().ToLowerInvariant()
            : null;
        var globalTheme = normalizedOverride ?? LayoutBoundsCatalog.ResolveDeckGlobalValue(layouts, "themeMode", "berry");
        var slideMs = LayoutBoundsCatalog.ResolveDeckGlobalValue(layouts, "slideTransitionMs", "380");
        var profiles = BuildProfilesMap(layouts);
        var toolMeta = metadataProvider.GetMetadata();
        var generatorInfo = new WebGeneratorInfoModel(toolMeta.ProductName, toolMeta.ExecutableName, toolMeta.Version, toolMeta.Runtime, DateTimeOffset.UtcNow.ToString("O"), toolMeta.AppName, toolMeta.RepositoryUrl);
        var payloadJson = JsonSerializer.Serialize(new WebBundlePayload(id, title, description, globalTheme, slideMs, profiles, generatorInfo, slides, linkCards, externalPreviews), JsonOptions);

        var features = WebAppFeatureSet.Analyze(slides, linkCards, externalPreviews);
        var neededModules = WebComponentCatalog.ResolveNeeded(features);

        var katexDir = Path.Combine(outDir, "katex");
        if (features.HasMath)
            await CopyEmbeddedKatexAssetsAsync(outDir, features.KatexFontFamilies, cancellationToken);
        else if (Directory.Exists(katexDir))
            Directory.Delete(katexDir, recursive: true);

        var componentsDir = Path.Combine(outDir, "components");
        if (Directory.Exists(componentsDir))
            Directory.Delete(componentsDir, recursive: true);

        foreach (var mod in neededModules)
        {
            var subDir = Path.Combine(componentsDir, mod.OutputSubDir);
            if (!string.IsNullOrWhiteSpace(mod.Css))
            {
                Directory.CreateDirectory(subDir);
                await File.WriteAllTextAsync(Path.Combine(subDir, $"{mod.Name}.css"), MinifyCss(mod.Css) + "\n", cancellationToken);
            }
            if (!string.IsNullOrWhiteSpace(mod.Js))
            {
                Directory.CreateDirectory(subDir);
                await File.WriteAllTextAsync(Path.Combine(subDir, $"{mod.Name}.js"), MinifyJs(mod.Js) + "\n", cancellationToken);
            }
        }

        var indexPath = Path.Combine(outDir, "index.html");
        await File.WriteAllTextAsync(indexPath, BuildHtml(title, description, globalTheme, toolMeta, features, neededModules), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(outDir, "styles.css"), MinifyCss(BuildCss(globalTheme, includeAllThemes)) + "\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(outDir, "app.js"), MinifyJs(BuildJs(payloadJson, features, includeAllThemes)) + "\n", cancellationToken);

        var previewJsonPath = Path.Combine(outDir, "preview-index.json");
        var previewJsPath = Path.Combine(outDir, "preview-index.js");
        if (isSession)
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

    private static bool ShouldCopyKatexFont(string fontFileName, IReadOnlySet<string>? neededFontFamilies)
    {
        if (fontFileName.StartsWith("KaTeX_Main-", StringComparison.OrdinalIgnoreCase) ||
            fontFileName.StartsWith("KaTeX_Math-", StringComparison.OrdinalIgnoreCase) ||
            fontFileName.StartsWith("KaTeX_Size", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (neededFontFamilies is null || neededFontFamilies.Count == 0)
            return false;

        foreach (var fam in neededFontFamilies)
        {
            if (fontFileName.StartsWith($"KaTeX_{fam}-", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task CopyEmbeddedKatexAssetsAsync(string outDir, IReadOnlySet<string>? neededFontFamilies, CancellationToken ct)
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
                if (!ShouldCopyKatexFont(fontFile, neededFontFamilies))
                    continue;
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

        var zoomModalHtml = features.HasImages
            ? """
  <div id="imageZoomModal" class="mby-zoom-modal hidden" role="dialog" aria-modal="true" aria-label="Zoomable image viewer">
    <div class="mby-zoom-topbar">
      <span id="zoomPercentBadge" class="mby-zoom-pill">100%</span>
      <div class="mby-zoom-actions">
        <button id="zoomOutBtn" class="mby-zoom-btn" type="button">−</button>
        <button id="zoomInBtn" class="mby-zoom-btn" type="button">+</button>
        <button id="zoomResetBtn" class="mby-zoom-btn hidden" type="button">Reset</button>
        <button id="zoomCloseBtn" class="mby-zoom-btn" type="button" aria-label="Close zoom view">✕</button>
      </div>
    </div>
    <div id="zoomStage" class="mby-zoom-stage"><img id="zoomTargetImg" class="mby-zoom-img" alt="Zoomed diagram" draggable="false" /></div>
  </div>

"""
            : string.Empty;

        var linkPopoverHtml = features.HasNativeLinks
            ? "  <div id=\"linkPreviewPopover\" class=\"mby-link-popover hidden\" role=\"dialog\" aria-live=\"polite\"></div>\n"
            : string.Empty;

        var bodyScripts = new System.Text.StringBuilder();
        if (features.HasMath)
            bodyScripts.Append("  <script src=\"katex/katex.min.js\"></script>\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
                bodyScripts.Append($"  <script src=\"components/{mod.OutputSubDir}/{mod.Name}.js\"></script>\n");
        }
        bodyScripts.Append("  <script src=\"app.js\"></script>");

        return $$"""
<!DOCTYPE html>
<html lang="en" data-theme="{{WebUtility.HtmlEncode(themeMode)}}">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <meta name="generator" content="{{WebUtility.HtmlEncode($"{toolMeta.ProductName} ({toolMeta.ExecutableName}) {toolMeta.Version}")}}" />
  <title>{{WebUtility.HtmlEncode(title)}} — Meloberry</title>
  <link rel="icon" href="data:," />
{{headLinks.ToString().TrimEnd()}}
</head>
<body>
  <svg class="hidden" aria-hidden="true">
    <defs>
      <symbol id="mby-ico-zoom" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></symbol>
      <symbol id="mby-ico-eye" viewBox="0 0 24 24"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/></symbol>
      <symbol id="mby-ico-eye-off" viewBox="0 0 24 24"><path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24"/><line x1="1" y1="1" x2="23" y2="23"/></symbol>
      <symbol id="mby-ico-save" viewBox="0 0 24 24"><path d="M17 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7l-4-4zm-5 16c-1.66 0-3-1.34-3-3s1.34-3 3-3 3 1.34 3 3-1.34 3-3 3zm3-10H5V5h10v4z"/></symbol>
      <symbol id="mby-ico-github" viewBox="0 0 24 24"><path d="M12 .5C5.65.5.5 5.65.5 12c0 5.08 3.29 9.39 7.86 10.91.58.11.79-.25.79-.56 0-.28-.01-1.02-.02-2-3.2.7-3.87-1.54-3.87-1.54-.52-1.33-1.28-1.68-1.28-1.68-1.05-.71.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.77 2.7 1.26 3.36.96.1-.75.4-1.26.73-1.55-2.55-.29-5.24-1.28-5.24-5.68 0-1.26.45-2.29 1.19-3.09-.12-.29-.52-1.47.11-3.06 0 0 .97-.31 3.17 1.18a11.1 11.1 0 0 1 5.78 0c2.2-1.49 3.17-1.18 3.17-1.18.63 1.59.23 2.77.11 3.06.74.8 1.19 1.83 1.19 3.09 0 4.41-2.69 5.39-5.25 5.67.41.36.78 1.07.78 2.15 0 1.55-.01 2.8-.01 3.18 0 .31.21.67.8.56A11.51 11.51 0 0 0 23.5 12C23.5 5.65 18.35.5 12 .5z"/></symbol>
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
          <div class="mby-greeting-actions">
            <button id="startSessionBtn" class="mby-nav-btn primary mby-start-btn" type="button">Start Session →</button>
            <button id="greetingSearchBtn" class="mby-nav-btn mby-start-search-btn" type="button" title="Search study materials (Ctrl+K)">🔍 Search</button>
          </div>
        </div>
        <div id="greetingGeneratorFooter" class="mby-generator-footer"></div>
      </div>
    </section>
    <header id="playerTopbar" class="mby-topbar hidden">
      <div class="mby-topbar-left">
        <button id="backToSlidesBtn" class="mby-icon-btn hidden" type="button" title="Back to slides" aria-label="Back to slides">
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><line x1="19" y1="12" x2="5" y2="12"/><polyline points="12 19 5 12 12 5"/></svg>
        </button>
        <div class="mby-brand-wrap"><div id="topbarTitle" class="mby-brand">{{WebUtility.HtmlEncode(title)}}</div></div>
      </div>
      <div class="mby-topbar-actions">
        <button id="topbarSearchBtn" class="mby-search-trigger" type="button" title="Search (Ctrl+K or /)">🔍 Search <kbd>Ctrl+K</kbd></button>
        <span id="topbarModeHint" class="mby-mode-hint"></span>
      </div>
    </header>
    <main id="playerViewport" class="mby-viewport hidden">
      <div id="slidesTrack" class="mby-slides-track"></div>
      <button id="scrollDownBtn" class="mby-scroll-down-btn hidden" type="button" title="Scroll down" aria-label="Scroll down">
        <svg class="mby-scroll-down-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="6 9 12 15 18 9"/></svg>
      </button>
    </main>
    <main id="finishScreen" class="mby-finish-viewport hidden"></main>
    <footer id="playerControls" class="mby-controls hidden">
      <div class="mby-prev-wrap">
        <div id="prevCompMenu" class="mby-prev-menu hidden" role="menu">
          <button id="prevCompMenuItem" class="mby-prev-menu-item" type="button" role="menuitem">Previous Article</button>
        </div>
        <button id="prevBtn" class="mby-nav-btn" type="button">← Previous</button>
      </div>
      <div id="dotsNav" class="mby-dots"></div>
      <button id="nextBtn" class="mby-nav-btn primary" type="button">Next →</button>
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
{{linkPopoverHtml}}{{bodyScripts}}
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
            .Replace("const DATA = __PAYLOAD_JSON__;", $"const DATA = {payloadJson};", StringComparison.Ordinal)
            .Replace("/*__BASE_CORE_JS__*/", WebAppSharedStyles.BuildBaseCoreJs(), StringComparison.Ordinal)
            .Replace("/*__RENDER_MATH_BLOCK__*/", renderMathBlock, StringComparison.Ordinal)
            .Replace("/*__THEME_BRIDGE_JS__*/", themeBridgeJs, StringComparison.Ordinal);
    }

    private static string MinifyCss(string css)
    {
        if (string.IsNullOrWhiteSpace(css)) return string.Empty;
        var sb = new System.Text.StringBuilder(css.Length);
        bool inString = false;
        char quote = '\0';
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < css.Length) { sb.Append(css[++i]); continue; }
                if (c == quote) inString = false;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                inString = true;
                quote = c;
                sb.Append(c);
                continue;
            }
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < css.Length && !(css[i] == '*' && css[i + 1] == '/')) i++;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length == 0) continue;
                char prev = sb[^1];
                int j = i + 1;
                while (j < css.Length && char.IsWhiteSpace(css[j])) j++;
                if (j >= css.Length) break;
                char next = css[j];
                if (prev is '{' or '}' or ';' or ':' or ',' || next is '{' or '}' or ';' or ':' or ',')
                {
                    i = j - 1;
                    continue;
                }
                if (prev != ' ') sb.Append(' ');
                i = j - 1;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string MinifyJs(string js)
    {
        if (string.IsNullOrWhiteSpace(js)) return string.Empty;
        var sb = new System.Text.StringBuilder(js.Length);
        int startIdx = 0;
        if (js.StartsWith("const DATA = ", StringComparison.Ordinal))
        {
            int nl = js.IndexOf('\n');
            if (nl > 0)
            {
                sb.Append(js, 0, nl + 1);
                startIdx = nl + 1;
            }
        }

        bool inString = false;
        char quote = '\0';
        bool inRegex = false;
        bool inRegexCharClass = false;
        char lastSig = '\n';
        string lastWord = string.Empty;
        var wordBuf = new System.Text.StringBuilder();

        void FlushWord()
        {
            if (wordBuf.Length > 0)
            {
                lastWord = wordBuf.ToString();
                wordBuf.Clear();
            }
        }

        static bool CanPrecedeRegex(char sig, string word) =>
            sig is '(' or ',' or '=' or ':' or '[' or '!' or '&' or '|' or '?' or '{' or '}' or ';' or '~' or '^' or '+' or '-' or '*' or '%' or '<' or '>' or '\n' ||
            word is "return" or "typeof" or "void" or "delete" or "throw" or "in" or "of" or "case" or "else" or "yield" or "await";

        for (int i = startIdx; i < js.Length; i++)
        {
            char c = js[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < js.Length) { sb.Append(js[++i]); continue; }
                if (c == quote) { inString = false; lastSig = quote; lastWord = string.Empty; }
                continue;
            }
            if (inRegex)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < js.Length) { sb.Append(js[++i]); continue; }
                if (c == '[' && !inRegexCharClass) inRegexCharClass = true;
                else if (c == ']' && inRegexCharClass) inRegexCharClass = false;
                else if (c == '/' && !inRegexCharClass)
                {
                    inRegex = false;
                    lastSig = '/';
                    lastWord = string.Empty;
                }
                continue;
            }
            if (c is '"' or '\'' or '`')
            {
                FlushWord();
                inString = true;
                quote = c;
                sb.Append(c);
                continue;
            }
            if (c == '/' && i + 1 < js.Length && js[i + 1] == '/')
            {
                FlushWord();
                i += 2;
                while (i < js.Length && js[i] != '\n') i++;
                i--;
                continue;
            }
            if (c == '/' && i + 1 < js.Length && js[i + 1] == '*')
            {
                FlushWord();
                i += 2;
                while (i + 1 < js.Length && !(js[i] == '*' && js[i + 1] == '/')) i++;
                i++;
                if (sb.Length > 0 && sb[^1] is not (' ' or '\n')) sb.Append(' ');
                continue;
            }
            if (c == '/' && CanPrecedeRegex(lastSig, lastWord))
            {
                FlushWord();
                inRegex = true;
                inRegexCharClass = false;
                sb.Append(c);
                continue;
            }
            if (c == '\r') continue;
            if (c == '\n')
            {
                FlushWord();
                while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
                if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                lastSig = '\n';
                continue;
            }
            if (c is ' ' or '\t')
            {
                FlushWord();
                if (sb.Length > 0 && sb[^1] is not (' ' or '\n')) sb.Append(' ');
                continue;
            }

            if (char.IsLetterOrDigit(c) || c is '_' or '$')
            {
                wordBuf.Append(c);
            }
            else
            {
                FlushWord();
                lastWord = string.Empty;
            }
            lastSig = c;
            sb.Append(c);
        }
        return sb.ToString().Trim();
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
        Dictionary<string, SessionPreviewSidecarModel>? ExternalPreviews = null);
    private sealed record WebGeneratorInfoModel(string ToolName, string Executable, string Version, string Runtime, string GeneratedAtUtc, string AppName = "Meloberry", string RepositoryUrl = "https://github.com/doc-shashank/meloberry-cli/");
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
        CaseGroupRenderModel? CaseGroup = null);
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
        RevealBlockRenderModel? Reveal = null);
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
    internal sealed record McqRenderModel(string PromptHtml, bool IsMultiCorrect, List<McqOptionRenderModel> Options, string? ImagePath = null, string? ExplanationHtml = null);
    internal sealed record McqOptionRenderModel(int Index, string? TextHtml, string? ImagePath, bool IsCorrect);
    internal sealed record FlashcardRenderModel(FlashcardSideRenderModel Front, FlashcardSideRenderModel Back);
    internal sealed record FlashcardSideRenderModel(string? TextHtml, string? ImagePath, string Position);
    internal sealed record FillBlankSlotRenderModel(int Index, List<string> Answers, string? PrimaryAnswerHtml = null);
    internal sealed record FillBlankRenderModel(string PromptHtml, List<FillBlankSlotRenderModel> Blanks, bool Fuzzy, bool CaseSensitive, string? ExplanationHtml, string? Placeholder = null);
    internal sealed record AssertionReasonRenderModel(string AssertionHtml, string ReasonHtml, string Answer, string Scheme, string? ExplanationHtml);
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
        string? Placeholder = null);
    internal sealed record MechanismStepRenderModel(int StepId, int OrderGroup, string Html, bool IsDistractor);
    internal sealed record MechanismRenderModel(string? Title, string? TitleHtml, List<MechanismStepRenderModel> Steps, string? ExplanationHtml);
    internal sealed record RelabelBoxRenderModel(int Index, string Label, List<string> Aliases, double X, double Y, double W, double H);
    internal sealed record RelabelRenderModel(
        string ImagePath,
        string? PromptHtml,
        string Mode,
        string Style,
        bool Fuzzy,
        bool CaseSensitive,
        List<RelabelBoxRenderModel> Boxes,
        List<string> Distractors,
        string? ExplanationHtml);
    internal sealed record DiagramHotspotRenderModel(int Index, string Label, string NoteHtml, double X, double Y, double W, double H);
    internal sealed record DiagramExploreRenderModel(string ImagePath, string? Title, string? TitleHtml, string? CaptionHtml, string? Alt, List<DiagramHotspotRenderModel> Hotspots);
    internal sealed record RevealStepRenderModel(int Index, string HeadingHtml, string BodyHtml);
    internal sealed record RevealBlockRenderModel(string? Title, string? TitleHtml, bool ShowFirst, List<RevealStepRenderModel> Steps);
    internal sealed record ClassifyBucketRenderModel(int BucketId, string Name, string NameHtml);
    internal sealed record ClassifyItemRenderModel(int ItemId, int BucketId, string Html);
    internal sealed record ClassifyRenderModel(string? Title, string? TitleHtml, List<ClassifyBucketRenderModel> Buckets, List<ClassifyItemRenderModel> Items, string? ExplanationHtml);
    internal sealed record MatchPairRenderModel(int PairId, string LeftHtml, string RightHtml);
    internal sealed record MatchBankOptionRenderModel(int OptionId, string Html, int? CorrectPairId);
    internal sealed record MatchRenderModel(string? Title, string? TitleHtml, List<MatchPairRenderModel> Pairs, List<MatchBankOptionRenderModel> RightPool, string? ExplanationHtml);
    internal sealed record NumericRenderModel(string PromptHtml, double Answer, double Tolerance, string ToleranceMode, string? Unit, string? Placeholder, string? ImagePath, string? ExplanationHtml);
    internal sealed record CaseGroupRenderModel(string? Title, string? TitleHtml, string StemHtml, string? ImagePath, string? CaptionHtml, List<SlideRenderModel> Questions, string? ExplanationHtml);
}
