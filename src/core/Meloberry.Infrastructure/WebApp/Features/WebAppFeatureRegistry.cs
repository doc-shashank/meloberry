namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed class WebAppFeatureRegistry
{
    public static WebAppFeatureRegistry Default { get; } = new(
    [
        MediaZoomFeature.Instance,
        NativeLinksFeature.Instance,
        QuizBundleFeature.Instance,
        GradedCoreFeature.Instance,
        RatingRowFeature.Instance,
        DndShuffleFeature.Instance,
        CalloutBadgesFeature.Instance,
        SearchFeature.Instance,
        PrintSheetFeature.Instance,
        ReaderControlsFeature.Instance,
        ProgressPersistenceFeature.Instance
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
