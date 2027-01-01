using Meloberry.Infrastructure.WebApp.Contracts;
using Meloberry.Infrastructure.WebApp.Specs;

namespace Meloberry.Infrastructure.WebApp.Capabilities;

internal sealed class WebAppFeatureSet
{
    private readonly IReadOnlySet<string> _specs;
    private readonly IReadOnlySet<string> _capabilities;
    private readonly bool _includeAll;

    private WebAppFeatureSet(
        IReadOnlySet<string> specs,
        IReadOnlySet<string> capabilities,
        bool includeAll = false)
    {
        _specs = specs;
        _capabilities = capabilities;
        _includeAll = includeAll;
    }

    public static WebAppFeatureSet All { get; } = new(
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        includeAll: true);

    public bool HasSpec(string kind) => _includeAll || _specs.Contains(kind);

    public bool HasCapability(string capability) => _includeAll || _capabilities.Contains(capability);

    public bool Has(string key) => _includeAll || _specs.Contains(key) || _capabilities.Contains(key);

    public bool HasAny(params ReadOnlySpan<string> keys)
    {
        if (_includeAll) return true;
        foreach (var key in keys)
        {
            if (_specs.Contains(key) || _capabilities.Contains(key))
                return true;
        }
        return false;
    }

    public bool HasMath => HasCapability(WebCapabilities.Math);
    public bool HasImages => HasCapability(WebCapabilities.Images);
    public bool HasNativeLinks => HasCapability(WebCapabilities.NativeLinks);

    public static WebAppFeatureSet Analyze(
        IReadOnlyList<SlideRenderModel> slides,
        IReadOnlyDictionary<string, LinkCardRenderModel>? linkCards,
        IReadOnlyDictionary<string, SessionPreviewSidecarModel>? externalPreviews,
        WebSpecPluginRegistry? specRegistry = null)
    {
        var registry = specRegistry ?? WebSpecPluginRegistry.Default;
        var specs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var capabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if ((linkCards is { Count: > 0 }) || (externalPreviews is { Count: > 0 }))
            capabilities.Add(WebCapabilities.NativeLinks);

        void InspectHtml(string? html)
        {
            if (string.IsNullOrEmpty(html)) return;
            if (!capabilities.Contains(WebCapabilities.NativeLinks) && html.Contains("mby-native-link", StringComparison.Ordinal))
                capabilities.Add(WebCapabilities.NativeLinks);
            if (!capabilities.Contains(WebCapabilities.Math) && html.Contains("class=\"math\"", StringComparison.Ordinal))
                capabilities.Add(WebCapabilities.Math);
        }

        WebAppFeatureAccumulator acc = null!;

        void VisitArticleBlocks(IReadOnlyList<ArticleBlockRenderModel>? blocks)
        {
            foreach (var b in blocks ?? [])
            {
                InspectHtml(b.TextHtml);
                InspectHtml(b.CaptionHtml);
                InspectHtml(b.TitleHtml);
                if (!string.IsNullOrWhiteSpace(b.ImagePath))
                    acc.AddCapability(WebCapabilities.Images);

                if (registry.TryGetByKind(b.Kind, out var blockPlugin))
                {
                    specs.Add(blockPlugin.Kind);
                    foreach (var cap in blockPlugin.RequiredCapabilities)
                        capabilities.Add(cap);
                    blockPlugin.ContributeBlockFeatures(b, acc);
                }
            }
        }

        void VisitSlide(SlideRenderModel s)
        {
            if (string.Equals(s.Kind, "article", StringComparison.OrdinalIgnoreCase))
            {
                capabilities.Add(WebCapabilities.Article);
                VisitArticleBlocks(s.ArticleBlocks);
                return;
            }

            if (string.Equals(s.Kind, "case-study", StringComparison.OrdinalIgnoreCase))
            {
                capabilities.Add(WebCapabilities.CaseStudy);
                capabilities.Add(WebCapabilities.Article);
                capabilities.Add(WebCapabilities.QuizBundle);
                capabilities.Add(WebCapabilities.GradedCore);
                VisitArticleBlocks(s.ArticleBlocks);
                foreach (var q in s.Questions ?? []) VisitSlide(q);
                return;
            }

            if (string.Equals(s.Kind, "quiz", StringComparison.OrdinalIgnoreCase))
            {
                capabilities.Add(WebCapabilities.QuizBundle);
                foreach (var q in s.Questions ?? []) VisitSlide(q);
                return;
            }

            if (registry.TryGetByKind(s.Kind, out var qPlugin))
            {
                specs.Add(qPlugin.Kind);
                foreach (var cap in qPlugin.RequiredCapabilities)
                    capabilities.Add(cap);
                qPlugin.ContributeQuestionFeatures(s, acc);
            }
        }

        acc = new WebAppFeatureAccumulator(specs, capabilities, InspectHtml, VisitSlide);

        if (linkCards is not null)
        {
            foreach (var lc in linkCards.Values)
            {
                if (!string.IsNullOrWhiteSpace(lc.ImagePath))
                    acc.AddCapability(WebCapabilities.Images);
                InspectHtml(lc.TextHtml);
            }
        }

        foreach (var slide in slides) VisitSlide(slide);

        return new WebAppFeatureSet(specs, capabilities);
    }
}
