using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record NumericPayload(
        string Prompt,
        double Answer,
        double Tolerance,
        string ToleranceMode,
        string? Unit,
        string? Placeholder,
        string? Explanation,
        string? ImagePath = null,
        IReadOnlyList<string>? UnitAliases = null,
        string ImagePosition = "above");

    public static partial class PayloadRules
    {
        public static bool IsValidToleranceMode(string? mode) =>
            string.IsNullOrWhiteSpace(mode)
            || mode.Trim().ToLowerInvariant() is "absolute" or "percent";

        public static string NormalizeToleranceMode(string? mode) =>
            string.Equals(mode?.Trim(), "percent", StringComparison.OrdinalIgnoreCase)
                ? "percent"
                : "absolute";

        public static string NormalizeNumericImagePosition(string? position) =>
            string.Equals(position?.Trim(), "below", StringComparison.OrdinalIgnoreCase)
                ? "below"
                : "above";
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Numeric
{
    public sealed class NumericSpecDescriptor : IContentSpecDescriptor
    {
        public static NumericSpecDescriptor Instance { get; } = new();

        public string Topic => "numeric";
        public string Category => "question";
        public string DisplayName => "Numeric Response";
        public QuestionType? QuestionType => Ir.QuestionType.Numeric;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<NumericPayload>(pq.PayloadJson, out var numP) &&
                !string.IsNullOrWhiteSpace(numP?.ImagePath))
            {
                assets.Add(numP.ImagePath);
            }
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<NumericPayload>(pq.PayloadJson, out var nm) && nm is not null
                ? (nm.Prompt, nm.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<NumericPayload>(pq.PayloadJson, out var nm) ||
                nm is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(nm.Prompt)) yield return nm.Prompt;
            if (!string.IsNullOrWhiteSpace(nm.Explanation)) yield return nm.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "prompt"))
                return (false, "Numeric spec requires a non-empty 'prompt'.");
            if (!SpecDescriptorHelpers.HasFiniteNumber(dataObject, "answer"))
                return (false, "Numeric spec requires a finite numeric 'answer'.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["prompt"] = "Calculate the expected value.",
                ["answer"] = 42,
                ["tolerance"] = 5,
                ["toleranceMode"] = "percent",
                ["unit"] = "units"
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<NumericPayload>(pq.PayloadJson, out var nm) ||
                nm is null)
                return null;

            var obj = new JsonObject
            {
                ["prompt"] = nm.Prompt,
                ["answer"] = nm.Answer,
                ["tolerance"] = nm.Tolerance,
                ["toleranceMode"] = PayloadRules.NormalizeToleranceMode(nm.ToleranceMode)
            };
            if (!string.IsNullOrWhiteSpace(nm.Unit)) obj["unit"] = nm.Unit;
            if (nm.UnitAliases is { Count: > 0 }) obj["unitAliases"] = new JsonArray(nm.UnitAliases.Select(u => (JsonNode)u).ToArray());
            if (!string.IsNullOrWhiteSpace(nm.Placeholder)) obj["placeholder"] = nm.Placeholder;
            if (!string.IsNullOrWhiteSpace(nm.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(nm.ImagePath);
            if (string.Equals(nm.ImagePosition, "below", StringComparison.OrdinalIgnoreCase)) obj["imagePosition"] = "below";
            if (!string.IsNullOrWhiteSpace(nm.Explanation)) obj["explanation"] = nm.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<NumericPayload>(payloadJson, out var nm) &&
            nm is not null &&
            !string.IsNullOrWhiteSpace(nm.Prompt) &&
            double.IsFinite(nm.Answer) &&
            double.IsFinite(nm.Tolerance) &&
            nm.Tolerance >= 0 &&
            PayloadRules.IsValidToleranceMode(nm.ToleranceMode) &&
            isSafeRelativeAssetPath(nm.ImagePath);
    }
}
