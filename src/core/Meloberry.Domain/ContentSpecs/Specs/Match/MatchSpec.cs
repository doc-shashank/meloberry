using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record MatchPair(
        int PairId,
        string? Left,
        string? Right,
        string? LeftImagePath = null,
        string? RightImagePath = null);

    [JsonConverter(typeof(MatchDistractorJsonConverter))]
    public sealed record MatchDistractor(
        string? Text,
        string? ImagePath = null)
    {
        public static MatchDistractor FromText(string text) => new(text, null);
    }

    public sealed class MatchDistractorJsonConverter : JsonConverter<MatchDistractor>
    {
        public override MatchDistractor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
                return new MatchDistractor(reader.GetString(), null);
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                using var doc = JsonDocument.ParseValue(ref reader);
                string? text = null, imagePath = null;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "text", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                        text = prop.Value.GetString();
                    else if (string.Equals(prop.Name, "imagePath", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                        imagePath = prop.Value.GetString();
                }
                return new MatchDistractor(text, imagePath);
            }
            throw new JsonException($"Unexpected token '{reader.TokenType}' when parsing match distractor.");
        }

        public override void Write(Utf8JsonWriter writer, MatchDistractor value, JsonSerializerOptions options)
        {
            if (string.IsNullOrWhiteSpace(value.ImagePath))
            {
                writer.WriteStringValue(value.Text ?? string.Empty);
                return;
            }
            writer.WriteStartObject();
            if (!string.IsNullOrWhiteSpace(value.Text)) writer.WriteString("text", value.Text);
            writer.WriteString("imagePath", value.ImagePath);
            writer.WriteEndObject();
        }
    }

    public sealed record MatchPayload(
        string? Title,
        IReadOnlyList<MatchPair> Pairs,
        IReadOnlyList<MatchDistractor> Distractors,
        string? Explanation,
        string? LeftHeader = null,
        string? RightHeader = null,
        bool ShuffleBank = true);

    public static partial class PayloadRules
    {
        public const int MaxMatchPairs = 12;
        public const int MaxMatchDistractors = 6;
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Match
{
    public sealed class MatchSpecDescriptor : IContentSpecDescriptor
    {
        public static MatchSpecDescriptor Instance { get; } = new();

        public string Topic => "match";
        public string Category => "question";
        public string DisplayName => "Matching";
        public QuestionType? QuestionType => Ir.QuestionType.Match;
        public bool IsCompositeQuestion => true;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MatchPayload>(pq.PayloadJson, out var mt) ||
                mt is null)
                return;
            foreach (var p in mt.Pairs ?? [])
            {
                if (!string.IsNullOrWhiteSpace(p?.LeftImagePath)) assets.Add(p.LeftImagePath);
                if (!string.IsNullOrWhiteSpace(p?.RightImagePath)) assets.Add(p.RightImagePath);
            }
            foreach (var d in mt.Distractors ?? [])
                if (!string.IsNullOrWhiteSpace(d?.ImagePath)) assets.Add(d.ImagePath);
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<MatchPayload>(pq.PayloadJson, out var mt) && mt is not null
                ? (mt.Title ?? "Matching", mt.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MatchPayload>(pq.PayloadJson, out var mt) ||
                mt is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(mt.Title)) yield return mt.Title;
            if (!string.IsNullOrWhiteSpace(mt.LeftHeader)) yield return mt.LeftHeader;
            if (!string.IsNullOrWhiteSpace(mt.RightHeader)) yield return mt.RightHeader;
            if (mt.Pairs is not null)
                foreach (var p in mt.Pairs)
                {
                    if (!string.IsNullOrWhiteSpace(p.Left)) yield return p.Left;
                    if (!string.IsNullOrWhiteSpace(p.Right)) yield return p.Right;
                }
            if (mt.Distractors is not null)
                foreach (var d in mt.Distractors)
                    if (!string.IsNullOrWhiteSpace(d?.Text)) yield return d.Text;
            if (!string.IsNullOrWhiteSpace(mt.Explanation)) yield return mt.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
            SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "pairs")
                ? (true, null)
                : (false, "Match spec requires a non-empty 'pairs' array.");

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["title"] = "Match Pairs",
                ["pairs"] = new JsonArray(
                    new JsonObject { ["left"] = "Term A", ["right"] = "Definition A" },
                    new JsonObject { ["left"] = "Term B", ["right"] = "Definition B" })
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MatchPayload>(pq.PayloadJson, out var mt) ||
                mt is null)
                return null;

            var obj = new JsonObject();
            if (!string.IsNullOrWhiteSpace(mt.Title)) obj["title"] = mt.Title;
            if (!string.IsNullOrWhiteSpace(mt.LeftHeader)) obj["leftHeader"] = mt.LeftHeader;
            if (!string.IsNullOrWhiteSpace(mt.RightHeader)) obj["rightHeader"] = mt.RightHeader;
            if (!mt.ShuffleBank) obj["shuffleBank"] = false;
            var pairs = new JsonArray();
            foreach (var p in mt.Pairs ?? [])
            {
                var pObj = new JsonObject();
                if (!string.IsNullOrWhiteSpace(p.Left)) pObj["left"] = p.Left;
                if (!string.IsNullOrWhiteSpace(p.LeftImagePath)) pObj["leftImagePath"] = SpecDescriptorHelpers.NormalizeAsset(p.LeftImagePath);
                if (!string.IsNullOrWhiteSpace(p.Right)) pObj["right"] = p.Right;
                if (!string.IsNullOrWhiteSpace(p.RightImagePath)) pObj["rightImagePath"] = SpecDescriptorHelpers.NormalizeAsset(p.RightImagePath);
                pairs.Add(pObj);
            }
            obj["pairs"] = pairs;
            if (mt.Distractors is { Count: > 0 })
            {
                var distArr = new JsonArray();
                foreach (var d in mt.Distractors)
                {
                    if (string.IsNullOrWhiteSpace(d.ImagePath))
                        distArr.Add(d.Text ?? string.Empty);
                    else
                    {
                        var dObj = new JsonObject();
                        if (!string.IsNullOrWhiteSpace(d.Text)) dObj["text"] = d.Text;
                        dObj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(d.ImagePath);
                        distArr.Add(dObj);
                    }
                }
                obj["distractors"] = distArr;
            }
            if (!string.IsNullOrWhiteSpace(mt.Explanation)) obj["explanation"] = mt.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<MatchPayload>(payloadJson, out var mt) &&
            mt is not null &&
            mt.Pairs is { Count: >= 2 } &&
            mt.Pairs.All(p =>
                p is not null &&
                (!string.IsNullOrWhiteSpace(p.Left) || !string.IsNullOrWhiteSpace(p.LeftImagePath)) &&
                (!string.IsNullOrWhiteSpace(p.Right) || !string.IsNullOrWhiteSpace(p.RightImagePath)) &&
                isSafeRelativeAssetPath(p.LeftImagePath) &&
                isSafeRelativeAssetPath(p.RightImagePath)) &&
            (mt.Distractors is null || mt.Distractors.All(d =>
                d is not null &&
                (!string.IsNullOrWhiteSpace(d.Text) || !string.IsNullOrWhiteSpace(d.ImagePath)) &&
                isSafeRelativeAssetPath(d.ImagePath)));
    }
}
