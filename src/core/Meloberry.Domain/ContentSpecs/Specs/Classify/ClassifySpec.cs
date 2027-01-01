using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record ClassifyBucket(
        int BucketId,
        string Name);

    public sealed record ClassifyItem(
        int ItemId,
        int? BucketId,
        string? Text,
        string? ImagePath = null,
        bool IsDistractor = false);

    public sealed record ClassifyPayload(
        string? Title,
        IReadOnlyList<ClassifyBucket> Buckets,
        IReadOnlyList<ClassifyItem> Items,
        string? Explanation,
        bool ShuffleBank = true);

    public static partial class PayloadRules
    {
        public const int MaxClassifyBuckets = 4;
        public const int MaxClassifyItems = 24;
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Classify
{
    public sealed class ClassifySpecDescriptor : IContentSpecDescriptor
    {
        public static ClassifySpecDescriptor Instance { get; } = new();

        public string Topic => "classify";
        public string Category => "question";
        public string DisplayName => "Classification";
        public QuestionType? QuestionType => Ir.QuestionType.Classify;
        public bool IsCompositeQuestion => true;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<ClassifyPayload>(pq.PayloadJson, out var cl) ||
                cl?.Items is null)
                return;
            foreach (var it in cl.Items)
                if (!string.IsNullOrWhiteSpace(it?.ImagePath))
                    assets.Add(it.ImagePath);
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<ClassifyPayload>(pq.PayloadJson, out var cl) && cl is not null
                ? (cl.Title ?? "Classification", cl.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<ClassifyPayload>(pq.PayloadJson, out var cl) ||
                cl is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(cl.Title)) yield return cl.Title;
            if (cl.Buckets is not null)
                foreach (var b in cl.Buckets)
                    if (!string.IsNullOrWhiteSpace(b.Name)) yield return b.Name;
            if (cl.Items is not null)
                foreach (var it in cl.Items)
                    if (!string.IsNullOrWhiteSpace(it.Text)) yield return it.Text;
            if (!string.IsNullOrWhiteSpace(cl.Explanation)) yield return cl.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "buckets"))
                return (false, "Classify spec requires a non-empty 'buckets' array.");
            if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "items"))
                return (false, "Classify spec requires a non-empty 'items' array.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["title"] = "Classify Items",
                ["buckets"] = new JsonArray("Category A", "Category B"),
                ["items"] = new JsonArray(
                    new JsonObject { ["bucket"] = "Category A", ["text"] = "Item 1" },
                    new JsonObject { ["bucket"] = "Category B", ["text"] = "Item 2" })
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<ClassifyPayload>(pq.PayloadJson, out var cl) ||
                cl is null)
                return null;

            var obj = new JsonObject();
            if (!string.IsNullOrWhiteSpace(cl.Title)) obj["title"] = cl.Title;
            if (!cl.ShuffleBank) obj["shuffleBank"] = false;
            var bucketById = (cl.Buckets ?? []).ToDictionary(b => b.BucketId, b => b.Name);
            obj["buckets"] = new JsonArray((cl.Buckets ?? []).Select(b => (JsonNode)b.Name).ToArray());
            var items = new JsonArray();
            foreach (var it in cl.Items ?? [])
            {
                var itemObj = new JsonObject();
                if (it.IsDistractor)
                    itemObj["isDistractor"] = true;
                else if (it.BucketId.HasValue)
                    itemObj["bucket"] = bucketById.TryGetValue(it.BucketId.Value, out var bn) ? bn : string.Empty;
                if (!string.IsNullOrWhiteSpace(it.Text)) itemObj["text"] = it.Text;
                if (!string.IsNullOrWhiteSpace(it.ImagePath)) itemObj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(it.ImagePath);
                items.Add(itemObj);
            }
            obj["items"] = items;
            if (!string.IsNullOrWhiteSpace(cl.Explanation)) obj["explanation"] = cl.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<ClassifyPayload>(payloadJson, out var cl) &&
            cl is not null &&
            cl.Buckets is { Count: >= 2 } &&
            cl.Buckets.All(b => b is not null && !string.IsNullOrWhiteSpace(b.Name)) &&
            cl.Items is { Count: >= 1 } &&
            cl.Items.All(it => it is not null && (!string.IsNullOrWhiteSpace(it.Text) || !string.IsNullOrWhiteSpace(it.ImagePath)) && isSafeRelativeAssetPath(it.ImagePath));
    }
}
