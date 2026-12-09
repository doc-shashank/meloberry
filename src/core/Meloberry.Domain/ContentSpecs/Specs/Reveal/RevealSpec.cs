using System.Text;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record RevealStep(
        int Index,
        string Heading,
        string Body);

    public sealed record RevealBlockPayload(
        string? Title,
        bool ShowFirst,
        IReadOnlyList<RevealStep> Steps);

    public static partial class Phase3PayloadRules
    {
        public const int MaxRevealSteps = 20;

        public static Result<IReadOnlyList<RevealStep>> ParseRevealSteps(string? rawBody)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
                return new Error("Reveal.EmptySteps", ":::reveal block must contain at least one '> Step Heading' card.", ErrorType.Validation);

            var lines = rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var steps = new List<RevealStep>();
            string? curHeading = null;
            var curBody = new StringBuilder();
            string? activeFence = null;

            void FlushStep()
            {
                if (curHeading is null) return;
                steps.Add(new RevealStep(steps.Count, curHeading.Trim(), curBody.ToString().Trim()));
                curHeading = null;
                curBody.Clear();
            }

            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (MarkdownFenceHelper.TryUpdateFenceState(trimmed, ref activeFence))
                {
                    if (curHeading is null)
                        return new Error("Reveal.MissingHeading", "Text or code fences inside :::reveal must appear under a '> Step Heading' line.", ErrorType.Validation);
                    if (curBody.Length > 0) curBody.Append('\n');
                    curBody.Append(rawLine.TrimEnd());
                    continue;
                }

                if (activeFence is null && rawLine.TrimStart().StartsWith('>'))
                {
                    FlushStep();
                    var heading = rawLine.TrimStart()[1..].Trim();
                    if (string.IsNullOrWhiteSpace(heading))
                        return new Error("Reveal.EmptyHeading", "Each '> Step Heading' in :::reveal must have a non-empty heading.", ErrorType.Validation);
                    curHeading = heading;
                    continue;
                }

                if (curHeading is null)
                {
                    if (string.IsNullOrWhiteSpace(rawLine)) continue;
                    return new Error("Reveal.MissingHeading", $"Line '{trimmed}' appears before any '> Step Heading' in :::reveal.", ErrorType.Validation);
                }

                if (curBody.Length > 0) curBody.Append('\n');
                curBody.Append(rawLine.TrimEnd());
            }

            FlushStep();
            if (steps.Count == 0)
                return new Error("Reveal.EmptySteps", ":::reveal block must contain at least one '> Step Heading' card.", ErrorType.Validation);

            foreach (var step in steps)
            {
                if (string.IsNullOrWhiteSpace(step.Body))
                    return new Error("Reveal.EmptyStepBody", $"Step '{step.Heading}' inside :::reveal must have non-empty body content.", ErrorType.Validation);
            }

            return steps;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Reveal
{
    public sealed class RevealSpecDescriptor : IContentSpecDescriptor
    {
        public static RevealSpecDescriptor Instance { get; } = new();

        public string Topic => "reveal";
        public string Category => "block";
        public string DisplayName => "Step-by-Step Reveal";
        public ArticleBlockKind? BlockKind => ArticleBlockKind.Reveal;

        public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
        {
            if (!Phase1PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var rev) || rev is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(rev.Title)) yield return rev.Title;
            if (rev.Steps is not null)
                foreach (var step in rev.Steps)
                {
                    if (!string.IsNullOrWhiteSpace(step.Heading)) yield return step.Heading;
                    if (!string.IsNullOrWhiteSpace(step.Body)) yield return step.Body;
                }
        }
    }
}
