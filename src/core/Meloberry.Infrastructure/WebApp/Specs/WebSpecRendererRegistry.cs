using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Infrastructure.WebApp.Specs;

internal sealed class WebSpecRendererRegistry
{
    public static WebSpecRendererRegistry Default { get; } = new(
    [
        TextWebSpecRenderer.Instance,
        ImageWebSpecRenderer.Instance,
        CalloutWebSpecRenderer.Instance,
        TableWebSpecRenderer.Instance,
        DiagramExploreWebSpecRenderer.Instance,
        RevealWebSpecRenderer.Instance,
        McqWebSpecRenderer.Instance,
        FlashcardWebSpecRenderer.Instance,
        FillBlankWebSpecRenderer.Instance,
        AssertionReasonWebSpecRenderer.Instance,
        SpotErrorWebSpecRenderer.Instance,
        DiffWebSpecRenderer.Instance,
        MechanismWebSpecRenderer.Instance,
        RelabelWebSpecRenderer.Instance,
        ClassifyWebSpecRenderer.Instance,
        MatchWebSpecRenderer.Instance,
        NumericWebSpecRenderer.Instance,
        CaseWebSpecRenderer.Instance
    ]);

    private readonly Dictionary<string, IWebSpecRenderer> _byKind;
    private readonly Dictionary<ArticleBlockKind, IWebSpecRenderer> _byBlockKind;
    private readonly Dictionary<QuestionType, IWebSpecRenderer> _byQuestionType;

    public WebSpecRendererRegistry(IEnumerable<IWebSpecRenderer> renderers)
    {
        var list = renderers.ToList();
        All = list;
        _byKind = list.ToDictionary(r => r.Kind, StringComparer.OrdinalIgnoreCase);
        _byBlockKind = list.Where(r => r.BlockKind.HasValue).ToDictionary(r => r.BlockKind!.Value);
        _byQuestionType = list.Where(r => r.QuestionType.HasValue).ToDictionary(r => r.QuestionType!.Value);
    }

    public IReadOnlyList<IWebSpecRenderer> All { get; }

    public bool TryGetByKind(string? kind, out IWebSpecRenderer renderer)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            renderer = null!;
            return false;
        }
        return _byKind.TryGetValue(kind.Trim(), out renderer!);
    }

    public bool TryGetByBlockKind(ArticleBlockKind kind, out IWebSpecRenderer renderer) =>
        _byBlockKind.TryGetValue(kind, out renderer!);

    public bool TryGetByQuestionType(QuestionType type, out IWebSpecRenderer renderer) =>
        _byQuestionType.TryGetValue(type, out renderer!);
}
