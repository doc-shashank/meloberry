using Meloberry.Infrastructure.WebApp.Capabilities;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class WebAppFeatureRegistry
{
    public static WebAppFeatureRegistry Default { get; } = new(
    [
        MediaZoomFeature.Instance,
        NativeLinksFeature.Instance,
        new CapabilityModuleFeature("quiz-bundle", 30, "auxiliary", f => f.HasCapability(WebCapabilities.QuizBundle), "quiz-bundle.css", "quiz-bundle.js"),
        GradedCoreFeature.Instance,
        new CapabilityModuleFeature("rating-row", 50, "auxiliary", f => f.HasCapability(WebCapabilities.RatingRow), "rating-row.css", null),
        new CapabilityModuleFeature("dnd-shuffle", 60, "auxiliary", f => f.HasCapability(WebCapabilities.DragAndDrop) || f.HasCapability(WebCapabilities.Shuffle), "dnd-shuffle.css", "dnd-shuffle.js"),
        new CapabilityModuleFeature("callout-badges", 70, "auxiliary", f => f.HasCapability(WebCapabilities.CalloutBadges), "callout-badges.css", "callout-badges.js"),
        SearchFeature.Instance,
        PrintSheetFeature.Instance,
        ReaderControlsFeature.Instance,
        ProgressPersistenceFeature.Instance,
        new CapabilityModuleFeature("article", 120, "blocks", f => f.HasCapability(WebCapabilities.Article), "article.css", null),
        new CapabilityModuleFeature("choice-grid", 130, "questions", f => f.HasCapability(WebCapabilities.ChoiceGrid), "choice-grid.css", null),
        new CapabilityModuleFeature("recall-utils", 140, "questions", f => f.HasCapability(WebCapabilities.RecallMatching), null, "recall-utils.js"),
        new CapabilityModuleFeature("blank-input", 150, "questions", f => f.HasCapability(WebCapabilities.BlankInput), "blank-input.css", null),
        new CapabilityModuleFeature("no-error", 160, "questions", f => f.HasCapability(WebCapabilities.NoErrorToggle), "no-error.css", null),
        new CapabilityModuleFeature("case", 170, "questions", f => f.HasCapability(WebCapabilities.CaseStudy), "case.css", "case.js")
    ]);

    private readonly Dictionary<string, IWebAppFeature> _byId;

    public WebAppFeatureRegistry(IEnumerable<IWebAppFeature> features)
    {
        var list = features.OrderBy(f => f.Order).ThenBy(f => f.Id, StringComparer.OrdinalIgnoreCase).ToList();
        All = list;
        _byId = list.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IWebAppFeature> All { get; }

    public bool TryGetById(string? id, out IWebAppFeature feature)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            feature = null!;
            return false;
        }
        return _byId.TryGetValue(id.Trim(), out feature!);
    }

    public IReadOnlyList<IWebAppFeature> ResolveEnabled(WebFeatureContext context) =>
        All.Where(f => f.IsEnabled(context)).ToList();
}
