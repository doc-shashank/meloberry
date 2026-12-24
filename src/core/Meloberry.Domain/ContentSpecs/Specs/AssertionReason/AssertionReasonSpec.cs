using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record AssertionReasonPayload(
        string Assertion,
        string Reason,
        string Answer,
        string Scheme,
        string? Explanation);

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

        public string? InferQuestionSubtype(Question question) =>
            PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) &&
            !string.IsNullOrWhiteSpace(ar?.Scheme)
                ? ar.Scheme
                : null;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<AssertionReasonPayload>(payloadJson, out var ar) &&
            ar is not null &&
            ar.Assertion is not null &&
            ar.Reason is not null &&
            ar.Answer is not null &&
            ar.Scheme is not null;
    }
}
