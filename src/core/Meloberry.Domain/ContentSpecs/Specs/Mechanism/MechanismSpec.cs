using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record MechanismStep(
        int StepId,
        int OrderGroup,
        string Text,
        bool IsDistractor);

    public sealed record MechanismPayload(
        string? Title,
        IReadOnlyList<MechanismStep> Steps,
        string? Explanation);

    public static partial class Phase2PayloadRules
    {
        [GeneratedRegex(@"^(?<num>\d+)(?<subletter>[a-zA-Z])?\.\s*(?<text>.*)$", RegexOptions.Compiled)]
        private static partial Regex MechanismOrderedLineRegex();

        [GeneratedRegex(@"^!(?:\s+(?<text>.*))?$", RegexOptions.Compiled)]
        private static partial Regex MechanismDistractorLineRegex();

        public static Result<IReadOnlyList<MechanismStep>> ParseMechanismLines(string? rawBody)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
                return new Error("Mechanism.EmptySteps", "Mechanism directive body must contain ordered steps.", ErrorType.Validation);

            var builders = new List<(int OrderGroup, bool IsDistractor, StringBuilder Text)>();
            var bareNumbers = new HashSet<int>();
            var sublettersByNum = new Dictionary<int, HashSet<char>>();

            foreach (var rawLine in rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var trimmed = rawLine.Trim();
                if (string.IsNullOrEmpty(trimmed))
                    continue;

                bool indented = rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t');
                var ordMatch = !indented ? MechanismOrderedLineRegex().Match(trimmed) : System.Text.RegularExpressions.Match.Empty;
                if (ordMatch.Success)
                {
                    if (!int.TryParse(ordMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) || num < 1)
                        return new Error("Mechanism.InvalidStepNumber", $"Invalid step number '{ordMatch.Groups["num"].Value}'. Step numbers must be >= 1.", ErrorType.Validation);

                    if (ordMatch.Groups["subletter"].Success)
                    {
                        char sub = char.ToLowerInvariant(ordMatch.Groups["subletter"].Value[0]);
                        if (bareNumbers.Contains(num))
                            return new Error("Mechanism.DuplicateStepNumber", $"Step {num} mixes bare '{num}.' and parallel '{num}{sub}.' numbering.", ErrorType.Validation);
                        if (!sublettersByNum.TryGetValue(num, out var subs))
                        {
                            subs = [];
                            sublettersByNum[num] = subs;
                        }
                        if (!subs.Add(sub))
                            return new Error("Mechanism.DuplicateStepNumber", $"Duplicate parallel step label '{num}{sub}.' in mechanism.", ErrorType.Validation);
                    }
                    else
                    {
                        if (sublettersByNum.ContainsKey(num) || !bareNumbers.Add(num))
                            return new Error("Mechanism.DuplicateStepNumber", $"Duplicate step number '{num}.' in mechanism. Use '{num}a.', '{num}b.' for parallel steps.", ErrorType.Validation);
                    }

                    builders.Add((num, false, new StringBuilder(ordMatch.Groups["text"].Value.Trim())));
                    continue;
                }

                var distMatch = !indented ? MechanismDistractorLineRegex().Match(trimmed) : System.Text.RegularExpressions.Match.Empty;
                if (distMatch.Success)
                {
                    builders.Add((0, true, new StringBuilder(distMatch.Groups["text"].Value.Trim())));
                    continue;
                }

                if (indented && builders.Count > 0)
                {
                    var prev = builders[^1].Text;
                    if (prev.Length > 0) prev.Append('\n');
                    prev.Append(trimmed);
                    continue;
                }

                return new Error("Mechanism.InvalidSyntax", $"Unexpected line '{trimmed}' in mechanism body. Prefix ordered steps with '1.', '2a.' or distractors with '! '.", ErrorType.Validation);
            }

            var steps = new List<MechanismStep>(builders.Count);
            for (int i = 0; i < builders.Count; i++)
            {
                var text = builders[i].Text.ToString().Trim();
                if (string.IsNullOrEmpty(text))
                    return new Error("Mechanism.EmptyStep", $"Mechanism step #{i + 1} has empty text.", ErrorType.Validation);
                steps.Add(new MechanismStep(i + 1, builders[i].OrderGroup, text, builders[i].IsDistractor));
            }

            return steps;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Mechanism
{
    public sealed class MechanismSpecDescriptor : IContentSpecDescriptor
    {
        public static MechanismSpecDescriptor Instance { get; } = new();

        public string Topic => "mechanism";
        public string Category => "question";
        public string DisplayName => "Mechanism Sequence";
        public QuestionType? QuestionType => Ir.QuestionType.Mechanism;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            Phase1PayloadCodec.TryDeserialize<MechanismPayload>(payloadJson, out var mp) &&
            mp is not null &&
            mp.Steps is { Count: >= 2 } &&
            mp.Steps.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Text));
    }
}
