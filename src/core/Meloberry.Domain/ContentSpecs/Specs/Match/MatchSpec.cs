using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record MatchPair(
        int PairId,
        string Left,
        string Right);

    public sealed record MatchPayload(
        string? Title,
        IReadOnlyList<MatchPair> Pairs,
        IReadOnlyList<string> Distractors,
        string? Explanation);

    public static partial class PayloadRules
    {
        public const int MaxMatchPairs = 12;
        public const int MaxMatchDistractors = 6;
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Match
{
    public sealed class MatchSpecDescriptor : IContentSpecDescriptor
    {
        public static MatchSpecDescriptor Instance { get; } = new();

        public string Topic => "match";
        public string Category => "question";
        public string DisplayName => "Matching";
        public QuestionType? QuestionType => Ir.QuestionType.Match;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<MatchPayload>(payloadJson, out var mt) &&
            mt is not null &&
            mt.Pairs is { Count: >= 2 } &&
            mt.Pairs.All(p => p is not null && !string.IsNullOrWhiteSpace(p.Left) && !string.IsNullOrWhiteSpace(p.Right)) &&
            (mt.Distractors is null || mt.Distractors.All(d => !string.IsNullOrWhiteSpace(d)));
    }
}
