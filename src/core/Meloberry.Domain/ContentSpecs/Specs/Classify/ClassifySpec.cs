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
        int BucketId,
        string Text);

    public sealed record ClassifyPayload(
        string? Title,
        IReadOnlyList<ClassifyBucket> Buckets,
        IReadOnlyList<ClassifyItem> Items,
        string? Explanation);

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
            var bucketById = (cl.Buckets ?? []).ToDictionary(b => b.BucketId, b => b.Name);
            obj["buckets"] = new JsonArray((cl.Buckets ?? []).Select(b => (JsonNode)b.Name).ToArray());
            var items = new JsonArray();
            foreach (var it in cl.Items ?? [])
            {
                items.Add(new JsonObject
                {
                    ["bucket"] = bucketById.TryGetValue(it.BucketId, out var bn) ? bn : string.Empty,
                    ["text"] = it.Text
                });
            }
            obj["items"] = items;
            if (!string.IsNullOrWhiteSpace(cl.Explanation)) obj["explanation"] = cl.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<ClassifyPayload>(payloadJson, out var cl) &&
            cl is not null &&
            cl.Buckets is { Count: >= 2 } &&
            cl.Buckets.All(b => b is not null && !string.IsNullOrWhiteSpace(b.Name)) &&
            cl.Items is { Count: >= 2 } &&
            cl.Items.All(it => it is not null && !string.IsNullOrWhiteSpace(it.Text));
    }
}
