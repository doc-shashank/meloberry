using System.Globalization;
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
        string? ImagePath = null);

    public static partial class Phase3PayloadRules
    {
        public static bool TryParseToleranceSpec(string? rawTolerance, string? explicitMode, out double value, out string mode)
        {
            mode = NormalizeToleranceMode(explicitMode);
            if (string.IsNullOrWhiteSpace(rawTolerance))
            {
                value = 0;
                return explicitMode is null || IsValidToleranceMode(explicitMode);
            }

            var trimmed = rawTolerance.Trim();
            if (trimmed.EndsWith('%'))
            {
                mode = "percent";
                trimmed = trimmed[..^1].Trim();
            }
            else if (explicitMode is not null && !IsValidToleranceMode(explicitMode))
            {
                value = 0;
                return false;
            }

            if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return false;

            return double.IsFinite(value) && value >= 0;
        }

        public static bool IsValidToleranceMode(string? mode) =>
            string.IsNullOrWhiteSpace(mode)
            || mode.Trim().ToLowerInvariant() is "absolute" or "abs" or "percent" or "pct" or "relative" or "%";

        public static string NormalizeToleranceMode(string? mode) =>
            mode?.Trim().ToLowerInvariant() is "percent" or "pct" or "relative" or "%"
                ? "percent"
                : "absolute";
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
                Phase1PayloadCodec.TryDeserialize<NumericPayload>(pq.PayloadJson, out var numP) &&
                !string.IsNullOrWhiteSpace(numP?.ImagePath))
            {
                assets.Add(numP.ImagePath);
            }
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            Phase1PayloadCodec.TryDeserialize<NumericPayload>(payloadJson, out var nm) &&
            nm is not null &&
            !string.IsNullOrWhiteSpace(nm.Prompt) &&
            double.IsFinite(nm.Answer) &&
            double.IsFinite(nm.Tolerance) &&
            nm.Tolerance >= 0 &&
            Phase3PayloadRules.IsValidToleranceMode(nm.ToleranceMode) &&
            isSafeRelativeAssetPath(nm.ImagePath);
    }
}
