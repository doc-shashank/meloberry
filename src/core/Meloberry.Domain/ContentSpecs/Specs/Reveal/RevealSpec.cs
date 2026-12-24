using System.Text.Json;
using System.Text.Json.Nodes;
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

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
            SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "steps")
                ? (true, null)
                : (false, "Reveal spec requires at least one entry in 'steps'.");

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["title"] = "Step-by-Step Reveal",
                ["showFirst"] = SpecDescriptorHelpers.HasToken(subtypeTokens, "showFirst"),
                ["steps"] = new JsonArray(
                    new JsonObject { ["heading"] = "Step 1", ["body"] = "Initial mechanism." },
                    new JsonObject { ["heading"] = "Step 2", ["body"] = "Downstream effect." })
            };

        public JsonObject ProjectBlockToDataObject(ArticleBlock block)
        {
            var obj = new JsonObject();
            if (PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var rp) && rp is not null)
            {
                if (!string.IsNullOrWhiteSpace(rp.Title)) obj["title"] = rp.Title;
                if (rp.ShowFirst) obj["showFirst"] = true;
                var steps = new JsonArray();
                foreach (var st in rp.Steps ?? [])
                    steps.Add(new JsonObject { ["heading"] = st.Heading, ["body"] = st.Body });
                obj["steps"] = steps;
            }
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<RevealBlockPayload>(payloadJson, out var parsedRev) &&
            parsedRev is not null &&
            parsedRev.Steps is { Count: > 0 } &&
            parsedRev.Steps.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Heading) && !string.IsNullOrWhiteSpace(s.Body));
    }
}
