using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Infrastructure.WebApp.Specs.Blocks;
using Meloberry.Infrastructure.WebApp.Specs.Questions;

namespace Meloberry.Infrastructure.WebApp.Specs;

internal sealed class WebSpecPluginRegistry
{
    public static WebSpecPluginRegistry Default { get; } = new(
    [
        TextWebSpecPlugin.Instance,
        ImageWebSpecPlugin.Instance,
        CalloutWebSpecPlugin.Instance,
        TableWebSpecPlugin.Instance,
        DiagramExploreWebSpecPlugin.Instance,
        RevealWebSpecPlugin.Instance,
        McqWebSpecPlugin.Instance,
        FlashcardWebSpecPlugin.Instance,
        FillBlankWebSpecPlugin.Instance,
        AssertionReasonWebSpecPlugin.Instance,
        SpotErrorWebSpecPlugin.Instance,
        DiffWebSpecPlugin.Instance,
        MechanismWebSpecPlugin.Instance,
        RelabelWebSpecPlugin.Instance,
        ClassifyWebSpecPlugin.Instance,
        MatchWebSpecPlugin.Instance,
        NumericWebSpecPlugin.Instance,
        FreeRecallWebSpecPlugin.Instance
    ]);

    private readonly Dictionary<string, IWebSpecPlugin> _byKind;
    private readonly Dictionary<ArticleBlockKind, IWebSpecPlugin> _byBlockKind;
    private readonly Dictionary<QuestionType, IWebSpecPlugin> _byQuestionType;

    public WebSpecPluginRegistry(IEnumerable<IWebSpecPlugin> plugins)
    {
        var list = plugins.ToList();
        All = list;
        _byKind = list.ToDictionary(p => p.Kind, StringComparer.OrdinalIgnoreCase);
        _byBlockKind = list.Where(p => p.BlockKind.HasValue).ToDictionary(p => p.BlockKind!.Value);
        _byQuestionType = list.Where(p => p.QuestionType.HasValue).ToDictionary(p => p.QuestionType!.Value);
    }

    public IReadOnlyList<IWebSpecPlugin> All { get; }

    public bool TryGetByKind(string? kind, out IWebSpecPlugin plugin)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            plugin = null!;
            return false;
        }
        return _byKind.TryGetValue(kind.Trim(), out plugin!);
    }

    public bool TryGetByBlockKind(ArticleBlockKind kind, out IWebSpecPlugin plugin) =>
        _byBlockKind.TryGetValue(kind, out plugin!);

    public bool TryGetByQuestionType(QuestionType type, out IWebSpecPlugin plugin) =>
        _byQuestionType.TryGetValue(type, out plugin!);
}
