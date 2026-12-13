using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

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

    public static partial class PayloadRules
    {
        public const int MaxRevealSteps = 20;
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
            if (!PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var rev) || rev is null)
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
