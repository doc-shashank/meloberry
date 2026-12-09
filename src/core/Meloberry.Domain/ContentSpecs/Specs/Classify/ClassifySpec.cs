using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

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

    public static partial class Phase3PayloadRules
    {
        public const int MaxClassifyBuckets = 4;
        public const int MaxClassifyItems = 24;

        public static Result<ClassifyPayload> ParseClassifyLines(string? rawBody, string? title = null, string? explanation = null)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
                return new Error("Classify.EmptyBody", ":::classify requires '[Bucket]' headers and '- Item' bullets.", ErrorType.Validation);

            var lines = rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var buckets = new List<ClassifyBucket>();
            var items = new List<ClassifyItem>();
            int currentBucketId = -1;
            string? curItemText = null;
            int curItemBucketId = -1;
            string? activeFence = null;

            void FlushItem()
            {
                if (curItemText is null) return;
                items.Add(new ClassifyItem(items.Count, curItemBucketId, curItemText.Trim()));
                curItemText = null;
            }

            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (MarkdownFenceHelper.TryUpdateFenceState(trimmed, ref activeFence))
                {
                    if (curItemText is null)
                        return new Error("Classify.InvalidLine", "Code blocks cannot appear outside a '- Item' inside :::classify.", ErrorType.Validation);
                    curItemText += "\n" + rawLine.TrimEnd();
                    continue;
                }

                if (activeFence is null && trimmed.StartsWith('[') && trimmed.EndsWith(']') && !trimmed.Contains("]("))
                {
                    FlushItem();
                    var bucketName = trimmed[1..^1].Trim();
                    if (string.IsNullOrWhiteSpace(bucketName))
                        return new Error("Classify.EmptyBucketName", "Bucket header '[]' cannot be empty.", ErrorType.Validation);

                    var existing = buckets.FirstOrDefault(b => string.Equals(b.Name, bucketName, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null)
                    {
                        currentBucketId = existing.BucketId;
                    }
                    else
                    {
                        currentBucketId = buckets.Count;
                        buckets.Add(new ClassifyBucket(currentBucketId, bucketName));
                    }
                    continue;
                }

                if (activeFence is null && rawLine.Length > 0 && !char.IsWhiteSpace(rawLine[0]))
                {
                    var m = BulletLineRegex().Match(rawLine);
                    if (m.Success)
                    {
                        if (currentBucketId < 0)
                            return new Error("Classify.ItemBeforeBucket", $"Item '{m.Groups[1].Value.Trim()}' appears before any '[Bucket]' header.", ErrorType.Validation);

                        FlushItem();
                        var text = m.Groups[1].Value.Trim();
                        if (string.IsNullOrWhiteSpace(text))
                            return new Error("Classify.EmptyItem", "Classification bullet item cannot be empty.", ErrorType.Validation);
                        curItemText = text;
                        curItemBucketId = currentBucketId;
                        continue;
                    }
                }

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    if (activeFence is not null && curItemText is not null)
                        curItemText += "\n";
                    continue;
                }

                if (curItemText is not null && (activeFence is not null || (rawLine.Length > 0 && char.IsWhiteSpace(rawLine[0]))))
                {
                    curItemText += "\n" + (activeFence is not null ? rawLine.TrimEnd() : trimmed);
                    continue;
                }

                return new Error("Classify.InvalidLine", $"Unexpected line '{trimmed}' in :::classify. Expected '[BucketName]' or '- Item text'.", ErrorType.Validation);
            }

            FlushItem();
            if (buckets.Count == 0 || items.Count == 0)
                return new Error("Classify.InsufficientContent", ":::classify requires '[Bucket]' headers and at least one '- Item'.", ErrorType.Validation);

            return new ClassifyPayload(
                string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
                buckets,
                items,
                string.IsNullOrWhiteSpace(explanation) ? null : explanation.Trim());
        }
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

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            Phase1PayloadCodec.TryDeserialize<ClassifyPayload>(payloadJson, out var cl) &&
            cl is not null &&
            cl.Buckets is { Count: >= 2 } &&
            cl.Buckets.All(b => b is not null && !string.IsNullOrWhiteSpace(b.Name)) &&
            cl.Items is { Count: >= 2 } &&
            cl.Items.All(it => it is not null && !string.IsNullOrWhiteSpace(it.Text));
    }
}
