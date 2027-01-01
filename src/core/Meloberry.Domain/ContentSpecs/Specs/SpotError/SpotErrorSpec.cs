using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record SpotErrorSegment(
        int? SpanIndex,
        string Text,
        bool IsCandidate,
        bool IsError,
        IReadOnlyList<string>? Corrections);

    public sealed record SpotErrorPayload(
        string Text,
        IReadOnlyList<SpotErrorSegment> Segments,
        bool RequireFix,
        bool AllowNoError,
        bool NoError,
        string? Explanation,
        string? ImagePath = null);

    public static partial class PayloadRules
    {
        [GeneratedRegex(@"^~~(?<wrong>.*?)~~\s*->\s*(?<fix>.*)$", RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex SpotErrorFaultRegex();

        public static Result<IReadOnlyList<SpotErrorSegment>> ParseSpotErrorTemplate(string? template)
        {
            if (string.IsNullOrWhiteSpace(template))
                return new Error("SpotError.EmptyTemplate", "Spot-the-error statement text cannot be empty.", ErrorType.Validation);

            var segments = new List<SpotErrorSegment>();
            var plain = new StringBuilder();
            int spanIdx = 0;

            for (int i = 0; i < template.Length; i++)
            {
                if (TrySkipInlineCodeSpan(template, i, out int afterCode))
                {
                    plain.Append(template, i, afterCode - i);
                    i = afterCode - 1;
                    continue;
                }
                if (TrySkipMathSpan(template, i, out int afterMath))
                {
                    plain.Append(template, i, afterMath - i);
                    i = afterMath - 1;
                    continue;
                }

                char c = template[i];
                if (c == '\\' && i + 1 < template.Length && template[i + 1] == '\\')
                {
                    plain.Append("\\\\");
                    i++;
                    continue;
                }
                if (c == '\\' && i + 1 < template.Length && (template[i + 1] == '[' || template[i + 1] == ']'))
                {
                    plain.Append(template[++i]);
                    continue;
                }

                if (c == ']')
                    return new Error("SpotError.UnbalancedBrackets", "Found unmatched ']' bracket in spot-the-error statement.", ErrorType.Validation);

                if (c == '[')
                {
                    if (plain.Length > 0)
                    {
                        segments.Add(new SpotErrorSegment(null, plain.ToString(), IsCandidate: false, IsError: false, Corrections: null));
                        plain.Clear();
                    }

                    int closeIdx = -1;
                    var innerSb = new StringBuilder();
                    for (int j = i + 1; j < template.Length; j++)
                    {
                        if (TrySkipInlineCodeSpan(template, j, out int afterInnerCode))
                        {
                            innerSb.Append(template, j, afterInnerCode - j);
                            j = afterInnerCode - 1;
                            continue;
                        }
                        if (TrySkipMathSpan(template, j, out int afterInnerMath))
                        {
                            innerSb.Append(template, j, afterInnerMath - j);
                            j = afterInnerMath - 1;
                            continue;
                        }
                        if (template[j] == '\\' && j + 1 < template.Length && template[j + 1] == '\\')
                        {
                            innerSb.Append("\\\\");
                            j++;
                            continue;
                        }
                        if (template[j] == '\\' && j + 1 < template.Length && (template[j + 1] == '[' || template[j + 1] == ']'))
                        {
                            innerSb.Append(template[++j]);
                            continue;
                        }
                        if (template[j] == '[')
                            return new Error("SpotError.UnbalancedBrackets", "Nested '[' bracket inside candidate span in spot-the-error statement.", ErrorType.Validation);
                        if (template[j] == ']')
                        {
                            closeIdx = j;
                            break;
                        }
                        innerSb.Append(template[j]);
                    }

                    if (closeIdx < 0)
                        return new Error("SpotError.UnbalancedBrackets", "Unclosed '[' candidate span in spot-the-error statement.", ErrorType.Validation);

                    var inner = innerSb.ToString().Trim();
                    if (string.IsNullOrEmpty(inner))
                        return new Error("SpotError.EmptySpan", "Spot-the-error statement contains an empty '[]' candidate span.", ErrorType.Validation);

                    spanIdx++;
                    if (inner.Contains("~~", StringComparison.Ordinal))
                    {
                        var m = SpotErrorFaultRegex().Match(inner);
                        if (!m.Success)
                            return new Error("SpotError.EmptyCorrection", $"Malformed error span '[{inner}]'. Use '[~~wrong~~ -> correction | alias]'.", ErrorType.Validation);

                        var wrongText = m.Groups["wrong"].Value.Trim();
                        var fixRaw = m.Groups["fix"].Value.Trim();
                        if (string.IsNullOrEmpty(wrongText) || string.IsNullOrEmpty(fixRaw))
                            return new Error("SpotError.EmptyCorrection", $"Error span '[{inner}]' must specify non-empty wrong text and correction.", ErrorType.Validation);

                        var fixParts = SplitPipeAliases(fixRaw);
                        var corrections = new List<string>(fixParts.Count);
                        foreach (var fp in fixParts)
                        {
                            var trimmedFix = fp.Trim();
                            if (string.IsNullOrEmpty(trimmedFix))
                                return new Error("SpotError.EmptyCorrection", $"Error span '[{inner}]' contains an empty correction alias.", ErrorType.Validation);
                            corrections.Add(trimmedFix);
                        }

                        segments.Add(new SpotErrorSegment(spanIdx, wrongText, IsCandidate: true, IsError: true, Corrections: corrections));
                    }
                    else
                    {
                        segments.Add(new SpotErrorSegment(spanIdx, inner, IsCandidate: true, IsError: false, Corrections: null));
                    }

                    i = closeIdx;
                    continue;
                }

                plain.Append(c);
            }

            if (plain.Length > 0)
                segments.Add(new SpotErrorSegment(null, plain.ToString(), IsCandidate: false, IsError: false, Corrections: null));

            return segments;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.SpotError
{
    public sealed class SpotErrorSpecDescriptor : IContentSpecDescriptor
    {
        public static SpotErrorSpecDescriptor Instance { get; } = new();

        public string Topic => "spot-error";
        public string Category => "question";
        public string DisplayName => "Spot the Error";
        public QuestionType? QuestionType => Ir.QuestionType.SpotError;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<SpotErrorPayload>(pq.PayloadJson, out var se) &&
                !string.IsNullOrWhiteSpace(se?.ImagePath))
            {
                assets.Add(se.ImagePath);
            }
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<SpotErrorPayload>(pq.PayloadJson, out var se) && se is not null
                ? (se.Text, se.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<SpotErrorPayload>(pq.PayloadJson, out var se) ||
                se is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(se.Text)) yield return se.Text;
            if (!string.IsNullOrWhiteSpace(se.Explanation)) yield return se.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
            SpecDescriptorHelpers.HasNonEmptyString(dataObject, "text")
                ? (true, null)
                : (false, "Spot-error spec requires a non-empty 'text' statement.");

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["text"] = "The [left ventricle] pumps blood into the [~~pulmonary artery~~ -> aorta].",
                ["requireFix"] = SpecDescriptorHelpers.HasToken(subtypeTokens, "requireFix"),
                ["allowNoError"] = SpecDescriptorHelpers.HasToken(subtypeTokens, "allowNoError")
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<SpotErrorPayload>(pq.PayloadJson, out var se) ||
                se is null)
                return null;

            var obj = new JsonObject
            {
                ["text"] = se.Text,
                ["requireFix"] = se.RequireFix,
                ["allowNoError"] = se.AllowNoError,
                ["noError"] = se.NoError
            };
            if (!string.IsNullOrWhiteSpace(se.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(se.ImagePath);
            if (!string.IsNullOrWhiteSpace(se.Explanation)) obj["explanation"] = se.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<SpotErrorPayload>(payloadJson, out var se) &&
            se is not null &&
            !string.IsNullOrWhiteSpace(se.Text) &&
            se.Segments is { Count: > 0 } &&
            se.Segments.All(s => s is not null && s.Text is not null) &&
            isSafeRelativeAssetPath(se.ImagePath);
    }
}
