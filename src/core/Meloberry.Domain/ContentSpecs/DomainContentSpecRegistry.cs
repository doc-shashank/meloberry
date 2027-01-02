using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.AssertionReason;
using Meloberry.Domain.ContentSpecs.Specs.Callout;
using Meloberry.Domain.ContentSpecs.Specs.Classify;
using Meloberry.Domain.ContentSpecs.Specs.DiagramExplore;
using Meloberry.Domain.ContentSpecs.Specs.Diff;
using Meloberry.Domain.ContentSpecs.Specs.FillBlank;
using Meloberry.Domain.ContentSpecs.Specs.Flashcard;
using Meloberry.Domain.ContentSpecs.Specs.FreeRecall;
using Meloberry.Domain.ContentSpecs.Specs.Image;
using Meloberry.Domain.ContentSpecs.Specs.Link;
using Meloberry.Domain.ContentSpecs.Specs.Match;
using Meloberry.Domain.ContentSpecs.Specs.Mcq;
using Meloberry.Domain.ContentSpecs.Specs.Mechanism;
using Meloberry.Domain.ContentSpecs.Specs.Numeric;
using Meloberry.Domain.ContentSpecs.Specs.Relabel;
using Meloberry.Domain.ContentSpecs.Specs.Reveal;
using Meloberry.Domain.ContentSpecs.Specs.SpotError;
using Meloberry.Domain.ContentSpecs.Specs.Table;
using Meloberry.Domain.ContentSpecs.Specs.Text;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs;

/// <summary>
/// Canonical Domain registry of all 19 content spec descriptors.
/// </summary>
public static class DomainContentSpecRegistry
{
    public static IReadOnlyList<IContentSpecDescriptor> All { get; } =
    [
        TextSpecDescriptor.Instance,
        ImageSpecDescriptor.Instance,
        CalloutSpecDescriptor.Instance,
        TableSpecDescriptor.Instance,
        DiagramExploreSpecDescriptor.Instance,
        RevealSpecDescriptor.Instance,
        LinkSpecDescriptor.Instance,
        McqSpecDescriptor.Instance,
        FlashcardSpecDescriptor.Instance,
        FillBlankSpecDescriptor.Instance,
        AssertionReasonSpecDescriptor.Instance,
        SpotErrorSpecDescriptor.Instance,
        DiffSpecDescriptor.Instance,
        MechanismSpecDescriptor.Instance,
        RelabelSpecDescriptor.Instance,
        ClassifySpecDescriptor.Instance,
        MatchSpecDescriptor.Instance,
        NumericSpecDescriptor.Instance,
        FreeRecallSpecDescriptor.Instance
    ];

    private static readonly Dictionary<string, IContentSpecDescriptor> ByTopic =
        All.ToDictionary(d => d.Topic, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<ArticleBlockKind, IContentSpecDescriptor> ByBlockKind =
        All.Where(d => d.BlockKind.HasValue).ToDictionary(d => d.BlockKind!.Value);

    private static readonly Dictionary<QuestionType, IContentSpecDescriptor> ByQuestionType =
        All.Where(d => d.QuestionType.HasValue).ToDictionary(d => d.QuestionType!.Value);

    public static bool TryGetByTopic(string? topic, out IContentSpecDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            descriptor = null!;
            return false;
        }
        return ByTopic.TryGetValue(topic.Trim(), out descriptor!);
    }

    public static bool TryGetByBlockKind(ArticleBlockKind kind, out IContentSpecDescriptor descriptor) =>
        ByBlockKind.TryGetValue(kind, out descriptor!);

    public static bool TryGetByQuestionType(QuestionType type, out IContentSpecDescriptor descriptor) =>
        ByQuestionType.TryGetValue(type, out descriptor!);

    public static IQuestionKindCatalog QuestionKindCatalog { get; } = new ContentSpecQuestionKindCatalog(All);

    private sealed class ContentSpecQuestionKindCatalog : IQuestionKindCatalog
    {
        private readonly IReadOnlyList<QuestionKindDescriptor> _all;
        private readonly Dictionary<string, QuestionKindDescriptor> _byKind;

        public ContentSpecQuestionKindCatalog(IReadOnlyList<IContentSpecDescriptor> descriptors)
        {
            _all = descriptors
                .Where(d => d.QuestionType.HasValue)
                .Select(d => new QuestionKindDescriptor(
                    d.Topic.Trim().ToLowerInvariant(),
                    d.GradingKind,
                    d.IsCompositeQuestion,
                    d.EasyCeilingMs,
                    d.HardFloorMs))
                .ToList();
            _byKind = _all.ToDictionary(d => d.Kind, StringComparer.OrdinalIgnoreCase);
        }

        public bool TryGet(string? kind, out QuestionKindDescriptor descriptor)
        {
            if (string.IsNullOrWhiteSpace(kind))
            {
                descriptor = null!;
                return false;
            }

            return _byKind.TryGetValue(kind.Trim(), out descriptor!);
        }

        public bool IsQuestionKind(string? kind) => TryGet(kind, out var d) && d.GradingKind != QuestionGradingKind.NonQuestion;
        public bool IsGradedKind(string? kind) => TryGet(kind, out var d) && d.GradingKind == QuestionGradingKind.Graded;
        public bool IsFlashcardKind(string? kind) => TryGet(kind, out var d) && d.GradingKind == QuestionGradingKind.Flashcard;
        public bool IsFreeRecallKind(string? kind) => TryGet(kind, out var d) && d.GradingKind == QuestionGradingKind.FreeRecall;
        public bool IsSelfRatedKind(string? kind) => TryGet(kind, out var d) && d.GradingKind is QuestionGradingKind.Flashcard or QuestionGradingKind.FreeRecall;
        public IReadOnlyList<QuestionKindDescriptor> GetAll() => _all;
    }
}
