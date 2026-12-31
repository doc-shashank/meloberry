using Meloberry.Infrastructure.WebApp.Specs;

namespace Meloberry.Infrastructure.WebApp.Components;

internal static class WebAppFeatures
{
    public const string Math = "math";
    public const string Article = "article";
    public const string Callout = "callout";
    public const string Table = "table";
    public const string DiagramExplore = "diagram-explore";
    public const string Reveal = "reveal";
    public const string QuizBundle = "quiz-bundle";
    public const string Mcq = "mcq";
    public const string Flashcard = "flashcard";
    public const string FillBlank = "fill-blank";
    public const string AssertionReason = "assertion-reason";
    public const string SpotError = "spot-error";
    public const string Diff = "diff";
    public const string Mechanism = "mechanism";
    public const string Relabel = "relabel";
    public const string Classify = "classify";
    public const string Match = "match";
    public const string Numeric = "numeric";
    public const string Case = "case";
    public const string Images = "images";
    public const string NativeLinks = "native-links";
    public const string Shuffle = "shuffle";
}

internal sealed class WebAppFeatureSet
{
    private readonly IReadOnlySet<string> _features;
    private readonly bool _includeAll;

    private WebAppFeatureSet(IReadOnlySet<string> features, bool includeAll = false)
    {
        _features = features;
        _includeAll = includeAll;
    }

    public static WebAppFeatureSet All { get; } = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), includeAll: true);

    public bool Has(string feature) => _includeAll || _features.Contains(feature);

    public bool HasAny(params ReadOnlySpan<string> features)
    {
        if (_includeAll) return true;
        foreach (var feature in features)
        {
            if (_features.Contains(feature))
                return true;
        }
        return false;
    }

    public bool HasMath => Has(WebAppFeatures.Math);
    public bool HasImages => Has(WebAppFeatures.Images);
    public bool HasNativeLinks => Has(WebAppFeatures.NativeLinks);

    public bool HasAnyGradedQuestion => HasAny(
        WebAppFeatures.Mcq,
        WebAppFeatures.FillBlank,
        WebAppFeatures.AssertionReason,
        WebAppFeatures.SpotError,
        WebAppFeatures.Diff,
        WebAppFeatures.Mechanism,
        WebAppFeatures.Relabel,
        WebAppFeatures.Classify,
        WebAppFeatures.Match,
        WebAppFeatures.Numeric,
        WebAppFeatures.Case);

    public bool HasChoiceGrid => HasAny(WebAppFeatures.Mcq, WebAppFeatures.AssertionReason);
    public bool HasRatingRow => HasAny(WebAppFeatures.Flashcard, WebAppFeatures.Relabel);
    public bool HasRecallMatching => HasAny(WebAppFeatures.FillBlank, WebAppFeatures.SpotError, WebAppFeatures.Diff, WebAppFeatures.Relabel);
    public bool HasBlankInput => HasAny(WebAppFeatures.FillBlank, WebAppFeatures.Diff, WebAppFeatures.Relabel);
    public bool HasNoErrorToggle => HasAny(WebAppFeatures.SpotError, WebAppFeatures.Diff);
    public bool HasDragAndDrop => HasAny(WebAppFeatures.Diff, WebAppFeatures.Mechanism, WebAppFeatures.Relabel, WebAppFeatures.Classify, WebAppFeatures.Match);
    public bool HasShuffle => HasDragAndDrop || Has(WebAppFeatures.Shuffle);

    public static WebAppFeatureSet Analyze(
        IReadOnlyList<SlidingWebAppGenerator.SlideRenderModel> slides,
        IReadOnlyDictionary<string, SlidingWebAppGenerator.LinkCardRenderModel>? linkCards,
        IReadOnlyDictionary<string, SlidingWebAppGenerator.SessionPreviewSidecarModel>? externalPreviews)
    {
        var features = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if ((linkCards is { Count: > 0 }) || (externalPreviews is { Count: > 0 }))
            features.Add(WebAppFeatures.NativeLinks);

        void InspectHtml(string? html)
        {
            if (string.IsNullOrEmpty(html)) return;
            if (!features.Contains(WebAppFeatures.NativeLinks) && html.Contains("mby-native-link", StringComparison.Ordinal))
                features.Add(WebAppFeatures.NativeLinks);
            if (!features.Contains(WebAppFeatures.Math) && html.Contains("class=\"math\"", StringComparison.Ordinal))
                features.Add(WebAppFeatures.Math);
        }

        WebAppFeatureAccumulator acc = null!;

        void VisitSlide(SlidingWebAppGenerator.SlideRenderModel s)
        {
            if (string.Equals(s.Kind, "article", StringComparison.OrdinalIgnoreCase))
            {
                features.Add(WebAppFeatures.Article);
                foreach (var b in s.ArticleBlocks ?? [])
                {
                    InspectHtml(b.TextHtml);
                    InspectHtml(b.CaptionHtml);
                    InspectHtml(b.TitleHtml);
                    if (!string.IsNullOrWhiteSpace(b.ImagePath))
                        acc.Add(WebAppFeatures.Images);

                    if (WebSpecRendererRegistry.Default.TryGetByKind(b.Kind, out var blockRenderer))
                        blockRenderer.ContributeBlockFeatures(b, acc);
                }
                return;
            }

            if (string.Equals(s.Kind, "case-study", StringComparison.OrdinalIgnoreCase))
            {
                features.Add(WebAppFeatures.Case);
                features.Add(WebAppFeatures.Article);
                foreach (var b in s.ArticleBlocks ?? [])
                {
                    InspectHtml(b.TextHtml);
                    InspectHtml(b.CaptionHtml);
                    InspectHtml(b.TitleHtml);
                    if (!string.IsNullOrWhiteSpace(b.ImagePath))
                        acc.Add(WebAppFeatures.Images);

                    if (WebSpecRendererRegistry.Default.TryGetByKind(b.Kind, out var blockRenderer))
                        blockRenderer.ContributeBlockFeatures(b, acc);
                }
                foreach (var q in s.Questions ?? []) VisitSlide(q);
                return;
            }

            if (string.Equals(s.Kind, "quiz", StringComparison.OrdinalIgnoreCase))
            {
                features.Add(WebAppFeatures.QuizBundle);
                foreach (var q in s.Questions ?? []) VisitSlide(q);
                return;
            }

            if (WebSpecRendererRegistry.Default.TryGetByKind(s.Kind, out var qRenderer))
                qRenderer.ContributeQuestionFeatures(s, acc);
        }

        acc = new WebAppFeatureAccumulator(features, InspectHtml, VisitSlide);

        if (linkCards is not null)
        {
            foreach (var lc in linkCards.Values)
            {
                if (!string.IsNullOrWhiteSpace(lc.ImagePath))
                    acc.Add(WebAppFeatures.Images);
                InspectHtml(lc.TextHtml);
            }
        }

        foreach (var slide in slides) VisitSlide(slide);

        return new WebAppFeatureSet(features);
    }
}
