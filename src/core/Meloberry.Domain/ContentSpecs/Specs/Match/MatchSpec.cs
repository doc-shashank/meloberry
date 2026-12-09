using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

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

    public static partial class Phase3PayloadRules
    {
        public const int MaxMatchPairs = 12;
        public const int MaxMatchDistractors = 6;

        [GeneratedRegex(@"^\s*!(?:\s+(.*)|\s*)$")]
        private static partial Regex DistractorLineRegex();

        public static Result<MatchPayload> ParseMatchLines(string? rawBody, string? title = null, string? explanation = null)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
                return new Error("Match.EmptyBody", ":::match requires 'Left :: Right' pair lines.", ErrorType.Validation);

            var lines = rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var pairs = new List<MatchPair>();
            var distractors = new List<string>();

            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;

                var distractorMatch = DistractorLineRegex().Match(trimmed);
                if (distractorMatch.Success)
                {
                    var decoy = distractorMatch.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(decoy))
                        return new Error("Match.EmptyDistractor", "Distractor line '!' cannot be empty in :::match.", ErrorType.Validation);
                    distractors.Add(decoy);
                    continue;
                }

                var contentLine = trimmed;
                var bulletMatch = BulletLineRegex().Match(rawLine);
                if (bulletMatch.Success)
                    contentLine = bulletMatch.Groups[1].Value.Trim();

                int sepIdx = FindDoubleColonSeparator(contentLine);
                if (sepIdx <= 0)
                    return new Error("Match.InvalidLine", $"Line '{trimmed}' must contain 'Left :: Right' or start with '! Distractor'.", ErrorType.Validation);

                var left = contentLine[..sepIdx].Trim();
                var right = contentLine[(sepIdx + 2)..].Trim();
                if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
                    return new Error("Match.EmptySide", $"Both Left and Right sides of '{trimmed}' must be non-empty.", ErrorType.Validation);

                pairs.Add(new MatchPair(pairs.Count, left, right));
            }

            if (pairs.Count == 0)
                return new Error("Match.EmptyPairs", ":::match must contain at least one 'Left :: Right' pair.", ErrorType.Validation);

            return new MatchPayload(
                string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
                pairs,
                distractors,
                string.IsNullOrWhiteSpace(explanation) ? null : explanation.Trim());
        }

        private static int FindDoubleColonSeparator(string text)
        {
            int i = 0;
            while (i + 1 < text.Length)
            {
                if (Phase1PayloadRules.TrySkipInlineCodeSpan(text, i, out int nextCode))
                {
                    i = nextCode;
                    continue;
                }
                if (Phase1PayloadRules.TrySkipMathSpan(text, i, out int nextMath))
                {
                    i = nextMath;
                    continue;
                }
                if (text[i] == ':' && text[i + 1] == ':')
                    return i;
                i++;
            }
            return -1;
        }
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
            Phase1PayloadCodec.TryDeserialize<MatchPayload>(payloadJson, out var mt) &&
            mt is not null &&
            mt.Pairs is { Count: >= 2 } &&
            mt.Pairs.All(p => p is not null && !string.IsNullOrWhiteSpace(p.Left) && !string.IsNullOrWhiteSpace(p.Right)) &&
            (mt.Distractors is null || mt.Distractors.All(d => !string.IsNullOrWhiteSpace(d)));
    }
}
