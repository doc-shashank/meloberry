using System.Text.Json;
using System.Text.Json.Nodes;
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
        public bool IsCompositeQuestion => true;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MatchPayload>(pq.PayloadJson, out var mt) ||
                mt is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(mt.Title)) yield return mt.Title;
            if (mt.Pairs is not null)
                foreach (var p in mt.Pairs)
                {
                    if (!string.IsNullOrWhiteSpace(p.Left)) yield return p.Left;
                    if (!string.IsNullOrWhiteSpace(p.Right)) yield return p.Right;
                }
            if (mt.Distractors is not null)
                foreach (var d in mt.Distractors)
                    if (!string.IsNullOrWhiteSpace(d)) yield return d;
            if (!string.IsNullOrWhiteSpace(mt.Explanation)) yield return mt.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
            SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "pairs")
                ? (true, null)
                : (false, "Match spec requires a non-empty 'pairs' array.");

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["title"] = "Match Pairs",
                ["pairs"] = new JsonArray(
                    new JsonObject { ["left"] = "Term A", ["right"] = "Definition A" },
                    new JsonObject { ["left"] = "Term B", ["right"] = "Definition B" })
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MatchPayload>(pq.PayloadJson, out var mt) ||
                mt is null)
                return null;

            var obj = new JsonObject();
            if (!string.IsNullOrWhiteSpace(mt.Title)) obj["title"] = mt.Title;
            var pairs = new JsonArray();
            foreach (var p in mt.Pairs ?? [])
                pairs.Add(new JsonObject { ["left"] = p.Left, ["right"] = p.Right });
            obj["pairs"] = pairs;
            if (mt.Distractors is { Count: > 0 })
                obj["distractors"] = new JsonArray(mt.Distractors.Select(d => (JsonNode)d).ToArray());
            if (!string.IsNullOrWhiteSpace(mt.Explanation)) obj["explanation"] = mt.Explanation;
            return obj;
        }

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
