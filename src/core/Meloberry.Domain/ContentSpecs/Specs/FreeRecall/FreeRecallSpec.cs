using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record FreeRecallPayload(
        string Prompt,
        string ModelAnswer,
        IReadOnlyList<string>? KeyPoints = null,
        string? Placeholder = null,
        string? Explanation = null,
        string? ImagePath = null,
        string ImagePosition = "above");

    public static partial class PayloadRules
    {
        public static string NormalizeFreeRecallImagePosition(string? position) =>
            string.Equals(position?.Trim(), "below", StringComparison.OrdinalIgnoreCase)
                ? "below"
                : "above";
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.FreeRecall
{
    public sealed class FreeRecallSpecDescriptor : IContentSpecDescriptor
    {
        public static FreeRecallSpecDescriptor Instance { get; } = new();

        public string Topic => "free-recall";
        public string Category => "question";
        public string DisplayName => "Free Recall";
        public QuestionType? QuestionType => Ir.QuestionType.FreeRecall;
        public QuestionGradingKind GradingKind => QuestionGradingKind.FreeRecall;
        public long EasyCeilingMs => 30_000;
        public long HardFloorMs => 180_000;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<FreeRecallPayload>(pq.PayloadJson, out var fr) &&
                !string.IsNullOrWhiteSpace(fr?.ImagePath))
            {
                assets.Add(fr.ImagePath);
            }
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<FreeRecallPayload>(pq.PayloadJson, out var fr) && fr is not null
                ? (fr.Prompt, !string.IsNullOrWhiteSpace(fr.Explanation) ? fr.Explanation : fr.ModelAnswer)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<FreeRecallPayload>(pq.PayloadJson, out var fr) ||
                fr is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(fr.Prompt)) yield return fr.Prompt;
            if (!string.IsNullOrWhiteSpace(fr.ModelAnswer)) yield return fr.ModelAnswer;
            if (fr.KeyPoints is { Count: > 0 })
            {
                foreach (var kp in fr.KeyPoints)
                {
                    if (!string.IsNullOrWhiteSpace(kp)) yield return kp;
                }
            }
            if (!string.IsNullOrWhiteSpace(fr.Explanation)) yield return fr.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "prompt"))
                return (false, "Free Recall spec requires a non-empty 'prompt'.");
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "modelAnswer"))
                return (false, "Free Recall spec requires a non-empty 'modelAnswer'.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["prompt"] = "Explain the core mechanism in your own words.\n\n(a) State the primary trigger.\n(b) Describe the downstream effect.",
                ["modelAnswer"] = "(a) Primary trigger...\n\n(b) Downstream effect...",
                ["keyPoints"] = new JsonArray("Identifies the primary trigger", "Explains the downstream effect")
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<FreeRecallPayload>(pq.PayloadJson, out var fr) ||
                fr is null)
                return null;

            var obj = new JsonObject
            {
                ["prompt"] = fr.Prompt,
                ["modelAnswer"] = fr.ModelAnswer
            };
            if (fr.KeyPoints is { Count: > 0 })
                obj["keyPoints"] = new JsonArray(fr.KeyPoints.Select(k => (JsonNode)k).ToArray());
            if (!string.IsNullOrWhiteSpace(fr.Placeholder)) obj["placeholder"] = fr.Placeholder;
            if (!string.IsNullOrWhiteSpace(fr.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(fr.ImagePath);
            if (string.Equals(fr.ImagePosition, "below", StringComparison.OrdinalIgnoreCase)) obj["imagePosition"] = "below";
            if (!string.IsNullOrWhiteSpace(fr.Explanation)) obj["explanation"] = fr.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<FreeRecallPayload>(payloadJson, out var fr) &&
            fr is not null &&
            !string.IsNullOrWhiteSpace(fr.Prompt) &&
            !string.IsNullOrWhiteSpace(fr.ModelAnswer) &&
            isSafeRelativeAssetPath(fr.ImagePath);
    }
}
