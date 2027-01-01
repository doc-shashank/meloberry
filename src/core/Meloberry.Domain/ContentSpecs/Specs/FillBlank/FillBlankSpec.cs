using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record FillBlankSlot(
        int Index,
        IReadOnlyList<string> Answers);

    public sealed record FillBlankPayload(
        string Text,
        IReadOnlyList<FillBlankSlot> Blanks,
        bool Fuzzy,
        bool CaseSensitive,
        string? Explanation,
        string? Placeholder = null,
        string? ImagePath = null);

    public readonly record struct FillBlankSpan(int OpenIndex, int CloseIndex);

    public static partial class PayloadRules
    {
        public static Result<IReadOnlyList<FillBlankSpan>> FindFillBlankSpans(string template)
        {
            var spans = new List<FillBlankSpan>();
            int i = 0;
            while (i < template.Length)
            {
                if (TrySkipInlineCodeSpan(template, i, out int afterCode))
                {
                    i = afterCode;
                    continue;
                }
                if (TrySkipMathSpan(template, i, out int afterMath))
                {
                    i = afterMath;
                    continue;
                }

                if (i + 1 < template.Length && template[i] == '}' && template[i + 1] == '}')
                    return new Error("FillBlank.UnbalancedDelimiters", "Found unmatched '}}' delimiter in fill-in-the-blank template.", ErrorType.Validation);

                if (i + 1 < template.Length && template[i] == '{' && template[i + 1] == '{')
                {
                    int openIdx = i;
                    int j = i + 2;
                    int closeIdx = -1;
                    while (j < template.Length)
                    {
                        if (TrySkipInlineCodeSpan(template, j, out int afterInnerCode))
                        {
                            j = afterInnerCode;
                            continue;
                        }
                        if (TrySkipMathSpan(template, j, out int afterInnerMath))
                        {
                            j = afterInnerMath;
                            continue;
                        }
                        if (j + 1 < template.Length && template[j] == '{' && template[j + 1] == '{')
                            return new Error("FillBlank.UnbalancedDelimiters", "Nested '{{' delimiter inside blank in fill-in-the-blank template.", ErrorType.Validation);
                        if (j + 1 < template.Length && template[j] == '}' && template[j + 1] == '}')
                        {
                            closeIdx = j;
                            break;
                        }
                        j++;
                    }

                    if (closeIdx < 0)
                        return new Error("FillBlank.UnbalancedDelimiters", "Unclosed '{{' delimiter in fill-in-the-blank template.", ErrorType.Validation);

                    spans.Add(new FillBlankSpan(openIdx, closeIdx));
                    i = closeIdx + 2;
                    continue;
                }

                i++;
            }

            return spans;
        }

        public static Result<IReadOnlyList<FillBlankSlot>> ParseFillBlankTemplate(string? template)
        {
            if (string.IsNullOrWhiteSpace(template))
                return new Error("FillBlank.EmptyTemplate", "Fill-in-the-blank prompt text cannot be empty.", ErrorType.Validation);

            var spansRes = FindFillBlankSpans(template);
            if (!spansRes.IsSuccess)
                return spansRes.Error!;

            var slots = new List<FillBlankSlot>(spansRes.Value.Count);
            foreach (var span in spansRes.Value)
            {
                var inner = template[(span.OpenIndex + 2)..span.CloseIndex];
                var parts = SplitPipeAliases(inner);
                var answers = new List<string>(parts.Count);
                foreach (var part in parts)
                {
                    var trimmed = part.Trim();
                    if (string.IsNullOrEmpty(trimmed))
                        return new Error("FillBlank.EmptyAnswer", $"Blank #{slots.Count + 1} contains an empty answer or alias.", ErrorType.Validation);
                    answers.Add(trimmed);
                }

                if (answers.Count == 0)
                    return new Error("FillBlank.EmptyAnswer", $"Blank #{slots.Count + 1} has no accepted answers.", ErrorType.Validation);

                slots.Add(new FillBlankSlot(slots.Count + 1, answers));
            }

            if (slots.Count == 0)
                return new Error("FillBlank.NoBlanks", "Fill-in-the-blank template must contain at least one '{{answer}}' blank.", ErrorType.Validation);

            return slots;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.FillBlank
{
    public sealed class FillBlankSpecDescriptor : IContentSpecDescriptor
    {
        public static FillBlankSpecDescriptor Instance { get; } = new();

        public string Topic => "fill-blank";
        public string Category => "question";
        public string DisplayName => "Fill in the Blank";
        public QuestionType? QuestionType => Ir.QuestionType.FillBlank;
        public bool IsCompositeQuestion => true;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<FillBlankPayload>(pq.PayloadJson, out var fb) &&
                !string.IsNullOrWhiteSpace(fb?.ImagePath))
            {
                assets.Add(fb.ImagePath);
            }
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<FillBlankPayload>(pq.PayloadJson, out var fb) && fb is not null
                ? (fb.Text, fb.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<FillBlankPayload>(pq.PayloadJson, out var fb) ||
                fb is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(fb.Text)) yield return fb.Text;
            if (!string.IsNullOrWhiteSpace(fb.Explanation)) yield return fb.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
            SpecDescriptorHelpers.HasNonEmptyString(dataObject, "text")
                ? (true, null)
                : (false, "Fill-blank spec requires a non-empty 'text' template.");

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["text"] = "The primary ion entering during depolarization is {{sodium | Na+}}.",
                ["fuzzy"] = !SpecDescriptorHelpers.HasToken(subtypeTokens, "exact"),
                ["caseSensitive"] = SpecDescriptorHelpers.HasToken(subtypeTokens, "caseSensitive")
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<FillBlankPayload>(pq.PayloadJson, out var fb) ||
                fb is null)
                return null;

            var obj = new JsonObject
            {
                ["text"] = fb.Text,
                ["fuzzy"] = fb.Fuzzy,
                ["caseSensitive"] = fb.CaseSensitive
            };
            if (!string.IsNullOrWhiteSpace(fb.Placeholder)) obj["placeholder"] = fb.Placeholder;
            if (!string.IsNullOrWhiteSpace(fb.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(fb.ImagePath);
            if (!string.IsNullOrWhiteSpace(fb.Explanation)) obj["explanation"] = fb.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<FillBlankPayload>(payloadJson, out var fb) &&
            fb is not null &&
            !string.IsNullOrWhiteSpace(fb.Text) &&
            fb.Blanks is { Count: > 0 } &&
            fb.Blanks.All(b => b is not null && b.Answers is { Count: > 0 }) &&
            isSafeRelativeAssetPath(fb.ImagePath);
    }
}
