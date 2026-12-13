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
