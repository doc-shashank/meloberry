using Meloberry.Application.ContentSpecs.Specs.AssertionReason;
using Meloberry.Application.ContentSpecs.Specs.Callout;
using Meloberry.Application.ContentSpecs.Specs.Classify;
using Meloberry.Application.ContentSpecs.Specs.DiagramExplore;
using Meloberry.Application.ContentSpecs.Specs.Diff;
using Meloberry.Application.ContentSpecs.Specs.FillBlank;
using Meloberry.Application.ContentSpecs.Specs.Flashcard;
using Meloberry.Application.ContentSpecs.Specs.FreeRecall;
using Meloberry.Application.ContentSpecs.Specs.Image;
using Meloberry.Application.ContentSpecs.Specs.Link;
using Meloberry.Application.ContentSpecs.Specs.Match;
using Meloberry.Application.ContentSpecs.Specs.Mcq;
using Meloberry.Application.ContentSpecs.Specs.Mechanism;
using Meloberry.Application.ContentSpecs.Specs.Numeric;
using Meloberry.Application.ContentSpecs.Specs.Relabel;
using Meloberry.Application.ContentSpecs.Specs.Reveal;
using Meloberry.Application.ContentSpecs.Specs.SpotError;
using Meloberry.Application.ContentSpecs.Specs.Table;
using Meloberry.Application.ContentSpecs.Specs.Text;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.ContentSpecs;

public sealed class ContentSpecRegistry : IContentSpecRegistry
{
    public static ContentSpecRegistry Default { get; } = new(
    [
        TextSpecModule.Instance,
        ImageSpecModule.Instance,
        CalloutSpecModule.Instance,
        TableSpecModule.Instance,
        DiagramExploreSpecModule.Instance,
        RevealSpecModule.Instance,
        LinkSpecModule.Instance,
        McqSpecModule.Instance,
        FlashcardSpecModule.Instance,
        FillBlankSpecModule.Instance,
        AssertionReasonSpecModule.Instance,
        SpotErrorSpecModule.Instance,
        DiffSpecModule.Instance,
        MechanismSpecModule.Instance,
        RelabelSpecModule.Instance,
        ClassifySpecModule.Instance,
        MatchSpecModule.Instance,
        NumericSpecModule.Instance,
        FreeRecallSpecModule.Instance
    ]);

    private readonly Dictionary<string, IContentSpecModule> _byTopic;
    private readonly Dictionary<ArticleBlockKind, IContentSpecModule> _byBlockKind;
    private readonly Dictionary<QuestionType, IContentSpecModule> _byQuestionType;

    public ContentSpecRegistry(IEnumerable<IContentSpecModule> modules)
    {
        var list = modules.ToList();
        All = list;
        _byTopic = list.ToDictionary(m => m.Topic, StringComparer.OrdinalIgnoreCase);
        _byBlockKind = list.Where(m => m.BlockKind.HasValue).ToDictionary(m => m.BlockKind!.Value);
        _byQuestionType = list.Where(m => m.QuestionType.HasValue).ToDictionary(m => m.QuestionType!.Value);
    }

    public IReadOnlyList<IContentSpecModule> All { get; }

    public bool TryGetByTopic(string? topic, out IContentSpecModule module)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            module = null!;
            return false;
        }
        return _byTopic.TryGetValue(topic.Trim(), out module!);
    }

    public bool TryGetByBlockKind(ArticleBlockKind kind, out IContentSpecModule module) =>
        _byBlockKind.TryGetValue(kind, out module!);

    public bool TryGetByQuestionType(QuestionType type, out IContentSpecModule module) =>
        _byQuestionType.TryGetValue(type, out module!);
}
