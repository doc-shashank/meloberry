using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record AssertionReasonCustomOption(
        string Code,
        string Label);

    public sealed record AssertionReasonPayload(
        string Assertion,
        string Reason,
        string Answer,
        string Scheme,
        string? Explanation,
        string? ImagePath = null,
        IReadOnlyList<AssertionReasonCustomOption>? CustomOptions = null);

    public static partial class PayloadRules
    {
        public static readonly IReadOnlyList<string> AssertionReasonAnswers =
            ["both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"];

        public static readonly IReadOnlyList<string> AssertionReasonSchemes =
            ["4opt", "5opt"];

        public static bool IsValidAssertionReasonAnswer(string? answer) =>
            !string.IsNullOrWhiteSpace(answer) &&
            AssertionReasonAnswers.Contains(answer.Trim(), StringComparer.OrdinalIgnoreCase);

        public static bool IsValidAssertionReasonScheme(string? scheme) =>
            !string.IsNullOrWhiteSpace(scheme) &&
            AssertionReasonSchemes.Contains(scheme.Trim(), StringComparer.OrdinalIgnoreCase);

        public static string NormalizeAssertionReasonAnswer(string? answer) =>
            string.IsNullOrWhiteSpace(answer) ? string.Empty : answer.Trim().ToLowerInvariant();

        public static string ResolveAssertionReasonScheme(string? rawScheme, string? answer)
        {
            if (!string.IsNullOrWhiteSpace(rawScheme))
                return rawScheme.Trim().ToLowerInvariant();
            return string.Equals(answer?.Trim(), "both-false", StringComparison.OrdinalIgnoreCase)
                ? "5opt"
                : "4opt";
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.AssertionReason
{
    public sealed class AssertionReasonSpecDescriptor : IContentSpecDescriptor
    {
        public static AssertionReasonSpecDescriptor Instance { get; } = new();

        public string Topic => "assertion-reason";
        public string Category => "question";
        public string DisplayName => "Assertion-Reason";
        public QuestionType? QuestionType => Ir.QuestionType.AssertionReason;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<AssertionReasonPayload>(pq.PayloadJson, out var ar) &&
                !string.IsNullOrWhiteSpace(ar?.ImagePath))
            {
                assets.Add(ar.ImagePath);
            }
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<AssertionReasonPayload>(pq.PayloadJson, out var ar) && ar is not null
                ? ($"Assertion: {ar.Assertion} | Reason: {ar.Reason}", ar.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<AssertionReasonPayload>(pq.PayloadJson, out var ar) ||
                ar is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(ar.Assertion)) yield return ar.Assertion;
            if (!string.IsNullOrWhiteSpace(ar.Reason)) yield return ar.Reason;
            if (ar.CustomOptions is not null)
                foreach (var opt in ar.CustomOptions)
                    if (!string.IsNullOrWhiteSpace(opt?.Label)) yield return opt.Label;
            if (!string.IsNullOrWhiteSpace(ar.Explanation)) yield return ar.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "assertion"))
                return (false, "Assertion-Reason spec requires a non-empty 'assertion'.");
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "reason"))
                return (false, "Assertion-Reason spec requires a non-empty 'reason'.");
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "answer"))
                return (false, "Assertion-Reason spec requires a non-empty 'answer'.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
        {
            bool bothFalse = SpecDescriptorHelpers.HasToken(subtypeTokens, "both-false");
            var scheme = bothFalse || SpecDescriptorHelpers.HasToken(subtypeTokens, "5opt") ? "5opt" : "4opt";
            return new JsonObject
            {
                ["assertion"] = "Placeholder assertion statement.",
                ["reason"] = "Placeholder reason statement.",
                ["answer"] = bothFalse ? "both-false" : "both-explain",
                ["scheme"] = scheme
            };
        }

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<AssertionReasonPayload>(pq.PayloadJson, out var ar) ||
                ar is null)
                return null;

            var obj = new JsonObject
            {
                ["assertion"] = ar.Assertion,
                ["reason"] = ar.Reason,
                ["answer"] = ar.Answer,
                ["scheme"] = ar.Scheme
            };
            if (!string.IsNullOrWhiteSpace(ar.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(ar.ImagePath);
            if (ar.CustomOptions is { Count: > 0 })
            {
                var customArr = new JsonArray();
                foreach (var opt in ar.CustomOptions)
                    customArr.Add(new JsonObject { ["code"] = opt.Code, ["label"] = opt.Label });
                obj["customOptions"] = customArr;
            }
            if (!string.IsNullOrWhiteSpace(ar.Explanation)) obj["explanation"] = ar.Explanation;
            return obj;
        }

        public string? InferQuestionSubtype(Question question) =>
            PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) &&
            !string.IsNullOrWhiteSpace(ar?.Scheme)
                ? ar.Scheme
                : null;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<AssertionReasonPayload>(payloadJson, out var ar) &&
            ar is not null &&
            ar.Assertion is not null &&
            ar.Reason is not null &&
            ar.Answer is not null &&
            ar.Scheme is not null &&
            isSafeRelativeAssetPath(ar.ImagePath) &&
            (ar.CustomOptions is null || (ar.CustomOptions.Count >= 2 && ar.CustomOptions.Count <= 6 && ar.CustomOptions.All(o => o is not null && !string.IsNullOrWhiteSpace(o.Code) && !string.IsNullOrWhiteSpace(o.Label))));
    }
}
